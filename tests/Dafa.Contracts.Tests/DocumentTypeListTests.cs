using System.Text;
using Dafa.Contracts.Core.Common;
using Dafa.Contracts.Core.Domain;
using Dafa.Contracts.Core.Dtos;
using Dafa.Contracts.Core.Services;
using Dafa.Contracts.Infrastructure.Data;
using Dafa.Contracts.Infrastructure.Seed;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Dafa.Contracts.Tests;

/// <summary>December 2026: the 15 document types, and the one-time move of an existing database to them.</summary>
public sealed class DocumentTypeListTests : IDisposable
{
    private static readonly string[] Expected =
    {
        "Purchase & supply agreement|Buy", "Services & consultancy|Buy", "IT, software & data processing|Buy",
        "Transport & logistics|Buy", "Equipment lease & maintenance|Buy", "Property lease|Buy", "Insurance|Buy",
        "Sales & supply agreement|Sell", "Distributor & agent agreement|Sell", "Customer bonus & price agreement|Sell",
        "NDA|Neutral", "Loan, bank & guarantee|Neutral",
        "Intercompany agreement|Neutral", "Corporate & M&A|Neutral", "IP & licence|Neutral"
    };

    private readonly SqliteConnection _connection = new("Data Source=:memory:");
    private readonly DbContextOptions<AppDbContext> _options;

    public DocumentTypeListTests()
    {
        _connection.Open();
        _options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_connection).Options;
        using var db = NewDb();
        db.Database.EnsureCreated();
    }

    public void Dispose() => _connection.Dispose();

    private AppDbContext NewDb() => new(_options);

    /// <summary>The 17 types as seeded before 23 December 2026, with the ids they got then.</summary>
    private void AddOldTypes()
    {
        using var db = NewDb();
        var order = 0;
        foreach (var name in LegacyContractTypes.All)
            db.ContractTypes.Add(new ContractType { Id = SeedIds.For("type:" + name), Name = name, SortOrder = ++order, Side = LegacyContractTypes.SideOf(name) });
        db.SaveChanges();
    }

    private static Guid Old(string name) => SeedIds.For("type:" + name);

    private async Task<bool> UpgradeAsync(bool typesExisted = true)
    {
        using var db = NewDb();
        return await ContractTypeListUpgrade.RunAsync(db, typesExisted, DateTime.UtcNow);
    }

    private ContractType Type(string name)
    {
        using var db = NewDb();
        return db.ContractTypes.AsNoTracking().Single(t => t.Name == name);
    }

    [Fact]
    public void TheSeededList_IsThe15AgreedTypes()
    {
        Assert.Equal(Expected, SeedNames.ContractTypes.Select(n => n + "|" + SeedNames.SideOf(n)));
    }

    [Fact]
    public async Task Upgrade_OffersExactlyTheNewList_AndKeepsTheOldTypesInactive()
    {
        AddOldTypes();
        Assert.True(await UpgradeAsync());

        using var db = NewDb();
        var types = db.ContractTypes.AsNoTracking().OrderBy(t => t.SortOrder).ToList();
        Assert.Equal(Expected, types.Where(t => t.IsActive).Select(t => t.Name + "|" + t.Side));
        Assert.Equal(
            new[]
            {
                "Supplier – indirect and services", "Lease and property", "Finance and insurance", "R&D and partnership",
                "Customer – sales terms", "Customer – price and tender agreement", "Customer – quality and SLA agreement",
                "Customer – consignment and VMI", "Other"
            }.OrderBy(n => n, StringComparer.Ordinal),
            types.Where(t => !t.IsActive).Select(t => t.Name).OrderBy(n => n, StringComparer.Ordinal));
        // Old types come after the new list.
        Assert.True(types.Take(15).All(t => t.IsActive));
    }

    [Theory]
    [InlineData("Supplier – direct materials", "Purchase & supply agreement")]
    [InlineData("Logistics", "Transport & logistics")]
    [InlineData("IT and SaaS", "IT, software & data processing")]
    [InlineData("Corporate (shareholder, M&A)", "Corporate & M&A")]
    [InlineData("Customer – framework and supply agreement", "Sales & supply agreement")]
    [InlineData("Distributor and agent agreement", "Distributor & agent agreement")]
    [InlineData("Customer – rebate and bonus agreement", "Customer bonus & price agreement")]
    [InlineData("NDA", "NDA")]
    public async Task Upgrade_RenamesInPlace_SoEverythingLinkedToTheTypeFollows(string old, string renamed)
    {
        AddOldTypes();
        await UpgradeAsync();
        Assert.Equal(Old(old), Type(renamed).Id);
        // A database seeded today uses the same id.
        Assert.Equal(Old(old), SeedIds.ContractType(renamed));
    }

    [Fact]
    public async Task Upgrade_GivesNewTypesTheSettingsOfTheTypeTheyReplace()
    {
        AddOldTypes();
        var lease = Old("Lease and property");
        using (var db = NewDb())
        {
            db.RetentionRules.Add(new RetentionRule { Id = Guid.NewGuid(), TypeId = lease, Years = 10, Action = RetentionAction.ReviewThenDelete });
            db.FieldRules.Add(new ContractTypeFieldRule { Id = Guid.NewGuid(), ContractTypeId = lease, Field = "endDate", Required = true });
            db.ReminderSchedules.Add(new ReminderSchedule { Id = Guid.NewGuid(), ContractTypeId = lease, NoticeDays = "270,180", EscalationDays = 60 });
            db.ApprovalRules.Add(new ApprovalRule { Id = Guid.NewGuid(), Name = "Leases", TypeId = lease, Side = ContractSide.Buy, Priority = 7, StagesJson = "[1]" });
            db.ApprovalRules.Add(new ApprovalRule { Id = Guid.NewGuid(), Name = "Finance", TypeId = Old("Finance and insurance"), Side = ContractSide.Buy, StagesJson = "[2]" });
            db.CustomFieldDefinitions.Add(new CustomFieldDefinition { Id = Guid.NewGuid(), Key = "deposit", Label = "Deposit", ContractTypeIdsJson = JsonDefaults.Write(new List<Guid> { lease }) });
            db.CustomFieldDefinitions.Add(new CustomFieldDefinition { Id = Guid.NewGuid(), Key = "everywhere", Label = "Everywhere" });
            db.Templates.Add(new ContractTemplate { Id = Guid.NewGuid(), Name = "Lease", TypeId = lease });
            db.SaveChanges();
        }

        await UpgradeAsync();

        using var after = NewDb();
        foreach (var name in new[] { "Property lease", "Equipment lease & maintenance" })
        {
            var type = after.ContractTypes.Single(t => t.Name == name);
            Assert.Equal(10, after.RetentionRules.Single(r => r.TypeId == type.Id).Years);
            Assert.True(after.FieldRules.Single(r => r.ContractTypeId == type.Id).Required);
            Assert.Equal("270,180", after.ReminderSchedules.Single(r => r.ContractTypeId == type.Id).NoticeDays);
            var rule = after.ApprovalRules.Single(r => r.TypeId == type.Id);
            Assert.Equal("[1]", rule.StagesJson);
            Assert.Equal(7, rule.Priority);
            Assert.Contains(type.Id, JsonDefaults.ReadList<Guid>(after.CustomFieldDefinitions.Single(d => d.Key == "deposit").ContractTypeIdsJson));
            Assert.Contains(type.Id, JsonDefaults.ReadList<Guid>(after.Templates.Single().ContractTypeIdsJson));
        }
        // A copied rule must match documents of its own type, also where the category changed (Supplier to Other).
        foreach (var name in new[] { "Loan, bank & guarantee", "Insurance" })
        {
            var type = after.ContractTypes.Single(t => t.Name == name);
            Assert.Equal(type.Side, after.ApprovalRules.Single(r => r.TypeId == type.Id).Side);
        }
        // The old type keeps its own, and a field for every type stays one.
        Assert.Equal(1, after.RetentionRules.Count(r => r.TypeId == lease));
        Assert.Equal(1, after.ApprovalRules.Count(r => r.TypeId == lease));
        Assert.Contains(lease, JsonDefaults.ReadList<Guid>(after.CustomFieldDefinitions.Single(d => d.Key == "deposit").ContractTypeIdsJson));
        Assert.Contains(lease, JsonDefaults.ReadList<Guid>(after.Templates.Single().ContractTypeIdsJson));
        Assert.Null(after.CustomFieldDefinitions.Single(d => d.Key == "everywhere").ContractTypeIdsJson);
    }

    [Fact]
    public async Task Upgrade_LeavesTypesAnAdministratorMadeOrRenamed_AndReusesAnExistingName()
    {
        AddOldTypes();
        var ownInsurance = Guid.NewGuid();
        using (var db = NewDb())
        {
            db.ContractTypes.Single(t => t.Name == "Other").Name = "Miscellaneous";
            db.ContractTypes.Single(t => t.Name == "Logistics").Name = "Freight";
            db.ContractTypes.Add(new ContractType { Id = Guid.NewGuid(), Name = "Joint venture", SortOrder = 40, Side = ContractSide.Neutral });
            db.ContractTypes.Add(new ContractType { Id = ownInsurance, Name = "Insurance", SortOrder = 41, Side = ContractSide.Neutral });
            db.SaveChanges();
        }
        await UpgradeAsync();
        Assert.True(Type("Miscellaneous").IsActive);
        Assert.True(Type("Joint venture").IsActive);
        Assert.Equal(Old("Logistics"), Type("Freight").Id);
        Assert.NotEqual(Old("Logistics"), Type("Transport & logistics").Id);
        Assert.Equal(ownInsurance, Type("Insurance").Id);
    }

    [Fact]
    public async Task Upgrade_RunsOnce_SoLaterAdministratorChangesStand()
    {
        AddOldTypes();
        Assert.True(await UpgradeAsync());
        using (var db = NewDb())
        {
            db.ContractTypes.Single(t => t.Name == "Other").IsActive = true;
            db.ContractTypes.Remove(db.ContractTypes.Single(t => t.Name == "Intercompany agreement"));
            db.SaveChanges();
        }
        Assert.False(await UpgradeAsync());
        Assert.True(Type("Other").IsActive);
        using var after = NewDb();
        Assert.False(after.ContractTypes.Any(t => t.Name == "Intercompany agreement"));
    }

    [Fact]
    public async Task ANewDatabase_IsOnlyMarkedAsDone()
    {
        Assert.False(await UpgradeAsync(typesExisted: false));
        AddOldTypes();
        Assert.False(await UpgradeAsync());
        Assert.True(Type("Other").IsActive);
    }

    // ---------- inactive types ----------

    private static ContractInput Input(TestWorld world, Guid typeId) => new()
    {
        Title = "Type test", TypeId = typeId, EntityId = world.EntityA, DepartmentId = world.Purchasing, OwnerId = world.Owner,
        SupplierId = world.DefaultSupplier, CounterpartyName = "Release 3 Supplier A/S", ChangeOfControl = false, StartDate = new DateOnly(2026, 1, 1), EndDate = new DateOnly(2027, 12, 31),
        NoticePeriodDays = 90, AutoRenew = false, AnnualValue = 100_000m, Currency = "DKK", ReminderRecipient = ReminderRecipient.Owner
    };

    private static void Deactivate(TestWorld world, Guid typeId)
    {
        using var db = world.NewDb();
        db.ContractTypes.Single(t => t.Id == typeId).IsActive = false;
        db.SaveChanges();
    }

    [Fact]
    public async Task AnInactiveType_CannotBeChosen_ButStaysOnTheDocumentsThatHaveIt()
    {
        using var world = new TestWorld();
        var owner = world.As(world.Owner);
        var id = await owner.Commands.CreateAsync(Input(world, world.TypeSupplier));
        var nda = await owner.Commands.CreateAsync(Input(world, world.TypeNda));
        Deactivate(world, world.TypeSupplier);

        var kept = Input(world, world.TypeSupplier);
        kept.Title = "Renamed";
        await world.As(world.Owner).Commands.UpdateAsync(id, kept);
        using (var db = world.NewDb()) Assert.Equal("Renamed", db.Contracts.Single(c => c.Id == id).Title);

        var create = await Assert.ThrowsAsync<InputValidationException>(() => world.As(world.Owner).Commands.CreateAsync(Input(world, world.TypeSupplier)));
        Assert.Contains("typeId", create.Errors.Keys);
        var change = await Assert.ThrowsAsync<InputValidationException>(() => world.As(world.Owner).Commands.UpdateAsync(nda, Input(world, world.TypeSupplier)));
        Assert.Contains("typeId", change.Errors.Keys);
    }

    [Fact]
    public async Task AnImport_RefusesAnInactiveTypeOnNewRows()
    {
        using var world = new TestWorld();
        Deactivate(world, world.TypeSupplier);
        var admin = world.As(world.Admin);
        var csv = "Title;Counterparty;Type;Entity;Department;Owner;Start;End\nOld type;Imported Supplier;Supplier;Entity A;Purchasing;Owner User;2024-01-01;2027-12-31\n";
        var session = await admin.Imports.UploadAsync(ImportKind.Contracts, "types.csv", Encoding.UTF8.GetBytes(csv));
        var preview = await admin.Imports.PreviewAsync(session.Id, new ImportRunInput
        {
            Mapping = new Dictionary<string, string?>
            {
                ["title"] = "Title", ["counterparty"] = "Counterparty", ["type"] = "Type", ["entity"] = "Entity",
                ["department"] = "Department", ["owner"] = "Owner", ["startDate"] = "Start", ["endDate"] = "End"
            },
            Options = new ImportOptionsDto { Mode = "CreateOnly", CreateMissingCounterparties = true }
        });
        Assert.Contains(preview.Rows.Single().Errors, e => e.Message.Contains("inactive", StringComparison.Ordinal));
    }
}
