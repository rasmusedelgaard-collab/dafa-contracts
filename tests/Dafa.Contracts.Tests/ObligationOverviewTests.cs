using Dafa.Contracts.Core.Common;
using Dafa.Contracts.Core.Domain;
using Dafa.Contracts.Core.Dtos;
using Microsoft.EntityFrameworkCore;

namespace Dafa.Contracts.Tests;

/// <summary>December 2026: the "Tasks and obligations" page, completion history and start page counts.</summary>
public class ObligationOverviewTests
{
    private static Obligation Add(TestWorld world, Guid contractId, string description, Guid responsible, int? dueInDays, int? frequency = null, ObligationStatus status = ObligationStatus.Open)
    {
        var o = new Obligation
        {
            Id = Guid.NewGuid(),
            ContractId = contractId,
            Description = description,
            ResponsibleId = responsible,
            DueDate = dueInDays is null ? null : world.Clock.Today.AddDays(dueInDays.Value),
            FrequencyMonths = frequency,
            Status = status
        };
        using var db = world.NewDb();
        db.Obligations.Add(o);
        db.SaveChanges();
        return o;
    }

    [Fact]
    public async Task List_DefaultsToMyOpenItems_SortedByDueDate_WithCounts()
    {
        using var world = new TestWorld();
        var c = world.AddContract(x => x.Title = "IT services");
        Add(world, c.Id, "Later", world.Owner, 40);
        Add(world, c.Id, "Overdue report", world.Owner, -3);
        Add(world, c.Id, "Soon", world.Owner, 10);
        Add(world, c.Id, "No date", world.Owner, null);
        Add(world, c.Id, "Finished", world.Owner, -20, status: ObligationStatus.Done);
        Add(world, c.Id, "Someone else's", world.PurchasingHead, 5);

        var list = await world.As(world.Owner).ObligationOverview.ListAsync(new ObligationQuery(), null);

        Assert.Equal(new[] { "Overdue report", "Soon", "Later", "No date" }, list.Items.Select(i => i.Description));
        Assert.True(list.Items[0].Overdue);
        Assert.Equal("IT services", list.Items[0].ContractTitle);
        Assert.Equal(4, list.Counts.Open);
        Assert.Equal(1, list.Counts.Overdue);
        Assert.Equal(1, list.Counts.Due30);
        Assert.Equal(1, list.Counts.NoDueDate);
        Assert.Equal(1, list.Counts.Done);
        Assert.All(list.Items, i => Assert.True(i.CanManage));
        Assert.All(list.Items, i => Assert.True(i.CanReassign)); // Owner owns the document
    }

    [Fact]
    public async Task List_FiltersByStatusScopeAndSearch()
    {
        using var world = new TestWorld();
        var a = world.AddContract(x => { x.Title = "Cleaning"; x.CounterpartyName = "ISS"; });
        var b = world.AddContract(x => { x.Title = "Hosting"; x.CounterpartyName = "Atea"; });
        Add(world, a.Id, "Quality audit", world.Owner, -1);
        Add(world, b.Id, "SLA report", world.PurchasingHead, 20);

        var asOwner = world.As(world.Owner).ObligationOverview;
        Assert.Single((await asOwner.ListAsync(new ObligationQuery { Status = "overdue" }, null)).Items);
        Assert.Empty((await asOwner.ListAsync(new ObligationQuery { Status = "due30" }, null)).Items);
        Assert.Equal(2, (await asOwner.ListAsync(new ObligationQuery { Scope = "all" }, null)).Total);
        var search = await asOwner.ListAsync(new ObligationQuery { Scope = "all", Q = "atea" }, null);
        Assert.Equal("SLA report", Assert.Single(search.Items).Description);

        // A department member sees the department's items, but cannot reassign (not the document owner).
        var member = await world.As(world.PurchasingMember).ObligationOverview.ListAsync(new ObligationQuery { Scope = "department" }, null);
        Assert.Equal(2, member.Total);
        Assert.All(member.Items, i => Assert.False(i.CanReassign));
    }

    [Fact]
    public async Task List_OnlyShowsItemsOnDocumentsTheCallerCanSee()
    {
        using var world = new TestWorld();
        var c = world.AddContract();
        Add(world, c.Id, "Hidden", world.Owner, 5);
        var list = await world.As(world.Outsider).ObligationOverview.ListAsync(new ObligationQuery { Scope = "all" }, null);
        Assert.Empty(list.Items);
        Assert.Equal(0, list.Counts.Open);
    }

    [Fact]
    public async Task Complete_KeepsHistoryWithNote_AndRollsRecurringItemForward()
    {
        using var world = new TestWorld();
        var c = world.AddContract();
        var o = Add(world, c.Id, "Quarterly report", world.Owner, -2, frequency: 3);
        var firstDue = o.DueDate;

        var dto = await world.As(world.Owner).Obligations.CompleteAsync(o.Id, "  Sent to finance  ");
        Assert.Equal("Open", dto.Status);
        Assert.Equal(firstDue!.Value.AddMonths(3), dto.DueDate);

        var history = await world.As(world.Owner).Obligations.HistoryAsync(o.Id);
        var row = Assert.Single(history);
        Assert.Equal("Sent to finance", row.Note);
        Assert.Equal(firstDue, row.DueDate);
        Assert.Equal("Owner User", row.CompletedByName);

        var list = await world.As(world.Owner).ObligationOverview.ListAsync(new ObligationQuery(), null);
        Assert.Equal("Sent to finance", list.Items.Single().LastNote);
        Assert.Equal("Owner User", list.Items.Single().LastCompletedByName);
    }

    [Fact]
    public async Task Complete_WithoutNote_StillRecordsHistory_AndADoneItemCannotBeCompletedAgain()
    {
        using var world = new TestWorld();
        var c = world.AddContract();
        var o = Add(world, c.Id, "One-off", world.Owner, 5);
        await world.As(world.Owner).Obligations.CompleteAsync(o.Id);
        Assert.Null(Assert.Single(await world.As(world.Owner).Obligations.HistoryAsync(o.Id)).Note);
        await Assert.ThrowsAsync<ConflictException>(() => world.As(world.Owner).Obligations.CompleteAsync(o.Id));
        await Assert.ThrowsAsync<InputValidationException>(() =>
            world.As(world.Owner).Obligations.CompleteAsync(Add(world, c.Id, "x", world.Owner, 1).Id, new string('a', 1001)));
    }

    [Fact]
    public async Task BulkComplete_IsAllOrNothing()
    {
        using var world = new TestWorld();
        var c = world.AddContract();
        var a = Add(world, c.Id, "A", world.Owner, 1);
        var done = Add(world, c.Id, "B", world.Owner, 1, status: ObligationStatus.Done);

        await Assert.ThrowsAsync<ConflictException>(() =>
            world.As(world.Owner).ObligationOverview.CompleteManyAsync(new BulkCompleteObligationsInput { Ids = new() { a.Id, done.Id } }));
        using (var db = world.NewDb())
        {
            Assert.Equal(ObligationStatus.Open, db.Obligations.AsNoTracking().Single(o => o.Id == a.Id).Status);
            Assert.False(db.ObligationCompletions.Any());
        }

        var result = await world.As(world.Owner).ObligationOverview.CompleteManyAsync(new BulkCompleteObligationsInput { Ids = new() { a.Id }, Note = "ok" });
        Assert.Equal(1, result.Updated);
    }

    [Fact]
    public async Task BulkReassign_OnlyAdminsAndDocumentOwners_AndTheNewPersonMustSeeTheDocument()
    {
        using var world = new TestWorld();
        var c = world.AddContract();
        var o = Add(world, c.Id, "Report", world.Owner, 10);

        // Department head can see the document but does not own it.
        await Assert.ThrowsAsync<ForbiddenException>(() =>
            world.As(world.PurchasingHead).ObligationOverview.ReassignManyAsync(new BulkReassignObligationsInput { Ids = new() { o.Id }, ResponsibleId = world.PurchasingMember }));
        // The outsider cannot see the document.
        await Assert.ThrowsAsync<InputValidationException>(() =>
            world.As(world.Owner).ObligationOverview.ReassignManyAsync(new BulkReassignObligationsInput { Ids = new() { o.Id }, ResponsibleId = world.Outsider }));

        var result = await world.As(world.Owner).ObligationOverview.ReassignManyAsync(new BulkReassignObligationsInput { Ids = new() { o.Id }, ResponsibleId = world.PurchasingMember });
        Assert.Equal(1, result.Updated);
        var admin = await world.As(world.Admin).ObligationOverview.ReassignManyAsync(new BulkReassignObligationsInput { Ids = new() { o.Id }, ResponsibleId = world.Owner });
        Assert.Equal(1, admin.Updated);
    }

    [Fact]
    public async Task Home_CountsMyOpenItems_AndListsThoseDueWithin60Days()
    {
        using var world = new TestWorld();
        var c = world.AddContract();
        Add(world, c.Id, "In 45 days", world.Owner, 45);
        Add(world, c.Id, "In 70 days", world.Owner, 70);
        Add(world, c.Id, "Overdue", world.Owner, -1);
        Add(world, c.Id, "No date", world.Owner, null);

        var home = await world.As(world.Owner).Queries.HomeAsync();
        Assert.Equal(4, home.MyObligations.Open);
        Assert.Equal(1, home.MyObligations.Overdue);
        Assert.Equal(1, home.MyObligations.NoDueDate);
        var titles = home.Tasks.Where(t => t.Kind == "Obligation").Select(t => t.Title).ToList();
        Assert.Contains("In 45 days", titles);
        Assert.DoesNotContain("In 70 days", titles);
    }

    [Fact]
    public async Task DeletingAnItem_RemovesItsHistory()
    {
        using var world = new TestWorld();
        var c = world.AddContract();
        var o = Add(world, c.Id, "Report", world.Owner, 5, frequency: 1);
        await world.As(world.Owner).Obligations.CompleteAsync(o.Id, "done");
        await world.As(world.Owner).Obligations.DeleteAsync(o.Id);
        using var db = world.NewDb();
        Assert.False(db.ObligationCompletions.Any());
    }
}
