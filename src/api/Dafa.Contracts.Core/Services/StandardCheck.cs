using System.Globalization;
using System.Text.RegularExpressions;
using Dafa.Contracts.Core.Abstractions;
using Dafa.Contracts.Core.Common;
using Dafa.Contracts.Core.Domain;
using Dafa.Contracts.Core.Dtos;
using Microsoft.EntityFrameworkCore;

namespace Dafa.Contracts.Core.Services;

public enum StandardFieldKind { Number, Text, YesNo, Choice }

public sealed record StandardField(string Key, string Label, StandardFieldKind Kind, string Unit = "");

/// <summary>The document fields a DAFA standard rule can cover; custom fields come on top as "cf." + key.</summary>
public static class StandardFields
{
    public const string CustomPrefix = "cf.";
    public const string PaymentTerms = "paymentTerms";
    public const string NoticePeriod = "noticePeriodDays";
    public const string Renewal = "renewalMonths";
    public const string Length = "contractMonths";
    public const string LiabilityCap = "liabilityCapMonths";
    public const string GoverningLaw = "governingLaw";
    public const string PriceAdjustment = "priceAdjustment";
    public const string ChangeOfControl = "changeOfControl";

    public static readonly StandardField[] BuiltIn =
    {
        new(PaymentTerms, "Payment terms", StandardFieldKind.Number, "days"),
        new(NoticePeriod, "Notice period", StandardFieldKind.Number, "days"),
        new(Renewal, "Renewal period", StandardFieldKind.Number, "months"),
        new(Length, "Contract length", StandardFieldKind.Number, "months"),
        new(LiabilityCap, "Liability cap", StandardFieldKind.Number, "months of fees"),
        new(GoverningLaw, "Governing law", StandardFieldKind.Text),
        new(PriceAdjustment, "Price adjustment", StandardFieldKind.Text),
        new(ChangeOfControl, "Change-of-control clause", StandardFieldKind.YesNo)
    };

    /// <summary>The field of a custom field definition, or null when its type cannot be compared.</summary>
    public static StandardField? Of(CustomFieldDefinition definition) => definition.FieldType switch
    {
        CustomFieldType.Number => new StandardField(CustomPrefix + definition.Key, definition.Label, StandardFieldKind.Number),
        CustomFieldType.Choice => new StandardField(CustomPrefix + definition.Key, definition.Label, StandardFieldKind.Choice),
        CustomFieldType.YesNo => new StandardField(CustomPrefix + definition.Key, definition.Label, StandardFieldKind.YesNo),
        _ => null
    };

    public static StandardField? Find(string? key, IEnumerable<CustomFieldDefinition> definitions)
    {
        if (string.IsNullOrEmpty(key)) return null;
        if (!key.StartsWith(CustomPrefix, StringComparison.Ordinal)) return BuiltIn.FirstOrDefault(f => f.Key == key);
        var definition = definitions.FirstOrDefault(d => d.Key == key.Substring(CustomPrefix.Length));
        return definition is null ? null : Of(definition);
    }

    public static StandardOperator[] OperatorsOf(StandardFieldKind kind) => kind switch
    {
        StandardFieldKind.Number => new[] { StandardOperator.AtLeast, StandardOperator.AtMost, StandardOperator.Between, StandardOperator.Stated },
        StandardFieldKind.Text => new[] { StandardOperator.Contains, StandardOperator.Stated },
        StandardFieldKind.YesNo => new[] { StandardOperator.YesNo, StandardOperator.Stated },
        _ => new[] { StandardOperator.OneOf, StandardOperator.Stated }
    };

    /// <summary>Which standard field a changed document field belongs to; null = it changes which rules apply (all fields).</summary>
    public static string? OfChange(string changedField) => changedField switch
    {
        "autoRenew" => Renewal,
        "startDate" or "endDate" => Length,
        "liabilityCap" => LiabilityCap,
        "typeId" or "entityId" or "departmentId" => null,
        _ => changedField
    };
}

/// <summary>
/// Compares the values of a document with the DAFA standard rules (December 2026). Drafts are checked
/// every time they are read, against the current rules; the result is stored when the document is
/// submitted and is not recalculated after that.
/// </summary>
public static class StandardCheck
{
    public const string Outside = "Outside";
    public const string Within = "Within";
    /// <summary>The field is empty.</summary>
    public const string NotStated = "NotStated";
    /// <summary>There is a value, but it cannot be compared with the limit.</summary>
    public const string Unclear = "Check";

    public const int MaxReasonLength = 1000;

    /// <summary>One value to compare. Not applicable = null in the values dictionary.</summary>
    public sealed record Value(string? Display, double? Number = null, bool? YesNo = null, bool AboveAnyLimit = false)
    {
        public bool IsEmpty => string.IsNullOrWhiteSpace(Display);
    }

    // ---------- choosing the rule ----------

    private static int Specificity(StandardRule rule) =>
        (rule.EntityId.HasValue ? 1 : 0)
        // A document type always belongs to one category, so it counts as both.
        + (rule.TypeId.HasValue ? 2 : rule.Side.HasValue ? 1 : 0)
        + (rule.DepartmentId.HasValue ? 1 : 0);

    public static bool Matches(StandardRule rule, Guid typeId, ContractSide? side, Guid? entityId, Guid? departmentId) =>
        rule.IsActive
        && (rule.TypeId.HasValue ? rule.TypeId == typeId : !rule.Side.HasValue || rule.Side == side)
        && (!rule.EntityId.HasValue || rule.EntityId == entityId)
        && (!rule.DepartmentId.HasValue || rule.DepartmentId == departmentId);

    /// <summary>
    /// One rule per field: the one with the most criteria. On a tie the legal entity wins (statutory
    /// limits follow the country), then the document type, then the department.
    /// </summary>
    public static List<StandardRule> Pick(IEnumerable<StandardRule> rules, Guid typeId, ContractSide? side, Guid? entityId, Guid? departmentId) =>
        rules.Where(r => Matches(r, typeId, side, entityId, departmentId))
            .GroupBy(r => r.Field, StringComparer.Ordinal)
            .Select(g => g.OrderByDescending(Specificity)
                .ThenByDescending(r => r.EntityId.HasValue)
                .ThenByDescending(r => r.TypeId.HasValue)
                .ThenByDescending(r => r.DepartmentId.HasValue)
                .ThenBy(r => r.Id)
                .First())
            .ToList();

    // ---------- comparing ----------

    private static string Num(double? value) => (value ?? 0).ToString("0.##", CultureInfo.InvariantCulture);

    /// <summary>The standard in words: the administrator's description, or one written from the limit.</summary>
    public static string Describe(StandardRule rule, StandardField field)
    {
        if (!string.IsNullOrWhiteSpace(rule.Description)) return rule.Description.Trim();
        var unit = field.Unit.Length == 0 ? "" : " " + field.Unit;
        var values = JsonDefaults.ReadList<string>(rule.ValuesJson);
        return rule.Operator switch
        {
            StandardOperator.AtLeast => "At least " + Num(rule.MinValue) + unit,
            StandardOperator.AtMost => "At most " + Num(rule.MaxValue) + unit,
            StandardOperator.Between => "Between " + Num(rule.MinValue) + " and " + Num(rule.MaxValue) + unit,
            StandardOperator.OneOf => (values.Count == 1 ? "" : "One of: ") + string.Join(", ", values),
            StandardOperator.Contains => "Mentions " + string.Join(" or ", values),
            StandardOperator.YesNo => values.Contains("yes") ? "Yes" : "No",
            _ => "Must be stated"
        };
    }

    private static string Compare(StandardRule rule, Value value)
    {
        if (value.IsEmpty) return rule.Operator == StandardOperator.Stated ? Outside : NotStated;
        var values = JsonDefaults.ReadList<string>(rule.ValuesJson);
        bool ok;
        switch (rule.Operator)
        {
            case StandardOperator.Stated:
                return Within;
            case StandardOperator.Contains:
                ok = values.Any(v => value.Display!.Contains(v, StringComparison.OrdinalIgnoreCase));
                break;
            case StandardOperator.OneOf:
                ok = values.Any(v => string.Equals(v, value.Display!.Trim(), StringComparison.OrdinalIgnoreCase));
                break;
            case StandardOperator.YesNo:
                if (value.YesNo is null) return Unclear;
                ok = value.YesNo.Value == values.Contains("yes");
                break;
            default:
                if (value.AboveAnyLimit) return rule.Operator == StandardOperator.AtLeast ? Within : Outside;
                if (value.Number is null) return Unclear;
                ok = (rule.Operator == StandardOperator.AtMost || value.Number >= rule.MinValue)
                    && (rule.Operator == StandardOperator.AtLeast || value.Number <= rule.MaxValue);
                break;
        }
        return ok ? Within : Outside;
    }

    public static Deviation Evaluate(StandardRule rule, StandardField field, Value value)
    {
        var result = Compare(rule, value);
        var text = result switch
        {
            NotStated => field.Label + " not stated",
            Outside when value.IsEmpty => field.Label + " not stated",
            Unclear => field.Label + ": " + value.Display + " (cannot be compared with the standard)",
            _ => field.Label + ": " + value.Display
        };
        return new Deviation
        {
            Severity = result == Within ? DeviationSeverity.None : rule.Severity,
            Text = text,
            Standard = Describe(rule, field),
            Field = rule.Field,
            Result = result,
            Value = value.IsEmpty ? "" : value.Display!.Trim(),
            ReasonRequired = result == Outside && rule.ReasonRequired,
            Guidance = result == Within ? null : rule.Guidance,
            Number = value.Number,
            Min = rule.Operator is StandardOperator.AtLeast or StandardOperator.Between ? rule.MinValue : null,
            Max = rule.Operator is StandardOperator.AtMost or StandardOperator.Between ? rule.MaxValue : null
        };
    }

    private static int Rank(Deviation d) => d.Result switch
    {
        Outside => (int)d.Severity,
        Unclear => 10,
        NotStated => 11,
        _ => 12
    };

    public static List<Deviation> Sort(IEnumerable<Deviation> items) =>
        items.OrderBy(Rank).ThenBy(d => d.Text, StringComparer.Ordinal).ToList();

    // ---------- values ----------

    private static readonly Regex PlainNet = new(@"^\s*(?:net\s+)?(\d{1,4})\s+days(?:\s+net)?\s*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    /// <summary>Days from the payment terms list (Settings > Payment terms), or from plain text such as "Net 45 days".</summary>
    public static double? PaymentDays(string? text, IEnumerable<PaymentTerm> terms)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var term = terms.FirstOrDefault(t => string.Equals(t.Name.Trim(), text.Trim(), StringComparison.OrdinalIgnoreCase));
        if (term is not null) return term.Days;
        var match = PlainNet.Match(text);
        return match.Success ? double.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture) : null;
    }

    /// <summary>Length of a term in months, with one decimal: 1 January to 31 December is 12.</summary>
    public static double Months(DateOnly start, DateOnly end)
    {
        var after = end.AddDays(1);
        var whole = (after.Year - start.Year) * 12 + after.Month - start.Month;
        if (start.AddMonths(whole) > after) whole--;
        var from = start.AddMonths(whole);
        var days = from.AddMonths(1).DayNumber - from.DayNumber;
        return Math.Round(whole + (double)(after.DayNumber - from.DayNumber) / days, 1);
    }

    private static Value Count(int? number, string unit) =>
        number is null ? new Value(null) : new Value(number.Value.ToString(CultureInfo.InvariantCulture) + " " + unit, number.Value);

    /// <summary>The values of the built-in fields; a field that does not apply to the document is null.</summary>
    private static Dictionary<string, Value?> ValuesOf(ContractInput d, IReadOnlyCollection<PaymentTerm> terms)
    {
        Value? length = null;
        if (d.OpenEnded == true)
        {
            length = new Value("Open-ended", AboveAnyLimit: true);
        }
        else if (d.StartDate is not null && d.EndDate is not null && d.EndDate >= d.StartDate)
        {
            var months = Months(d.StartDate.Value, d.EndDate.Value);
            length = new Value(Num(months) + " months", months);
        }
        return new Dictionary<string, Value?>(StringComparer.Ordinal)
        {
            [StandardFields.PaymentTerms] = new(d.PaymentTerms, PaymentDays(d.PaymentTerms, terms)),
            [StandardFields.NoticePeriod] = Count(d.NoticePeriodDays, "days"),
            [StandardFields.Renewal] = d.AutoRenew == true ? Count(d.RenewalMonths, "months") : null,
            [StandardFields.Length] = length,
            // A cap that is only stated in words cannot be compared, but it is stated.
            [StandardFields.LiabilityCap] = d.LiabilityCapMonths is null ? new Value(d.LiabilityCap) : Count(d.LiabilityCapMonths, "months of fees"),
            [StandardFields.GoverningLaw] = new(d.GoverningLaw),
            [StandardFields.PriceAdjustment] = new(d.PriceAdjustment),
            [StandardFields.ChangeOfControl] = new(d.ChangeOfControl is null ? null : d.ChangeOfControl.Value ? "Yes" : "No", null, d.ChangeOfControl)
        };
    }

    private static Value CustomValue(string? text, double? number, bool? yesNo) => new(
        yesNo is not null ? (yesNo.Value ? "Yes" : "No") : number is not null ? Num(number) : text, number, yesNo);

    /// <summary>
    /// The rules and the reference rows they need, loaded once, so that a whole list of documents can
    /// be compared without a query per document.
    /// </summary>
    public sealed class RuleSet
    {
        private readonly Dictionary<Guid, ContractSide> _sides;
        private readonly List<PaymentTerm> _terms;

        private RuleSet(List<StandardRule> rules, Dictionary<Guid, ContractSide> sides, List<CustomFieldDefinition> definitions, List<PaymentTerm> terms)
        {
            Rules = rules;
            _sides = sides;
            Definitions = definitions;
            _terms = terms;
        }

        /// <summary>The active rules.</summary>
        public IReadOnlyList<StandardRule> Rules { get; }
        /// <summary>The active custom fields.</summary>
        public IReadOnlyList<CustomFieldDefinition> Definitions { get; }

        public static async Task<RuleSet> LoadAsync(IAppDbContext db, CancellationToken cancellationToken = default) => new(
            await db.StandardRules.AsNoTracking().Where(r => r.IsActive).ToListAsync(cancellationToken),
            await db.ContractTypes.AsNoTracking().ToDictionaryAsync(t => t.Id, t => t.Side, cancellationToken),
            await db.CustomFieldDefinitions.AsNoTracking().Where(d => d.IsActive).ToListAsync(cancellationToken),
            await db.PaymentTerms.AsNoTracking().ToListAsync(cancellationToken));

        /// <summary>The comparable values by field; null = the field does not apply to the document.</summary>
        /// <param name="custom">The custom field values by definition id; a missing one is empty.</param>
        public Dictionary<string, Value?> Values(ContractInput document, IReadOnlyDictionary<Guid, Value> custom)
        {
            var values = ValuesOf(document, _terms);
            if (document.TypeId is null) return values;
            foreach (var definition in Definitions.Where(d => ReferenceData.Applies(d, document.TypeId.Value, document.DepartmentId)))
            {
                values[StandardFields.CustomPrefix + definition.Key] = custom.TryGetValue(definition.Id, out var given) ? given : new Value(null);
            }
            return values;
        }

        public List<Deviation> Compare(ContractInput document, IReadOnlyDictionary<string, Value?> values)
        {
            // Which rules apply is decided by the document type, so without one there is nothing to check yet.
            if (document.TypeId is null) return new List<Deviation>();
            var typeId = document.TypeId.Value;
            ContractSide? side = _sides.TryGetValue(typeId, out var known) ? known : null;
            var result = new List<Deviation>();
            foreach (var rule in Pick(Rules, typeId, side, document.EntityId, document.DepartmentId))
            {
                var field = StandardFields.Find(rule.Field, Definitions);
                if (field is not null && values.TryGetValue(rule.Field, out var value) && value is not null)
                {
                    result.Add(Evaluate(rule, field, value));
                }
            }
            return Sort(result);
        }
    }

    private static async Task<List<Deviation>> RunAsync(IAppDbContext db, ContractInput document, IReadOnlyDictionary<Guid, Value> custom, CancellationToken cancellationToken)
    {
        if (document.TypeId is null) return new List<Deviation>();
        var rules = await RuleSet.LoadAsync(db, cancellationToken);
        return rules.Compare(document, rules.Values(document, custom));
    }

    /// <summary>A form that is being filled in (nothing is stored).</summary>
    public static async Task<List<Deviation>> CheckAsync(IAppDbContext db, ContractInput input, CancellationToken cancellationToken = default)
    {
        var custom = new Dictionary<Guid, Value>();
        if (input.CustomFields is { Count: > 0 })
        {
            var definitions = await db.CustomFieldDefinitions.AsNoTracking().Where(d => d.IsActive).ToListAsync(cancellationToken);
            foreach (var definition in definitions.Where(d => StandardFields.Of(d) is not null))
            {
                // A value that is not valid yet counts as empty; the form shows its own error.
                if (input.CustomFields.TryGetValue(definition.Key, out var json)
                    && CustomFieldService.ParseJson(definition, json, Array.Empty<string>(), out var parsed) is null && !parsed.IsEmpty)
                {
                    custom[definition.Id] = CustomValue(parsed.TextValue, parsed.NumberValue, parsed.BoolValue);
                }
            }
        }
        return await RunAsync(db, input, custom, cancellationToken);
    }

    /// <summary>The compared fields of a stored document.</summary>
    public static ContractInput InputOf(Contract contract)
    {
        var input = ContractValidator.ToInput(contract);
        input.OpenEnded = contract.EndDate is null;
        input.PaymentTerms = contract.PaymentTerms;
        input.PriceAdjustment = contract.PriceAdjustment;
        input.GoverningLaw = contract.GoverningLaw;
        input.LiabilityCap = contract.LiabilityCap;
        input.LiabilityCapMonths = contract.LiabilityCapMonths;
        return input;
    }

    /// <summary>The comparable values of a document's stored custom fields, by definition id.</summary>
    public static Dictionary<Guid, Value> CustomValuesOf(IEnumerable<CustomFieldValue> stored) => stored
        .GroupBy(v => v.FieldId)
        .ToDictionary(g => g.Key, g => CustomValue(g.First().TextValue, g.First().NumberValue, g.First().BoolValue));

    /// <summary>A stored document. Custom field changes that are not saved yet are included.</summary>
    public static async Task<List<Deviation>> CheckAsync(IAppDbContext db, Contract contract, CancellationToken cancellationToken = default)
    {
        var id = contract.Id;
        // Loads the stored rows into the context; Local then leaves out removed rows and has added ones.
        await db.CustomFieldValues.Where(v => v.ContractId == id).LoadAsync(cancellationToken);
        var custom = CustomValuesOf(db.CustomFieldValues.Local.Where(v => v.ContractId == id));
        return await RunAsync(db, InputOf(contract), custom, cancellationToken);
    }

    // ---------- reasons ----------

    /// <summary>A reason belongs to the value it was given for: after the value changes it no longer counts.</summary>
    public sealed class StoredReason
    {
        public string Field { get; set; } = "";
        public string Value { get; set; } = "";
        public string Reason { get; set; } = "";
    }

    public static void AttachReasons(List<Deviation> items, string? reasonsJson)
    {
        var reasons = JsonDefaults.ReadList<StoredReason>(reasonsJson);
        foreach (var item in items.Where(i => i.Result == Outside))
        {
            item.Reason = reasons.FirstOrDefault(r => r.Field == item.Field && r.Value == item.Value)?.Reason;
        }
    }

    /// <summary>The live result of a draft, with the reasons given so far.</summary>
    public static async Task<List<Deviation>> OfDraftAsync(IAppDbContext db, Contract contract, CancellationToken cancellationToken = default)
    {
        var items = await CheckAsync(db, contract, cancellationToken);
        AttachReasons(items, contract.DeviationReasonsJson);
        return items;
    }

    /// <summary>Sets the given reasons (by field) on the items and returns what to store on the document.</summary>
    public static string? ApplyReasons(List<Deviation> items, IReadOnlyDictionary<string, string?>? given)
    {
        foreach (var item in items.Where(i => i.Result == Outside && i.Field is not null))
        {
            if (given is null || !given.TryGetValue(item.Field!, out var text)) continue;
            text = text?.Trim();
            if (text is { Length: > MaxReasonLength })
            {
                throw new InputValidationException("deviationReasons." + item.Field, "The reason can be at most " + MaxReasonLength + " characters.");
            }
            item.Reason = string.IsNullOrEmpty(text) ? null : text;
        }
        var stored = items.Where(i => i.Reason is not null)
            .Select(i => new StoredReason { Field = i.Field!, Value = i.Value ?? "", Reason = i.Reason! }).ToList();
        return stored.Count == 0 ? null : JsonDefaults.Write(stored);
    }

    /// <summary>
    /// A change to a document that has left Draft: the stored result stays as the approvers saw it, and
    /// a new value that is not within the standard is added to it, marked as entered later.
    /// </summary>
    public static async Task AddLaterChangesAsync(IAppDbContext db, Contract contract, IEnumerable<string> changedFields, CancellationToken cancellationToken = default)
    {
        if (contract.Status == ContractStatus.Draft) return;
        var fields = changedFields.Select(StandardFields.OfChange).ToHashSet();
        if (fields.Count == 0) return;
        var all = fields.Contains(null);
        var fresh = (await CheckAsync(db, contract, cancellationToken)).Where(d => all || fields.Contains(d.Field)).ToList();
        var stored = JsonDefaults.ReadList<Deviation>(contract.DeviationsJson);
        // An empty field stays as it was: only values that were entered are news.
        var added = fresh.Where(d => d.Result is Outside or Unclear
            && !stored.Any(s => !s.LaterChange && s.Field == d.Field && s.Value == d.Value && s.Result == d.Result)).ToList();
        var kept = stored.Where(s => !(s.LaterChange && fresh.Any(d => d.Field == s.Field))).ToList();
        if (added.Count == 0 && kept.Count == stored.Count) return;
        foreach (var item in added)
        {
            item.LaterChange = true;
            item.ReasonRequired = false;
        }
        contract.DeviationsJson = JsonDefaults.Write(added.Concat(kept).ToList());
    }
}
