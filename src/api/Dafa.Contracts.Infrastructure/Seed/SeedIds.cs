using System.Security.Cryptography;
using System.Text;

namespace Dafa.Contracts.Infrastructure.Seed;

/// <summary>Stable ids for seeded rows, so seeding is repeatable and tests can refer to demo data.</summary>
public static class SeedIds
{
    public static Guid For(string key)
    {
        var hash = MD5.HashData(Encoding.UTF8.GetBytes("dafa-contracts:" + key));
        return new Guid(hash);
    }

    public static Guid Entity(string name) => For("entity:" + name);
    public static Guid Department(string name) => For("department:" + name);
    /// <summary>
    /// The id of a seeded contract type. A type that was renamed in December 2026 keeps the id of its first name,
    /// so an upgraded database and a new one use the same ids. Old names still give their own id.
    /// </summary>
    public static Guid ContractType(string name) =>
        For("type:" + (LegacyContractTypes.RenamedFrom.TryGetValue(name, out var first) ? first : name));
    public static Guid User(string key) => For("user:" + key);
    public static Guid Supplier(string externalId) => For("supplier:" + externalId);
}

/// <summary>The fixed reference data from the build brief, section 4.</summary>
public static class SeedNames
{
    public static readonly string[] Entities =
    {
        "DAFA Group A/S",
        "DAFA A/S",
        "DAFA Building Solutions A/S",
        "DAFA Sverige AB",
        "DAFA Deutschland GmbH",
        "DAFA Sealing Technology (Tianjin) Co., Ltd.",
        "DAFA US Inc.",
        "DAFA Polska sp. z o.o.",
        "DAFA Italia S.r.l."
    };

    public static readonly string[] Departments =
    {
        "Management",
        "Finance",
        "Purchasing",
        "Sales",
        "Production",
        "Supply chain and logistics",
        "Quality",
        "R&D and engineering",
        "Maintenance and facilities",
        "HSE",
        "IT",
        "HR",
        "Marketing"
    };

    /// <summary>The 15 document types agreed on 23 December 2026, in order: supplier, customer, other.</summary>
    public static readonly string[] ContractTypes =
    {
        TypeDirect, TypeServices, TypeIt, TypeLogistics, TypeEquipment,
        TypeCustomerSupply, TypeDistributor, TypeCustomerPrice,
        TypeNda, TypeProperty, TypeLoan, TypeInsurance, TypeIntercompany, TypeCorporate, TypeIp
    };

    /// <summary>The seeded sell-side (customer) contract types, in order.</summary>
    public static readonly string[] SellSideTypes = { TypeCustomerSupply, TypeDistributor, TypeCustomerPrice };

    /// <summary>The seeded types that are neither buy nor sell side (category Other).</summary>
    public static readonly string[] NeutralTypes =
    {
        TypeNda, TypeProperty, TypeLoan, TypeInsurance, TypeIntercompany, TypeCorporate, TypeIp
    };

    public static Dafa.Contracts.Core.Domain.ContractSide SideOf(string typeName) =>
        SellSideTypes.Contains(typeName) ? Dafa.Contracts.Core.Domain.ContractSide.Sell
        : NeutralTypes.Contains(typeName) ? Dafa.Contracts.Core.Domain.ContractSide.Neutral
        : Dafa.Contracts.Core.Domain.ContractSide.Buy;

    public const string TypeDirect = "Purchase & supply agreement";
    public const string TypeServices = "Services & consultancy";
    public const string TypeIt = "IT, software & data processing";
    public const string TypeLogistics = "Transport & logistics";
    public const string TypeEquipment = "Equipment lease & maintenance";
    public const string TypeCustomerSupply = "Sales & supply agreement";
    public const string TypeDistributor = "Distributor & agent agreement";
    public const string TypeCustomerPrice = "Customer bonus & price agreement";
    public const string TypeNda = "NDA";
    public const string TypeProperty = "Property lease";
    public const string TypeLoan = "Loan, bank & guarantee";
    public const string TypeInsurance = "Insurance";
    public const string TypeIntercompany = "Intercompany agreement";
    public const string TypeCorporate = "Corporate & M&A";
    public const string TypeIp = "IP & licence";
}

/// <summary>
/// The 17 contract types seeded before 23 December 2026, and what happened to each: renamed (same meaning),
/// replaced by new types, or kept without a successor.
/// </summary>
public static class LegacyContractTypes
{
    public const string Indirect = "Supplier – indirect and services";
    public const string Lease = "Lease and property";
    public const string Finance = "Finance and insurance";
    public const string Rd = "R&D and partnership";
    public const string Other = "Other";

    public static readonly string[] SellSide =
    {
        "Customer – framework and supply agreement",
        "Customer – sales terms",
        "Customer – price and tender agreement",
        "Customer – rebate and bonus agreement",
        "Distributor and agent agreement",
        "Customer – quality and SLA agreement",
        "Customer – consignment and VMI"
    };

    public static readonly string[] Neutral = { SeedNames.TypeNda, Rd, "Corporate (shareholder, M&A)", Other };

    public static readonly string[] All =
        new[] { "Supplier – direct materials", Indirect, "Logistics", "IT and SaaS", Lease, Finance, SeedNames.TypeNda, Rd, "Corporate (shareholder, M&A)" }
            .Concat(SellSide).Append(Other).ToArray();

    /// <summary>New name -> old name, where the new type covers everything the old one did.</summary>
    public static readonly IReadOnlyDictionary<string, string> RenamedFrom = new Dictionary<string, string>
    {
        [SeedNames.TypeDirect] = "Supplier – direct materials",
        [SeedNames.TypeLogistics] = "Logistics",
        [SeedNames.TypeIt] = "IT and SaaS",
        [SeedNames.TypeCorporate] = "Corporate (shareholder, M&A)",
        [SeedNames.TypeCustomerSupply] = "Customer – framework and supply agreement",
        [SeedNames.TypeDistributor] = "Distributor and agent agreement",
        [SeedNames.TypeCustomerPrice] = "Customer – rebate and bonus agreement"
    };

    /// <summary>New name -> the old type it was split from; its settings are the starting point of the new type.</summary>
    public static readonly IReadOnlyDictionary<string, string> SplitFrom = new Dictionary<string, string>
    {
        [SeedNames.TypeServices] = Indirect,
        [SeedNames.TypeEquipment] = Lease,
        [SeedNames.TypeProperty] = Lease,
        [SeedNames.TypeLoan] = Finance,
        [SeedNames.TypeInsurance] = Finance
    };

    public static Dafa.Contracts.Core.Domain.ContractSide SideOf(string typeName) =>
        SellSide.Contains(typeName) ? Dafa.Contracts.Core.Domain.ContractSide.Sell
        : Neutral.Contains(typeName) ? Dafa.Contracts.Core.Domain.ContractSide.Neutral
        : Dafa.Contracts.Core.Domain.ContractSide.Buy;
}
