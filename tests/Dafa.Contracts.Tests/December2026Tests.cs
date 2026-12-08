using System.Text;
using System.Text.Json;
using Dafa.Contracts.Core.Common;
using Dafa.Contracts.Core.Domain;
using Dafa.Contracts.Core.Dtos;
using Dafa.Contracts.Core.Services;
using Microsoft.EntityFrameworkCore;

namespace Dafa.Contracts.Tests;

/// <summary>Owner feedback, December 2026: department scope on custom fields; payment terms master data; data room for admins only.</summary>
public class December2026Tests
{
    private static ContractInput NewInput(TestWorld world, string title, Guid departmentId, Guid? typeId = null) => new()
    {
        Title = title,
        TypeId = typeId ?? world.TypeSupplier,
        SupplierId = world.DefaultSupplier,
        CounterpartyName = "Release 3 Supplier A/S",
        EntityId = world.EntityA,
        DepartmentId = departmentId,
        OwnerId = world.Owner,
        ReminderRecipient = ReminderRecipient.Owner,
        StartDate = new DateOnly(2026, 1, 1),
        EndDate = new DateOnly(2027, 12, 31),
        NoticePeriodDays = 90,
        AutoRenew = false,
        Currency = "DKK",
        AnnualValue = 100_000m,
        ChangeOfControl = false
    };

    private static JsonElement Json(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    // ---------- custom fields: several contract types and a department scope ----------

    [Fact]
    public async Task CustomField_ScopedToDepartments_AppliesOnlyThere()
    {
        using var world = new TestWorld();
        var admin = world.As(world.Admin);
        var def = await admin.CustomFields.CreateAsync(new CustomFieldInput
        {
            Key = "itAsset", Label = "IT asset no.", Type = "Text", Required = true,
            ContractTypeIds = new List<Guid> { world.TypeSupplier, world.TypeNda },
            DepartmentIds = new List<Guid> { world.It }
        });
        Assert.Equal(new List<Guid> { world.It }, def.DepartmentIds);
        Assert.Equal(2, def.ContractTypeIds.Count);

        var unknown = await Assert.ThrowsAsync<InputValidationException>(() => admin.CustomFields.CreateAsync(new CustomFieldInput { Key = "other", Label = "Other", Type = "Text", DepartmentIds = new List<Guid> { Guid.NewGuid() } }));
        Assert.True(unknown.Errors.ContainsKey("departmentIds"));

        var owner = world.As(world.Owner);
        // Purchasing: the field does not apply, so it is neither required nor accepted.
        var purchasingId = await owner.Commands.CreateAsync(NewInput(world, "Purchasing contract", world.Purchasing));
        Assert.NotEqual(Guid.Empty, purchasingId);
        var sent = NewInput(world, "Purchasing with value", world.Purchasing);
        sent.CustomFields = new Dictionary<string, JsonElement> { ["itAsset"] = Json("\"A-1\"") };
        var refused = await Assert.ThrowsAsync<InputValidationException>(() => owner.Commands.CreateAsync(sent));
        Assert.Contains("department", refused.Errors["customFields.itAsset"][0]);

        // IT: required, and stored when given.
        var missing = await Assert.ThrowsAsync<InputValidationException>(() => owner.Commands.CreateAsync(NewInput(world, "IT without", world.It)));
        Assert.True(missing.Errors.ContainsKey("customFields.itAsset"));
        var it = NewInput(world, "IT with", world.It, world.TypeNda);
        it.CustomFields = new Dictionary<string, JsonElement> { ["itAsset"] = Json("\"A-7\"") };
        var itId = await owner.Commands.CreateAsync(it);
        var detail = await owner.Queries.GetDetailAsync(itId, false);
        Assert.Equal("A-7", detail.CustomFields["itAsset"]);

        // Clearing the scope makes it apply everywhere again.
        await admin.CustomFields.UpdateAsync(def.Id, new CustomFieldInput { Label = "IT asset no.", Type = "Text", Required = false, DepartmentIds = new List<Guid>() });
        Assert.True(ReferenceData.Applies(world.NewDb().CustomFieldDefinitions.Single(), world.TypeSupplier, world.Purchasing));
    }

    // ---------- payment terms ----------

    [Fact]
    public async Task PaymentTerms_AdminMaintains_EveryoneReadsActive()
    {
        using var world = new TestWorld();
        var admin = world.As(world.Admin);
        var net30 = await admin.PaymentTerms.CreateAsync(new PaymentTermInput { Code = "N30", Name = "Net 30 days", Days = 30 });
        await admin.PaymentTerms.CreateAsync(new PaymentTermInput { Code = "OLD", Name = "Old term", IsActive = false });
        var dup = await Assert.ThrowsAsync<ConflictException>(() => admin.PaymentTerms.CreateAsync(new PaymentTermInput { Name = "net 30 DAYS" }));
        Assert.Equal(ProblemTypes.Duplicate, dup.ProblemType);
        var bad = await Assert.ThrowsAsync<InputValidationException>(() => admin.PaymentTerms.CreateAsync(new PaymentTermInput { Name = " ", Days = -1 }));
        Assert.True(bad.Errors.ContainsKey("name") && bad.Errors.ContainsKey("days"));

        var active = await world.As(world.PurchasingMember).PaymentTerms.GetActiveAsync();
        Assert.Equal("Net 30 days", Assert.Single(active).Name);
        var lookups = await world.As(world.PurchasingMember).Queries.LookupsAsync();
        Assert.Equal("Net 30 days", Assert.Single(lookups.PaymentTerms).Name);

        await admin.PaymentTerms.UpdateAsync(net30.Id, new PaymentTermInput { Code = "N30", Name = "Net 30", Days = 30 });
        await admin.PaymentTerms.DeleteAsync(net30.Id);
        using var db = world.NewDb();
        Assert.Single(db.PaymentTerms);
        Assert.Equal(4, db.AuditEvents.Count(e => e.Action == "settings.payment-terms"));
    }

    [Fact]
    public async Task PaymentTermImport_MatchesCodeThenName_AndUpdates()
    {
        using var world = new TestWorld();
        var admin = world.As(world.Admin);
        await admin.PaymentTerms.CreateAsync(new PaymentTermInput { Code = "N30", Name = "Net 30 days", Days = 30 });

        var csv = "Code;Name;Days;Active\nN30;Net 30 days net;30;yes\nN60;Net 60 days;60;yes\n;Prepayment;0;\nN90;Net 90;ninety;yes\n";
        var session = await admin.Imports.UploadAsync(ImportKind.PaymentTerms, "terms.csv", Encoding.UTF8.GetBytes(csv));
        Assert.Equal("payment-terms", session.Kind);
        var input = new ImportRunInput
        {
            Mapping = new Dictionary<string, string?> { ["code"] = "Code", ["name"] = "Name", ["days"] = "Days", ["isActive"] = "Active" },
            Options = new ImportOptionsDto { Mode = "CreateAndUpdate" }
        };
        var preview = await admin.Imports.PreviewAsync(session.Id, input);
        Assert.Equal(1, preview.Update);
        Assert.Equal(2, preview.Create);
        Assert.Equal(1, preview.Error);

        var result = await admin.Imports.RunAsync(session.Id, input);
        Assert.Equal(2, result.Created);
        Assert.Equal(1, result.Updated);
        using var db = world.NewDb();
        Assert.Equal(3, db.PaymentTerms.Count());
        Assert.Equal("Net 30 days net", db.PaymentTerms.Single(t => t.Code == "N30").Name);
        Assert.Equal("Import", db.PaymentTerms.Single(t => t.Code == "N60").Source);
        Assert.Contains(db.AuditEvents, e => e.Action == "import.payment-term-created");

    }
}
