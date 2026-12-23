using System.Globalization;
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
/// and documents from before the rules existed are included. The comparison is not stored; asking the
/// owner to follow up adds a task to the document.
/// </summary>
public class DataControlService
{
    /// <summary>Days until a follow-up is due when the administrator does not choose a date.</summary>
    public const int FollowUpDays = 14;
    /// <summary>A follow-up is reminded at most this many days before it is due: its owner was notified when it was asked for.</summary>
    public const int FollowUpReminderDays = 3;
    public const int MaxMessageLength = 500;

    private readonly IAppDbContext _db;
    private readonly ICurrentUser _currentUser;
    private readonly IContractAccessService _access;
    private readonly IClock _clock;
    private readonly AuditService _audit;
    private readonly INotifier _notifier;

    public DataControlService(IAppDbContext db, ICurrentUser currentUser, IContractAccessService access, IClock clock, AuditService audit, INotifier notifier)
    {
        _db = db;
        _currentUser = currentUser;
        _access = access;
        _clock = clock;
        _audit = audit;
        _notifier = notifier;
    }

    private sealed record Row(Contract Contract, Dictionary<string, StandardCheck.Value?> Values, List<Deviation> Deviations);

    /// <param name="Fields">Every built-in field and the custom fields that a rule covers; fields with a rule first.</param>
    private sealed record Result(List<Row> Rows, ReferenceData Reference, List<StandardField> Fields, HashSet<string> Covered);

    private static bool IsOpen(Deviation d) => d.Result is StandardCheck.NotStated or StandardCheck.Unclear;

    /// <summary>High counts before any number of Medium, Medium before any number of Low.</summary>
    private static (int High, int Medium, int Low, int Open) Weight(Row row)
    {
        int Count(DeviationSeverity severity) => row.Deviations.Count(d => d.Result == StandardCheck.Outside && d.Severity == severity);
        return (Count(DeviationSeverity.High), Count(DeviationSeverity.Medium), Count(DeviationSeverity.Low), row.Deviations.Count(IsOpen));
    }

    private async Task<AccessProfile> RequireAdminAsync(CancellationToken cancellationToken)
    {
        var profile = await _currentUser.GetProfileAsync(cancellationToken);
        return profile.IsAdmin ? profile : throw new ForbiddenException("Only administrators can use Data control.");
    }

    /// <summary>Every document, the most serious first.</summary>
    private async Task<Result> RunAsync(CancellationToken cancellationToken)
    {
        await RequireAdminAsync(cancellationToken);
        var rules = await StandardCheck.RuleSet.LoadAsync(_db, cancellationToken);
        var covered = rules.Rules.Select(r => r.Field).ToHashSet(StringComparer.Ordinal);
        var fields = StandardFields.BuiltIn
            .Concat(rules.Definitions.OrderBy(d => d.Label, StringComparer.OrdinalIgnoreCase).Select(StandardFields.Of).OfType<StandardField>().Where(f => covered.Contains(f.Key)))
            .OrderByDescending(f => covered.Contains(f.Key))
            .ToList();
        var found = await new ContractFilterEngine(_db, _access, _currentUser, _clock).RunAsync(new ContractFilter { Sort = "title" }, true, cancellationToken);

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
            rows.Add(new Row(contract, values, deviations));
        }
        // Stable, so equal documents stay in title order.
        return new Result(rows.OrderByDescending(Weight).ToList(), found.Reference, fields, covered);
    }

    /// <summary>The result kept at submission; null when there is none (a draft, or from before the rules).</summary>
    private static List<Deviation>? KeptResult(Contract contract)
    {
        if (contract.Status == ContractStatus.Draft) return null;
        var kept = JsonDefaults.ReadList<Deviation>(contract.DeviationsJson).Where(d => d.Result is not null).ToList();
        return kept.Count == 0 ? null : kept;
    }

    private static DataControlCheckDto Check(Deviation d, List<Deviation>? kept)
    {
        var then = kept?.FirstOrDefault(x => x.Field == d.Field);
        var same = then is null || (then.Result == d.Result && then.Standard == d.Standard && (then.Value ?? "") == (d.Value ?? ""));
        return new DataControlCheckDto
        {
            Field = d.Field ?? "",
            Result = d.Result ?? "",
            Severity = d.Severity.ToString(),
            Value = d.Value ?? "",
            Standard = d.Standard,
            Reason = d.Reason,
            Number = d.Number,
            Min = d.Min,
            Max = d.Max,
            AtSubmission = same ? null : new DataControlThenDto { Result = then!.Result ?? "", Value = then.Value ?? "", Standard = then.Standard }
        };
    }

    private DataControlFollowUpDto FollowUp(Obligation task, string? note, ReferenceData reference) => new()
    {
        Id = task.Id,
        ResponsibleName = reference.UserName(task.ResponsibleId),
        DueDate = task.DueDate,
        Done = task.Status == ObligationStatus.Done,
        Overdue = task.Status == ObligationStatus.Open && task.DueDate < _clock.Today,
        DoneAt = task.Status == ObligationStatus.Done ? task.LastCompletedAt : null,
        Note = note
    };

    public async Task<DataControlDto> ListAsync(CancellationToken cancellationToken = default)
    {
        var result = await RunAsync(cancellationToken);
        var reference = result.Reference;
        // Per document the open follow-up, otherwise the one that was done last.
        var tasks = (await _db.Obligations.AsNoTracking().Where(o => o.Source == Obligation.FromDataControl).ToListAsync(cancellationToken))
            .GroupBy(o => o.ContractId)
            .ToDictionary(g => g.Key, g => g.OrderBy(o => o.Status == ObligationStatus.Open ? 0 : 1).ThenByDescending(o => o.LastCompletedAt).First());
        var doneIds = tasks.Values.Where(o => o.Status == ObligationStatus.Done).Select(o => o.Id).ToList();
        var notes = (await _db.ObligationCompletions.AsNoTracking().Where(h => doneIds.Contains(h.ObligationId)).ToListAsync(cancellationToken))
            .GroupBy(h => h.ObligationId).ToDictionary(g => g.Key, g => g.OrderByDescending(h => h.CompletedAt).First().Note);
        return new DataControlDto
        {
            Fields = result.Fields.Where(f => result.Covered.Contains(f.Key)).Select(f => new DataControlFieldDto { Key = f.Key, Label = f.Label, Unit = f.Unit }).ToList(),
            Items = result.Rows.Select(row =>
            {
                var c = row.Contract;
                var kept = KeptResult(c);
                return new DataControlItemDto
                {
                    Id = c.Id,
                    ContractNo = c.ContractNo,
                    Title = c.Title,
                    Counterparty = c.CounterpartyName,
                    TypeId = c.TypeId,
                    TypeName = reference.Type(c.TypeId),
                    Side = reference.Side(c.TypeId).ToString(),
                    EntityId = c.EntityId,
                    EntityName = reference.Entity(c.EntityId),
                    DepartmentId = c.DepartmentId,
                    DepartmentName = reference.Department(c.DepartmentId),
                    OwnerId = c.OwnerId,
                    OwnerName = reference.UserName(c.OwnerId),
                    Status = c.Status.ToString(),
                    MissingData = reference.Missing(c),
                    Checks = row.Deviations.Select(d => Check(d, kept)).ToList(),
                    FollowUp = tasks.TryGetValue(c.Id, out var task) ? FollowUp(task, notes.GetValueOrDefault(task.Id), reference) : null
                };
            }).ToList()
        };
    }

    // ---------- asking the owner ----------

    private static string Gap(Deviation d) => d.Result switch
    {
        StandardCheck.NotStated => d.Text,
        StandardCheck.Unclear => d.Text,
        _ => d.Text + " (standard: " + d.Standard + ")"
    };

    /// <summary>
    /// Adds a task to the document for its owner, naming every value that differs or is missing, and
    /// notifies the owner. One open follow-up per document at a time.
    /// </summary>
    public async Task<DataControlFollowUpDto> AskOwnerAsync(Guid contractId, DataControlFollowUpInput input, CancellationToken cancellationToken = default)
    {
        var profile = await RequireAdminAsync(cancellationToken);
        var contract = await _access.GetReadableAsync(contractId, false, cancellationToken);
        var due = input.DueDate ?? _clock.Today.AddDays(FollowUpDays);
        var message = (input.Message ?? "").Trim();
        if (due < _clock.Today)
        {
            throw new InputValidationException("dueDate", "The due date cannot be in the past.");
        }
        if (message.Length > MaxMessageLength)
        {
            throw new InputValidationException("message", "The message can be at most " + MaxMessageLength + " characters.");
        }
        if (contract.Status is ContractStatus.Expired or ContractStatus.Terminated)
        {
            throw new ConflictException("This document has ended, so there is nothing to follow up.");
        }
        if (await AccessProfileLoader.LoadAsync(_db, contract.OwnerId, cancellationToken) is null)
        {
            throw new ConflictException("The owner is no longer active. Choose another owner on the document first.");
        }
        if (await _db.Obligations.AnyAsync(o => o.ContractId == contractId && o.Source == Obligation.FromDataControl && o.Status == ObligationStatus.Open, cancellationToken))
        {
            throw new ConflictException("The owner has already been asked to follow up on this document.");
        }
        var gaps = (await StandardCheck.CheckAsync(_db, contract, cancellationToken)).Where(d => d.Result != StandardCheck.Within).ToList();
        if (gaps.Count == 0)
        {
            throw new ConflictException("Every value is within the DAFA standard now.");
        }

        var terms = string.Join("; ", gaps.Select(Gap));
        var task = new Obligation
        {
            Id = Guid.NewGuid(),
            ContractId = contract.Id,
            Description = "Follow up on the DAFA standard: " + terms + (message.Length > 0 ? ". " + message : ""),
            DueDate = due,
            ResponsibleId = contract.OwnerId,
            Status = ObligationStatus.Open,
            Source = Obligation.FromDataControl
        };
        _db.Obligations.Add(task);
        _audit.Record("obligation.created", "Asked the owner to follow up: " + terms, contract.Id);
        var deadline = due.ToString("d MMM yyyy", CultureInfo.InvariantCulture);
        await _notifier.SendAsync(new Notification(
            contract.OwnerId, NotificationCatalog.FollowUpRequested,
            "Please follow up on " + contract.Title,
            profile.Name + " asks you to follow up on document " + contract.ContractNo + " (" + contract.Title + ") by " + deadline + ". " + terms + "."
                + (message.Length > 0 ? " " + message : "") + " Correct the values, or mark the task as done with a note.",
            contract.Id,
            new Dictionary<string, string>
            {
                ["deadline"] = deadline,
                ["days"] = (due.DayNumber - _clock.Today.DayNumber).ToString(CultureInfo.InvariantCulture),
                ["terms"] = terms,
                ["message"] = message
            }), cancellationToken);
        await _db.SaveChangesAsync(cancellationToken);
        return FollowUp(task, null, await ReferenceData.LoadAsync(_db, cancellationToken));
    }

    // ---------- export ----------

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

    /// <summary>The documents as a CSV: per field the value, the result and the standard.</summary>
    /// <param name="ids">Which documents, in this order; null = all, the most serious first.</param>
    public async Task<byte[]> ExportCsvAsync(IReadOnlyCollection<Guid>? ids, CancellationToken cancellationToken = default)
    {
        var result = await RunAsync(cancellationToken);
        var rows = result.Rows;
        if (ids is not null)
        {
            var byId = rows.ToDictionary(r => r.Contract.Id);
            rows = ids.Distinct().Where(byId.ContainsKey).Select(id => byId[id]).ToList();
        }
        var reference = result.Reference;
        var csv = new StringBuilder();
        void Line(IEnumerable<string?> cells) => csv.AppendLine(string.Join(",", cells.Select(ContractQueryService.CsvCell)));
        var header = new List<string?> { "Document no", "Title", "Counterparty", "Type", "Document category", "Entity", "Department", "Owner", "Status", "Outside standard" };
        foreach (var f in result.Fields)
        {
            header.Add(f.Label);
            if (result.Covered.Contains(f.Key)) header.AddRange(new[] { f.Label + ": result", f.Label + ": standard" });
        }
        header.AddRange(new[] { "Reasons", "Missing data" });
        Line(header);
        foreach (var row in rows)
        {
            var c = row.Contract;
            var cells = new List<string?>
            {
                c.ContractNo, c.Title, c.CounterpartyName, reference.Type(c.TypeId), ContractSides.Label(reference.Side(c.TypeId)), reference.Entity(c.EntityId),
                reference.Department(c.DepartmentId), reference.UserName(c.OwnerId), c.Status.ToString(),
                row.Deviations.Count(d => d.Result == StandardCheck.Outside).ToString(CultureInfo.InvariantCulture)
            };
            foreach (var f in result.Fields)
            {
                cells.Add(Shown(row, f.Key));
                if (!result.Covered.Contains(f.Key)) continue;
                var d = row.Deviations.FirstOrDefault(x => x.Field == f.Key);
                cells.Add(ResultText(d));
                cells.Add(d?.Standard);
            }
            cells.Add(string.Join("; ", row.Deviations.Where(d => d.Reason is not null).Select(d => d.Text + ": " + d.Reason)));
            cells.Add(string.Join("; ", reference.Missing(c)));
            Line(cells);
        }
        _audit.Record("contracts.exported", "Exported " + rows.Count + " contracts from Data control to CSV");
        await _db.SaveChangesAsync(cancellationToken);
        return ContractQueryService.WithBom(csv.ToString());
    }
}
