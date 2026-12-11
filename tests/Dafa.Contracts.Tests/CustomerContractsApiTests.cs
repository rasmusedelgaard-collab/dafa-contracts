using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Dafa.Contracts.Core.Domain;
using Dafa.Contracts.Infrastructure.Data;
using Dafa.Contracts.Infrastructure.Seed;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Dafa.Contracts.Tests;

/// <summary>December 2026, customer contracts over HTTP on the demo seed.</summary>
[Collection(ApiCollection.Name)]
public class CustomerContractsApiTests : IClassFixture<ApiFactory>
{
    private readonly ApiFactory _factory;

    public CustomerContractsApiTests(ApiFactory factory)
    {
        _factory = factory;
    }

    private static StringContent Json(object body) =>
        new(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");

    [Fact]
    public async Task DemoSeed_HasSellSideTypes_NeutralTypes_AndSellSideApprovalRules()
    {
        var admin = await _factory.LoginAsync("mette");
        var lookups = await admin.GetFromJsonAsync<JsonElement>("/api/lookups");
        var types = lookups.GetProperty("contractTypes").EnumerateArray()
            .ToDictionary(t => t.GetProperty("name").GetString()!, t => t.GetProperty("side").GetString());
        foreach (var name in SeedNames.SellSideTypes) Assert.Equal("Sell", types[name]);
        Assert.Equal("Neutral", types[SeedNames.TypeNda]);
        Assert.Equal("Buy", types[SeedNames.TypeDirect]);

        var rules = await admin.GetFromJsonAsync<JsonElement>("/api/admin/approval-rules");
        Assert.Equal(2, rules.EnumerateArray().Count(r => r.GetProperty("side").GetString() == "Sell"));
    }

    [Fact]
    public async Task CrmDeepLink_Endpoint_ResolvesCustomersOnly()
    {
        var anonymous = _factory.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/counterparties/by-erp-customer-no/10040")).StatusCode);
        var newcomer = await _factory.LoginAsync("nina");
        var found = await newcomer.GetFromJsonAsync<JsonElement>("/api/counterparties/by-erp-customer-no/10040");
        Assert.Equal(SeedIds.Supplier("cust:10040"), found.GetProperty("id").GetGuid());
        Assert.Equal(new[] { "id", "name" }, found.EnumerateObject().Select(p => p.Name).OrderBy(n => n).ToArray());
        // A vendor number is not a customer number.
        Assert.Equal(HttpStatusCode.NotFound, (await newcomer.GetAsync("/api/counterparties/by-erp-customer-no/S-10010")).StatusCode);
        // The supplier that is also a customer resolves by its customer number.
        var both = await newcomer.GetFromJsonAsync<JsonElement>("/api/counterparties/by-erp-customer-no/40310");
        Assert.Equal(SeedIds.Supplier("S-10080"), both.GetProperty("id").GetGuid());
    }

    [Fact]
    public async Task Register_SideFilter_AndHeadOfSalesSeesTheSalesContracts()
    {
        var sales = await _factory.LoginAsync("anders");
        var list = await sales.GetFromJsonAsync<JsonElement>("/api/contracts?pageSize=200&side=Sell");
        var items = list.GetProperty("items").EnumerateArray().ToList();
        Assert.True(items.Count >= 5);
        Assert.All(items, i => Assert.Equal("Sell", i.GetProperty("side").GetString()));
        Assert.Equal(HttpStatusCode.BadRequest, (await sales.GetAsync("/api/contracts?side=Up")).StatusCode);

        // Purchasing does not see the customer contracts of Sales.
        var purchasing = await _factory.LoginAsync("jonas");
        var none = await purchasing.GetFromJsonAsync<JsonElement>("/api/contracts?pageSize=200&side=Sell");
        Assert.Equal(0, none.GetProperty("items").GetArrayLength());

        var overview = await (await _factory.LoginAsync("mette")).GetFromJsonAsync<JsonElement>("/api/overview/analytics");
        Assert.True(overview.GetProperty("kpis").GetProperty("revenueAnnualDkk").GetDecimal() > 0);
        Assert.True(overview.GetProperty("kpis").GetProperty("spendAnnualDkk").GetDecimal() > 0);
        Assert.NotEmpty(overview.GetProperty("topCustomers").EnumerateArray());
    }

    [Fact]
    public async Task DataRoom_PutsBuySellAndOtherInTheirOwnFolders()
    {
        var admin = await _factory.LoginAsync("mette");
        var created = await admin.PostAsync("/api/data-room/exports", Json(new { name = "Sides", filter = new { includeEnded = true }, documents = "MainOnly", versions = "Latest" }));
        var export = await created.Content.ReadFromJsonAsync<JsonElement>();
        var zipBytes = await admin.GetByteArrayAsync("/api/data-room/exports/" + export.GetProperty("id").GetGuid() + "/content");
        using var zip = new ZipArchive(new MemoryStream(zipBytes), ZipArchiveMode.Read);
        var documents = zip.Entries.Where(e => e.FullName.StartsWith("documents/", StringComparison.Ordinal)).Select(e => e.FullName).ToList();
        Assert.Contains(documents, p => p.StartsWith("documents/Customer/", StringComparison.Ordinal));
        Assert.Contains(documents, p => p.StartsWith("documents/Supplier/", StringComparison.Ordinal));
        Assert.All(documents, p => Assert.Matches("^documents/(Supplier|Customer|Other)/", p));
        using var index = new StreamReader(zip.GetEntry("index.csv")!.Open());
        Assert.Contains("Contract category", (await index.ReadLineAsync())!);
    }

    [Fact]
    public async Task Migration_MovesACustomersErpIdToTheCustomerNumber_Once()
    {
        using var connection = new SqliteConnection("Data Source=:memory:");
        connection.Open();
        var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options;
        using var db = new AppDbContext(options);
        db.Database.EnsureCreated();
        db.Suppliers.Add(new Supplier { Id = Guid.NewGuid(), Name = "Old Customer", Kind = CounterpartyKind.Customer, ExternalId = "C-1", IsActive = true });
        db.Suppliers.Add(new Supplier { Id = Guid.NewGuid(), Name = "Supplier", Kind = CounterpartyKind.Supplier, ExternalId = "S-1", IsActive = true });
        db.SaveChanges();

        Assert.Equal(1, await DatabaseInitializer.MoveCustomerErpIdsAsync(db));
        Assert.Equal(0, await DatabaseInitializer.MoveCustomerErpIdsAsync(db));
        var customer = db.Suppliers.AsNoTracking().Single(s => s.Name == "Old Customer");
        Assert.Equal("C-1", customer.ErpCustomerNo);
        Assert.Null(customer.ExternalId);
        Assert.Equal("S-1", db.Suppliers.AsNoTracking().Single(s => s.Name == "Supplier").ExternalId);
    }

    [Fact]
    public async Task Search_FiltersByContractCategory()
    {
        var admin = await _factory.LoginAsync("mette");
        var all = await admin.GetFromJsonAsync<JsonElement>("/api/search/full?q=Bauprofi&group=contracts");
        Assert.True(all.GetProperty("contracts").GetProperty("total").GetInt32() > 0);
        var customers = await admin.GetFromJsonAsync<JsonElement>("/api/search/full?q=Bauprofi&group=contracts&side=Customer");
        Assert.Equal(all.GetProperty("contracts").GetProperty("total").GetInt32(), customers.GetProperty("contracts").GetProperty("total").GetInt32());
        var suppliers = await admin.GetFromJsonAsync<JsonElement>("/api/search/full?q=Bauprofi&group=contracts&side=Buy");
        Assert.Equal(0, suppliers.GetProperty("contracts").GetProperty("total").GetInt32());
        var bad = await admin.GetAsync("/api/search/full?q=Bauprofi&side=up");
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
    }

    [Fact]
    public async Task Startup_RenamesTheSeededSellSideRules_UnlessAnAdministratorRenamedThem()
    {
        using var connection = new SqliteConnection("Data Source=:memory:");
        connection.Open();
        var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options;
        using var db = new AppDbContext(options);
        db.Database.EnsureCreated();
        db.ApprovalRules.Add(new ApprovalRule { Id = SeedIds.For("rule:Sell side under DKK 5m"), Name = "Sell side under DKK 5m", Side = ContractSide.Sell, StagesJson = "[]" });
        db.ApprovalRules.Add(new ApprovalRule { Id = SeedIds.For("rule:Sell side DKK 5m and over"), Name = "Big customer deals", Side = ContractSide.Sell, StagesJson = "[]" });
        db.SaveChanges();

        Assert.Equal(1, await DatabaseInitializer.RenameSellSideRulesAsync(db));
        Assert.Equal(0, await DatabaseInitializer.RenameSellSideRulesAsync(db));
        var names = db.ApprovalRules.AsNoTracking().Select(r => r.Name).OrderBy(n => n).ToList();
        Assert.Equal(new[] { "Big customer deals", "Customers under DKK 5m" }, names);
    }
}
