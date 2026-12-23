using System.Text;
using Dafa.Contracts.Core.Abstractions;
using Dafa.Contracts.Core.Common;
using Dafa.Contracts.Core.Domain;
using Dafa.Contracts.Core.Dtos;
using Dafa.Contracts.Core.Services;
using Dafa.Contracts.Infrastructure.Data;
using Dafa.Contracts.Infrastructure.Providers;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Dafa.Contracts.Tests;

internal static class Release5Helpers
{
    public static CoverInput Cover(Guid userId, Guid deputyId, DateOnly first, DateOnly last, string? note = null) =>
        new() { UserId = userId, DeputyId = deputyId, From = first, To = last, Note = note };

    public static async Task<List<AuditEventDto>> EventsAsync(TestWorld world, string action)
    {
        var page = await world.As(world.Admin).AuditLog.QueryAsync(new AuditQuery { Action = new List<string> { action }, PageSize = 200 });
        return page.Items;
    }

    public static AuditChangeDto Change(AuditEventDto auditEvent, string field) =>
        auditEvent.Changes.Single(c => c.Field == field);
}

// ---------- item 2: holiday cover ----------

public class Release5CoverTests
{
    [Fact]
    public async Task AUser_CreatesChangesAndCancels_TheirOwnCover_AndEveryStepIsAudited()
    {
        using var world = new TestWorld();
        var today = world.Clock.Today;
        var member = world.As(world.PurchasingMember);

        var created = await member.Covers.CreateAsync(Release5Helpers.Cover(world.PurchasingMember, world.Deputy, today.AddDays(3), today.AddDays(10), "Summer holiday"));
        Assert.Equal("Upcoming", created.State);
        Assert.True(created.CanEdit);
        Assert.True(created.DeputyCanApprove);
        Assert.Equal("Purchasing Member", created.CreatedByName);
        Assert.Equal("Summer holiday", created.Note);

        var mine = await world.As(world.PurchasingMember).Covers.ListAsync(null, false);
        Assert.Single(mine);
        // The deputy sees it under "mine" too, and cannot change it.
        var asDeputy = await world.As(world.Deputy).Covers.ListAsync("mine", false);
        Assert.False(Assert.Single(asDeputy).CanEdit);

        var updated = await world.As(world.PurchasingMember).Covers.UpdateAsync(created.Id,
            Release5Helpers.Cover(world.PurchasingMember, world.Legal, today.AddDays(3), today.AddDays(12)));
        Assert.Equal(world.Legal, updated.DeputyId);

        await world.As(world.PurchasingMember).Covers.DeleteAsync(created.Id);
        Assert.Empty(await world.As(world.PurchasingMember).Covers.ListAsync(null, true));

        var createdEvent = Assert.Single(await Release5Helpers.EventsAsync(world, "cover.created"));
        Assert.Equal("Users", createdEvent.Area);
        Assert.Equal("Holiday cover: Purchasing Member", createdEvent.Subject);
        Assert.Equal("Deputy User", Release5Helpers.Change(createdEvent, "deputy").To);
        Assert.Null(Release5Helpers.Change(createdEvent, "deputy").From);
        Assert.Equal("date", Release5Helpers.Change(createdEvent, "from").Type);

        var updatedEvent = Assert.Single(await Release5Helpers.EventsAsync(world, "cover.updated"));
        var deputyChange = Release5Helpers.Change(updatedEvent, "deputy");
        Assert.Equal("Deputy User", deputyChange.From);
        Assert.Equal("Legal User", deputyChange.To);
        Assert.Equal("ref", deputyChange.Type);

        var deletedEvent = Assert.Single(await Release5Helpers.EventsAsync(world, "cover.deleted"));
        Assert.Equal("Legal User", Release5Helpers.Change(deletedEvent, "deputy").From);
        Assert.Null(Release5Helpers.Change(deletedEvent, "deputy").To);
    }

    [Fact]
    public async Task ADepartmentHead_ManagesTheirOwnDepartment_OtherDepartmentsAreRefused_AndAnAdministratorManagesEveryone()
    {
        using var world = new TestWorld();
        var today = world.Clock.Today;
        var input = Release5Helpers.Cover(world.PurchasingMember, world.Deputy, today.AddDays(1), today.AddDays(5));

        // Head of the member's own department.
        var byHead = await world.As(world.PurchasingHead).Covers.CreateAsync(input);
        Assert.Equal("Purchasing Head", byHead.CreatedByName);

        // Head of another department: refused, for create, change and cancel alike.
        var refused = await Assert.ThrowsAsync<NotPermittedException>(() => world.As(world.ItHead).Covers.CreateAsync(
            Release5Helpers.Cover(world.PurchasingMember, world.Deputy, today.AddDays(20), today.AddDays(25))));
        Assert.Equal(CoverRules.NotPermittedMessage, refused.Message);
        await Assert.ThrowsAsync<NotFoundException>(() => world.As(world.ItHead).Covers.UpdateAsync(byHead.Id, input));
        await Assert.ThrowsAsync<NotFoundException>(() => world.As(world.ItHead).Covers.DeleteAsync(byHead.Id));
        // The deputy is part of the cover, so they learn it exists, but may not change it.
        await Assert.ThrowsAsync<NotPermittedException>(() => world.As(world.Deputy).Covers.DeleteAsync(byHead.Id));
        // An ordinary colleague, and group management without another function: refused.
        await Assert.ThrowsAsync<NotPermittedException>(() => world.As(world.Outsider).Covers.CreateAsync(
            Release5Helpers.Cover(world.PurchasingMember, world.Deputy, today.AddDays(20), today.AddDays(25))));
        await Assert.ThrowsAsync<NotPermittedException>(() => world.As(world.Cfo).Covers.CreateAsync(
            Release5Helpers.Cover(world.PurchasingMember, world.Deputy, today.AddDays(20), today.AddDays(25))));

        // An administrator manages everyone and sees everything.
        var byAdmin = await world.As(world.Admin).Covers.CreateAsync(Release5Helpers.Cover(world.ItHead, world.Deputy, today, today.AddDays(2)));
        Assert.Equal("Current", byAdmin.State);
        Assert.Equal(2, (await world.As(world.Admin).Covers.ListAsync("all", false)).Count);
        await Assert.ThrowsAsync<NotPermittedException>(() => world.As(world.PurchasingHead).Covers.ListAsync("all", false));

        // "team" for the head: the member's cover, not the other department's.
        var team = await world.As(world.PurchasingHead).Covers.ListAsync("team", false);
        Assert.Equal(byHead.Id, Assert.Single(team).Id);
    }

    [Fact]
    public async Task AnEntityManager_ManagesPeopleWhoseHomeEntityTheyManage_AndTheTeamListShowsOnlyThem()
    {
        using var world = new TestWorld();
        var today = world.Clock.Today;
        world.UpdateUser(world.Outsider, u => u.HomeEntityId = world.EntityA);
        world.UpdateUser(world.Owner, u => u.HomeEntityId = world.EntityB);

        var cover = await world.As(world.EntityAManager).Covers.CreateAsync(Release5Helpers.Cover(world.Outsider, world.Deputy, today.AddDays(1), today.AddDays(3)));
        Assert.True(cover.CanEdit);
        await Assert.ThrowsAsync<NotPermittedException>(() => world.As(world.EntityAManager).Covers.CreateAsync(
            Release5Helpers.Cover(world.Owner, world.Deputy, today.AddDays(1), today.AddDays(3))));

        var team = await world.As(world.EntityAManager).Covers.TeamAsync();
        Assert.False(team.All);
        Assert.Equal("Entity A", Assert.Single(team.Entities).Name);
        var person = Assert.Single(team.People);
        Assert.Equal(world.Outsider, person.UserId);
        Assert.Equal(cover.Id, Assert.Single(person.Covers).Id);

        var headTeam = await world.As(world.PurchasingHead).Covers.TeamAsync();
        Assert.Equal("Purchasing", Assert.Single(headTeam.Departments).Name);
        Assert.Equal(world.PurchasingMember, Assert.Single(headTeam.People).UserId);

        // Someone without a function has no team.
        await Assert.ThrowsAsync<NotPermittedException>(() => world.As(world.Outsider).Covers.TeamAsync());
    }

    [Fact]
    public async Task Validation_Deputy_Dates_Overlap_AndCycle()
    {
        using var world = new TestWorld();
        var today = world.Clock.Today;
        var owner = world.As(world.Owner);

        var self = await Assert.ThrowsAsync<InputValidationException>(() => owner.Covers.CreateAsync(
            Release5Helpers.Cover(world.Owner, world.Owner, today.AddDays(1), today.AddDays(2))));
        Assert.True(self.Errors.ContainsKey("deputyId"));

        world.UpdateUser(world.Deputy, u => u.IsActive = false);
        var inactive = await Assert.ThrowsAsync<InputValidationException>(() => world.As(world.Owner).Covers.CreateAsync(
            Release5Helpers.Cover(world.Owner, world.Deputy, today.AddDays(1), today.AddDays(2))));
        Assert.Equal("The deputy must be an active user", inactive.Errors["deputyId"][0]);
        world.UpdateUser(world.Deputy, u => u.IsActive = true);

        var backwards = await Assert.ThrowsAsync<InputValidationException>(() => world.As(world.Owner).Covers.CreateAsync(
            Release5Helpers.Cover(world.Owner, world.Deputy, today.AddDays(5), today.AddDays(2))));
        Assert.True(backwards.Errors.ContainsKey("to"));

        var past = await Assert.ThrowsAsync<InputValidationException>(() => world.As(world.Owner).Covers.CreateAsync(
            Release5Helpers.Cover(world.Owner, world.Deputy, today.AddDays(-9), today.AddDays(-2))));
        Assert.Equal("The period has already ended", past.Errors["to"][0]);

        var first = await world.As(world.Owner).Covers.CreateAsync(Release5Helpers.Cover(world.Owner, world.Deputy, today.AddDays(1), today.AddDays(10)));

        // Overlap on the last day (inclusive) is a 409 with the existing cover's id.
        var overlap = await Assert.ThrowsAsync<ConflictException>(() => world.As(world.Owner).Covers.CreateAsync(
            Release5Helpers.Cover(world.Owner, world.Legal, today.AddDays(10), today.AddDays(12))));
        Assert.Equal(CoverRules.Overlap, overlap.ProblemType);
        Assert.Equal(first.Id, overlap.Extensions!["existingId"]);
        // The day after is fine; and the cover itself does not block its own update.
        await world.As(world.Owner).Covers.CreateAsync(Release5Helpers.Cover(world.Owner, world.Legal, today.AddDays(11), today.AddDays(12)));
        await world.As(world.Owner).Covers.UpdateAsync(first.Id, Release5Helpers.Cover(world.Owner, world.Deputy, today.AddDays(2), today.AddDays(10)));

        // The person who is away cannot be swapped on an existing cover.
        var swapped = await Assert.ThrowsAsync<InputValidationException>(() => world.As(world.Admin).Covers.UpdateAsync(first.Id,
            Release5Helpers.Cover(world.Legal, world.Deputy, today.AddDays(2), today.AddDays(10))));
        Assert.True(swapped.Errors.ContainsKey("userId"));

        // Cycle: the deputy is away in the same period with the owner as deputy.
        var cycle = await Assert.ThrowsAsync<InputValidationException>(() => world.As(world.Deputy).Covers.CreateAsync(
            Release5Helpers.Cover(world.Deputy, world.Owner, today.AddDays(5), today.AddDays(6))));
        Assert.True(cycle.Errors.ContainsKey("deputyId"));
        // Outside the period there is no cycle.
        await world.As(world.Deputy).Covers.CreateAsync(Release5Helpers.Cover(world.Deputy, world.Owner, today.AddDays(40), today.AddDays(45)));
    }

    [Fact]
    public async Task ADeputyWhoCannotApprove_IsSavedWithAWarning_AndApprovalsAreNotReroutedToThem()
    {
        using var world = new TestWorld();
        var today = world.Clock.Today;

        // Purchasing Member is a Reader: no Approver or Admin role.
        var cover = await world.As(world.Legal).Covers.CreateAsync(Release5Helpers.Cover(world.Legal, world.PurchasingMember, today.AddDays(-1), today.AddDays(5)));
        Assert.False(cover.DeputyCanApprove);
        Assert.True(cover.DeputyIsActive);
        Assert.Equal("Current", cover.State);

        using (var db = world.NewDb())
        {
            var directory = await ApproverDirectory.LoadAsync(db);
            Assert.Null(directory.ActiveDeputy(world.Legal, today));
        }

        // The same cover with an approver as deputy is followed.
        await world.As(world.Legal).Covers.UpdateAsync(cover.Id, Release5Helpers.Cover(world.Legal, world.Deputy, today.AddDays(-1), today.AddDays(5)));
        using (var db = world.NewDb())
        {
            var directory = await ApproverDirectory.LoadAsync(db);
            Assert.Equal(world.Deputy, directory.ActiveDeputy(world.Legal, today)!.Id);
        }
    }

    [Fact]
    public async Task Me_TellsWhoIsHead_AndWhoManagesATeam()
    {
        using var world = new TestWorld();
        var head = await world.As(world.PurchasingHead).Queries.MeAsync("Dev");
        Assert.Equal(new List<Guid> { world.Purchasing }, head.HeadOfDepartmentIds);
        Assert.True(head.CanManageTeamCover);
        var member = await world.As(world.PurchasingMember).Queries.MeAsync("Dev");
        Assert.Empty(member.HeadOfDepartmentIds);
        Assert.False(member.CanManageTeamCover);
        Assert.True((await world.As(world.Admin).Queries.MeAsync("Dev")).CanManageTeamCover);
        Assert.True((await world.As(world.EntityAManager).Queries.MeAsync("Dev")).CanManageTeamCover);
        // Group management alone gives no cover right.
        Assert.False((await world.As(world.Cfo).Queries.MeAsync("Dev")).CanManageTeamCover);
    }
}

// ---------- item 3: drafts ----------

public class Release5DraftTests
{
    private static Contract DraftElsewhere(TestWorld world, Guid creatorId) =>
        world.AddContract(c =>
        {
            c.Status = ContractStatus.Draft;
            c.SignedDate = null;
            c.SigningMethod = null;
            c.DepartmentId = world.It;
            c.EntityId = world.EntityB;
            c.OwnerId = world.ItHead;
            c.CreatedById = creatorId;
        });

    [Fact]
    public async Task TheCreatorOfADraft_SeesItWhileItIsADraft_OnHomeInMyDraftsAndInDetail_ButNotAfterwards()
    {
        using var world = new TestWorld();
        var draft = DraftElsewhere(world, world.Outsider);
        var active = world.AddContract();

        // The creator has no other access rule (not in IT, no entity management, not on the contract).
        var detail = await world.As(world.Outsider).Queries.GetDetailAsync(draft.Id, false);
        Assert.Equal(world.Outsider, detail.CreatedById);
        Assert.Equal("Outsider User", detail.CreatedByName);

        var list = await world.As(world.Outsider).Queries.ListAsync(new ContractListQuery { View = "myDrafts" });
        Assert.Equal(draft.Id, Assert.Single(list.Items).Id);

        var home = await world.As(world.Outsider).Queries.HomeAsync();
        Assert.Equal(1, home.DraftsToFinish);
        var task = Assert.Single(home.Tasks, t => t.Kind == "Draft");
        Assert.Equal(draft.Id, task.ContractId);
        Assert.Equal("Draft", task.Pill);
        Assert.Equal("info", task.Urgency);
        Assert.Contains("by Outsider User", task.Meta);
        Assert.True(task.CanDelete);
        // One row per draft: no separate "complete data" row for it.
        Assert.DoesNotContain(home.Tasks, t => t.Kind == "MissingData" && t.ContractId == draft.Id);

        // The owner has it on their home page too; a bystander does not see it at all.
        var ownerHome = await world.As(world.ItHead).Queries.HomeAsync();
        Assert.Contains(ownerHome.Tasks, t => t.Kind == "Draft" && t.ContractId == draft.Id);
        Assert.Equal(1, ownerHome.DraftsToFinish);
        await Assert.ThrowsAsync<ForbiddenException>(() => world.As(world.PurchasingMember).Queries.GetDetailAsync(draft.Id, false));
        Assert.Empty((await world.As(world.PurchasingMember).Queries.ListAsync(new ContractListQuery { View = "myDrafts" })).Items);

        // An active contract of the owner is not a draft task.
        var purchasingOwnerHome = await world.As(world.Owner).Queries.HomeAsync();
        Assert.DoesNotContain(purchasingOwnerHome.Tasks, t => t.Kind == "Draft" && t.ContractId == active.Id);

        // The rule ends when the contract leaves Draft.
        using (var db = world.NewDb())
        {
            db.Contracts.Single(c => c.Id == draft.Id).Status = ContractStatus.InApproval;
            db.SaveChanges();
        }
        await Assert.ThrowsAsync<ForbiddenException>(() => world.As(world.Outsider).Queries.GetDetailAsync(draft.Id, false));
        Assert.Equal(0, (await world.As(world.Outsider).Queries.HomeAsync()).DraftsToFinish);
    }

    [Fact]
    public async Task TheAccessFilter_AndTheRule_AgreeOnTheDraftCreator()
    {
        using var world = new TestWorld();
        var draft = DraftElsewhere(world, world.Outsider);
        var other = DraftElsewhere(world, world.Owner);
        using var db = world.NewDb();
        var profile = (await AccessProfileLoader.LoadAsync(db, world.Outsider))!;
        var visible = ContractAccessService.ApplyFilter(db.Contracts.AsNoTracking(), profile, new List<Guid>()).Select(c => c.Id).ToList();
        Assert.Contains(draft.Id, visible);
        Assert.DoesNotContain(other.Id, visible);
        Assert.True(ContractAccessRules.CanRead(profile, draft));
        Assert.False(ContractAccessRules.CanRead(profile, other));
        Assert.Contains("DraftCreator", ContractAccessRules.GrantingRules(profile, draft, false));
        // A Reader who created a draft may read it but not edit it; the role is still required.
        Assert.False(ContractAccessRules.CanEdit(profile, draft));
    }

    [Fact]
    public async Task ADraft_IsDeletedByItsCreator_WithItsDocuments_AndTheDeletionIsAudited()
    {
        using var world = new TestWorld();
        var draft = world.AddContract(c =>
        {
            c.Status = ContractStatus.Draft;
            c.SignedDate = null;
            c.SigningMethod = null;
            c.CreatedById = world.PurchasingHead;
        });
        var storeKey = draft.Id.ToString("N") + "/v1_draft.docx";
        world.Store.Files[storeKey] = Encoding.UTF8.GetBytes("draft");
        using (var db = world.NewDb())
        {
            db.Documents.Add(new ContractDocument { Id = Guid.NewGuid(), ContractId = draft.Id, Name = "draft.docx", Kind = DocumentKind.Main, StoreKey = storeKey, Version = 1, Size = 5, UploadedAt = world.Clock.UtcNow });
            db.Obligations.Add(new Obligation { Id = Guid.NewGuid(), ContractId = draft.Id, Description = "Report", ResponsibleId = world.Owner });
            db.SaveChanges();
        }

        // A department colleague can see the draft but did not create it and does not own it.
        var refused = await Assert.ThrowsAsync<NotPermittedException>(() => world.As(world.PurchasingMember).Commands.DeleteDraftAsync(draft.Id));
        Assert.Equal(ProblemTypesV4.NotPermitted, refused.ProblemType);
        // Someone who cannot see it at all learns nothing more.
        await Assert.ThrowsAsync<ForbiddenException>(() => world.As(world.Outsider).Commands.DeleteDraftAsync(draft.Id));

        var detail = await world.As(world.PurchasingHead).Queries.GetDetailAsync(draft.Id, false);
        Assert.True(detail.CanDelete);
        Assert.False((await world.As(world.PurchasingMember).Queries.GetDetailAsync(draft.Id, false)).CanDelete);

        await world.As(world.PurchasingHead).Commands.DeleteDraftAsync(draft.Id);

        using (var db = world.NewDb())
        {
            Assert.False(db.Contracts.Any(c => c.Id == draft.Id));
            Assert.False(db.Documents.Any(d => d.ContractId == draft.Id));
            Assert.False(db.Obligations.Any(o => o.ContractId == draft.Id));
        }
        Assert.False(world.Store.Files.ContainsKey(storeKey));
        var deleted = Assert.Single(await Release5Helpers.EventsAsync(world, "contract.deleted"));
        Assert.Null(deleted.ContractId);
        Assert.Contains(draft.ContractNo, deleted.Text);
        Assert.Contains(draft.Title, deleted.Text);
        Assert.Equal("Purchasing Head", deleted.Who);
    }

    [Fact]
    public async Task OnlyDraftsThatWereNeverApprovedOrSigned_CanBeDeleted_AndAStorageFailureDoesNotStopTheDelete()
    {
        using var world = new TestWorld();
        var active = world.AddContract();
        var notDraft = await Assert.ThrowsAsync<ConflictException>(() => world.As(world.Admin).Commands.DeleteDraftAsync(active.Id));
        Assert.Equal(DraftRules.NotDraft, notDraft.ProblemType);
        Assert.False((await world.As(world.Admin).Queries.GetDetailAsync(active.Id, false)).CanDelete);

        // A draft with an approval that is under way (or was approved) is no longer just a draft.
        var submitted = world.AddContract(c => { c.Status = ContractStatus.Draft; c.SignedDate = null; });
        using (var db = world.NewDb())
        {
            db.ApprovalInstances.Add(new ApprovalInstance { Id = Guid.NewGuid(), ContractId = submitted.Id, RuleName = "rule", Status = ApprovalStatus.Approved, StartedAt = world.Clock.UtcNow });
            db.SaveChanges();
        }
        var approved = await Assert.ThrowsAsync<ConflictException>(() => world.As(world.Owner).Commands.DeleteDraftAsync(submitted.Id));
        Assert.Equal(DraftRules.NotDraft, approved.ProblemType);

        // A draft that came back from a rejected approval may go; the owner may delete it; the store is down.
        var rejected = world.AddContract(c => { c.Status = ContractStatus.Draft; c.SignedDate = null; c.CreatedById = world.PurchasingHead; });
        using (var db = world.NewDb())
        {
            db.ApprovalInstances.Add(new ApprovalInstance { Id = Guid.NewGuid(), ContractId = rejected.Id, RuleName = "rule", Status = ApprovalStatus.Rejected, StartedAt = world.Clock.UtcNow });
            db.Documents.Add(new ContractDocument { Id = Guid.NewGuid(), ContractId = rejected.Id, Name = "a.pdf", StoreKey = "missing/key", Version = 1, UploadedAt = world.Clock.UtcNow });
            db.SaveChanges();
        }
        world.Store.Failure = new StorageUnavailableException("down");
        await world.As(world.Owner).Commands.DeleteDraftAsync(rejected.Id);
        world.Store.Failure = null;
        using (var db = world.NewDb())
        {
            Assert.False(db.Contracts.Any(c => c.Id == rejected.Id));
            Assert.False(db.ApprovalInstances.Any(i => i.ContractId == rejected.Id));
        }
        await Assert.ThrowsAsync<NotFoundException>(() => world.As(world.Owner).Commands.DeleteDraftAsync(rejected.Id));
    }
}

// ---------- item 4: shared views ----------

public class Release5ViewTests
{
    [Fact]
    public async Task ASharedView_IsChangedOnlyByItsCreatorOrAnAdministrator_AndTheListNamesTheCreator()
    {
        using var world = new TestWorld();
        var view = await world.As(world.Owner).Collaboration.CreateViewAsync(new SavedViewInput { Name = "Big contracts", Scope = "Shared", Columns = new List<string> { "contract", "owner" } });
        Assert.True(view.CanEdit);

        // Another contract owner sees it, with the creator's id and name, and cannot change it.
        var seen = Assert.Single(await world.As(world.PurchasingHead).Collaboration.GetViewsAsync(), v => v.Id == view.Id);
        Assert.Equal(world.Owner, seen.OwnerId);
        Assert.Equal("Owner User", seen.OwnerName);
        Assert.False(seen.CanEdit);
        Assert.Equal(view.CreatedAt, seen.CreatedAt);

        var rename = await Assert.ThrowsAsync<NotPermittedException>(() => world.As(world.PurchasingHead).Collaboration.UpdateViewAsync(view.Id,
            new SavedViewInput { Name = "Mine now", Scope = "Shared", Columns = new List<string> { "contract" } }));
        Assert.Equal("Only Owner User or an administrator can change this shared view.", rename.Message);
        Assert.Equal(ProblemTypesV4.NotPermitted, rename.ProblemType);
        await Assert.ThrowsAsync<NotPermittedException>(() => world.As(world.PurchasingHead).Collaboration.DeleteViewAsync(view.Id));
        await Assert.ThrowsAsync<NotPermittedException>(() => world.As(world.Outsider).Collaboration.DeleteViewAsync(view.Id));
        // Making it personal would take it away from everyone: also refused.
        await Assert.ThrowsAsync<NotPermittedException>(() => world.As(world.PurchasingHead).Collaboration.UpdateViewAsync(view.Id,
            new SavedViewInput { Name = "Big contracts", Scope = "Personal", Columns = new List<string> { "contract" } }));

        // An administrator may rename it; the creator may delete it.
        var renamed = await world.As(world.Admin).Collaboration.UpdateViewAsync(view.Id,
            new SavedViewInput { Name = "Large contracts", Scope = "Shared", Columns = new List<string> { "contract", "owner" } });
        Assert.Equal("Large contracts", renamed.Name);
        Assert.Equal(world.Owner, renamed.OwnerId);
        await world.As(world.Owner).Collaboration.DeleteViewAsync(view.Id);

        Assert.Single(await Release5Helpers.EventsAsync(world, "view.created"));
        var updated = Assert.Single(await Release5Helpers.EventsAsync(world, "view.updated"));
        var name = Release5Helpers.Change(updated, "name");
        Assert.Equal("Big contracts", name.From);
        Assert.Equal("Large contracts", name.To);
        Assert.Equal("Admin User", updated.Who);
        Assert.Single(await Release5Helpers.EventsAsync(world, "view.deleted"));
    }

    [Fact]
    public async Task APersonalViewOfSomeoneElse_StaysInvisible_AndIsNotAudited()
    {
        using var world = new TestWorld();
        var view = await world.As(world.Owner).Collaboration.CreateViewAsync(new SavedViewInput { Name = "Private", Scope = "Personal" });
        await Assert.ThrowsAsync<NotFoundException>(() => world.As(world.PurchasingHead).Collaboration.DeleteViewAsync(view.Id));
        await Assert.ThrowsAsync<NotFoundException>(() => world.As(world.Admin).Collaboration.DeleteViewAsync(view.Id));
        Assert.Empty(await Release5Helpers.EventsAsync(world, "view.created"));
    }
}

// ---------- item 5: audit log with from/to ----------

public class Release5AuditTests
{
    [Fact]
    public async Task TheTextSearch_FindsDanishLettersInChangedValues_AndDoesNotMatchTheJsonAroundThem()
    {
        using var world = new TestWorld();
        // A settings change whose values are only in the stored change data (not in the text or the subject).
        var renamed = Guid.NewGuid();
        var other = Guid.NewGuid();
        using (var db = world.NewDb())
        {
            db.AuditEvents.Add(new AuditEvent
            {
                Id = renamed, At = world.Clock.UtcNow, UserName = "Admin User", Action = "settings.departments", Text = "Department changed",
                DataJson = JsonDefaults.Write(new List<FieldChangeDto> { new() { Field = "name", Label = "Name", Old = "Indk\u00f8b", New = "Indk\u00f8b & Logistik", Type = "text" } })
            });
            db.AuditEvents.Add(new AuditEvent
            {
                Id = other, At = world.Clock.UtcNow, UserName = "Admin User", Action = "settings.departments", Text = "Department changed",
                DataJson = JsonDefaults.Write(new List<FieldChangeDto> { new() { Field = "isActive", Label = "Active", Old = "true", New = "false", Type = "bool" } })
            });
            db.SaveChanges();
        }
        var log = world.As(world.Admin).AuditLog;

        async Task<List<Guid>> FoundAsync(string text) =>
            (await log.QueryAsync(new AuditQuery { Q = text })).Items.Select(e => e.Id).Where(id => id == renamed || id == other).ToList();

        // The value is stored JSON-escaped ("Indk\u00F8b \u0026 Logistik"); the search finds it as the user types it.
        var danish = await log.QueryAsync(new AuditQuery { Q = "Indk\u00f8b & Logistik" });
        var hit = Assert.Single(danish.Items);
        Assert.Equal(renamed, hit.Id);
        Assert.Equal("Indk\u00f8b & Logistik", Assert.Single(hit.Changes).To);
        Assert.Equal(new List<Guid> { renamed }, await FoundAsync("Logistik"));

        // Words that are part of the stored JSON (keys, type names) match labels and values only.
        Assert.Empty(await FoundAsync("label"));
        Assert.Empty(await FoundAsync("currency"));
        Assert.Empty(await FoundAsync("bool"));
        Assert.Equal(new List<Guid> { other }, await FoundAsync("Active"));
        Assert.Equal(new List<Guid> { renamed }, await FoundAsync("Name"));
        Assert.Equal(new List<Guid> { other }, await FoundAsync("false"));

        Assert.True(AuditLogService.IsStructural("new"));
        Assert.True(AuditLogService.IsStructural("Date"));
        Assert.False(AuditLogService.IsStructural("Logistik"));
        Assert.Equal("Indk\\u00F8b", AuditLogService.StoredForm("Indk\u00f8b"));
    }

    [Fact]
    public async Task AContractEdit_CarriesItsChanges_AndCanBeFoundByFieldUserActionTextAndDate()
    {
        using var world = new TestWorld();
        var contract = world.AddContract(c => { c.Status = ContractStatus.Draft; c.SignedDate = null; c.SigningMethod = null; });
        var input = ReviewTestHelpers.InputFor(world, contract.Id);
        input.Title = "Renamed agreement";
        input.EndDate = world.Clock.Today.AddDays(200);
        input.AutoRenew = true;
        input.RenewalMonths = 12;
        await world.As(world.Owner).Commands.UpdateAsync(contract.Id, input);

        var log = world.As(world.Admin).AuditLog;
        var page = await log.QueryAsync(new AuditQuery { ContractId = contract.Id, Action = new List<string> { "contract.updated" } });
        var updated = Assert.Single(page.Items);
        Assert.Equal("Contract", updated.Area);
        Assert.Equal("Document updated", updated.ActionLabel);
        Assert.Equal(world.Owner, updated.UserId);
        Assert.Equal(contract.ContractNo, updated.ContractNo);
        var title = Release5Helpers.Change(updated, "title");
        Assert.Equal("Title", title.Label);
        Assert.Equal(contract.Title, title.From);
        Assert.Equal("Renamed agreement", title.To);
        Assert.Equal("text", title.Type);
        Assert.Equal("date", Release5Helpers.Change(updated, "endDate").Type);
        var autoRenew = Release5Helpers.Change(updated, "autoRenew");
        Assert.Equal("bool", autoRenew.Type);
        Assert.Equal("false", autoRenew.From);
        Assert.Equal("true", autoRenew.To);
        Assert.Null(Release5Helpers.Change(updated, "renewalMonths").From);

        // Filters.
        Assert.Single((await log.QueryAsync(new AuditQuery { Field = "title" })).Items);
        Assert.Empty((await log.QueryAsync(new AuditQuery { Field = "governingLaw" })).Items);
        Assert.Single((await log.QueryAsync(new AuditQuery { UserId = world.Owner, ChangesOnly = true })).Items);
        Assert.Empty((await log.QueryAsync(new AuditQuery { UserId = world.Outsider })).Items);
        Assert.Contains((await log.QueryAsync(new AuditQuery { Q = "Renamed agreement" })).Items, e => e.Id == updated.Id);
        Assert.Empty((await log.QueryAsync(new AuditQuery { Q = "No such text anywhere" })).Items);
        Assert.Single((await log.QueryAsync(new AuditQuery { Area = new List<string> { "Contract" }, ChangesOnly = true })).Items);
        Assert.Empty((await log.QueryAsync(new AuditQuery { Area = new List<string> { "Signature" } })).Items);
        var today = world.Clock.Today.ToString("yyyy-MM-dd");
        Assert.NotEmpty((await log.QueryAsync(new AuditQuery { From = today, To = today })).Items);
        Assert.Empty((await log.QueryAsync(new AuditQuery { From = world.Clock.Today.AddDays(2).ToString("yyyy-MM-dd") })).Items);
        Assert.Empty((await log.QueryAsync(new AuditQuery { To = world.Clock.Today.AddDays(-2).ToString("yyyy-MM-dd") })).Items);
        await Assert.ThrowsAsync<InputValidationException>(() => log.QueryAsync(new AuditQuery { From = "02-03-2026" }));
        await Assert.ThrowsAsync<InputValidationException>(() => log.QueryAsync(new AuditQuery { Area = new List<string> { "Nonsense" } }));

        // The same changes are on the contract page for everyone who can see the contract.
        var detail = await world.As(world.PurchasingMember).Queries.GetDetailAsync(contract.Id, false);
        var entry = Assert.Single(detail.Activity, a => a.Action == "contract.updated");
        Assert.Equal(updated.Id, entry.Id);
        Assert.Contains(entry.Changes, c => c.Field == "title" && c.To == "Renamed agreement");

        // The version comparison of release 3 still reads the same event.
        var versions = await world.As(world.Owner).Versions.GetVersionsAsync(contract.Id);
        Assert.NotEmpty(versions);
    }

    [Fact]
    public async Task SettingsChanges_CarryFromAndTo_ForDepartmentsRemindersCustomFieldsGeneralSettingsUsersAndApprovalRules()
    {
        using var world = new TestWorld();
        var admin = world.As(world.Admin);

        // 1. Department.
        await admin.Admin.UpdateDepartmentAsync(world.Purchasing, new NamedItemDto { Name = "Procurement" });
        var department = Assert.Single(await Release5Helpers.EventsAsync(world, "admin.department.updated"));
        Assert.Equal("MasterData", department.Area);
        Assert.Equal("Department: Procurement", department.Subject);
        var departmentName = Release5Helpers.Change(department, "name");
        Assert.Equal("Purchasing", departmentName.From);
        Assert.Equal("Procurement", departmentName.To);

        // 2. Reminder settings.
        await world.As(world.Admin).Admin.UpdateReminderSettingsAsync(new ReminderSettingsDto { NoticeDays = new List<int> { 90, 45 }, EscalationDays = 10, ObligationDays = 7 });
        var reminders = Assert.Single(await Release5Helpers.EventsAsync(world, "admin.reminderSettings.updated"));
        Assert.Equal("Settings", reminders.Area);
        var escalation = Release5Helpers.Change(reminders, "escalationDays");
        Assert.Equal("14", escalation.From);
        Assert.Equal("10", escalation.To);
        Assert.Equal("number", escalation.Type);
        var notice = Release5Helpers.Change(reminders, "noticeDays");
        Assert.Equal("120; 60; 30", notice.From);
        Assert.Equal("90; 45", notice.To);
        Assert.Equal("list", notice.Type);

        // 3. Custom field (created: every value comes from nothing).
        await world.As(world.Admin).CustomFields.CreateAsync(new CustomFieldInput { Key = "riskLevel", Label = "Risk level", Type = "Choice", Options = new List<string> { "Low", "High" }, ContractTypeIds = new List<Guid> { world.TypeNda } });
        var customField = Assert.Single(await Release5Helpers.EventsAsync(world, "settings.custom-fields"));
        Assert.Equal("Custom field: Risk level", customField.Subject);
        Assert.Null(Release5Helpers.Change(customField, "label").From);
        Assert.Equal("Risk level", Release5Helpers.Change(customField, "label").To);
        Assert.Equal("Low; High", Release5Helpers.Change(customField, "options").To);
        Assert.Equal("NDA", Release5Helpers.Change(customField, "contractTypeIds").To);

        // 4. General settings (a JSON document: one change per setting).
        var general = await world.As(world.Admin).Settings.GetAppSettingsAsync();
        general.DateFormat = "dd.MM.yyyy";
        await world.As(world.Admin).Settings.UpdateAppSettingsAsync(general);
        general.DateFormat = "yyyy-MM-dd";
        general.SessionTimeoutMinutes = 120;
        await world.As(world.Admin).Settings.UpdateAppSettingsAsync(general);
        var generalEvents = await Release5Helpers.EventsAsync(world, "settings.general");
        Assert.Equal(2, generalEvents.Count);
        var latest = generalEvents.OrderByDescending(e => e.At).ThenByDescending(e => e.Changes.Count(c => c.From is not null)).First(e => e.Changes.Any(c => c.Field == "dateFormat" && c.From == "dd.MM.yyyy"));
        Assert.Equal("yyyy-MM-dd", Release5Helpers.Change(latest, "dateFormat").To);
        Assert.Contains(latest.Changes, c => c.Field == "sessionTimeoutMinutes" && c.To == "120");
        Assert.DoesNotContain(latest.Changes, c => c.Field == "appName");

        // 5. User: roles and department membership, with names instead of ids.
        var users = world.As(world.Admin);
        users.Db.Users.Single(u => u.Id == world.Outsider).Roles = AppRole.Reader | AppRole.Approver;
        users.Db.UserDepartments.Add(new UserDepartment { UserId = world.Outsider, DepartmentId = world.It });
        users.Db.UserEntityManagements.Add(new UserEntityManagement { UserId = world.Outsider, EntityId = world.EntityB });
        users.Audit.Record("settings.users", "Updated user Outsider User");
        await users.Db.SaveChangesAsync();
        var user = Assert.Single(await Release5Helpers.EventsAsync(world, "settings.users"));
        Assert.Equal("Users", user.Area);
        Assert.Equal("User: Outsider User", user.Subject);
        var roles = Release5Helpers.Change(user, "roles");
        Assert.Equal("Reader", roles.From);
        Assert.Equal("Reader; Approver", roles.To);
        Assert.Equal("list", roles.Type);
        Assert.Equal("IT", Release5Helpers.Change(user, "departments").To);
        Assert.Null(Release5Helpers.Change(user, "departments").From);
        Assert.Equal("Entity B", Release5Helpers.Change(user, "managedEntities").To);

        // 6. Approval rule: money with its currency, and the stages in words.
        var rule = world.AddRule("legal only", null, 1_000_000m, null, 0, new[] { ApproverKind.Legal });
        var rules = world.As(world.Admin);
        var stored = rules.Db.ApprovalRules.Single(r => r.Id == rule.Id);
        stored.MaxValue = 2_500_000m;
        stored.TypeId = world.TypeNda;
        stored.StagesJson = JsonDefaults.Write(new List<ApprovalStageDefinition>
        {
            new() { Order = 1, Approvers = new List<ApproverDefinition> { new() { Kind = ApproverKind.Legal }, new() { Kind = ApproverKind.User, UserId = world.Cfo } } }
        });
        rules.Audit.Record("admin.approvalRule.updated", "Updated approval rule legal only");
        await rules.Db.SaveChangesAsync();
        var ruleEvent = Assert.Single(await Release5Helpers.EventsAsync(world, "admin.approvalRule.updated"));
        var max = Release5Helpers.Change(ruleEvent, "maxValue");
        Assert.Equal("1000000", max.From);
        Assert.Equal("2500000", max.To);
        Assert.Equal("money", max.Type);
        Assert.Equal("DKK", max.Currency);
        Assert.Equal("NDA", Release5Helpers.Change(ruleEvent, "typeId").To);
        Assert.Equal("Stage 1: Legal, Cfo User", Release5Helpers.Change(ruleEvent, "stages").To);

        // Facets list what is in the log.
        var facets = await world.As(world.Admin).AuditLog.FacetsAsync();
        Assert.Contains(facets.Actions, a => a.Value == "settings.users" && a.Area == "Users" && a.Label == "User changed");
        Assert.Contains(facets.Fields, f => f.Value == "roles" && f.Label == "Roles");
        Assert.Contains(facets.Users, u => u.Id == world.Admin && u.Name == "Admin User");
    }

    [Fact]
    public async Task OldEvents_HaveNoChanges_Paging_AndTheCsvExportHasOneRowPerChange()
    {
        using var world = new TestWorld();
        using (var db = world.NewDb())
        {
            // An event from before structured changes existed, and one whose text starts like a formula.
            db.AuditEvents.Add(new AuditEvent { Id = Guid.NewGuid(), At = world.Clock.UtcNow.AddDays(-30), UserName = "Old User", Action = "admin.department.updated", Text = "Updated department Sales" });
            db.AuditEvents.Add(new AuditEvent { Id = Guid.NewGuid(), At = world.Clock.UtcNow.AddDays(-29), UserName = "=cmd()", Action = "contract.updated", Text = "Updated contract details. Title: \"A\" -> \"B\"" });
            db.SaveChanges();
        }
        await world.As(world.Admin).Admin.UpdateDepartmentAsync(world.It, new NamedItemDto { Name = "IT and data", IsActive = false });

        var log = world.As(world.Admin).AuditLog;
        var all = await log.QueryAsync(new AuditQuery());
        Assert.Equal(3, all.Total);
        Assert.Equal(50, all.PageSize);
        var old = all.Items.Single(e => e.Who == "Old User");
        Assert.Empty(old.Changes);
        Assert.Equal("MasterData", old.Area);
        Assert.Null(old.UserId);
        // Release 2 text-only contract events keep an empty list.
        Assert.Empty(all.Items.Single(e => e.Action == "contract.updated").Changes);

        var firstPage = await log.QueryAsync(new AuditQuery { PageSize = 1 });
        Assert.Single(firstPage.Items);
        Assert.Equal(3, firstPage.Total);
        Assert.Equal("IT and data", Release5Helpers.Change(firstPage.Items[0], "name").To);
        var thirdPage = await log.QueryAsync(new AuditQuery { PageSize = 1, Page = 3 });
        Assert.Equal("Old User", Assert.Single(thirdPage.Items).Who);
        Assert.Single((await log.QueryAsync(new AuditQuery { ChangesOnly = true })).Items);

        var bytes = await log.ExportCsvAsync(new AuditQuery());
        // UTF-8 with BOM.
        Assert.Equal(new byte[] { 0xEF, 0xBB, 0xBF }, bytes.Take(3).ToArray());
        var csv = Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
        var lines = csv.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal("\"When\";\"User\";\"Area\";\"Action\";\"Document no\";\"Document\";\"Subject\";\"Field\";\"From\";\"To\";\"Text\"", lines[0]);
        // Two changes on the department (name, active) + one row for each event without changes.
        Assert.Equal(1 + 2 + 2, lines.Length);
        Assert.Contains(lines, l => l.Contains("\"Name\";\"IT\";\"IT and data\""));
        Assert.Contains(lines, l => l.Contains("\"Active\";\"true\";\"false\""));
        // Formula guard: a value that starts with = is prefixed.
        Assert.Contains(lines, l => l.Contains("\"'=cmd()\""));
        Assert.StartsWith("audit-log-", log.ExportFileName());
    }
}

// ---------- items 1 and 6: channels, HTML e-mail, outbox ----------

public class Release5MailTests
{
    private const string Evil = "<script>alert('x')</script> & Sons";

    [Fact]
    public void TheLayout_EncodesEveryValue_HasNoScriptOrExternalResource_AndATextAlternative()
    {
        var email = EmailLayout.Render(new EmailModel
        {
            AppName = "DAFA <Contracts>",
            Subject = Evil,
            Body = "First line\nSecond line with https://contracts.test/contracts/1?a=1&b=2.\n\nNew paragraph <img src=x onerror=alert(1)>",
            ActionUrl = "https://contracts.test/contracts/1",
            Facts = new List<EmailFact> { new("Counterparty", "\"Quote\" <b>Bold</b> A/S"), new("Empty", "") },
            Reason = "you are the owner",
            PreferencesUrl = "https://contracts.test/preferences",
            HasLogo = true
        });

        Assert.DoesNotContain("<script", email.Html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("<img src=x", email.Html);
        Assert.DoesNotContain("<b>Bold</b>", email.Html);
        Assert.Contains("&lt;script&gt;alert(&#39;x&#39;)&lt;/script&gt; &amp; Sons", email.Html);
        Assert.Contains("&lt;img src=x onerror=alert(1)&gt;", email.Html);
        Assert.Contains("DAFA &lt;Contracts&gt;", email.Html);
        // Table layout, 600 px, inline styles, a link button, the footer with the settings link.
        Assert.Contains("max-width:600px", email.Html);
        Assert.Contains("role=\"presentation\"", email.Html);
        Assert.Contains("href=\"https://contracts.test/contracts/1\"", email.Html);
        Assert.Contains("href=\"https://contracts.test/contracts/1?a=1&amp;b=2\"", email.Html);
        Assert.Contains("You receive this e-mail because you are the owner.", email.Html);
        Assert.Contains("href=\"https://contracts.test/preferences\"", email.Html);
        Assert.Contains("First line<br>Second line", email.Html);
        // Nothing to fetch and nothing that runs: the only image is the inline logo part.
        Assert.Contains("src=\"cid:dafa-logo\"", email.Html);
        Assert.DoesNotContain("src=\"http", email.Html);
        Assert.DoesNotContain("<link", email.Html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("<form", email.Html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("<iframe", email.Html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("javascript:", email.Html, StringComparison.OrdinalIgnoreCase);
        // A fact without a value is left out.
        Assert.DoesNotContain(">Empty<", email.Html);

        // The plain-text part says the same, unencoded.
        Assert.Contains(Evil, email.Text);
        Assert.Contains("Counterparty: \"Quote\" <b>Bold</b> A/S", email.Text);
        Assert.Contains("https://contracts.test/contracts/1", email.Text);
        Assert.Contains("Change your notification settings: https://contracts.test/preferences", email.Text);
    }

    [Fact]
    public void UnsafeLinks_NeverBecomeLinks_AndTheMimeMessageHasBothParts()
    {
        var email = EmailLayout.Render(new EmailModel { Subject = "S", Body = "See javascript:alert(1) and ftp://x.test/file", ActionUrl = "javascript:alert(1)", PreferencesUrl = "data:text/html,x" });
        Assert.DoesNotContain("href=\"javascript", email.Html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("href=\"data:", email.Html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("href=\"ftp", email.Html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("<a ", email.Html);

        email.LogoContent = new byte[] { 1, 2, 3 };
        email.LogoContentType = "image/png";
        var withoutLogoReference = EmailLayout.BuildMime("contracts@dafa.example", "anna@example.test", "Subject\r\nBcc: evil@example.test", email, "id@dafa.example", new DateTime(2026, 3, 2, 9, 0, 0, DateTimeKind.Utc));
        Assert.Contains("Content-Type: multipart/alternative", withoutLogoReference);
        Assert.Contains("Content-Type: text/plain; charset=utf-8", withoutLogoReference);
        Assert.Contains("Content-Type: text/html; charset=utf-8", withoutLogoReference);
        Assert.True(withoutLogoReference.IndexOf("text/plain", StringComparison.Ordinal) < withoutLogoReference.IndexOf("text/html", StringComparison.Ordinal));
        // The HTML has no logo reference, so no logo part is attached.
        Assert.DoesNotContain("multipart/related", withoutLogoReference);
        // No header injection through the subject: it is one encoded word, and no Bcc header appears.
        Assert.DoesNotContain("\r\nBcc:", withoutLogoReference);

        var branded = EmailLayout.Render(new EmailModel { Subject = "S", Body = "B", HasLogo = true });
        branded.LogoContent = new byte[] { 1, 2, 3 };
        branded.LogoContentType = "image/png";
        var mime = EmailLayout.BuildMime("contracts@dafa.example", "anna@example.test", "Subject", branded, "id@dafa.example", new DateTime(2026, 3, 2, 9, 0, 0, DateTimeKind.Utc));
        Assert.Contains("multipart/related", mime);
        Assert.Contains("Content-ID: <dafa-logo>", mime);

        // For display the logo part becomes a data: address; without a logo, a transparent pixel.
        Assert.Contains("src=\"data:image/png;base64,AQID\"", EmailLayout.InlineLogo(branded.Html, branded.LogoContent, branded.LogoContentType));
        Assert.DoesNotContain("cid:", EmailLayout.InlineLogo(branded.Html, null, null));
    }

    [Fact]
    public async Task ANotification_IsStoredWithItsHtmlAndTextParts_AndAHostileTitleIsEscaped()
    {
        using var world = new TestWorld();
        var contract = world.AddContract(c => c.Title = Evil);
        var actor = world.As(world.Owner);
        await actor.MailDispatcher.SendAsync(new Notification(world.Legal, "ApprovalRequested", "Approval needed: " + contract.Title,
            "Contract " + contract.ContractNo + " (" + contract.Title + ") is waiting for your approval.", contract.Id,
            new Dictionary<string, string> { ["step.role"] = "Legal" }));
        await actor.Db.SaveChangesAsync();

        OutboxMessage row;
        using (var db = world.NewDb())
        {
            row = db.OutboxMessages.AsNoTracking().Single();
        }
        Assert.Equal("legal.user@example.test", row.RecipientEmail);
        Assert.Equal("ApprovalRequested", row.Event);
        Assert.Equal(OutboxStatus.Stored, row.Status);
        Assert.Equal("Mail", row.Channel);
        Assert.Null(row.Error);
        Assert.NotNull(row.Html);
        Assert.NotNull(row.TextBody);
        Assert.DoesNotContain("<script", row.Html!, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("&lt;script&gt;", row.Html!);
        Assert.Contains("max-width:600px", row.Html!);
        Assert.Contains(contract.ContractNo, row.Html!);
        // The button goes to the approvals page of this installation; the footer to the settings.
        Assert.Contains("href=\"https://contracts.test/approvals\"", row.Html!);
        Assert.Contains("href=\"https://contracts.test/preferences\"", row.Html!);
        Assert.Contains(Evil, row.TextBody!);
        Assert.Contains("https://contracts.test/approvals", row.TextBody!);
    }

    [Fact]
    public async Task TheOutbox_ListsFiltersShowsAndResends_AndOldRowsGetTheLayoutWhenRead()
    {
        using var world = new TestWorld();
        var contract = world.AddContract();
        var actor = world.As(world.Owner);
        await actor.MailDispatcher.SendAsync(new Notification(world.Legal, "ApprovalRequested", "Approval needed: " + contract.Title, "Please approve.", contract.Id));
        await actor.Mail.SendAsync(new Notification(world.Owner, "Digest", "Your DAFADocs summary", "Nothing new.", null));
        await actor.Db.SaveChangesAsync();
        Guid oldId = Guid.NewGuid();
        using (var db = world.NewDb())
        {
            // A row from before release 5 (no HTML, no event) and a Teams row of release 3.
            db.OutboxMessages.Add(new OutboxMessage { Id = oldId, CreatedAt = world.Clock.UtcNow.AddDays(-40), RecipientId = world.Cfo, RecipientEmail = "cfo.user@example.test", Kind = "Notice60", Subject = "Renewal <soon>", Body = "Old body <b>text</b>" });
            db.OutboxMessages.Add(new OutboxMessage { Id = Guid.NewGuid(), CreatedAt = world.Clock.UtcNow, RecipientId = world.Cfo, RecipientEmail = "cfo.user@example.test", Kind = "Mention", Subject = "Teams message", Body = "x", Channel = "Teams" });
            db.SaveChanges();
        }

        var outbox = world.As(world.Admin).Outbox;
        var all = await outbox.ListAsync(new OutboxQuery());
        // The Teams row is left out.
        Assert.Equal(3, all.Total);
        Assert.Equal(25, all.PageSize);
        Assert.All(all.Items, i => Assert.Equal("Email", i.Channel));
        Assert.DoesNotContain(all.Items, i => i.Subject == "Teams message");
        var approval = all.Items.Single(i => i.Event == "ApprovalRequested");
        Assert.Equal("Approval requested", approval.EventLabel);
        Assert.Equal("Legal User", approval.RecipientName);
        Assert.Equal("Stored", approval.Status);
        Assert.Equal(contract.ContractNo, approval.ContractNo);
        Assert.Equal("Digest", all.Items.Single(i => i.Subject.StartsWith("Your DAFA")).Event);
        Assert.Equal("NoticeReminder", all.Items.Single(i => i.Id == oldId).Event);

        Assert.Single((await outbox.ListAsync(new OutboxQuery { Event = "ApprovalRequested" })).Items);
        Assert.Single((await outbox.ListAsync(new OutboxQuery { Event = "NoticeReminder" })).Items);
        Assert.Single((await outbox.ListAsync(new OutboxQuery { Event = "Digest" })).Items);
        Assert.Single((await outbox.ListAsync(new OutboxQuery { Recipient = "legal" })).Items);
        Assert.Single((await outbox.ListAsync(new OutboxQuery { Q = "summary" })).Items);
        Assert.Equal(3, (await outbox.ListAsync(new OutboxQuery { Status = "Stored" })).Total);
        Assert.Empty((await outbox.ListAsync(new OutboxQuery { Status = "Failed" })).Items);
        Assert.Equal(2, (await outbox.ListAsync(new OutboxQuery { From = world.Clock.Today.ToString("yyyy-MM-dd") })).Total);
        Assert.Single((await outbox.ListAsync(new OutboxQuery { PageSize = 1, Page = 2 })).Items);
        await Assert.ThrowsAsync<InputValidationException>(() => outbox.ListAsync(new OutboxQuery { Status = "Lost" }));

        var detail = await outbox.GetAsync(approval.Id);
        Assert.Contains("<!DOCTYPE html>", detail.Html);
        Assert.Contains("Please approve.", detail.Text);
        Assert.Equal("Legal User <legal.user@example.test>", detail.Headers.To);
        Assert.Contains("contracts@dafa.example", detail.Headers.From);
        Assert.Equal("Stored", detail.Headers.Status);
        Assert.Equal(0, detail.Attempts);

        // A row from before release 5: rendered in the layout from its plain body, encoded.
        var old = await outbox.GetAsync(oldId);
        Assert.Contains("max-width:600px", old.Html);
        Assert.Contains("Old body &lt;b&gt;text&lt;/b&gt;", old.Html);
        Assert.Contains("Renewal &lt;soon&gt;", old.Html);
        Assert.Contains("Old body <b>text</b>", old.Text);
        await Assert.ThrowsAsync<NotFoundException>(() => outbox.GetAsync(Guid.NewGuid()));

        // Resend: a new row that points at the original, with the same parts; audited.
        var resent = await world.As(world.Admin).Outbox.ResendAsync(approval.Id);
        Assert.NotEqual(approval.Id, resent.Id);
        Assert.Equal(approval.Id, resent.ResentFromId);
        Assert.Equal(approval.Subject, resent.Subject);
        Assert.Equal("Stored", resent.Status);
        var copy = await world.As(world.Admin).Outbox.GetAsync(resent.Id);
        Assert.Equal(detail.Html, copy.Html);
        Assert.Equal(detail.Text, copy.Text);
        Assert.Equal(4, (await world.As(world.Admin).Outbox.ListAsync(new OutboxQuery())).Total);
        var audited = Assert.Single(await Release5Helpers.EventsAsync(world, "outbox.resent"));
        Assert.Equal("Admin User", audited.Who);
        Assert.Equal(contract.Id, audited.ContractId);

        // The recipient has left: refused.
        world.UpdateUser(world.Legal, u => u.IsActive = false);
        var gone = await Assert.ThrowsAsync<ConflictException>(() => world.As(world.Admin).Outbox.ResendAsync(approval.Id));
        Assert.Equal("Legal User is no longer active.", gone.Message);
    }

    [Fact]
    public async Task TheTemplatePreview_ReturnsTheHtmlMail_WithTheAdministratorsTextEncoded()
    {
        using var world = new TestWorld();
        var preview = await world.As(world.Admin).LinkedSettings.PreviewAsync(new TemplatePreviewInput
        {
            Event = "NoticeReminder",
            Subject = "Decide: {{contract.title}} <now>",
            Body = "Dear {{recipient.name}},\n\n<b>Deadline</b> {{deadline}}. Open {{contract.url}} {{nonsense}}"
        });
        Assert.Equal("Decide: Supply agreement, EPDM rubber compounds <now>", preview.Subject);
        Assert.Contains("nonsense", preview.Unknown);
        Assert.Contains("<!DOCTYPE html>", preview.Html);
        Assert.Contains("&lt;b&gt;Deadline&lt;/b&gt; 1 Mar 2027", preview.Html);
        Assert.DoesNotContain("<b>Deadline</b>", preview.Html);
        Assert.Contains("Decide: Supply agreement, EPDM rubber compounds &lt;now&gt;", preview.Html);
        // The sample contract link is a link and a button; the facts table shows the sample contract.
        Assert.Contains("href=\"https://contracts.example/contracts/00000000-0000-0000-0000-000000000000\"", preview.Html);
        Assert.Contains("C-2026-0042", preview.Html);
        Assert.Contains("<b>Deadline</b> 1 Mar 2027", preview.Text);
        Assert.Contains("Dear Jonas Berg,", preview.Text);
        await Assert.ThrowsAsync<InputValidationException>(() => world.As(world.Admin).LinkedSettings.PreviewAsync(new TemplatePreviewInput { Event = "Nope" }));
    }

    [Fact]
    public async Task Preferences_ListOnlyTheEventsTheUserCanReceive()
    {
        using var world = new TestWorld();
        async Task<List<string>> EventsOf(Guid userId) =>
            (await world.As(userId).Personal.GetPreferencesAsync()).Events.Select(e => e.Event).ToList();
        async Task Configure(string eventName, List<string> recipients, List<Guid>? extra = null)
        {
            var settings = await world.As(world.Admin).Settings.GetNotificationSettingsAsync();
            var item = settings.Events.Single(e => e.Event == eventName);
            item.Recipients = recipients;
            item.ExtraRecipientIds = extra ?? new List<Guid>();
            await world.As(world.Admin).Settings.UpdateNotificationSettingsAsync(settings);
        }

        // Without stored settings the catalog defaults count: imports and syncs go to administrators.
        Assert.Equal(NotificationCatalog.All.Count, (await EventsOf(world.Admin)).Count);
        var owner = await EventsOf(world.Owner);
        Assert.Equal(NotificationCatalog.All.Count - 2, owner.Count);
        Assert.DoesNotContain("ImportFinished", owner);
        Assert.DoesNotContain("SyncFailed", owner);

        // The owner has escalations switched off, then the event becomes administrators only.
        var preferences = await world.As(world.Owner).Personal.GetPreferencesAsync();
        preferences.Events.Single(e => e.Event == "Escalation").Email = false;
        await world.As(world.Owner).Personal.UpdatePreferencesAsync(preferences);
        await Configure("Escalation", new List<string> { "Admins" });
        Assert.Contains("Escalation", await EventsOf(world.Admin));
        Assert.DoesNotContain("Escalation", await EventsOf(world.Owner));

        // Saving My settings meanwhile (even with the hidden event sent along) keeps the stored choice.
        preferences = await world.As(world.Owner).Personal.GetPreferencesAsync();
        preferences.Events.Add(new PreferenceEventDto { Event = "Escalation", Email = true, InApp = true });
        await world.As(world.Owner).Personal.UpdatePreferencesAsync(preferences);

        // A person named as extra recipient does get the event, so sees it, with the earlier choice.
        await Configure("Escalation", new List<string> { "Admins" }, new List<Guid> { world.Owner });
        var escalation = (await world.As(world.Owner).Personal.GetPreferencesAsync()).Events.Single(e => e.Event == "Escalation");
        Assert.False(escalation.Email);
        Assert.True(escalation.InApp);
        Assert.DoesNotContain("Escalation", await EventsOf(world.PurchasingMember));

        // Document roles mean nothing for an event without a document: still administrators only.
        await Configure("SyncFailed", new List<string> { "Admins", "Owner" });
        Assert.DoesNotContain("SyncFailed", await EventsOf(world.Owner));
    }

    [Fact]
    public async Task Teams_IsNoLongerAChannel_InSettingsPreferencesOrDelivery()
    {
        using var world = new TestWorld();
        var contract = world.AddContract();
        var settings = await world.As(world.Admin).Settings.GetNotificationSettingsAsync();
        Assert.All(settings.Events, e => Assert.DoesNotContain("Teams", e.Channels));
        Assert.Equal("Task or obligation due", settings.Events.Single(e => e.Event == "ObligationDue").Label);
        Assert.DoesNotContain("Obligation due", settings.Events.Single(e => e.Event == "ObligationDue").Subject);

        // A client that still sends Teams is accepted; the channel is dropped.
        var mention = settings.Events.Single(e => e.Event == "Mention");
        mention.Channels = new List<string> { "Teams", "Email" };
        var noMail = settings.Events.Single(e => e.Event == "ApprovalDecided");
        noMail.Channels = new List<string> { "Teams" };
        var saved = await world.As(world.Admin).Settings.UpdateNotificationSettingsAsync(settings);
        Assert.Equal(new List<string> { "Email" }, saved.Events.Single(e => e.Event == "Mention").Channels);
        Assert.Empty(saved.Events.Single(e => e.Event == "ApprovalDecided").Channels);
        using (var db = world.NewDb())
        {
            Assert.Equal("Email", db.NotificationSettings.Single(s => s.EventType == "Mention").Channels);
            // A stored setting from release 3 that still names Teams produces no message.
            db.NotificationSettings.Single(s => s.EventType == "ApprovalDecided").Channels = "Teams";
            db.SaveChanges();
        }
        var actor = world.As(world.Admin);
        await actor.MailDispatcher.SendAsync(new Notification(world.Owner, "ApprovalCompleted", "Approved", "Approved.", contract.Id));
        await actor.Db.SaveChangesAsync();
        using (var db = world.NewDb())
        {
            Assert.Empty(db.OutboxMessages.ToList());
        }

        // Preferences: teams is always false, ignored on input, and the allowed flags follow the admin setting.
        var preferences = await world.As(world.Owner).Personal.GetPreferencesAsync();
        Assert.All(preferences.Events, e => Assert.False(e.Teams));
        var mentionPreference = preferences.Events.Single(e => e.Event == "Mention");
        Assert.True(mentionPreference.EmailAllowed);
        Assert.False(mentionPreference.InAppAllowed);
        Assert.False(mentionPreference.InApp);
        foreach (var item in preferences.Events)
        {
            item.Teams = true;
            item.Email = true;
            item.InApp = true;
        }
        var stored = await world.As(world.Owner).Personal.UpdatePreferencesAsync(preferences);
        Assert.All(stored.Events, e => Assert.False(e.Teams));
        // A channel the administrator has turned off cannot be turned on by the user.
        Assert.False(stored.Events.Single(e => e.Event == "Mention").InApp);
        Assert.True(stored.Events.Single(e => e.Event == "Mention").Email);
        Assert.False(stored.Events.Single(e => e.Event == "ApprovalDecided").Email);
    }
}

// ---------- item 7: template fields ----------

public class Release5TemplateFieldTests
{
    [Fact]
    public async Task TheCatalogue_IsTheEngineRegistry_PlusTheActiveCustomFields()
    {
        using var world = new TestWorld();
        var admin = world.As(world.Admin);
        await admin.CustomFields.CreateAsync(new CustomFieldInput { Key = "costCentre", Label = "Cost centre", Type = "Text", HelpText = "Where the cost is booked." });
        await world.As(world.Admin).CustomFields.CreateAsync(new CustomFieldInput { Key = "riskLevel", Label = "Risk level", Type = "Choice", Options = new List<string> { "Low", "High" }, ContractTypeIds = new List<Guid> { world.TypeNda } });
        var retired = await world.As(world.Admin).CustomFields.CreateAsync(new CustomFieldInput { Key = "oldField", Label = "Old field", Type = "Number" });
        using (var db = world.NewDb())
        {
            db.CustomFieldDefinitions.Single(d => d.Id == retired.Id).IsActive = false;
            db.SaveChanges();
        }

        // Any signed-in user may read it.
        var catalog = await world.As(world.Outsider).TemplateFields.GetCatalogAsync();

        // Every field of the registry the engine fills from is listed, with the same key and aliases.
        foreach (var definition in TemplateFieldRegistry.Standard)
        {
            var listed = Assert.Single(catalog.Fields, f => f.Key == definition.Key);
            Assert.Equal("{{" + definition.Key + "}}", listed.Placeholder);
            Assert.Equal(definition.Aliases, listed.Aliases);
            Assert.Equal(definition.Label, listed.Label);
            Assert.False(string.IsNullOrWhiteSpace(listed.Example));
            Assert.False(string.IsNullOrWhiteSpace(listed.Description));
            Assert.Contains(catalog.Groups, g => g.Key == listed.Group);
        }
        Assert.Equal(TemplateFieldRegistry.Standard.Count + 2, catalog.Fields.Count);
        Assert.Equal(catalog.Fields.Count, catalog.Fields.Select(f => f.Key).Distinct().Count());
        foreach (var key in new[] { "contract.title", "contract.endDate", "contract.annualValue", "owner.name", "owner.email", "department.name", "entity.name", "counterparty.vatNo", "signature.dafa.name", "signature.block", "today", "app.name", "user.name" })
        {
            Assert.Contains(catalog.Fields, f => f.Key == key);
        }
        var title = catalog.Fields.Single(f => f.Key == "contract.title");
        Assert.Equal("Contract", title.Group);
        Assert.Equal("Standard", title.Source);
        Assert.Contains("title", title.Aliases);
        Assert.Equal("Signature", catalog.Fields.Single(f => f.Key == "signature.block").Source);

        // Active custom fields, with their type restriction; the inactive one is not offered.
        var costCentre = catalog.Fields.Single(f => f.Key == "custom.costCentre");
        Assert.Equal("{{custom.costCentre}}", costCentre.Placeholder);
        Assert.Equal(new List<string> { "cf.costCentre" }, costCentre.Aliases);
        Assert.Equal("Custom", costCentre.Group);
        Assert.Equal("Custom", costCentre.Source);
        Assert.Equal("Where the cost is booked.", costCentre.Description);
        Assert.Empty(costCentre.ContractTypeIds);
        Assert.NotNull(costCentre.CustomFieldId);
        var risk = catalog.Fields.Single(f => f.Key == "custom.riskLevel");
        Assert.Equal("Choice", risk.Type);
        Assert.Equal("Low", risk.Example);
        Assert.Equal(new List<Guid> { world.TypeNda }, risk.ContractTypeIds);
        Assert.Equal(new List<string> { "NDA" }, risk.ContractTypeNames);
        Assert.DoesNotContain(catalog.Fields, f => f.Key == "custom.oldField");

        // Fields are ordered by group, in the order of the groups.
        var order = catalog.Groups.Select(g => g.Key).ToList();
        var positions = catalog.Fields.Select(f => order.IndexOf(f.Group)).ToList();
        Assert.Equal(positions.OrderBy(p => p).ToList(), positions);
    }

    [Fact]
    public async Task TheEngine_FillsDottedKeysAndOldAliasesAlike_FromTheSameRegistry()
    {
        var engine = new OpenXmlTemplateEngine();
        var template = DocxBuilder.Create(new[]
        {
            "A {{contract.title}} | {{title}} | {{entityName}} | {{entity.name}} | {{counterparty}} | {{custom.costCentre}} | {{cf.costCentre}} | {{own.thing}} Z"
        });
        // The engine reports the names exactly as they stand in the document.
        Assert.Contains("contract.title", engine.GetPlaceholders(template));
        Assert.Contains("entityName", engine.GetPlaceholders(template));

        var filled = engine.Fill(template, new Dictionary<string, string>
        {
            ["title"] = "Supply agreement",
            ["entity"] = "DAFA A/S",
            ["counterparty.name"] = "Nordic Polymer AB",
            ["cf.costCentre"] = "4711",
            ["own.thing"] = "kept"
        });
        var text = (await new DocumentTextExtractor().ExtractAsync("filled.docx", filled)).Text;
        Assert.Contains("A Supply agreement | Supply agreement | DAFA A/S | DAFA A/S | Nordic Polymer AB | 4711 | 4711 | kept Z", text);

        // Every alias leads to its field, and no alias is claimed by two fields.
        var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var definition in TemplateFieldRegistry.Standard)
        {
            foreach (var name in definition.Aliases.Append(definition.Key))
            {
                Assert.True(names.TryAdd(name, definition.Key), "Two template fields share the name " + name);
                Assert.Equal(definition.Key, TemplateFieldRegistry.CanonicalKey(name));
            }
        }
        Assert.Equal("custom.costCentre", TemplateFieldRegistry.CanonicalKey("cf.costCentre"));
        Assert.Equal("unknown.name", TemplateFieldRegistry.CanonicalKey("unknown.name"));

        // The starter template is written with registry placeholders only.
        foreach (var placeholder in engine.GetPlaceholders(engine.CreateStarter("Starter")).Where(p => p != "placeholders"))
        {
            Assert.NotNull(TemplateFieldRegistry.Find(placeholder));
        }
    }

    [Fact]
    public async Task ADocumentFromATemplate_GetsTheValuesBehindTheIdsTheFormSends()
    {
        using var world = new TestWorld();
        world.UpdateUser(world.Owner, u => u.JobTitle = "Category manager");
        var supplier = world.AddSupplier("Nordic Polymer AB", true, "SE5566778899");
        var engine = new OpenXmlTemplateEngine();
        var content = DocxBuilder.Create(new[]
        {
            "{{title}} between {{entity.name}} and {{counterpartyName}} ({{counterparty.vatNo}}).",
            "Owner: {{owner.name}}, {{owner.title}}, {{owner.email}}. Department: {{department.name}}. Type: {{contract.type}}.",
            "Value: {{contract.annualValue}} {{currency}} = {{contract.annualValueDkk}} DKK. Notice deadline {{contract.noticeDeadline}}. By {{user.name}} on {{today}}."
        });
        var template = await world.As(world.Admin).Admin.CreateTemplateAsync(new TemplateInput { Name = "With ids" }, "with-ids.docx", content);

        var result = await world.As(world.Owner).Intake.FromTemplateAsync(new FromTemplateInput
        {
            TemplateId = template.Id,
            Fields = new Dictionary<string, string?>
            {
                ["title"] = "Supply agreement",
                ["entityId"] = world.EntityA.ToString(),
                ["departmentId"] = world.Purchasing.ToString(),
                ["typeId"] = world.TypeSupplier.ToString(),
                ["supplierId"] = supplier.ToString(),
                ["ownerId"] = world.Owner.ToString(),
                ["annualValue"] = "1000",
                ["currency"] = "DKK",
                ["endDate"] = "2027-12-31",
                ["noticePeriodDays"] = "90"
            }
        });

        byte[] bytes;
        using (var db = world.NewDb())
        {
            bytes = db.PendingUploads.Single(u => u.Id == result.UploadId).Content;
        }
        var text = (await new DocumentTextExtractor().ExtractAsync("filled.docx", bytes)).Text;
        Assert.Contains("Supply agreement between Entity A and Nordic Polymer AB (SE5566778899).", text);
        Assert.Contains("Owner: Owner User, Category manager, owner.user@example.test. Department: Purchasing. Type: Supplier.", text);
        Assert.Contains("Value: 1000 DKK = 1,000 DKK. Notice deadline 2027-10-02. By Owner User on 2026-03-02.", text);
        // An id is never written into a document.
        Assert.DoesNotContain(world.EntityA.ToString(), text);
    }
}

// ---------- schema step 5 ----------

public class Release5SchemaTests
{
    private static void Execute(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private static string Scalar(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        return Convert.ToString(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture) ?? "";
    }

    [Fact]
    public async Task Step5_UpgradesAReleaseFourDatabase_KeepsItsRows_AndIsIdempotent()
    {
        using var connection = new SqliteConnection("Data Source=:memory:");
        connection.Open();
        // Release 4 style tables with a row each, without the release 5 columns; steps 1 to 4 recorded.
        Execute(connection,
            "CREATE TABLE \"OutboxMessages\" (\"Id\" TEXT NOT NULL CONSTRAINT \"PK_OutboxMessages\" PRIMARY KEY, \"CreatedAt\" TEXT NOT NULL, \"RecipientId\" TEXT NULL, \"RecipientEmail\" TEXT NOT NULL, \"Kind\" TEXT NOT NULL, \"Subject\" TEXT NOT NULL, \"Body\" TEXT NOT NULL, \"ContractId\" TEXT NULL, \"DeliveredAt\" TEXT NULL, \"Channel\" TEXT NULL);"
            + "INSERT INTO \"OutboxMessages\" VALUES ('3F2504E0-4F89-11D3-9A0C-0305E82C3311', '2026-11-20 08:00:00', NULL, 'old@example.test', 'Notice60', 'Old subject', 'Old body', NULL, NULL, NULL);"
            + "CREATE TABLE \"HolidayCovers\" (\"Id\" TEXT NOT NULL CONSTRAINT \"PK_HolidayCovers\" PRIMARY KEY, \"UserId\" TEXT NOT NULL, \"DeputyId\" TEXT NOT NULL, \"FromDate\" TEXT NOT NULL, \"ToDate\" TEXT NOT NULL);"
            + "INSERT INTO \"HolidayCovers\" VALUES ('3F2504E0-4F89-11D3-9A0C-0305E82C3312', '3F2504E0-4F89-11D3-9A0C-0305E82C3303', '3F2504E0-4F89-11D3-9A0C-0305E82C3304', '2026-12-20', '2027-01-03');"
            + "CREATE TABLE \"AuditEvents\" (\"Id\" TEXT NOT NULL CONSTRAINT \"PK_AuditEvents\" PRIMARY KEY, \"At\" TEXT NOT NULL, \"UserId\" TEXT NULL, \"UserName\" TEXT NOT NULL, \"Action\" TEXT NOT NULL, \"ContractId\" TEXT NULL, \"Text\" TEXT NOT NULL, \"DataJson\" TEXT NULL);"
            + "INSERT INTO \"AuditEvents\" VALUES ('3F2504E0-4F89-11D3-9A0C-0305E82C3313', '2026-11-20 08:00:00', NULL, 'Old User', 'settings.users', NULL, 'Updated user', NULL);"
            + "CREATE TABLE \"SchemaVersion\" (\"Version\" INTEGER NOT NULL, \"Description\" TEXT NOT NULL, \"AppliedAt\" TEXT NOT NULL, CONSTRAINT \"PK_SchemaVersion\" PRIMARY KEY (\"Version\"));"
            + "INSERT INTO \"SchemaVersion\" VALUES (1, 'baseline', '2026-11-01 00:00:00');"
            + "INSERT INTO \"SchemaVersion\" VALUES (2, 'release 3', '2026-11-20 00:00:00');"
            + "INSERT INTO \"SchemaVersion\" VALUES (3, 'release 4', '2026-11-22 00:00:00');"
            + "INSERT INTO \"SchemaVersion\" VALUES (4, 'storage', '2026-11-22 00:00:00');");
        var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options;

        using (var db = new AppDbContext(options))
        {
            var first = await new SchemaUpgrader(db).UpgradeAsync();
            Assert.Equal(new List<int> { 5, 6, 7, 8, 9, 10, 11, 12, 13 }, first.AppliedVersions);
            Assert.Equal(13, first.CurrentVersion);
            Assert.Contains(first.Statements, s => s.Contains("\"OutboxMessages\"") && s.Contains("\"Status\"") && s.Contains("NOT NULL DEFAULT 'Stored'"));
            Assert.Contains(first.Statements, s => s.Contains("\"OutboxMessages\"") && s.Contains("\"Attempts\"") && s.Contains("NOT NULL DEFAULT 0"));
            foreach (var column in new[] { "Html", "TextBody", "Event", "Error", "ResentFromId" })
            {
                Assert.Contains(first.Statements, s => s.Contains("\"OutboxMessages\"") && s.Contains("\"" + column + "\"") && s.EndsWith(" NULL", StringComparison.Ordinal) && !s.Contains("NOT NULL"));
            }
            foreach (var column in new[] { "CreatedById", "CreatedAt", "UpdatedAt", "Note" })
            {
                Assert.Contains(first.Statements, s => s.Contains("\"HolidayCovers\"") && s.Contains("\"" + column + "\""));
            }
            Assert.Contains(first.Statements, s => s.Contains("\"AuditEvents\"") && s.Contains("\"Area\""));
            Assert.Contains(first.Statements, s => s.Contains("\"AuditEvents\"") && s.Contains("\"Subject\""));
            // Additive only.
            Assert.DoesNotContain(first.Statements, s => s.Contains("DROP ", StringComparison.OrdinalIgnoreCase) || s.Contains("DELETE ", StringComparison.OrdinalIgnoreCase) || s.Contains("UPDATE ", StringComparison.OrdinalIgnoreCase));
        }

        // The old rows are still there, with the defaults.
        Assert.Equal("Stored", Scalar(connection, "SELECT \"Status\" FROM \"OutboxMessages\""));
        Assert.Equal("0", Scalar(connection, "SELECT \"Attempts\" FROM \"OutboxMessages\""));
        Assert.Equal("Old body", Scalar(connection, "SELECT \"Body\" FROM \"OutboxMessages\""));
        Assert.Equal("1", Scalar(connection, "SELECT COUNT(*) FROM \"HolidayCovers\" WHERE \"CreatedById\" IS NULL AND \"Note\" IS NULL"));
        Assert.Equal("1", Scalar(connection, "SELECT COUNT(*) FROM \"AuditEvents\" WHERE \"Area\" IS NULL"));

        using (var db = new AppDbContext(options))
        {
            // The rows can be read and written through the model.
            var message = db.OutboxMessages.Single();
            Assert.Equal(OutboxStatus.Stored, message.Status);
            Assert.Null(message.Html);
            var cover = db.HolidayCovers.Single();
            cover.Note = "Christmas";
            db.SaveChanges();

            var second = await new SchemaUpgrader(db).UpgradeAsync();
            Assert.Empty(second.AppliedVersions);
            Assert.Empty(second.Statements);
            Assert.Equal(new List<int> { 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13 }, await new SchemaUpgrader(db).GetRecordedVersionsAsync());
        }
        Assert.Equal("Christmas", Scalar(connection, "SELECT \"Note\" FROM \"HolidayCovers\""));
    }

    [Fact]
    public async Task OnAFreshDatabase_Step5FindsItsWorkDone()
    {
        using var connection = new SqliteConnection("Data Source=:memory:");
        connection.Open();
        var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options;
        using var db = new AppDbContext(options);
        db.Database.EnsureCreated();
        var result = await new SchemaUpgrader(db).UpgradeAsync();
        Assert.Contains(5, result.AppliedVersions);
        Assert.DoesNotContain(result.Statements, s => s.Contains("ALTER TABLE"));
        Assert.Empty((await new SchemaUpgrader(db).UpgradeAsync()).Statements);
    }
}
