using System.Text;
using Dafa.Contracts.Core.Abstractions;
using Dafa.Contracts.Core.Common;
using Dafa.Contracts.Core.Domain;
using Dafa.Contracts.Core.Dtos;
using Microsoft.EntityFrameworkCore;

namespace Dafa.Contracts.Core.Services;

/// <summary>
/// Manage > Data control (December 2026): every document with the values the DAFA standard covers and
/// how they compare with the current rules. Administrators only. Unlike the record, which keeps the
/// result from submission, this page always applies today's rules, so a changed rule shows at once
/// and documents from before the rules existed are included. Reads only; nothing is stored on a document.
/// </summary>
public class DataControlService
{
    /// <summary>Sort key: most serious deviations first.</summary>
    public const string StandardSort = "standard";
    public static readonly string[] Checks = { "all", "outside", "open", "within", "missing" };

    private readonly IAppDbContext _db;
    private readonly ICurrentUser _currentUser;
    private readonly IContractAccessService _access;
    private readonly IClock _clock;
    private readonly AuditService _audit;

    public DataControlService(IAppDbContext db, ICurrentUser currentUser, IContractAccessService access, IClock clock, AuditService audit)
    {
        _db = db;
        _currentUser = currentUser;
        _access = access;
        _clock = clock;
        _audit = audit;
    }

    private sealed record Row(Contract Contract, Dictionary<string, StandardCheck.Value?> Values, List<Deviation> Deviations, bool Missing);

    private sealed record Result(List<Row> Rows, ReferenceData Reference, AccessProfile Profile, List<DataControlFieldDto> Fields, DataControlCountsDto Counts);

    private static bool IsOpen(Deviation d) => d.Result is StandardCheck.NotStated or StandardCheck.Unclear;

    /// <param name="check">
    /// outside = a value is outside the standard; open = a value is not stated or cannot be compared;
    /// within = compared, and every value is within; missing = the register's own missing data.
    /// </param>
    private static bool Matches(Row row, string check, string? field)
    {
        var items = field is null ? row.Deviations : row.Deviations.Where(d => d.Field == field).ToList();
        return check switch
        {
            "outside" => items.Any(d => d.Result == StandardCheck.Outside),
            "open" => items.Any(IsOpen),
            "within" => items.Count > 0 && items.All(d => d.Result == StandardCheck.Within),
            "missing" => row.Missing,
            _ => true
        };
    }

    /// <summary>High counts before any number of Medium, Medium before any number of Low.</summary>
    private static (int High, int Medium, int Low, int Open) Weight(Row row)
    {
        int Count(DeviationSeverity severity) => row.Deviations.Count(d => d.Result == StandardCheck.Outside && d.Severity == severity);
        return (Count(DeviationSeverity.High), Count(DeviationSeverity.Medium), Count(DeviationSeverity.Low), row.Deviations.Count(IsOpen));
    }

    private async Task<Result> RunAsync(ContractFilter filter, string? check, string? field, CancellationToken cancellationToken)
    {
        if (!(await _currentUser.GetProfileAsync(cancellationToken)).IsAdmin)
        {
            throw new ForbiddenException("Only administrators can open Data control.");
        }
        check = string.IsNullOrWhiteSpace(check) ? "all" : check.Trim().ToLowerInvariant();
        if (!Checks.Contains(check))
        {
            throw new InputValidationException("check", "Use " + string.Join(", ", Checks) + ".");
        }
        var rules = await StandardCheck.RuleSet.LoadAsync(_db, cancellationToken);
        var covered = rules.Rules.Select(r => r.Field).ToHashSet(StringComparer.Ordinal);
        // Every built-in field, and the custom fields that a rule covers; fields with a rule first.
        var fields = StandardFields.BuiltIn
            .Concat(rules.Definitions.OrderBy(d => d.Label, StringComparer.OrdinalIgnoreCase).Select(StandardFields.Of).OfType<StandardField>().Where(f => covered.Contains(f.Key)))
            .Select(f => new DataControlFieldDto { Key = f.Key, Label = f.Label, HasRule = covered.Contains(f.Key) })
            .OrderByDescending(f => f.HasRule)
            .ToList();
        field = string.IsNullOrWhiteSpace(field) ? null : field.Trim();
        if (field is not null && fields.All(f => f.Key != field))
        {
            throw new InputValidationException("field", "Unknown field '" + field + "'.");
        }

        var key = ContractFilterEngine.NormalizeSortKey(filter.Sort, out var descending);
        var byStandard = key.Length == 0 || key.Equals(StandardSort, StringComparison.OrdinalIgnoreCase);
        if (byStandard) filter.Sort = "title";
        var found = await new ContractFilterEngine(_db, _access, _currentUser, _clock).RunAsync(filter, true, cancellationToken);

        var customIds = rules.Definitions.Where(d => covered.Contains(StandardFields.CustomPrefix + d.Key)).Select(d => d.Id).ToList();
        var custom = customIds.Count == 0
            ? new Dictionary<Guid, List<CustomFieldValue>>()
            : (await _db.CustomFieldValues.AsNoTracking().Where(v => customIds.Contains(v.FieldId)).ToListAsync(cancellationToken))
                .GroupBy(v => v.ContractId).ToDictionary(g => g.Key, g => g.ToList());

        var rows = new List<Row>(found.Items.Count);
        foreach (var contract in found.Items)
        {
            var input = StandardCheck.InputOf(contract);
            var values = rules.Values(input, StandardCheck.CustomValuesOf(custom.TryGetValue(contract.Id, out var own) ? own : Enumerable.Empty<CustomFieldValue>()));
            var deviations = rules.Compare(input, values);
            // The reasons given at submission stay with their value; an edited value has no reason yet.
            StandardCheck.AttachReasons(deviations, contract.DeviationReasonsJson);
            rows.Add(new Row(contract, values, deviations, found.Reference.Missing(contract).Count > 0));
        }
        // Choosing a field leaves out the documents where no rule covers it.
        if (field is not null) rows = rows.Where(r => r.Deviations.Any(d => d.Field == field)).ToList();
        var counts = new DataControlCountsDto
        {
            All = rows.Count,
            Outside = rows.Count(r => Matches(r, "outside", field)),
            Open = rows.Count(r => Matches(r, "open", field)),
            Within = rows.Count(r => Matches(r, "within", field)),
            Missing = rows.Count(r => Matches(r, "missing", field))
        };
        rows = rows.Where(r => Matches(r, check, field)).ToList();
        if (byStandard)
        {
            // Both are stable, so equal documents stay in title order.
            rows = (descending ? rows.OrderBy(Weight) : rows.OrderByDescending(Weight)).ToList();
        }
        return new Result(rows, found.Reference, found.Profile, fields, counts);
    }

    /// <summary>The result kept at submission; null when there is none (a draft, or from before the rules).</summary>
    private static List<Deviation>? KeptResult(Contract contract)
    {
        if (contract.Status == ContractStatus.Draft) return null;
        var kept = JsonDefaults.ReadList<Deviation>(contract.DeviationsJson).Where(d => d.Result is not null).ToList();
        return kept.Count == 0 ? null : kept;
    }

    public async Task<DataControlDto> ListAsync(ContractFilter filter, string? check, string? field, CancellationToken cancellationToken = default)
    {
        var result = await RunAsync(filter, check, field, cancellationToken);
        var page = Math.Max(1, filter.Page ?? 1);
        var pageSize = Math.Clamp(filter.PageSize ?? 25, 1, 200);
        var rows = result.Rows.Skip((page - 1) * pageSize).Take(pageSize).ToList();
        await result.Reference.LoadExtrasAsync(_db, rows.Select(r => r.Contract.Id).ToList(), result.Profile.UserId, cancellationToken);
        var today = _clock.Today;
        return new DataControlDto
        {
            Fields = result.Fields,
            Counts = result.Counts,
            Total = result.Rows.Count,
            Page = page,
            PageSize = pageSize,
            Items = rows.Select(row =>
            {
                var item = new DataControlItemDto
                {
                    Values = result.Fields.ToDictionary(f => f.Key, f => Shown(row, f.Key)),
                    Deviations = row.Deviations,
                    AtSubmission = KeptResult(row.Contract)
                };
                ContractQueryService.FillListItem(item, row.Contract, result.Reference, today);
                return item;
            }).ToList()
        };
    }

    /// <summary>The value as text; "" when it is empty, null when the field does not apply.</summary>
    private static string? Shown(Row row, string field) =>
        row.Values.TryGetValue(field, out var value) && value is not null ? (value.IsEmpty ? "" : value.Display!.Trim()) : null;

    private static string ResultText(Deviation? d) => d?.Result switch
    {
        StandardCheck.Outside => "Outside (" + d.Severity + ")",
        StandardCheck.Within => "Within",
        StandardCheck.NotStated => "Not stated",
        StandardCheck.Unclear => "Check",
        _ => ""
    };

    /// <summary>The same documents as a CSV: per field the value, the result and the standard.</summary>
    public async Task<byte[]> ExportCsvAsync(ContractFilter filter, string? check, string? field, CancellationToken cancellationToken = default)
    {
        var result = await RunAsync(filter, check, field, cancellationToken);
        var reference = result.Reference;
        var csv = new StringBuilder();
        void Line(IEnumerable<string?> cells) => csv.AppendLine(string.Join(",", cells.Select(ContractQueryService.CsvCell)));
        var header = new List<string?> { "Document no", "Title", "Counterparty", "Type", "Document category", "Entity", "Department", "Owner", "Status", "Outside standard" };
        foreach (var f in result.Fields)
        {
            header.Add(f.Label);
            if (f.HasRule) header.AddRange(new[] { f.Label + ": result", f.Label + ": standard" });
        }
        header.AddRange(new[] { "Reasons", "Missing data" });
        Line(header);
        foreach (var row in result.Rows)
        {
            var c = row.Contract;
            var cells = new List<string?>
            {
                c.ContractNo, c.Title, c.CounterpartyName, reference.Type(c.TypeId), ContractSides.Label(reference.Side(c.TypeId)), reference.Entity(c.EntityId),
                reference.Department(c.DepartmentId), reference.UserName(c.OwnerId), c.Status.ToString(),
                row.Deviations.Count(d => d.Result == StandardCheck.Outside).ToString(System.Globalization.CultureInfo.InvariantCulture)
            };
            foreach (var f in result.Fields)
            {
                cells.Add(Shown(row, f.Key));
                if (!f.HasRule) continue;
                var d = row.Deviations.FirstOrDefault(x => x.Field == f.Key);
                cells.Add(ResultText(d));
                cells.Add(d?.Standard);
            }
            cells.Add(string.Join("; ", row.Deviations.Where(d => d.Reason is not null).Select(d => d.Text + ": " + d.Reason)));
            cells.Add(string.Join("; ", reference.Missing(c)));
            Line(cells);
        }
        _audit.Record("contracts.exported", "Exported " + result.Rows.Count + " contracts from Data control to CSV");
        await _db.SaveChangesAsync(cancellationToken);
        return ContractQueryService.WithBom(csv.ToString());
    }
}
