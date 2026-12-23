using Dafa.Contracts.Core.Abstractions;
using Dafa.Contracts.Core.Common;
using Dafa.Contracts.Core.Domain;
using Dafa.Contracts.Core.Dtos;
using Microsoft.EntityFrameworkCore;

namespace Dafa.Contracts.Core.Services;

/// <summary>Settings > DAFA standard (December 2026): the rules administrators maintain, and the check of a form.</summary>
public class StandardRuleService
{
    private readonly IAppDbContext _db;
    private readonly AuditService _audit;
    private readonly ICurrentUser _currentUser;
    private readonly IClock _clock;

    public StandardRuleService(IAppDbContext db, AuditService audit, ICurrentUser currentUser, IClock clock)
    {
        _db = db;
        _audit = audit;
        _currentUser = currentUser;
        _clock = clock;
    }

    /// <summary>POST contracts/standard-check (any user): the flags for the values in the form. Stores nothing.</summary>
    public async Task<List<Deviation>> CheckAsync(ContractInput input, CancellationToken cancellationToken = default)
    {
        await _currentUser.GetProfileAsync(cancellationToken);
        return await StandardCheck.CheckAsync(_db, input ?? new ContractInput(), cancellationToken);
    }

    private static StandardRuleDto ToDto(StandardRule rule, StandardField? field) => new()
    {
        Id = rule.Id,
        Field = rule.Field,
        FieldLabel = field?.Label ?? rule.Field,
        Operator = rule.Operator.ToString(),
        MinValue = rule.MinValue,
        MaxValue = rule.MaxValue,
        Values = JsonDefaults.ReadList<string>(rule.ValuesJson),
        Side = rule.Side?.ToString(),
        TypeId = rule.TypeId,
        EntityId = rule.EntityId,
        DepartmentId = rule.DepartmentId,
        Severity = rule.Severity.ToString(),
        ReasonRequired = rule.ReasonRequired,
        Description = rule.Description,
        Guidance = rule.Guidance,
        IsActive = rule.IsActive,
        Standard = field is null ? "The field no longer exists" : StandardCheck.Describe(rule, field)
    };

    private Task<List<CustomFieldDefinition>> DefinitionsAsync(CancellationToken cancellationToken) =>
        _db.CustomFieldDefinitions.AsNoTracking().ToListAsync(cancellationToken);

    public async Task<List<StandardRuleDto>> GetAllAsync(CancellationToken cancellationToken = default)
    {
        var definitions = await DefinitionsAsync(cancellationToken);
        var rules = await _db.StandardRules.AsNoTracking().ToListAsync(cancellationToken);
        var order = StandardFields.BuiltIn.Select(f => f.Key).ToList();
        return rules
            .OrderBy(r => order.IndexOf(r.Field) is var i && i < 0 ? int.MaxValue : i)
            .ThenBy(r => r.Field, StringComparer.Ordinal)
            .ThenBy(r => r.Side)
            .ThenBy(r => (r.TypeId.HasValue ? 1 : 0) + (r.EntityId.HasValue ? 1 : 0) + (r.DepartmentId.HasValue ? 1 : 0))
            .ThenBy(r => r.Id)
            .Select(r => ToDto(r, StandardFields.Find(r.Field, definitions)))
            .ToList();
    }

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private async Task<StandardField> ApplyAsync(StandardRule rule, StandardRuleInput input, CancellationToken cancellationToken)
    {
        input ??= new StandardRuleInput();
        var errors = new Dictionary<string, string[]>();
        var definitions = await DefinitionsAsync(cancellationToken);
        var field = StandardFields.Find(input.Field, definitions);
        if (field is null)
        {
            throw new InputValidationException("field", "Choose a field.");
        }
        var known = Enum.TryParse<StandardOperator>(input.Operator, true, out var op) && Enum.IsDefined(op);
        if (!known || !StandardFields.OperatorsOf(field.Kind).Contains(op))
        {
            throw new InputValidationException("operator", "Choose a limit that fits the field.");
        }
        var usesMin = op is StandardOperator.AtLeast or StandardOperator.Between;
        var usesMax = op is StandardOperator.AtMost or StandardOperator.Between;
        void Limit(bool used, double? value, string name)
        {
            if (used && (value is null || !double.IsFinite(value.Value) || value < 0 || value > 1_000_000_000))
                ContractValidator.Add(errors, name, "Enter a number of 0 or more.");
        }
        Limit(usesMin, input.MinValue, "minValue");
        Limit(usesMax, input.MaxValue, "maxValue");
        if (op == StandardOperator.Between && errors.Count == 0 && input.MinValue > input.MaxValue)
            ContractValidator.Add(errors, "maxValue", "The upper limit must not be below the lower limit.");

        var values = (input.Values ?? new List<string>()).Select(v => (v ?? "").Trim()).Where(v => v.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (op == StandardOperator.YesNo)
        {
            values = values.Select(v => v.ToLowerInvariant()).ToList();
            if (values.Count != 1 || values[0] is not ("yes" or "no")) ContractValidator.Add(errors, "values", "Choose yes or no.");
        }
        else if (op == StandardOperator.Contains)
        {
            if (values.Count == 0) ContractValidator.Add(errors, "values", "Enter at least one word.");
            else if (values.Count > 50 || values.Any(v => v.Length > 100)) ContractValidator.Add(errors, "values", "At most 50 words of 100 characters each.");
        }
        else if (op == StandardOperator.OneOf)
        {
            var options = CustomFieldService.ReadOptions(definitions.First(d => StandardFields.CustomPrefix + d.Key == field.Key));
            if (values.Count == 0) ContractValidator.Add(errors, "values", "Choose at least one option.");
            else if (values.Any(v => !options.Contains(v, StringComparer.OrdinalIgnoreCase))) ContractValidator.Add(errors, "values", "Choose from the options of the field.");
        }
        else
        {
            values.Clear();
        }

        if (!Enum.TryParse<DeviationSeverity>(input.Severity, true, out var severity) || !Enum.IsDefined(severity) || severity == DeviationSeverity.None)
            ContractValidator.Add(errors, "severity", "Choose High, Medium or Low.");
        ContractSide? side = null;
        if (!string.IsNullOrWhiteSpace(input.Side))
        {
            if (Enum.TryParse<ContractSide>(input.Side, true, out var parsed) && Enum.IsDefined(parsed)) side = parsed;
            else ContractValidator.Add(errors, "side", "Unknown category.");
        }
        if (input.TypeId is not null)
        {
            var typeId = input.TypeId.Value;
            var type = await _db.ContractTypes.AsNoTracking().FirstOrDefaultAsync(t => t.Id == typeId, cancellationToken);
            if (type is null) ContractValidator.Add(errors, "typeId", "Unknown document type.");
            // The category follows from the type, so it is stored as the type has it.
            else side = type.Side;
        }
        if (input.EntityId is not null && !await _db.LegalEntities.AnyAsync(e => e.Id == input.EntityId.Value, cancellationToken))
            ContractValidator.Add(errors, "entityId", "Unknown legal entity.");
        if (input.DepartmentId is not null && !await _db.Departments.AnyAsync(d => d.Id == input.DepartmentId.Value, cancellationToken))
            ContractValidator.Add(errors, "departmentId", "Unknown department.");
        if (input.Description?.Trim().Length > 200) ContractValidator.Add(errors, "description", "At most 200 characters.");
        if (input.Guidance?.Trim().Length > 1000) ContractValidator.Add(errors, "guidance", "At most 1000 characters.");
        if (errors.Count > 0)
        {
            throw new InputValidationException(errors);
        }

        var active = input.IsActive ?? true;
        if (active)
        {
            // Two rules with the same scope would contradict each other. Overlapping scopes are fine: the most specific wins.
            var key = field.Key;
            var id = rule.Id;
            var others = await _db.StandardRules.AsNoTracking().Where(r => r.Id != id && r.IsActive && r.Field == key).ToListAsync(cancellationToken);
            if (others.Any(r => r.TypeId == input.TypeId && r.EntityId == input.EntityId && r.DepartmentId == input.DepartmentId && (input.TypeId is not null || r.Side == side)))
            {
                throw new ConflictException("There is already an active rule for " + field.Label.ToLowerInvariant() + " with the same scope. Change that rule, or give this one a narrower scope.", ProblemTypes.Duplicate);
            }
        }
        rule.Field = field.Key;
        rule.Operator = op;
        rule.MinValue = usesMin ? input.MinValue : null;
        rule.MaxValue = usesMax ? input.MaxValue : null;
        rule.ValuesJson = values.Count == 0 ? null : JsonDefaults.Write(values);
        rule.Side = side;
        rule.TypeId = input.TypeId;
        rule.EntityId = input.EntityId;
        rule.DepartmentId = input.DepartmentId;
        rule.Severity = severity;
        rule.ReasonRequired = input.ReasonRequired ?? severity != DeviationSeverity.Low;
        rule.Description = Clean(input.Description);
        rule.Guidance = Clean(input.Guidance);
        rule.IsActive = active;
        rule.UpdatedAt = _clock.UtcNow;
        return field;
    }

    private static string Name(StandardRule rule, StandardField? field) =>
        field is null ? rule.Field : field.Label + " (" + StandardCheck.Describe(rule, field) + ")";

    public async Task<StandardRuleDto> CreateAsync(StandardRuleInput input, CancellationToken cancellationToken = default)
    {
        var rule = new StandardRule { Id = Guid.NewGuid() };
        var field = await ApplyAsync(rule, input, cancellationToken);
        _db.StandardRules.Add(rule);
        _audit.Record("settings.dafa-standard", "Created DAFA standard rule: " + Name(rule, field));
        await _db.SaveChangesAsync(cancellationToken);
        return ToDto(rule, field);
    }

    private async Task<StandardRule> FindAsync(Guid id, CancellationToken cancellationToken) =>
        await _db.StandardRules.FirstOrDefaultAsync(r => r.Id == id, cancellationToken) ?? throw new NotFoundException("Rule not found.");

    public async Task<StandardRuleDto> UpdateAsync(Guid id, StandardRuleInput input, CancellationToken cancellationToken = default)
    {
        var rule = await FindAsync(id, cancellationToken);
        var field = await ApplyAsync(rule, input, cancellationToken);
        _audit.Record("settings.dafa-standard", "Updated DAFA standard rule: " + Name(rule, field));
        await _db.SaveChangesAsync(cancellationToken);
        return ToDto(rule, field);
    }

    /// <summary>Submitted documents keep the result they were submitted with, so a rule can always be deleted.</summary>
    public async Task DeleteAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var rule = await FindAsync(id, cancellationToken);
        var field = StandardFields.Find(rule.Field, await DefinitionsAsync(cancellationToken));
        _db.StandardRules.Remove(rule);
        _audit.Record("settings.dafa-standard", "Deleted DAFA standard rule: " + Name(rule, field));
        await _db.SaveChangesAsync(cancellationToken);
    }
}
