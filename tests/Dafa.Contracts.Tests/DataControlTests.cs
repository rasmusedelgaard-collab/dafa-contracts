using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Dafa.Contracts.Core.Abstractions;
using Dafa.Contracts.Core.Common;
using Dafa.Contracts.Core.Domain;
using Dafa.Contracts.Core.Dtos;
using Dafa.Contracts.Core.Services;

namespace Dafa.Contracts.Tests;

/// <summary>December 2026: Manage > Data control, every document against the current DAFA standard.</summary>
public class DataControlTests
{
    private static async Task<StandardRuleDto> PaymentRuleAsync(TestWorld world, double min) =>
        await world.As(world.Admin).StandardRules.CreateAsync(new StandardRuleInput { Field = "paymentTerms", Operator = "AtLeast", MinValue = min, Side = "Buy", Severity = "High" });

    private static Contract Add(TestWorld world, string title, string? terms, Action<Contract>? change = null) => world.AddContract(c =>
    {
        c.Title = title;
        c.PaymentTerms = terms;
        change?.Invoke(c);
    });

    private static DataControlCheckDto Payment(DataControlDto all, string title) => all.Items.Single(i => i.Title == title).Checks.Single(c => c.Field == "paymentTerms");

    [Fact]
    public async Task EveryDocument_IsComparedWithTheCurrentRules()
    {
        using var world = new TestWorld();
        var rule = await PaymentRuleAsync(world, 60);
        Add(world, "A within", "Net 60 days");
        Add(world, "B short", "Net 30 days", c => c.EntityId = world.EntityB);
        Add(world, "C empty", null);
        Add(world, "D words", "As agreed");
        Add(world, "E ended", "Net 60 days", c => c.Status = ContractStatus.Expired);

        var all = await world.As(world.Admin).DataControl.ListAsync();
        // The most serious first, then the gaps, equal ones by title.
        Assert.Equal("B short,C empty,D words,A within,E ended", string.Join(",", all.Items.Select(i => i.Title)));
        Assert.True(Assert.Single(all.Fields) is { Key: "paymentTerms", Label: "Payment terms", Unit: "days" });
        var low = Payment(all, "B short");
        Assert.Equal(("Outside", "High", "Net 30 days", "At least 60 days"), (low.Result, low.Severity, low.Value, low.Standard));
        Assert.Equal((30d, 60d, (double?)null), (low.Number, low.Min, low.Max));
        Assert.Equal("NotStated", Payment(all, "C empty").Result);
        Assert.Equal(("Check", (double?)null), (Payment(all, "D words").Result, Payment(all, "D words").Number));
        Assert.Equal(("Within", "None"), (Payment(all, "A within").Result, Payment(all, "A within").Severity));

        // A stricter rule shows at once on documents that are already active.
        await world.As(world.Admin).StandardRules.UpdateAsync(rule.Id, new StandardRuleInput { Field = "paymentTerms", Operator = "AtLeast", MinValue = 90, Side = "Buy", Severity = "High" });
        Assert.Equal("Outside", Payment(await world.As(world.Admin).DataControl.ListAsync(), "A within").Result);
    }

    [Fact]
    public async Task TheResultKeptAtSubmission_IsGivenOnlyWhenItDiffers()
    {
        using var world = new TestWorld();
        await PaymentRuleAsync(world, 60);
        string Kept(string result, string standard) => JsonDefaults.Write(new List<Deviation> { new() { Field = "paymentTerms", Result = result, Value = "Net 45 days", Standard = standard } });
        Add(world, "Changed", "Net 45 days", c =>
        {
            c.DeviationsJson = Kept(StandardCheck.Within, "At least 30 days");
            c.DeviationReasonsJson = JsonDefaults.Write(new List<StandardCheck.StoredReason> { new() { Field = "paymentTerms", Value = "Net 45 days", Reason = "Sole supplier" } });
        });
        Add(world, "Same", "Net 45 days", c => c.DeviationsJson = Kept(StandardCheck.Outside, "At least 60 days"));
        // Results from before the rules came from the uploaded file and have no field.
        Add(world, "Old", "Net 60 days", c => c.DeviationsJson = JsonDefaults.Write(new List<Deviation> { new() { Text = "Read from the file" } }));

        var all = await world.As(world.Admin).DataControl.ListAsync();
        Assert.Equal("Sole supplier", Payment(all, "Changed").Reason);
        Assert.Equal(("Within", "At least 30 days"), (Payment(all, "Changed").AtSubmission!.Result, Payment(all, "Changed").AtSubmission!.Standard));
        Assert.Null(Payment(all, "Same").AtSubmission);
        Assert.Null(Payment(all, "Old").AtSubmission);
    }

    [Fact]
    public async Task CustomFieldsWithARule_AreIncluded()
    {
        using var world = new TestWorld();
        var admin = world.As(world.Admin);
        await admin.CustomFields.CreateAsync(new CustomFieldInput { Key = "warranty", Label = "Warranty", Type = "Number" });
        await admin.CustomFields.CreateAsync(new CustomFieldInput { Key = "other", Label = "Other", Type = "Number" });
        await admin.StandardRules.CreateAsync(new StandardRuleInput { Field = "cf.warranty", Operator = "AtLeast", MinValue = 24, Severity = "Low" });
        var contract = Add(world, "Machine", null);
        using (var db = world.NewDb())
        {
            db.CustomFieldValues.Add(new CustomFieldValue { Id = Guid.NewGuid(), ContractId = contract.Id, FieldId = db.CustomFieldDefinitions.Single(d => d.Key == "warranty").Id, NumberValue = 12 });
            db.SaveChanges();
        }

        var result = await world.As(world.Admin).DataControl.ListAsync();
        Assert.Equal("cf.warranty", Assert.Single(result.Fields).Key);
        Assert.Equal(("12", 12d, 24d), (result.Items[0].Checks[0].Value, result.Items[0].Checks[0].Number, result.Items[0].Checks[0].Min));
    }

    [Fact]
    public async Task OnlyAdministrators_AlsoInTheService()
    {
        using var world = new TestWorld();
        await PaymentRuleAsync(world, 60);
        var contract = Add(world, "Short", "Net 30 days");
        await Assert.ThrowsAsync<ForbiddenException>(() => world.As(world.Owner).DataControl.ListAsync());
        await Assert.ThrowsAsync<ForbiddenException>(() => world.As(world.Owner).DataControl.ExportCsvAsync(null));
        await Assert.ThrowsAsync<ForbiddenException>(() => world.As(world.Owner).DataControl.AskOwnerAsync(contract.Id, new DataControlFollowUpInput()));
    }

    [Fact]
    public async Task AskingTheOwner_AddsATask_NotifiesThem_AndShowsTheirAnswer()
    {
        using var world = new TestWorld();
        await PaymentRuleAsync(world, 60);
        var contract = Add(world, "Short", "Net 30 days");
        var today = world.Clock.Today;

        var asked = await world.As(world.Admin).DataControl.AskOwnerAsync(contract.Id, new DataControlFollowUpInput { Message = " Please renegotiate. " });
        Assert.Equal((today.AddDays(14), false, false), (asked.DueDate, asked.Done, asked.Overdue));
        Guid taskId;
        using (var db = world.NewDb())
        {
            var task = Assert.Single(db.Obligations);
            taskId = task.Id;
            Assert.Equal((world.Owner, "Follow up on the DAFA standard: Payment terms: Net 30 days (standard: At least 60 days). Please renegotiate."), (task.ResponsibleId, task.Description));
            var mail = db.OutboxMessages.Single(m => m.Kind == NotificationCatalog.FollowUpRequested);
            Assert.Equal(world.Owner, mail.RecipientId);
            Assert.Contains("Please renegotiate.", mail.Body);
            Assert.Single(db.Notifications.Where(n => n.UserId == world.Owner && n.Event == NotificationCatalog.FollowUpRequested && n.Link == "/contracts/" + contract.Id));
        }
        // One open follow-up at a time.
        await Assert.ThrowsAsync<ConflictException>(() => world.As(world.Admin).DataControl.AskOwnerAsync(contract.Id, new DataControlFollowUpInput()));

        // The task is due in 14 days, the usual reminder time, but the owner has just been notified.
        await world.As(world.Admin).Jobs.SendObligationRemindersAsync(new JobRunResultDto());
        using (var db = world.NewDb()) Assert.Empty(db.Reminders.Where(r => r.ObligationId == taskId));
        await world.As(world.Admin, new FakeClock(world.Clock.UtcNow.AddDays(11))).Jobs.SendObligationRemindersAsync(new JobRunResultDto());
        using (var db = world.NewDb()) Assert.Single(db.Reminders.Where(r => r.ObligationId == taskId));

        await world.As(world.Owner).Obligations.CompleteAsync(taskId, "Supplier refused");
        var after = (await world.As(world.Admin).DataControl.ListAsync()).Items.Single().FollowUp!;
        Assert.Equal((true, "Supplier refused"), (after.Done, after.Note));
        // It still differs, so the owner can be asked again; the open one is then shown.
        await world.As(world.Admin).DataControl.AskOwnerAsync(contract.Id, new DataControlFollowUpInput { DueDate = today });
        Assert.False((await world.As(world.Admin).DataControl.ListAsync()).Items.Single().FollowUp!.Done);
    }

    [Fact]
    public async Task AskingTheOwner_IsRefused_WhenThereIsNothingToDo()
    {
        using var world = new TestWorld();
        await PaymentRuleAsync(world, 60);
        var control = world.As(world.Admin).DataControl;
        var within = Add(world, "Within", "Net 60 days");
        var ended = Add(world, "Ended", "Net 30 days", c => c.Status = ContractStatus.Terminated);
        var open = Add(world, "Open", "Net 30 days");
        await Assert.ThrowsAsync<ConflictException>(() => control.AskOwnerAsync(within.Id, new DataControlFollowUpInput()));
        await Assert.ThrowsAsync<ConflictException>(() => control.AskOwnerAsync(ended.Id, new DataControlFollowUpInput()));
        await Assert.ThrowsAsync<InputValidationException>(() => control.AskOwnerAsync(open.Id, new DataControlFollowUpInput { DueDate = world.Clock.Today.AddDays(-1) }));
        await Assert.ThrowsAsync<InputValidationException>(() => control.AskOwnerAsync(open.Id, new DataControlFollowUpInput { Message = new string('x', 501) }));
        using var db = world.NewDb();
        Assert.Empty(db.Obligations);
    }

    [Fact]
    public async Task Export_HasTheResultAndTheStandardPerField_ForTheGivenDocuments()
    {
        using var world = new TestWorld();
        await PaymentRuleAsync(world, 60);
        var a = Add(world, "=Short", "Net 30 days");
        Add(world, "Other", "Net 30 days");
        var c = Add(world, "Third", null);
        var control = world.As(world.Admin).DataControl;
        var text = Encoding.UTF8.GetString(await control.ExportCsvAsync(new[] { c.Id, a.Id, Guid.NewGuid() }));
        Assert.Contains("Payment terms,Payment terms: result,Payment terms: standard", text);
        Assert.Contains("Net 30 days,Outside (High),At least 60 days", text);
        Assert.True(text.IndexOf("Third", StringComparison.Ordinal) < text.IndexOf("'=Short", StringComparison.Ordinal));
        Assert.DoesNotContain("Other", text);
        Assert.Contains("Other", Encoding.UTF8.GetString(await control.ExportCsvAsync(null)));
    }
}

/// <summary>The same over HTTP, on the demo seed.</summary>
[Collection(ApiCollection.Name)]
public class DataControlApiTests : IClassFixture<ApiFactory>
{
    private readonly ApiFactory _factory;

    public DataControlApiTests(ApiFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task OnlyAdministratorsReadIt_AndTheySeeEveryDocument()
    {
        const string path = "/api/admin/data-control";
        var id = Guid.NewGuid();
        var jonas = await _factory.LoginAsync("jonas");
        Assert.Equal(HttpStatusCode.Unauthorized, (await _factory.CreateClient().GetAsync(path)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await jonas.GetAsync(path)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await jonas.PostAsJsonAsync(path + "/export", new { })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await jonas.PostAsJsonAsync(path + "/" + id + "/follow-up", new { })).StatusCode);

        var admin = await _factory.LoginAsync("mette");
        var register = await admin.GetFromJsonAsync<JsonElement>("/api/contracts");
        var items = (await admin.GetFromJsonAsync<JsonElement>(path)).GetProperty("items").EnumerateArray().ToList();
        Assert.Equal(register.GetProperty("total").GetInt32(), items.Count);
        var first = items[0];
        Assert.Equal("Outside", first.GetProperty("checks")[0].GetProperty("result").GetString());
        var csv = await admin.PostAsJsonAsync(path + "/export", new { ids = new[] { first.GetProperty("id").GetGuid() } });
        Assert.Contains(first.GetProperty("contractNo").GetString()!, await csv.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.NotFound, (await admin.PostAsJsonAsync(path + "/" + id + "/follow-up", new { })).StatusCode);
    }
}
