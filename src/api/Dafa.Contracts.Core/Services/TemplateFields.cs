using System.Globalization;
using Dafa.Contracts.Core.Abstractions;
using Dafa.Contracts.Core.Common;
using Dafa.Contracts.Core.Domain;
using Dafa.Contracts.Core.Dtos;
using Microsoft.EntityFrameworkCore;

namespace Dafa.Contracts.Core.Services;

/// <summary>What the document generator knows when it fills a template (rows resolved from the ids in the form).</summary>
public sealed class TemplateFieldContext
{
    /// <summary>The values the form sent, by dotted key or by an older flat name.</summary>
    public Dictionary<string, string> Form { get; } = new(StringComparer.OrdinalIgnoreCase);
    public LegalEntity? Entity { get; set; }
    public Department? Department { get; set; }
    public ContractType? Type { get; set; }
    public Supplier? Counterparty { get; set; }
    public AppUser? Owner { get; set; }
    public AppUser? Delegate { get; set; }
    public AppUser? Responsible { get; set; }
    public string AppName { get; set; } = "DAFADocs";
    public string UserName { get; set; } = "";
    public DateOnly Today { get; set; }
    public IReadOnlyDictionary<string, decimal> RatesToDkk { get; set; } = new Dictionary<string, decimal>();

    public string? FormValue(string key) => Form.TryGetValue(key, out var value) && !string.IsNullOrWhiteSpace(value) ? value : null;
}

/// <summary>One placeholder the document generator can fill.</summary>
public sealed class TemplateFieldDefinition
{
    public TemplateFieldDefinition(
        string key, string label, string group, string type, string example, string description,
        string[]? aliases = null, Func<TemplateFieldContext, string?>? derive = null, string source = "Standard")
    {
        Key = key;
        Label = label;
        Group = group;
        Type = type;
        Example = example;
        Description = description;
        Aliases = aliases ?? Array.Empty<string>();
        Derive = derive;
        Source = source;
    }

    /// <summary>The dotted key, e.g. contract.title: what goes between {{ and }} in the Word template.</summary>
    public string Key { get; }
    public string Label { get; }
    public string Group { get; }
    public string Type { get; }
    public string Example { get; }
    public string Description { get; }
    /// <summary>Older flat names that are still filled, e.g. title.</summary>
    public string[] Aliases { get; }
    /// <summary>The value when the form did not send one (from the rows the form's ids point at, or calculated).</summary>
    public Func<TemplateFieldContext, string?>? Derive { get; }
    public string Source { get; }
    public string Placeholder => "{{" + Key + "}}";
}

/// <summary>
/// Release 5: THE table of template placeholders (CONTRACT_V5 section 7). One table for three
/// things, so they cannot drift apart: the template engine resolves every name it finds in a Word
/// template through it (dotted keys and the older flat aliases), the document generator
/// (intake/from-template) builds the values from it, and GET template-fields lists it.
/// </summary>
public static class TemplateFieldRegistry
{
    public const string CustomPrefix = "custom.";
    public const string CustomAliasPrefix = "cf.";

    public static readonly (string Key, string Label, string Description)[] Groups =
    {
        ("Contract", "Contract", "The contract's own terms."),
        ("Dates", "Dates", "Dates of the contract, written as in the form."),
        ("Values", "Values", "Amounts and currency."),
        ("People", "People", "The people and the department on the contract."),
        ("Entity", "Legal entity", "The DAFA company that enters into the contract."),
        ("Counterparty", "Counterparty", "The other party, from the counterparty register."),
        ("Custom", "Custom fields", "The custom fields an administrator has defined."),
        ("Signature", "Signature", "Signature lines for both parties."),
        ("System", "System", "Values the app knows by itself.")
    };

    private static string? Text(decimal value) => value.ToString("#,##0.##", CultureInfo.InvariantCulture);

    private static decimal? Amount(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }
        var plain = text.Replace(" ", "").Replace(" ", "");
        return decimal.TryParse(plain, NumberStyles.Number, CultureInfo.InvariantCulture, out var value) ? value : null;
    }

    private static string? Dkk(TemplateFieldContext context, string amountKey)
    {
        var amount = Amount(context.FormValue(amountKey));
        var currency = context.FormValue("contract.currency");
        if (amount is null || string.IsNullOrWhiteSpace(currency))
        {
            return null;
        }
        if (string.Equals(currency, "DKK", StringComparison.OrdinalIgnoreCase))
        {
            return Text(amount.Value);
        }
        return context.RatesToDkk.TryGetValue(currency.Trim(), out var rate) ? Text(Math.Round(amount.Value * rate, 0)) : null;
    }

    private static string? Deadline(TemplateFieldContext context)
    {
        var end = context.FormValue("contract.endDate");
        var days = context.FormValue("contract.noticePeriodDays");
        if (end is null || days is null
            || !DateOnly.TryParseExact(end, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var endDate)
            || !int.TryParse(days, NumberStyles.Integer, CultureInfo.InvariantCulture, out var notice) || notice < 0 || notice > 36500)
        {
            return null;
        }
        return endDate.AddDays(-notice).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    }

    private static TemplateFieldDefinition F(
        string key, string label, string group, string type, string example, string description,
        string[]? aliases = null, Func<TemplateFieldContext, string?>? derive = null, string source = "Standard") =>
        new(key, label, group, type, example, description, aliases, derive, source);

    private static string[] A(params string[] aliases) => aliases;

    /// <summary>The standard and signature fields, in display order. Custom fields are added per installation.</summary>
    public static readonly IReadOnlyList<TemplateFieldDefinition> Standard = new List<TemplateFieldDefinition>
    {
        // Contract
        F("contract.title", "Title", "Contract", "Text", "Supply agreement, EPDM rubber compounds", "The contract's title.", A("title")),
        F("contract.no", "Contract no", "Contract", "Text", "C-2026-0042", "The contract number. It is assigned when the draft is saved, so it is blank in a document made before that.", A("contractNo")),
        F("contract.type", "Contract type", "Contract", "Text", "Purchase & supply agreement", "The contract type.", A("type", "typeName"), c => c.Type?.Name),
        F("contract.status", "Status", "Contract", "Text", "Draft", "The contract's status when the document is made.", A("status"), _ => "Draft"),
        F("contract.summary", "Summary", "Contract", "LongText", "Supply of EPDM compounds for the sealing plants.", "The short summary of the contract.", A("summary")),
        F("contract.governingLaw", "Governing law", "Contract", "Text", "Danish law", "The governing law.", A("governingLaw")),
        F("contract.paymentTerms", "Payment terms", "Contract", "Text", "Net 45 days", "The payment terms.", A("paymentTerms")),
        F("contract.priceAdjustment", "Price adjustment", "Contract", "Text", "Annual indexation, net price index", "How prices are adjusted.", A("priceAdjustment")),
        F("contract.liabilityCap", "Liability cap", "Contract", "Text", "100% of the annual value", "The limitation of liability.", A("liabilityCap")),
        F("contract.exclusivity", "Exclusivity", "Contract", "Text", "None", "Exclusivity terms.", A("exclusivity")),
        F("contract.changeOfControl", "Change of control", "Contract", "YesNo", "No", "Whether the contract has a change-of-control clause (Yes or No).", A("changeOfControl")),
        F("contract.autoRenew", "Auto-renew", "Contract", "YesNo", "Yes", "Whether the contract renews automatically (Yes or No).", A("autoRenew")),
        F("contract.renewalMonths", "Renewal period (months)", "Contract", "Number", "12", "The length of each renewal in months.", A("renewalMonths")),
        F("contract.noticePeriodDays", "Notice period (days)", "Contract", "Number", "90", "The notice period in days.", A("noticePeriodDays")),
        F("contract.tags", "Tags", "Contract", "Text", "Strategic, Framework", "The contract's tags, separated by commas.", A("tags")),
        F("contract.url", "Link to the contract", "Contract", "Text", "https://contracts.example/contracts/...", "The address of the contract in the app. It exists once the draft is saved, so it is blank in a document made before that.", A("url")),
        // Dates
        F("contract.startDate", "Start date", "Dates", "Date", "01-01-2027", "The start date, written as in the form.", A("startDate")),
        F("contract.endDate", "End date", "Dates", "Date", "31-12-2029", "The end date, or \"further notice\" for an open-ended contract.", A("endDate")),
        F("contract.noticeDeadline", "Notice deadline", "Dates", "Date", "2029-10-02", "The end date minus the notice period (filled when the form sends the end date as yyyy-MM-dd).", A("noticeDeadline"), Deadline),
        F("contract.signedDate", "Signed date", "Dates", "Date", "15-12-2026", "The date the contract was signed, when known.", A("signedDate")),
        F("contract.priceAdjustmentDate", "Price adjustment date", "Dates", "Date", "01-01-2028", "The date of the next price adjustment.", A("priceAdjustmentDate")),
        F("today", "Today's date", "Dates", "Date", "2026-12-02", "The date the document is made (yyyy-MM-dd).", A("date"), c => c.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)),
        // Values
        F("contract.annualValue", "Annual value", "Values", "Money", "1,250,000", "The annual value in the contract's currency.", A("annualValue")),
        F("contract.totalValue", "Total value", "Values", "Money", "3,750,000", "The total value in the contract's currency.", A("totalValue")),
        F("contract.currency", "Currency", "Values", "Text", "DKK", "The contract's currency code.", A("currency")),
        F("contract.annualValueDkk", "Annual value in DKK", "Values", "Money", "1,250,000", "The annual value converted to DKK with the rates in Settings.", A("annualValueDkk"), c => Dkk(c, "contract.annualValue")),
        F("contract.totalValueDkk", "Total value in DKK", "Values", "Money", "3,750,000", "The total value converted to DKK with the rates in Settings.", A("totalValueDkk"), c => Dkk(c, "contract.totalValue")),
        // People
        F("owner.name", "Owner", "People", "Person", "Mette Holm", "The contract owner's name.", A("owner", "ownerName"), c => c.Owner?.Name),
        F("owner.email", "Owner's e-mail", "People", "Text", "mette.holm@dafa.example", "The contract owner's e-mail address.", A("ownerEmail"), c => c.Owner?.Email),
        F("owner.title", "Owner's job title", "People", "Text", "Head of Purchasing", "The contract owner's job title.", A("ownerTitle"), c => c.Owner?.JobTitle),
        F("delegate.name", "Delegate", "People", "Person", "Jonas Berg", "The delegate's name.", A("delegate", "delegateName"), c => c.Delegate?.Name),
        F("delegate.email", "Delegate's e-mail", "People", "Text", "jonas.berg@dafa.example", "The delegate's e-mail address.", A("delegateEmail"), c => c.Delegate?.Email),
        F("responsible.name", "Responsible", "People", "Person", "Emma Lind", "The responsible person's name.", A("responsible", "responsibleName"), c => c.Responsible?.Name),
        F("responsible.email", "Responsible's e-mail", "People", "Text", "emma.lind@dafa.example", "The responsible person's e-mail address.", A("responsibleEmail"), c => c.Responsible?.Email),
        F("department.name", "Department", "People", "Text", "Purchasing", "The department that owns the contract.", A("department", "departmentName"), c => c.Department?.Name),
        // Entity
        F("entity.name", "Legal entity", "Entity", "Text", "DAFA A/S", "The DAFA company that enters into the contract.", A("entity", "entityName"), c => c.Entity?.Name),
        F("entity.country", "Legal entity's country", "Entity", "Text", "Denmark", "The country of the legal entity.", A("entityCountry"), c => c.Entity?.Country),
        // Counterparty
        F("counterparty.name", "Counterparty", "Counterparty", "Text", "Nordic Polymer Compounds AB", "The counterparty's name.", A("counterparty", "counterpartyName", "supplier", "supplierName"), c => c.Counterparty?.Name),
        F("counterparty.vatNo", "Counterparty's VAT no", "Counterparty", "Text", "SE556677889901", "The counterparty's VAT or company registration number.", A("counterpartyVatNo"), c => c.Counterparty?.VatNo),
        F("counterparty.country", "Counterparty's country", "Counterparty", "Text", "Sweden", "The counterparty's country.", A("counterpartyCountry"), c => c.Counterparty?.Country),
        F("counterparty.city", "Counterparty's city", "Counterparty", "Text", "Gothenburg", "The counterparty's city.", A("counterpartyCity"), c => c.Counterparty?.City),
        F("counterparty.email", "Counterparty's e-mail", "Counterparty", "Text", "contracts@nordicpolymer.example", "The counterparty's e-mail address.", A("counterpartyEmail"), c => c.Counterparty?.Email),
        F("counterparty.phone", "Counterparty's phone", "Counterparty", "Text", "+46 31 123 45 67", "The counterparty's phone number.", A("counterpartyPhone"), c => c.Counterparty?.Phone),
        // Signature
        F("signature.dafa.name", "DAFA signatory's name", "Signature", "Signature", "Lars Winther", "The name of the person who signs for DAFA. Left as a line to fill in when not given.", null, null, "Signature"),
        F("signature.dafa.title", "DAFA signatory's title", "Signature", "Signature", "Group CFO", "The title of the person who signs for DAFA.", null, null, "Signature"),
        F("signature.dafa.date", "DAFA signature date", "Signature", "Signature", "________", "The date DAFA signs. Left as a line to fill in.", null, null, "Signature"),
        F("signature.counterparty.name", "Counterparty signatory's name", "Signature", "Signature", "Anna Lindqvist", "The name of the person who signs for the counterparty.", null, null, "Signature"),
        F("signature.counterparty.title", "Counterparty signatory's title", "Signature", "Signature", "Sales Director", "The title of the person who signs for the counterparty.", null, null, "Signature"),
        F("signature.counterparty.date", "Counterparty signature date", "Signature", "Signature", "________", "The date the counterparty signs. Left as a line to fill in.", null, null, "Signature"),
        F("signature.block", "Signature lines", "Signature", "Signature", "For DAFA A/S: ____________________    For Nordic Polymer Compounds AB: ____________________",
            "One line per party to sign on. With e-signature the provider places the signatures on the document.", A("signatureBlock"),
            c => "For " + (c.Entity?.Name ?? c.FormValue("entity.name") ?? "DAFA") + ": ____________________    For "
                + (c.Counterparty?.Name ?? c.FormValue("counterparty.name") ?? "the counterparty") + ": ____________________", "Signature"),
        // System
        F("app.name", "App name", "System", "Text", "DAFADocs", "The name of this app (General settings).", A("appName"), c => c.AppName),
        F("user.name", "Generated by", "System", "Person", "Mette Holm", "The person who makes the document.", A("userName"), c => c.UserName)
    };

    private static readonly Dictionary<string, TemplateFieldDefinition> ByName = BuildIndex();

    private static Dictionary<string, TemplateFieldDefinition> BuildIndex()
    {
        var index = new Dictionary<string, TemplateFieldDefinition>(StringComparer.OrdinalIgnoreCase);
        foreach (var field in Standard)
        {
            index[field.Key] = field;
            foreach (var alias in field.Aliases)
            {
                index[alias] = field;
            }
        }
        return index;
    }

    /// <summary>The standard field behind a placeholder name (a dotted key or an older alias), or null.</summary>
    public static TemplateFieldDefinition? Find(string? name) =>
        name is not null && ByName.TryGetValue(name.Trim(), out var field) ? field : null;

    /// <summary>
    /// The dotted key of a placeholder name: "title" -> "contract.title", "cf.costCentre" ->
    /// "custom.costCentre". Names the table does not know are returned as they are.
    /// </summary>
    public static string CanonicalKey(string name)
    {
        var trimmed = (name ?? "").Trim();
        var field = Find(trimmed);
        if (field is not null)
        {
            return field.Key;
        }
        if (trimmed.StartsWith(CustomAliasPrefix, StringComparison.OrdinalIgnoreCase) && trimmed.Length > CustomAliasPrefix.Length)
        {
            return CustomPrefix + trimmed.Substring(CustomAliasPrefix.Length);
        }
        return trimmed;
    }

    /// <summary>Every name a value can be asked for by: the dotted key and its aliases.</summary>
    public static IEnumerable<string> NamesOf(string canonicalKey)
    {
        var field = Find(canonicalKey);
        if (field is not null)
        {
            yield return field.Key;
            foreach (var alias in field.Aliases)
            {
                yield return alias;
            }
            yield break;
        }
        yield return canonicalKey;
        if (canonicalKey.StartsWith(CustomPrefix, StringComparison.OrdinalIgnoreCase) && canonicalKey.Length > CustomPrefix.Length)
        {
            yield return CustomAliasPrefix + canonicalKey.Substring(CustomPrefix.Length);
        }
    }

    /// <summary>
    /// What the template engine fills from: the given values under EVERY name of their field, so
    /// {{contract.title}} and {{title}} get the same text whichever of them the caller supplied.
    /// A non-empty value wins over an empty one for the same field.
    /// </summary>
    public static Dictionary<string, string> Expand(IEnumerable<KeyValuePair<string, string>> values)
    {
        var canonical = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in values)
        {
            var key = CanonicalKey(pair.Key);
            var value = pair.Value ?? "";
            if (!canonical.TryGetValue(key, out var existing) || (existing.Length == 0 && value.Length > 0))
            {
                canonical[key] = value;
            }
        }
        var expanded = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in canonical)
        {
            foreach (var name in NamesOf(pair.Key))
            {
                expanded[name] = pair.Value;
            }
        }
        return expanded;
    }

    /// <summary>
    /// The values of every standard field for a document: what the form sent (by any of the
    /// field's names), otherwise what the field derives from the context. Form values the table
    /// does not know (custom fields, a template's own placeholders) are passed through.
    /// </summary>
    public static Dictionary<string, string> BuildValues(TemplateFieldContext context)
    {
        // The form's values under their dotted keys first, so Derive functions can read them.
        var canonicalForm = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in context.Form)
        {
            var key = CanonicalKey(pair.Key);
            if (!canonicalForm.TryGetValue(key, out var existing) || (existing.Length == 0 && (pair.Value ?? "").Length > 0))
            {
                canonicalForm[key] = pair.Value ?? "";
            }
        }
        foreach (var pair in canonicalForm)
        {
            context.Form[pair.Key] = pair.Value;
        }
        var values = new Dictionary<string, string>(canonicalForm, StringComparer.OrdinalIgnoreCase);
        foreach (var field in Standard)
        {
            if (values.TryGetValue(field.Key, out var given) && !string.IsNullOrWhiteSpace(given))
            {
                continue;
            }
            var derived = field.Derive?.Invoke(context);
            if (!string.IsNullOrWhiteSpace(derived))
            {
                values[field.Key] = derived!;
                context.Form[field.Key] = derived!;
            }
        }
        return values;
    }
}

/// <summary>GET template-fields and the values for intake/from-template, both from TemplateFieldRegistry.</summary>
public class TemplateFieldService
{
    private readonly IAppDbContext _db;
    private readonly ICurrentUser _currentUser;
    private readonly IClock _clock;

    public TemplateFieldService(IAppDbContext db, ICurrentUser currentUser, IClock clock)
    {
        _db = db;
        _currentUser = currentUser;
        _clock = clock;
    }

    private static string TypeOf(CustomFieldType type) => type switch
    {
        CustomFieldType.Number => "Number",
        CustomFieldType.Money => "Money",
        CustomFieldType.Date => "Date",
        CustomFieldType.YesNo => "YesNo",
        CustomFieldType.Choice => "Choice",
        CustomFieldType.MultiChoice => "MultiChoice",
        CustomFieldType.Person => "Person",
        _ => "Text"
    };

    private static string ExampleOf(CustomFieldDefinition definition)
    {
        var options = JsonDefaults.ReadList<string>(definition.OptionsJson);
        switch (definition.FieldType)
        {
            case CustomFieldType.Number: return "42";
            case CustomFieldType.Money: return "125,000 DKK";
            case CustomFieldType.Date: return "2027-01-01";
            case CustomFieldType.YesNo: return "Yes";
            case CustomFieldType.Choice: return options.Count > 0 ? options[0] : "Option";
            case CustomFieldType.MultiChoice: return options.Count > 0 ? string.Join(", ", options.Take(2)) : "Option A, Option B";
            case CustomFieldType.Person: return "Mette Holm";
            default: return definition.Label;
        }
    }

    /// <summary>The definition of a custom field's placeholder: custom.&lt;key&gt;, with cf.&lt;key&gt; as alias.</summary>
    public static TemplateFieldDefinition CustomDefinition(CustomFieldDefinition definition) =>
        new(TemplateFieldRegistry.CustomPrefix + definition.Key,
            definition.Label,
            "Custom",
            TypeOf(definition.FieldType),
            ExampleOf(definition),
            string.IsNullOrWhiteSpace(definition.HelpText) ? "Custom field \"" + definition.Label + "\"." : definition.HelpText!,
            new[] { TemplateFieldRegistry.CustomAliasPrefix + definition.Key },
            null,
            "Custom");

    /// <summary>
    /// Fields a new draft leaves as a blank line: they are not known when it is made (number, link,
    /// signing date) or the form does not ask for them (tags, the signatories).
    /// </summary>
    private static bool IsBlankInNewDraft(TemplateFieldDefinition field) =>
        field.Key is "contract.no" or "contract.url" or "contract.signedDate" or "contract.tags"
        || (field.Group == "Signature" && field.Key != "signature.block");

    /// <summary>The example value of every field a new draft fills, including the active custom fields (template preview).</summary>
    public static async Task<Dictionary<string, string>> ExampleValuesAsync(IAppDbContext db, CancellationToken cancellationToken = default)
    {
        var custom = await db.CustomFieldDefinitions.AsNoTracking().Where(d => d.IsActive).ToListAsync(cancellationToken);
        return TemplateFieldRegistry.Standard.Where(f => !IsBlankInNewDraft(f))
            .Concat(custom.Select(CustomDefinition))
            .GroupBy(f => f.Key, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First().Example, StringComparer.OrdinalIgnoreCase);
    }

    private static TemplateFieldDto ToDto(TemplateFieldDefinition field) => new()
    {
        Key = field.Key,
        Placeholder = field.Placeholder,
        Aliases = field.Aliases.ToList(),
        Label = field.Label,
        Group = field.Group,
        Type = field.Type,
        Example = field.Example,
        Description = field.Description,
        Source = field.Source
    };

    /// <summary>Every placeholder the generator can fill: the registry's fields plus one per ACTIVE custom field.</summary>
    public async Task<TemplateFieldCatalogDto> GetCatalogAsync(CancellationToken cancellationToken = default)
    {
        await _currentUser.GetProfileAsync(cancellationToken);
        var catalog = new TemplateFieldCatalogDto { GeneratedAt = _clock.UtcNow };
        foreach (var group in TemplateFieldRegistry.Groups)
        {
            catalog.Groups.Add(new TemplateFieldGroupDto { Key = group.Key, Label = group.Label, Description = group.Description });
        }
        var fields = TemplateFieldRegistry.Standard.Select(ToDto).ToList();
        var typeNames = (await _db.ContractTypes.AsNoTracking().Select(t => new { t.Id, t.Name }).ToListAsync(cancellationToken)).ToDictionary(t => t.Id, t => t.Name);
        var custom = await _db.CustomFieldDefinitions.AsNoTracking().Where(d => d.IsActive).ToListAsync(cancellationToken);
        foreach (var definition in custom.OrderBy(d => d.SortOrder).ThenBy(d => d.Label, StringComparer.OrdinalIgnoreCase))
        {
            var dto = ToDto(CustomDefinition(definition));
            dto.CustomFieldId = definition.Id;
            dto.ContractTypeIds = JsonDefaults.ReadList<Guid>(definition.ContractTypeIdsJson).Where(typeNames.ContainsKey).ToList();
            dto.ContractTypeNames = dto.ContractTypeIds.Select(id => typeNames[id]).ToList();
            fields.Add(dto);
        }
        var order = TemplateFieldRegistry.Groups.Select(g => g.Key).ToList();
        catalog.Fields = fields
            .OrderBy(f => order.IndexOf(f.Group))
            .ThenBy(f => f.Label, StringComparer.OrdinalIgnoreCase)
            .ToList();
        return catalog;
    }

    private static Guid? IdOf(Dictionary<string, string> form, params string[] names)
    {
        foreach (var name in names)
        {
            if (form.TryGetValue(name, out var text) && Guid.TryParse(text, out var id))
            {
                return id;
            }
        }
        return null;
    }

    /// <summary>
    /// The values for a document made from a template: the form's values, completed from the rows
    /// the form's ids point at (entityId, departmentId, typeId, supplierId or counterpartyId,
    /// ownerId, delegateId, responsibleId: all optional) and the calculated fields.
    /// Every signed-in user may look up people and counterparties, so nothing here widens access.
    /// </summary>
    public async Task<Dictionary<string, string>> BuildValuesAsync(IReadOnlyDictionary<string, string> form, CancellationToken cancellationToken = default)
    {
        var settings = await AppSettingsStore.LoadAsync(_db, cancellationToken);
        var context = new TemplateFieldContext
        {
            AppName = settings.AppName,
            UserName = _currentUser.UserName ?? "",
            Today = _clock.Today,
            RatesToDkk = await CurrencyTable.LoadRatesAsync(_db, cancellationToken)
        };
        foreach (var pair in form)
        {
            context.Form[pair.Key] = pair.Value ?? "";
        }
        var entityId = IdOf(context.Form, "entityId");
        if (entityId is not null)
        {
            var id = entityId.Value;
            context.Entity = await _db.LegalEntities.AsNoTracking().FirstOrDefaultAsync(e => e.Id == id, cancellationToken);
        }
        var departmentId = IdOf(context.Form, "departmentId");
        if (departmentId is not null)
        {
            var id = departmentId.Value;
            context.Department = await _db.Departments.AsNoTracking().FirstOrDefaultAsync(d => d.Id == id, cancellationToken);
        }
        var typeId = IdOf(context.Form, "typeId");
        if (typeId is not null)
        {
            var id = typeId.Value;
            context.Type = await _db.ContractTypes.AsNoTracking().FirstOrDefaultAsync(t => t.Id == id, cancellationToken);
        }
        var supplierId = IdOf(context.Form, "supplierId", "counterpartyId");
        if (supplierId is not null)
        {
            var id = supplierId.Value;
            context.Counterparty = await _db.Suppliers.AsNoTracking().FirstOrDefaultAsync(s => s.Id == id, cancellationToken);
        }
        context.Owner = await UserAsync(IdOf(context.Form, "ownerId"), cancellationToken);
        context.Delegate = await UserAsync(IdOf(context.Form, "delegateId"), cancellationToken);
        context.Responsible = await UserAsync(IdOf(context.Form, "responsibleId"), cancellationToken);
        // The ids themselves are not placeholders.
        foreach (var idKey in new[] { "entityId", "departmentId", "typeId", "supplierId", "counterpartyId", "ownerId", "delegateId", "responsibleId" })
        {
            context.Form.Remove(idKey);
        }
        return TemplateFieldRegistry.BuildValues(context);
    }

    private async Task<AppUser?> UserAsync(Guid? userId, CancellationToken cancellationToken)
    {
        if (userId is null)
        {
            return null;
        }
        var id = userId.Value;
        return await _db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == id, cancellationToken);
    }
}
