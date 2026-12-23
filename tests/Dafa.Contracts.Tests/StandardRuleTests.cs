using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Dafa.Contracts.Core.Abstractions;
using Dafa.Contracts.Core.Common;
using Dafa.Contracts.Core.Domain;
using Dafa.Contracts.Core.Dtos;
using Dafa.Contracts.Core.Services;
using Microsoft.EntityFrameworkCore;

namespace Dafa.Contracts.Tests;

/// <summary>December 2026: DAFA standard rules set by administrators, checked on the form values.</summary>
public class StandardRuleTests
{
    private static StandardRuleInput Payment(double min, Action<StandardRuleInput>? change = null)
    {
        var input = new StandardRuleInput { Field = "paymentTerms", Operator = "AtLeast", MinValue = min, Side = "Buy", Severity = "High" };
        change?.Invoke(input);
        return input;
    }

    private static Contract Draft(TestWorld world, Action<Contract>? change = null) => world.AddContract(c =>
    {
        c.Status = ContractStatus.Draft;
        c.SignedDate = null;
        c.PaymentTerms = "Net 30 days";
        c.SupplierId = world.DefaultSupplier;
        change?.Invoke(c);
    });

    private static ContractInput InputOf(Contract c)
    {
        var input = ContractValidator.ToInput(c);
        input.PaymentTerms = c.PaymentTerms;
        input.LiabilityCap = c.LiabilityCap;
        input.LiabilityCapMonths = c.LiabilityCapMonths;
        input.GoverningLaw = c.GoverningLaw;
        input.PriceAdjustment = c.PriceAdjustment;
        return input;
    }

    [Theory]
    [InlineData("Net 60 days", StandardCheck.Within)]
    [InlineData("60 days net", StandardCheck.Within)]
    [InlineData("Net 59 days", StandardCheck.Outside)]
    [InlineData("Prepayment", StandardCheck.Outside)]
    [InlineData("On delivery", StandardCheck.Unclear)]
    [InlineData("As agreed", StandardCheck.Unclear)]
    [InlineData(null, StandardCheck.NotStated)]
    public async Task PaymentTerms_AreComparedInDays(string? terms, string expected)
    {
        using var world = new TestWorld();
        var admin = world.As(world.Admin);
        await admin.PaymentTerms.CreateAsync(new PaymentTermInput { Name = "Prepayment", Days = 0 });
        await admin.PaymentTerms.CreateAsync(new PaymentTermInput { Name = "On delivery" });
        await admin.StandardRules.CreateAsync(Payment(60));

        var result = Assert.Single(await world.As(world.Owner).StandardRules.CheckAsync(new ContractInput { TypeId = world.TypeSupplier, PaymentTerms = terms }));

        Assert.Equal(expected, result.Result);
        Assert.Equal("At least 60 days", result.Standard);
        Assert.Equal(expected == StandardCheck.Outside, result.ReasonRequired);
        Assert.Equal(expected == StandardCheck.Within ? DeviationSeverity.None : DeviationSeverity.High, result.Severity);
    }

    [Fact]
    public async Task MostSpecificRuleWins_AndTheLegalEntityBreaksATie()
    {
        using var world = new TestWorld();
        var rules = world.As(world.Admin).StandardRules;
        await rules.CreateAsync(Payment(60));
        await rules.CreateAsync(Payment(45, r => r.TypeId = world.TypeSupplier));
        await rules.CreateAsync(Payment(0, r => { r.Side = "Buy"; r.EntityId = world.EntityB; r.Operator = "AtMost"; r.MinValue = null; r.MaxValue = 30; }));

        async Task<string> StandardFor(Guid type, Guid entity) => Assert.Single(await world.As(world.Owner).StandardRules.CheckAsync(
            new ContractInput { TypeId = type, EntityId = entity, PaymentTerms = "Net 30 days" })).Standard;

        Assert.Equal("At least 60 days", await StandardFor(world.TypeNda, world.EntityA));
        Assert.Equal("At least 45 days", await StandardFor(world.TypeSupplier, world.EntityA));
        Assert.Equal("At most 30 days", await StandardFor(world.TypeSupplier, world.EntityB));
    }

    [Fact]
    public async Task DeletingAType_RemovesTheRulesForIt_AndKeepsTheOthers()
    {
        using var world = new TestWorld();
        var admin = world.As(world.Admin);
        await admin.StandardRules.CreateAsync(Payment(60));
        await admin.StandardRules.CreateAsync(Payment(45, r => r.TypeId = world.TypeNda));
        await admin.Admin.DeleteContractTypeAsync(world.TypeNda);
        Assert.Null(Assert.Single(await admin.StandardRules.GetAllAsync()).TypeId);
    }

    [Fact]
    public async Task CustomerRules_DoNotTouchSupplierContracts_AndNoTypeMeansNoCheck()
    {
        using var world = new TestWorld();
        await world.As(world.Admin).StandardRules.CreateAsync(Payment(0, r => { r.Side = "Sell"; r.Operator = "AtMost"; r.MaxValue = 30; }));
        var check = world.As(world.Owner).StandardRules;
        Assert.Empty(await check.CheckAsync(new ContractInput { TypeId = world.TypeSupplier, PaymentTerms = "Net 90 days" }));
        Assert.Empty(await check.CheckAsync(new ContractInput { PaymentTerms = "Net 90 days" }));
    }

    [Fact]
    public async Task Rules_AreValidated_AndTheSameScopeIsRefused()
    {
        using var world = new TestWorld();
        var rules = world.As(world.Admin).StandardRules;
        async Task Refused(string field, StandardRuleInput input) =>
            Assert.True((await Assert.ThrowsAsync<InputValidationException>(() => rules.CreateAsync(input))).Errors.ContainsKey(field));

        await Refused("field", Payment(60, r => r.Field = "title"));
        await Refused("operator", Payment(60, r => r.Operator = "Contains"));
        await Refused("operator", Payment(60, r => r.Operator = "3"));
        await Refused("minValue", Payment(60, r => r.MinValue = null));
        await Refused("maxValue", Payment(60, r => { r.Operator = "Between"; r.MaxValue = 30; }));
        await Refused("severity", Payment(60, r => r.Severity = "None"));
        await Refused("values", new StandardRuleInput { Field = "governingLaw", Operator = "Contains", Severity = "Low" });
        await Refused("typeId", Payment(60, r => r.TypeId = Guid.NewGuid()));

        var first = await rules.CreateAsync(Payment(60));
        await Assert.ThrowsAsync<ConflictException>(() => rules.CreateAsync(Payment(90)));
        // Switched off it may exist, and it cannot be switched on while the other one is active.
        var second = await rules.CreateAsync(Payment(90, r => r.IsActive = false));
        await Assert.ThrowsAsync<ConflictException>(() => rules.UpdateAsync(second.Id, Payment(90)));
        await rules.DeleteAsync(first.Id);
        Assert.True((await rules.UpdateAsync(second.Id, Payment(90))).IsActive);
        Assert.Single(await rules.GetAllAsync());
    }

    [Fact]
    public async Task Submit_NeedsAReason_FreezesTheResult_AndIsNotChangedByLaterRules()
    {
        using var world = new TestWorld();
        world.AddRule("All", null, null, null, 0, new[] { ApproverKind.GroupCFO });
        var rules = world.As(world.Admin).StandardRules;
        var rule = await rules.CreateAsync(Payment(60));
        var draft = Draft(world);

        var refused = await Assert.ThrowsAsync<InputValidationException>(() => world.As(world.Owner).Commands.SubmitAsync(draft.Id));
        Assert.True(refused.Errors.ContainsKey("deviationReasons.paymentTerms"));
        await Assert.ThrowsAsync<InputValidationException>(() => world.As(world.Owner).Commands.SubmitAsync(
            draft.Id, new SubmitInput { DeviationReasons = new() { ["paymentTerms"] = "  " } }));

        await world.As(world.Owner).Commands.SubmitAsync(draft.Id, new SubmitInput { DeviationReasons = new() { ["paymentTerms"] = "Sole supplier" } });
        await rules.UpdateAsync(rule.Id, Payment(90));

        var approval = Assert.Single(await world.As(world.Cfo).Queries.MyApprovalsAsync());
        var seen = Assert.Single(approval.Contract.Deviations);
        Assert.Equal("At least 60 days", seen.Standard);
        Assert.Equal("Sole supplier", seen.Reason);
        using var db = world.NewDb();
        Assert.Contains("Sole supplier", db.AuditEvents.Single(e => e.Action == "approval.started" && e.ContractId == draft.Id).Text);
    }

    [Fact]
    public async Task Draft_FollowsTheCurrentRules_AndAReasonOnlyCountsForItsValue()
    {
        using var world = new TestWorld();
        var rules = world.As(world.Admin).StandardRules;
        var rule = await rules.CreateAsync(Payment(60));
        var draft = Draft(world);
        var input = InputOf(draft);
        input.DeviationReasons = new() { ["paymentTerms"] = "Agreed by phone" };
        await world.As(world.Owner).Commands.UpdateAsync(draft.Id, input);
        async Task<Deviation> Read() => Assert.Single((await world.As(world.Owner).Queries.GetDetailAsync(draft.Id, false)).Deviations);
        Assert.Equal("Agreed by phone", (await Read()).Reason);

        input.DeviationReasons = null;
        input.PaymentTerms = "Net 14 days";
        await world.As(world.Owner).Commands.UpdateAsync(draft.Id, input);
        Assert.Null((await Read()).Reason);

        await rules.UpdateAsync(rule.Id, Payment(10));
        Assert.Equal(StandardCheck.Within, (await Read()).Result);
    }

    [Fact]
    public async Task LowSeverity_NeedsNoReason_ByDefault()
    {
        using var world = new TestWorld();
        world.AddRule("All", null, null, null, 0, new[] { ApproverKind.GroupCFO });
        await world.As(world.Admin).StandardRules.CreateAsync(Payment(60, r => r.Severity = "Low"));
        var draft = Draft(world);
        await world.As(world.Owner).Commands.SubmitAsync(draft.Id);
        Assert.Equal("InApproval", (await world.As(world.Owner).Queries.GetDetailAsync(draft.Id, false)).Status);
    }

    [Fact]
    public async Task AfterApproval_PaymentTermsAreLocked_AndATermFilledInLaterIsMarked()
    {
        using var world = new TestWorld();
        await world.As(world.Admin).StandardRules.CreateAsync(Payment(60));
        var approved = world.AddContract(c => { c.PaymentTerms = "Net 60 days"; c.SupplierId = world.DefaultSupplier; });
        var input = InputOf(approved);
        input.PaymentTerms = "Net 30 days";
        await Assert.ThrowsAsync<ConflictException>(() => world.As(world.Owner).Commands.UpdateAsync(approved.Id, input));

        var empty = world.AddContract(c => c.SupplierId = world.DefaultSupplier);
        input = InputOf(empty);
        input.PaymentTerms = "Net 30 days";
        await world.As(world.Owner).Commands.UpdateAsync(empty.Id, input);
        var later = Assert.Single((await world.As(world.Owner).Queries.GetDetailAsync(empty.Id, false)).Deviations);
        Assert.True(later.LaterChange);
        Assert.Equal(StandardCheck.Outside, later.Result);
    }

    [Fact]
    public async Task OtherFields_LawLiabilityRenewalLengthAndCustomFields()
    {
        using var world = new TestWorld();
        var admin = world.As(world.Admin);
        await admin.CustomFields.CreateAsync(new CustomFieldInput { Key = "warranty", Label = "Warranty", Type = "Number" });
        await admin.CustomFields.CreateAsync(new CustomFieldInput { Key = "incoterm", Label = "Incoterm", Type = "Choice", Options = new() { "DAP", "EXW" } });
        var rules = admin.StandardRules;
        await rules.CreateAsync(new StandardRuleInput { Field = "governingLaw", Operator = "Contains", Values = new() { "Danish", "dansk" }, Severity = "Medium", Description = "Danish law" });
        await rules.CreateAsync(new StandardRuleInput { Field = "liabilityCapMonths", Operator = "AtLeast", MinValue = 12, Severity = "High" });
        await rules.CreateAsync(new StandardRuleInput { Field = "renewalMonths", Operator = "AtMost", MaxValue = 12, Severity = "Medium" });
        await rules.CreateAsync(new StandardRuleInput { Field = "contractMonths", Operator = "AtMost", MaxValue = 36, Severity = "Low" });
        await rules.CreateAsync(new StandardRuleInput { Field = "changeOfControl", Operator = "YesNo", Values = new() { "no" }, Severity = "Low" });
        await rules.CreateAsync(new StandardRuleInput { Field = "cf.warranty", Operator = "AtLeast", MinValue = 24, Severity = "Low" });
        await rules.CreateAsync(new StandardRuleInput { Field = "cf.incoterm", Operator = "OneOf", Values = new() { "DAP" }, Severity = "Low" });

        var input = new ContractInput
        {
            TypeId = world.TypeSupplier, GoverningLaw = "Swedish law", LiabilityCap = "EUR 1m", AutoRenew = false, RenewalMonths = 24,
            StartDate = new DateOnly(2026, 1, 1), EndDate = new DateOnly(2028, 12, 31), OpenEnded = false, ChangeOfControl = true,
            CustomFields = new() { ["warranty"] = JsonSerializer.SerializeToElement(12), ["incoterm"] = JsonSerializer.SerializeToElement("DAP") }
        };
        async Task<Dictionary<string, string?>> Run() => (await world.As(world.Owner).StandardRules.CheckAsync(input)).ToDictionary(d => d.Field!, d => d.Result);

        var result = await Run();
        Assert.Equal(StandardCheck.Outside, result["governingLaw"]);
        Assert.Equal(StandardCheck.Unclear, result["liabilityCapMonths"]);
        Assert.False(result.ContainsKey("renewalMonths"));
        Assert.Equal(StandardCheck.Within, result["contractMonths"]);
        Assert.Equal(StandardCheck.Outside, result["changeOfControl"]);
        Assert.Equal(StandardCheck.Outside, result["cf.warranty"]);
        Assert.Equal(StandardCheck.Within, result["cf.incoterm"]);

        input.GoverningLaw = "Dansk ret";
        input.LiabilityCapMonths = 12;
        input.AutoRenew = true;
        input.OpenEnded = true;
        result = await Run();
        Assert.Equal(StandardCheck.Within, result["governingLaw"]);
        Assert.Equal(StandardCheck.Within, result["liabilityCapMonths"]);
        Assert.Equal(StandardCheck.Outside, result["renewalMonths"]);
        Assert.Equal(StandardCheck.Outside, result["contractMonths"]);

        // A rule keeps its field from being deleted.
        var field = (await admin.CustomFields.GetAllAsync()).Single(f => f.Key == "warranty");
        await Assert.ThrowsAsync<ConflictException>(() => admin.CustomFields.DeleteAsync(field.Id));
    }

    [Fact]
    public async Task StoredCustomFieldValues_AreChecked_OnTheSavedDocument()
    {
        using var world = new TestWorld();
        var admin = world.As(world.Admin);
        await admin.CustomFields.CreateAsync(new CustomFieldInput { Key = "warranty", Label = "Warranty", Type = "Number" });
        await admin.StandardRules.CreateAsync(new StandardRuleInput { Field = "cf.warranty", Operator = "AtLeast", MinValue = 24, Severity = "Low" });
        var input = InputOf(Draft(world));
        input.CustomFields = new() { ["warranty"] = JsonSerializer.SerializeToElement(12) };
        input.DeviationReasons = new() { ["cf.warranty"] = "Second-hand machine" };
        var id = await world.As(world.Owner).Commands.CreateAsync(input);
        var item = Assert.Single((await world.As(world.Owner).Queries.GetDetailAsync(id, false)).Deviations);
        Assert.Equal("Warranty: 12", item.Text);
        Assert.Equal("Second-hand machine", item.Reason);
    }

    [Theory]
    [InlineData("2026-01-01", "2026-12-31", 12)]
    [InlineData("2026-01-31", "2026-02-27", 1)]
    [InlineData("2026-01-15", "2027-07-14", 18)]
    [InlineData("2026-01-01", "2026-01-15", 0.5)]
    [InlineData("2024-02-29", "2025-02-27", 12)]
    public void Months_CountsTheLastDay(string start, string end, double expected) =>
        Assert.Equal(expected, StandardCheck.Months(DateOnly.Parse(start), DateOnly.Parse(end)));
}

/// <summary>The same over HTTP, on the demo seed.</summary>
[Collection(ApiCollection.Name)]
public class StandardRuleApiTests : IClassFixture<ApiFactory>
{
    private readonly ApiFactory _factory;

    public StandardRuleApiTests(ApiFactory factory)
    {
        _factory = factory;
    }

    private static StringContent Json(object body) => new(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");

    [Fact]
    public async Task StartingRules_AreSeeded_AndOnlyAdministratorsMaintainThem()
    {
        var admin = await _factory.LoginAsync("mette");
        var rules = (await admin.GetFromJsonAsync<JsonElement>("/api/admin/standard-rules")).EnumerateArray().ToList();
        Assert.Equal(6, rules.Count);
        Assert.Contains(rules, r => r.GetProperty("side").GetString() == "Buy" && r.GetProperty("standard").GetString() == "At least 60 days");
        Assert.Contains(rules, r => r.GetProperty("side").GetString() == "Sell" && r.GetProperty("standard").GetString() == "At most 30 days");

        var owner = await _factory.LoginAsync("jonas");
        Assert.Equal(HttpStatusCode.Forbidden, (await owner.GetAsync("/api/admin/standard-rules")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await owner.PostAsync("/api/admin/standard-rules", Json(new { }))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await _factory.CreateClient().GetAsync("/api/admin/standard-rules")).StatusCode);

        var lookups = await owner.GetFromJsonAsync<JsonElement>("/api/lookups");
        var type = lookups.GetProperty("contractTypes").EnumerateArray().First(t => t.GetProperty("side").GetString() == "Buy").GetProperty("id").GetGuid();
        var check = await owner.PostAsync("/api/contracts/standard-check", Json(new { typeId = type, paymentTerms = "Net 30 days" }));
        Assert.Equal(HttpStatusCode.OK, check.StatusCode);
        var first = (await check.Content.ReadFromJsonAsync<JsonElement>())[0];
        Assert.Equal("Outside", first.GetProperty("result").GetString());
        Assert.Equal("High", first.GetProperty("severity").GetString());
    }
}
