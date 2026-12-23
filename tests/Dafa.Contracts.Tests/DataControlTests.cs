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

    [Fact]
    public async Task ActiveDocuments_AreComparedWithTheCurrentRules_AndCounted()
    {
        using var world = new TestWorld();
        var rule = await PaymentRuleAsync(world, 60);
        Add(world, "A within", "Net 60 days");
        Add(world, "B short", "Net 30 days", c => c.EntityId = world.EntityB);
        Add(world, "C empty", null);
        Add(world, "D words", "As agreed");
        var control = world.As(world.Admin).DataControl;

        var all = await control.ListAsync(new ContractFilter(), null, null);
        Assert.Equal(4, all.Total);
        Assert.Equal((4, 1, 2, 1), (all.Counts.All, all.Counts.Outside, all.Counts.Open, all.Counts.Within));
        Assert.Equal("B short", all.Items[0].Title);
        Assert.Equal("Net 30 days", all.Items[0].Values["paymentTerms"]);
        Assert.Equal("", all.Items.Single(i => i.Title == "C empty").Values["paymentTerms"]);
        Assert.Null(all.Items[0].AtSubmission);
        Assert.True(all.Fields[0] is { Key: "paymentTerms", HasRule: true });

        async Task<string> Titles(string check) => string.Join(",", (await control.ListAsync(new ContractFilter { Sort = "title" }, check, "paymentTerms")).Items.Select(i => i.Title));
        Assert.Equal("B short", await Titles("outside"));
        Assert.Equal("C empty,D words", await Titles("open"));
        Assert.Equal("A within", await Titles("within"));
        // No rule covers the field: nothing to control.
        Assert.Equal(0, (await control.ListAsync(new ContractFilter(), null, "noticePeriodDays")).Total);

        // A stricter rule shows at once on documents that are already active.
        await world.As(world.Admin).StandardRules.UpdateAsync(rule.Id, new StandardRuleInput { Field = "paymentTerms", Operator = "AtLeast", MinValue = 90, Side = "Buy", Severity = "High" });
        Assert.Equal(2, (await world.As(world.Admin).DataControl.ListAsync(new ContractFilter(), "outside", null)).Total);
    }

    [Fact]
    public async Task TheResultKeptAtSubmission_IsShownBesideToday()
    {
        using var world = new TestWorld();
        await PaymentRuleAsync(world, 60);
        Add(world, "Submitted", "Net 45 days", c =>
        {
            c.DeviationsJson = JsonDefaults.Write(new List<Deviation> { new() { Field = "paymentTerms", Result = StandardCheck.Within, Value = "Net 45 days", Standard = "At least 30 days" } });
            c.DeviationReasonsJson = JsonDefaults.Write(new List<StandardCheck.StoredReason> { new() { Field = "paymentTerms", Value = "Net 45 days", Reason = "Sole supplier" } });
        });
        // Results from before the rules came from the uploaded file and have no field.
        Add(world, "Old", "Net 60 days", c => c.DeviationsJson = JsonDefaults.Write(new List<Deviation> { new() { Text = "Read from the file" } }));

        var items = (await world.As(world.Admin).DataControl.ListAsync(new ContractFilter(), null, null)).Items;
        var submitted = items.Single(i => i.Title == "Submitted");
        Assert.Equal(StandardCheck.Outside, submitted.Deviations.Single().Result);
        Assert.Equal("Sole supplier", submitted.Deviations.Single().Reason);
        Assert.Equal("At least 30 days", submitted.AtSubmission!.Single().Standard);
        Assert.Null(items.Single(i => i.Title == "Old").AtSubmission);
    }

    [Fact]
    public async Task CustomFieldsWithARule_AreColumns()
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

        var result = await world.As(world.Admin).DataControl.ListAsync(new ContractFilter(), "outside", "cf.warranty");
        Assert.Equal("12", Assert.Single(result.Items).Values["cf.warranty"]);
        Assert.DoesNotContain(result.Fields, f => f.Key == "cf.other");
    }

    [Fact]
    public async Task OnlyAdministrators_AlsoInTheService()
    {
        using var world = new TestWorld();
        await Assert.ThrowsAsync<ForbiddenException>(() => world.As(world.Owner).DataControl.ListAsync(new ContractFilter(), null, null));
        await Assert.ThrowsAsync<ForbiddenException>(() => world.As(world.Owner).DataControl.ExportCsvAsync(new ContractFilter(), null, null));
        await Assert.ThrowsAsync<InputValidationException>(() => world.As(world.Admin).DataControl.ListAsync(new ContractFilter(), "nonsense", null));
    }

    [Fact]
    public async Task Export_HasTheResultAndTheStandardPerField()
    {
        using var world = new TestWorld();
        await PaymentRuleAsync(world, 60);
        Add(world, "=Short", "Net 30 days");
        var text = Encoding.UTF8.GetString(await world.As(world.Admin).DataControl.ExportCsvAsync(new ContractFilter(), "outside", null));
        Assert.Contains("Payment terms,Payment terms: result,Payment terms: standard", text);
        Assert.Contains("Net 30 days,Outside (High),At least 60 days", text);
        Assert.Contains("'=Short", text);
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
        foreach (var path in new[] { "/api/admin/data-control", "/api/admin/data-control/export" })
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await _factory.CreateClient().GetAsync(path)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await (await _factory.LoginAsync("jonas")).GetAsync(path)).StatusCode);
        }
        var admin = await _factory.LoginAsync("mette");
        var register = await admin.GetFromJsonAsync<JsonElement>("/api/contracts");
        var control = await admin.GetFromJsonAsync<JsonElement>("/api/admin/data-control?pageSize=5");
        Assert.Equal(register.GetProperty("total").GetInt32(), control.GetProperty("counts").GetProperty("all").GetInt32());
        Assert.True(control.GetProperty("counts").GetProperty("outside").GetInt32() > 0);
        Assert.Equal(5, control.GetProperty("items").GetArrayLength());
        Assert.True(control.GetProperty("items")[0].GetProperty("values").TryGetProperty("paymentTerms", out _));
        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync("/api/admin/data-control/export?check=outside")).StatusCode);
    }
}
