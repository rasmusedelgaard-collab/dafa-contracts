using System.Text;
using Dafa.Contracts.Core.Common;
using Dafa.Contracts.Core.Domain;
using Dafa.Contracts.Core.Dtos;
using Dafa.Contracts.Core.Services;

namespace Dafa.Contracts.Tests;

/// <summary>
/// December 2026: customers and customer contracts. Contract types carry a side (buy, sell, neutral),
/// counterparties an ERP customer number in its own series, and the CRM deep link resolves customers only.
/// </summary>
public class CustomerContractsTests
{
    private static Guid AddType(TestWorld world, string name, ContractSide side)
    {
        var id = Guid.NewGuid();
        using var db = world.NewDb();
        db.ContractTypes.Add(new ContractType { Id = id, Name = name, SortOrder = 10, IsActive = true, Side = side });
        db.SaveChanges();
        return id;
    }

    private static Guid AddCounterparty(TestWorld world, string name, CounterpartyKind kind, string? vendorNo, string? customerNo, bool active = true)
    {
        var id = Guid.NewGuid();
        using var db = world.NewDb();
        db.Suppliers.Add(new Supplier { Id = id, Name = name, Kind = kind, ExternalId = vendorNo, ErpCustomerNo = customerNo, IsActive = active });
        db.SaveChanges();
        return id;
    }

    private static byte[] Csv(string text) => Encoding.UTF8.GetBytes(text.Replace("\r\n", "\n"));

    // ---------- counterparties ----------

    [Fact]
    public async Task CustomerAndVendorNumbers_AreSeparateSeries_EachUniqueAmongActiveRecords()
    {
        using var world = new TestWorld();
        var admin = world.As(world.Admin);
        // Overlapping series: vendor 10040 and customer 10040 are two different companies.
        await admin.Counterparties.CreateAsync(new CounterpartyInput { Name = "Vendor Ten A/S", Kind = "Supplier", ExternalId = "10040" });
        var customer = await admin.Counterparties.CreateAsync(new CounterpartyInput { Name = "Customer Ten A/S", Kind = "Customer", ErpCustomerNo = "10040" });
        Assert.Equal("10040", customer.ErpCustomerNo);
        Assert.Null(customer.ExternalId);

        var clash = await Assert.ThrowsAsync<ConflictException>(() =>
            admin.Counterparties.CreateAsync(new CounterpartyInput { Name = "Other Customer A/S", Kind = "Customer", ErpCustomerNo = " 10040 " }));
        Assert.Contains("ERP customer number", clash.Message);
        // An inactive record may keep an old number.
        await admin.Counterparties.CreateAsync(new CounterpartyInput { Name = "Retired Customer A/S", Kind = "Customer", ErpCustomerNo = "10040", IsActive = false });

        // One record can be both, with both numbers.
        var both = await admin.Counterparties.CreateAsync(new CounterpartyInput { Name = "Both Ways Inc.", Kind = "CustomerAndSupplier", ExternalId = "S-9", ErpCustomerNo = "K-9" });
        Assert.Equal("CustomerAndSupplier", both.Kind);

        // Only a customer has a customer number.
        var invalid = await Assert.ThrowsAsync<InputValidationException>(() =>
            admin.Counterparties.CreateAsync(new CounterpartyInput { Name = "Plain Supplier A/S", Kind = "Supplier", ErpCustomerNo = "K-10" }));
        Assert.True(invalid.Errors.ContainsKey("erpCustomerNo"));

        // Listing customers includes the records that are both.
        var customers = await admin.Counterparties.ListAsync(null, true, "Customer", 1, 50);
        Assert.Contains(customers.Items, c => c.Name == "Both Ways Inc.");
        Assert.Contains(customers.Items, c => c.Name == "Customer Ten A/S");
        Assert.DoesNotContain(customers.Items, c => c.Name == "Vendor Ten A/S");
    }

    [Fact]
    public async Task CrmDeepLink_ResolvesTheCustomerNumber_NeverAVendorWithTheSameNumber()
    {
        using var world = new TestWorld();
        var vendor = AddCounterparty(world, "Vendor 500 A/S", CounterpartyKind.Supplier, "500", null);
        var customer = AddCounterparty(world, "Customer 500 A/S", CounterpartyKind.Customer, null, "500");
        AddCounterparty(world, "Retired 600 A/S", CounterpartyKind.Customer, null, "600", active: false);
        var both = AddCounterparty(world, "Both 700 Inc.", CounterpartyKind.CustomerAndSupplier, "S-700", "700");

        var search = world.As(world.Outsider).Search;
        Assert.Equal(customer, (await search.CounterpartyByErpCustomerNoAsync("500")).Id);
        Assert.Equal(vendor, (await search.CounterpartyByExternalIdAsync("500")).Id);
        Assert.Equal(both, (await search.CounterpartyByErpCustomerNoAsync(" 700 ")).Id);
        await Assert.ThrowsAsync<NotFoundException>(() => search.CounterpartyByErpCustomerNoAsync("S-700"));
        await Assert.ThrowsAsync<NotFoundException>(() => search.CounterpartyByErpCustomerNoAsync("600"));
        await Assert.ThrowsAsync<NotFoundException>(() => search.CounterpartyByErpCustomerNoAsync(""));

        // Legacy duplicates are reported, never guessed.
        AddCounterparty(world, "Dup A", CounterpartyKind.Customer, null, "800");
        AddCounterparty(world, "Dup B", CounterpartyKind.Customer, null, "800");
        await Assert.ThrowsAsync<ConflictException>(() => search.CounterpartyByErpCustomerNoAsync("800"));
    }

    [Fact]
    public async Task Merge_CarriesTheCustomerNumberAndRole_ToTheKeptRecord()
    {
        using var world = new TestWorld();
        var supplier = AddCounterparty(world, "Same Company A/S", CounterpartyKind.Supplier, "S-1", null);
        var customer = AddCounterparty(world, "Same Company A/S (customer)", CounterpartyKind.Customer, null, "K-1");
        await world.As(world.Admin).Counterparties.MergeAsync(new MergeInput { TargetId = supplier, SourceIds = new List<Guid> { customer } });
        Assert.Equal(supplier, (await world.As(world.Admin).Search.CounterpartyByErpCustomerNoAsync("K-1")).Id);
        using var db = world.NewDb();
        var kept = db.Suppliers.Single(s => s.Id == supplier);
        Assert.Equal(CounterpartyKind.CustomerAndSupplier, kept.Kind);
        Assert.Equal("S-1", kept.ExternalId);
    }

    [Fact]
    public async Task CounterpartyImport_MatchesAndSetsTheCustomerNumber()
    {
        using var world = new TestWorld();
        var supplier = AddCounterparty(world, "Already A Supplier A/S", CounterpartyKind.Supplier, "S-50", null);
        var admin = world.As(world.Admin);
        var session = await admin.Imports.UploadAsync(ImportKind.Counterparties, "customers.csv",
            Csv("Customer No;Vendor No;Name\nK-1;;New Customer A/S\nK-2;S-50;Already A Supplier A/S\n"));
        var result = await admin.Imports.RunAsync(session.Id, new ImportRunInput
        {
            Mapping = new Dictionary<string, string?> { ["erpCustomerNo"] = "Customer No", ["externalId"] = "Vendor No", ["name"] = "Name" },
            Options = new ImportOptionsDto { Mode = "CreateAndUpdate" }
        });
        Assert.Equal(1, result.Created);
        Assert.Equal(1, result.Updated);
        using var db = world.NewDb();
        var created = db.Suppliers.Single(s => s.Name == "New Customer A/S");
        Assert.Equal(CounterpartyKind.Customer, created.Kind);
        Assert.Equal("K-1", created.ErpCustomerNo);
        var updated = db.Suppliers.Single(s => s.Id == supplier);
        Assert.Equal(CounterpartyKind.CustomerAndSupplier, updated.Kind);
        Assert.Equal("K-2", updated.ErpCustomerNo);
    }

    // ---------- contract types, register, overview ----------

    [Fact]
    public async Task ContractTypes_HaveASide_AdminCanSetIt_AndLookupsShowIt()
    {
        using var world = new TestWorld();
        var admin = world.As(world.Admin);
        var created = await admin.Admin.CreateContractTypeAsync(new NamedItemDto { Name = "Customer framework", Side = "Sell" });
        Assert.Equal("Sell", created.Side);
        var plain = await admin.Admin.CreateContractTypeAsync(new NamedItemDto { Name = "Plain" });
        Assert.Equal("Buy", plain.Side);
        var updated = await admin.Admin.UpdateContractTypeAsync(plain.Id, new NamedItemDto { Name = "Plain", Side = "Neutral" });
        Assert.Equal("Neutral", updated.Side);
        await Assert.ThrowsAsync<InputValidationException>(() => admin.Admin.CreateContractTypeAsync(new NamedItemDto { Name = "Bad", Side = "Sideways" }));
        var lookups = await admin.Queries.LookupsAsync();
        Assert.Equal("Sell", lookups.ContractTypes.Single(t => t.Id == created.Id).Side);
    }

    [Fact]
    public async Task Register_FiltersBySide_AndShowsTheSide()
    {
        using var world = new TestWorld();
        var sell = AddType(world, "Customer framework", ContractSide.Sell);
        var buyContract = world.AddContract();
        var sellContract = world.AddContract(c => c.TypeId = sell);
        var admin = world.As(world.Admin);

        var sellList = await admin.Queries.ListAsync(new ContractFilter { Sides = { "Sell" } });
        Assert.Equal(new[] { sellContract.Id }, sellList.Items.Select(i => i.Id).ToArray());
        Assert.Equal("Sell", sellList.Items[0].Side);
        var buyList = await admin.Queries.ListAsync(new ContractFilter { Sides = { "Buy" } });
        Assert.Equal(new[] { buyContract.Id }, buyList.Items.Select(i => i.Id).ToArray());

        var parsed = ContractFilterParser.FromQuery(new[] { new KeyValuePair<string, string[]>("side", new[] { "sell" }) });
        Assert.Equal(new List<string> { "Sell" }, parsed.Sides);
        var byLabel = ContractFilterParser.FromQuery(new[] { new KeyValuePair<string, string[]>("side", new[] { "Customer", "other" }) });
        Assert.Equal(new List<string> { "Sell", "Neutral" }, byLabel.Sides);
        Assert.Equal("Customer", ContractSides.Label(ContractSide.Sell));
        Assert.Equal("Supplier", ContractSides.Label(ContractSide.Buy));
        Assert.Equal("Other", ContractSides.Label(ContractSide.Neutral));
        Assert.Throws<InputValidationException>(() => ContractFilterParser.FromQuery(new[] { new KeyValuePair<string, string[]>("side", new[] { "up" }) }));
    }

    [Fact]
    public async Task Overview_KeepsSpendAndRevenueApart()
    {
        using var world = new TestWorld();
        var sell = AddType(world, "Customer framework", ContractSide.Sell);
        var neutral = AddType(world, "Corporate", ContractSide.Neutral);
        var supplier = AddCounterparty(world, "Big Supplier A/S", CounterpartyKind.Supplier, "S-1", null);
        var customer = AddCounterparty(world, "Big Customer A/S", CounterpartyKind.Customer, null, "K-1");
        world.AddContract(c => { c.AnnualValue = 1_000_000m; c.SupplierId = supplier; c.CounterpartyName = "Big Supplier A/S"; });
        world.AddContract(c => { c.TypeId = sell; c.AnnualValue = 4_000_000m; c.SupplierId = customer; c.CounterpartyName = "Big Customer A/S"; });
        world.AddContract(c => { c.TypeId = neutral; c.AnnualValue = 500_000m; });

        var result = await world.As(world.Admin).Analytics.GetAsync(new ContractFilter(), null);
        Assert.Equal(1_000_000m, result.Kpis.SpendAnnualDkk);
        Assert.Equal(4_000_000m, result.Kpis.RevenueAnnualDkk);
        Assert.Equal(500_000m, result.Kpis.NeutralAnnualDkk);
        Assert.Equal((1, 1, 1), (result.Kpis.BuyCount, result.Kpis.SellCount, result.Kpis.NeutralCount));
        Assert.Equal("Big Supplier A/S", Assert.Single(result.TopSuppliers).Label);
        Assert.Equal(100m, result.TopSuppliersSharePct);
        Assert.Equal("Big Customer A/S", Assert.Single(result.TopCustomers).Label);
        Assert.Equal(100m, result.TopCustomers[0].SharePct);
        Assert.Equal(3, result.BySide.Count);

        var sellOnly = await world.As(world.Admin).Analytics.GetAsync(new ContractFilter { Sides = { "Sell" } }, null);
        Assert.Equal(1, sellOnly.Kpis.Count);
        Assert.Equal(0m, sellOnly.Kpis.SpendAnnualDkk);
    }

    [Fact]
    public void ExportAndDataRoomIndex_HaveASideColumn()
    {
        Assert.Contains(ContractQueryService.ExportColumns, c => c.Key == "side");
    }

    [Fact]
    public async Task DataRoom_FiltersOnCounterpartyKindTypeAndStatus_AndTheEstimateMatchesTheExport()
    {
        using var world = new TestWorld();
        var supplier = AddCounterparty(world, "Only Supplier", CounterpartyKind.Supplier, "S-1", null);
        var customer = AddCounterparty(world, "Only Customer", CounterpartyKind.Customer, null, "C-1");
        var both = AddCounterparty(world, "Both Ways", CounterpartyKind.CustomerAndSupplier, "S-2", "C-2");
        var otherType = AddType(world, "Sales agreement", ContractSide.Sell);
        world.AddContract(c => { c.Title = "S active"; c.SupplierId = supplier; c.Status = ContractStatus.Active; });
        world.AddContract(c => { c.Title = "C notice"; c.SupplierId = customer; c.Status = ContractStatus.NoticeGiven; });
        world.AddContract(c => { c.Title = "C draft"; c.SupplierId = customer; c.Status = ContractStatus.Draft; });
        world.AddContract(c => { c.Title = "C expired"; c.SupplierId = customer; c.Status = ContractStatus.Expired; });
        var typed = world.AddContract(c => { c.Title = "B active"; c.SupplierId = both; c.TypeId = otherType; c.Status = ContractStatus.Active; });
        world.AddContract(c => { c.Title = "No record"; c.SupplierId = null; c.Status = ContractStatus.Active; });
        await world.As(world.Admin).Documents.UploadAsync(typed.Id, "b.txt", "Main", new MemoryStream(Encoding.UTF8.GetBytes("12345")));
        var room = world.As(world.Admin).DataRoom;
        DataRoomInput Input(object filter) => new() { Name = "DD", Filter = System.Text.Json.JsonSerializer.SerializeToElement(filter) };
        async Task<int> Count(object filter) => (await room.EstimateAsync(Input(filter))).ContractCount;

        var inForce = new[] { "Active", "NoticeGiven" };
        Assert.Equal(6, await Count(new { }));
        Assert.Equal(4, await Count(new { counterpartyKind = "Customer" }));
        Assert.Equal(2, await Count(new { counterpartyKind = new[] { "Supplier" } }));
        Assert.Equal(5, await Count(new { counterpartyKind = new[] { "Supplier", "Customer" } }));
        Assert.Equal(0, await Count(new { counterpartyKind = "Partner" }));
        Assert.Equal(4, await Count(new { status = inForce }));
        Assert.Equal(2, await Count(new { counterpartyKind = "Customer", status = inForce }));

        var narrow = Input(new { counterpartyKind = "Customer", typeId = new[] { otherType }, status = inForce });
        var estimate = await room.EstimateAsync(narrow);
        var export = await room.CreateAsync(narrow);
        Assert.Equal("Ready", export.Status);
        Assert.Equal((1, 1, 5L), (estimate.ContractCount, estimate.DocumentCount, estimate.SizeBytes));
        Assert.Equal((1, 1), (export.ContractCount, export.DocumentCount));

        await Assert.ThrowsAsync<InputValidationException>(() => room.EstimateAsync(Input(new { counterpartyKind = "Nonsense" })));
        await Assert.ThrowsAsync<ForbiddenException>(() => world.As(world.Cfo).DataRoom.EstimateAsync(Input(new { })));
    }

    // ---------- approvals ----------

    [Fact]
    public void ApprovalRule_WithASide_MatchesThatSideOnly_AndIsMoreSpecificThanABand()
    {
        var bands = new ApprovalRule { Id = Guid.NewGuid(), Name = "under 5m", MaxValue = 5_000_000m, IsActive = true, StagesJson = "[]" };
        var sellRule = new ApprovalRule { Id = Guid.NewGuid(), Name = "sell under 5m", MaxValue = 5_000_000m, Side = ContractSide.Sell, IsActive = true, StagesJson = "[]" };
        var rules = new[] { bands, sellRule };
        Assert.Equal("sell under 5m", ApprovalRuleMatcher.Match(rules, null, null, null, 100m, ContractSide.Sell)!.Name);
        Assert.Equal("under 5m", ApprovalRuleMatcher.Match(rules, null, null, null, 100m, ContractSide.Buy)!.Name);
        Assert.Equal("under 5m", ApprovalRuleMatcher.Match(rules, null, null, null, 100m)!.Name);
        Assert.Null(ApprovalRuleMatcher.Match(new[] { sellRule }, null, null, null, 100m, ContractSide.Neutral));
    }

    [Fact]
    public async Task ApprovalRule_SideIsSavedFromSettings_AndUsedByThePreview()
    {
        using var world = new TestWorld();
        var sell = AddType(world, "Customer framework", ContractSide.Sell);
        var admin = world.As(world.Admin);
        var stages = new List<RuleStageDto> { new() { Order = 1, Approvers = new List<RuleApproverDto> { new() { Role = ApproverKind.GroupCFO } } } };
        await admin.Admin.CreateApprovalRuleAsync(new ApprovalRuleDto { Name = "Any", Stages = new List<RuleStageDto> { new() { Order = 1, Approvers = new List<RuleApproverDto> { new() { Role = ApproverKind.Legal } } } } });
        var rule = await admin.Admin.CreateApprovalRuleAsync(new ApprovalRuleDto { Name = "Sell side", Side = "Sell", Stages = stages });
        Assert.Equal("Sell", rule.Side);
        await Assert.ThrowsAsync<InputValidationException>(() => admin.Admin.CreateApprovalRuleAsync(new ApprovalRuleDto { Name = "Bad", Side = "Up", Stages = stages }));

        var sellPreview = await world.As(world.Owner).Approvals.PreviewAsync(world.EntityA, sell, world.Purchasing, 100_000m, "DKK");
        Assert.Equal(rule.Id, sellPreview.RuleId);
        var buyPreview = await world.As(world.Owner).Approvals.PreviewAsync(world.EntityA, world.TypeSupplier, world.Purchasing, 100_000m, "DKK");
        Assert.NotEqual(rule.Id, buyPreview.RuleId);
    }
}
