using System.Globalization;
using System.Text;
using Dafa.Contracts.Core.Abstractions;
using Dafa.Contracts.Core.Common;
using Dafa.Contracts.Core.Domain;
using Dafa.Contracts.Core.Dtos;
using Microsoft.EntityFrameworkCore;

namespace Dafa.Contracts.Core.Services;

/// <summary>Areas and labels of audit actions (CONTRACT_V5 section 5).</summary>
public static class AuditCatalog
{
    public const string Contract = "Contract";
    public const string Approval = "Approval";
    public const string Document = "Document";
    public const string Signature = "Signature";
    public const string Access = "Access";
    public const string Settings = "Settings";
    public const string Users = "Users";
    public const string MasterData = "MasterData";
    public const string Import = "Import";
    public const string System = "System";

    public static readonly string[] Areas = { Contract, Approval, Document, Signature, Access, Settings, Users, MasterData, Import, System };

    private static readonly Dictionary<string, string> Labels = new(StringComparer.Ordinal)
    {
        ["contract.created"] = "Document created",
        ["contract.updated"] = "Document updated",
        ["contract.deleted"] = "Draft deleted",
        ["contract.viewed"] = "Document opened",
        ["contract.signed"] = "Document signed",
        ["contract.expired"] = "Document expired",
        ["contract.terminated"] = "Document terminated",
        ["contract.reassigned"] = "People reassigned",
        ["contract.type-moved"] = "Document type changed",
        ["contract.tags-changed"] = "Tags changed",
        ["contract.watch"] = "Watch changed",
        ["contract.bulk"] = "Bulk action",
        ["contract.approved-terms-changed"] = "Approved terms changed",
        ["contract.missing-data-completed"] = "Missing data completed",
        ["contract.data-completion-requested"] = "Data completion requested",
        ["contracts.exported"] = "Documents exported",
        ["renewal.decided"] = "Renewal decision recorded",
        ["renewal.renewed"] = "Document renewed",
        ["renewal.automatic"] = "Document renewed automatically",
        ["reminders.reset"] = "Reminders reset",
        ["obligation.created"] = "Task or obligation added",
        ["obligation.updated"] = "Task or obligation changed",
        ["obligation.completed"] = "Task or obligation completed",
        ["obligation.deleted"] = "Task or obligation deleted",
        ["link.created"] = "Link added",
        ["link.deleted"] = "Link removed",
        ["comment.added"] = "Comment added",
        ["comment.edited"] = "Comment edited",
        ["comment.deleted"] = "Comment deleted",
        ["approval.started"] = "Submitted for approval",
        ["approval.approved"] = "Approval step approved",
        ["approval.rejected"] = "Approval rejected",
        ["approval.completed"] = "Approval completed",
        ["approval.delegated"] = "Approval delegated",
        ["approval.reassigned"] = "Approval reassigned",
        ["approval.log-saved"] = "Approval log saved",
        ["document.uploaded"] = "Document uploaded",
        ["document.opened"] = "Document opened",
        ["document.upload-failed"] = "Document upload failed",
        ["dataroom.exported"] = "Data room exported",
        ["dataroom.downloaded"] = "Data room downloaded",
        ["intake.extracted"] = "Document analysed",
        ["intake.template"] = "Draft made from a template",
        ["settings.users"] = "User changed",
        ["settings.entities"] = "Legal entity changed",
        ["settings.entities.deleted"] = "Legal entity deleted",
        ["settings.currencies"] = "Currencies changed",
        ["settings.tags"] = "Tag changed",
        ["settings.payment-terms"] = "Payment term changed",
        ["import.payment-term-created"] = "Payment term imported",
        ["import.payment-term-updated"] = "Payment term updated by import",
        ["settings.custom-fields"] = "Custom field changed",
        ["settings.field-rules"] = "Field rules changed",
        ["settings.general"] = "General settings changed",
        ["settings.notifications"] = "Notification settings changed",
        ["settings.jobs"] = "Job schedule changed",
        ["settings.sync-sources"] = "Sync source changed",
        ["settings.esign"] = "E-signature settings changed",
        ["settings.assistant"] = "AI assistant settings changed",
        ["settings.branding"] = "Branding changed",
        ["settings.template-categories"] = "Template category changed",
        ["admin.approvalRule.created"] = "Approval rule created",
        ["admin.approvalRule.updated"] = "Approval rule changed",
        ["admin.approvalRule.deleted"] = "Approval rule deleted",
        ["admin.contractType.created"] = "Document type created",
        ["admin.contractType.updated"] = "Document type changed",
        ["admin.contractType.moved"] = "Documents moved to another type",
        ["admin.contractType.deleted"] = "Document type deleted",
        ["admin.department.created"] = "Department created",
        ["admin.department.updated"] = "Department changed",
        ["admin.department.deleted"] = "Department deleted",
        ["admin.retentionRule.created"] = "Retention rule created",
        ["admin.retentionRule.updated"] = "Retention rule changed",
        ["admin.retentionRule.deleted"] = "Retention rule deleted",
        ["admin.template.created"] = "Template created",
        ["admin.template.updated"] = "Template changed",
        ["admin.template.deleted"] = "Template deleted",
        ["admin.reminderSettings.updated"] = "Reminder settings changed",
        ["admin.holidayCover.updated"] = "Holiday cover list replaced",
        ["cover.created"] = "Cover created",
        ["cover.updated"] = "Cover changed",
        ["cover.deleted"] = "Cover cancelled",
        ["view.created"] = "Shared view created",
        ["view.updated"] = "Shared view changed",
        ["view.deleted"] = "Shared view deleted",
        ["view.shared-changed"] = "Shared view changed",
        ["counterparty.created"] = "Counterparty created",
        ["counterparty.updated"] = "Counterparty changed",
        ["counterparty.deactivated"] = "Counterparty deactivated",
        ["counterparty.merged"] = "Counterparties merged",
        ["entity.link-tested"] = "Legal entity link tested",
        ["department.link-tested"] = "Department link tested",
        ["outbox.resent"] = "E-mail sent again",
        ["storage.reconciled"] = "Storage reconciled",
        ["storage.file-missing"] = "File missing in storage",
        ["directory.memberships-synced"] = "Memberships synced from the directory",
        ["import.run"] = "Import run",
        ["sync.run"] = "Sync run",
        ["assistant.asked"] = "Question to the AI assistant"
    };

    /// <summary>"Contract updated" for a known action; otherwise the key made readable ("signature.sent" -> "Signature sent").</summary>
    public static string LabelOf(string? action)
    {
        var key = action ?? "";
        if (Labels.TryGetValue(key, out var label))
        {
            return label;
        }
        var text = key.Replace('.', ' ').Replace('-', ' ').Trim();
        return TemplateCatalog.LabelFor(text.Replace(' ', '_'));
    }

    public static string AreaOf(string? action)
    {
        var key = action ?? "";
        bool Starts(string prefix) => key.StartsWith(prefix, StringComparison.Ordinal);
        if (Starts("approval.")) return Approval;
        if (Starts("signature.")) return Signature;
        if (Starts("document.") || Starts("dataroom.")) return Document;
        if (Starts("import.") || Starts("sync.")) return Import;
        if (key == "settings.users" || Starts("cover.") || Starts("admin.holidayCover.")) return Users;
        if (Starts("directory.")) return Access;
        if (Starts("counterparty.") || key == "settings.entities" || key == "settings.entities.deleted" || key == "settings.currencies" || key == "settings.tags" || key == "settings.payment-terms"
            || Starts("admin.department.") || Starts("admin.contractType.") || key == "entity.link-tested" || key == "department.link-tested")
        {
            return MasterData;
        }
        if (Starts("settings.") || Starts("admin.") || Starts("view.")) return Settings;
        if (Starts("contract.") || Starts("contracts.") || Starts("renewal.") || Starts("obligation.") || Starts("link.")
            || Starts("comment.") || Starts("reminders.") || Starts("intake."))
        {
            return Contract;
        }
        return System;
    }
}

/// <summary>The administrators' audit log: filters, paging, facets and the CSV export (CONTRACT_V5 section 5).</summary>
public class AuditLogService
{
    public const int MaxExportRows = 50_000;

    private readonly IAppDbContext _db;
    private readonly IClock _clock;

    public AuditLogService(IAppDbContext db, IClock clock)
    {
        _db = db;
        _clock = clock;
    }

    private static DateOnly? ParseDate(string? text, string field)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }
        if (!DateOnly.TryParseExact(text.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
        {
            throw new InputValidationException(field, "Use the format yyyy-MM-dd.");
        }
        return date;
    }

    /// <summary>The start of a business-time-zone day as UTC (also used by the outbox filters).</summary>
    public static DateTime StartOfDayUtc(DateOnly date)
    {
        var local = date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified);
        try
        {
            return TimeZoneInfo.ConvertTimeToUtc(local, UtcClock.BusinessTimeZone);
        }
        catch (ArgumentException)
        {
            // A local time that does not exist (clock change at midnight): fall back to UTC.
            return DateTime.SpecifyKind(local, DateTimeKind.Utc);
        }
    }

    private async Task<IQueryable<AuditEvent>> FilterAsync(AuditQuery query, CancellationToken cancellationToken)
    {
        IQueryable<AuditEvent> events = _db.AuditEvents.AsNoTracking();
        if (query.ContractId is not null)
        {
            var contractId = query.ContractId.Value;
            events = events.Where(e => e.ContractId == contractId);
        }
        if (query.UserId is not null)
        {
            var userId = query.UserId.Value;
            events = events.Where(e => e.UserId == userId);
        }
        var actions = (query.Action ?? new List<string>()).Where(a => !string.IsNullOrWhiteSpace(a)).Select(a => a.Trim()).Distinct().ToList();
        if (actions.Count > 0)
        {
            events = events.Where(e => actions.Contains(e.Action));
        }
        var areas = (query.Area ?? new List<string>()).Where(a => !string.IsNullOrWhiteSpace(a)).Select(a => a.Trim()).Distinct().ToList();
        if (areas.Count > 0)
        {
            foreach (var area in areas)
            {
                if (!AuditCatalog.Areas.Contains(area))
                {
                    throw new InputValidationException("area", "Unknown area: " + area + ".");
                }
            }
            events = events.Where(e => e.Area != null && areas.Contains(e.Area));
        }
        if (!string.IsNullOrWhiteSpace(query.Field))
        {
            // DataJson is written by JsonDefaults (compact, camelCase), so the key appears exactly like this.
            var needle = "\"field\":" + System.Text.Json.JsonSerializer.Serialize(query.Field.Trim());
            events = events.Where(e => e.DataJson != null && e.DataJson.Contains(needle));
        }
        var from = ParseDate(query.From, "from");
        var to = ParseDate(query.To, "to");
        if (from is not null)
        {
            var start = StartOfDayUtc(from.Value);
            events = events.Where(e => e.At >= start);
        }
        if (to is not null)
        {
            var end = StartOfDayUtc(to.Value.AddDays(1));
            events = events.Where(e => e.At < end);
        }
        if (query.ChangesOnly == true)
        {
            events = events.Where(e => e.DataJson != null && e.DataJson != "" && e.DataJson != "[]");
        }
        if (!string.IsNullOrWhiteSpace(query.Q))
        {
            var term = query.Q.Trim();
            var contractIds = await _db.Contracts.AsNoTracking()
                .Where(c => c.ContractNo.Contains(term) || c.Title.Contains(term))
                .Select(c => c.Id)
                .Take(500)
                .ToListAsync(cancellationToken);
            var nullableIds = contractIds.Select(id => (Guid?)id).ToList();
            // The change data is stored as JSON, so it is searched in the form it was written in:
            // "Kjær" is stored as "Kj\u00E6r". A word that is also part of the JSON itself (a key
            // such as "new" or "label", a type such as "date") is searched with those parts removed,
            // so it only matches labels and values, not every event that has changes.
            var stored = StoredForm(term);
            if (IsStructural(term))
            {
                events = events.Where(e =>
                    e.Text.Contains(term)
                    || (e.Subject != null && e.Subject.Contains(term))
                    || (e.DataJson != null && e.DataJson
                        .Replace("\"type\":\"datetime\"", "")
                        .Replace("\"type\":\"date\"", "")
                        .Replace("\"type\":\"text\"", "")
                        .Replace("\"type\":\"number\"", "")
                        .Replace("\"type\":\"money\"", "")
                        .Replace("\"type\":\"bool\"", "")
                        .Replace("\"type\":\"ref\"", "")
                        .Replace("\"type\":\"list\"", "")
                        .Replace("\"field\":", "")
                        .Replace("\"label\":", "")
                        .Replace("\"old\":", "")
                        .Replace("\"new\":", "")
                        .Replace("\"currency\":", "")
                        .Contains(stored))
                    || nullableIds.Contains(e.ContractId));
            }
            else
            {
                events = events.Where(e =>
                    e.Text.Contains(term)
                    || (e.Subject != null && e.Subject.Contains(term))
                    || (e.DataJson != null && e.DataJson.Contains(stored))
                    || nullableIds.Contains(e.ContractId));
            }
        }
        return events;
    }

    /// <summary>The parts of the stored change data that are JSON, not content: keys and type names.</summary>
    private static readonly string[] StructuralWords =
    {
        "field", "label", "old", "new", "type", "currency",
        AuditFormat.TypeText, AuditFormat.TypeDate, AuditFormat.TypeDateTime, AuditFormat.TypeNumber,
        AuditFormat.TypeMoney, AuditFormat.TypeBool, AuditFormat.TypeRef, AuditFormat.TypeList
    };

    /// <summary>True when a search term could match the JSON around the values instead of a value ("new", "date", "abel").</summary>
    public static bool IsStructural(string term) =>
        StructuralWords.Any(word => word.Contains(term, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// A search term as it appears inside the stored change data: escaped exactly as JsonDefaults
    /// writes a string (non-ASCII letters as \uXXXX, quotes and backslashes escaped), without the
    /// surrounding quotes.
    /// </summary>
    public static string StoredForm(string term)
    {
        var json = JsonDefaults.Write(term);
        return json.Length >= 2 ? json.Substring(1, json.Length - 2) : term;
    }

    private async Task<List<AuditEventDto>> ToDtosAsync(List<AuditEvent> events, CancellationToken cancellationToken)
    {
        var contractIds = events.Where(e => e.ContractId is not null).Select(e => e.ContractId!.Value).Distinct().ToList();
        var contracts = new Dictionary<Guid, (string No, string Title)>();
        // In slices, so the id list of a large export stays within the parameter limits of SQL Server.
        for (var offset = 0; offset < contractIds.Count; offset += 500)
        {
            var slice = contractIds.Skip(offset).Take(500).ToList();
            foreach (var row in await _db.Contracts.AsNoTracking().Where(c => slice.Contains(c.Id)).Select(c => new { c.Id, c.ContractNo, c.Title }).ToListAsync(cancellationToken))
            {
                contracts[row.Id] = (row.ContractNo, row.Title);
            }
        }
        return events.Select(e => ToDto(e, contracts)).ToList();
    }

    public static AuditEventDto ToDto(AuditEvent e, IReadOnlyDictionary<Guid, (string No, string Title)> contracts)
    {
        var known = e.ContractId is not null && contracts.ContainsKey(e.ContractId.Value);
        return new AuditEventDto
        {
            Id = e.Id,
            At = e.At,
            Who = e.UserName,
            UserId = e.UserId,
            Action = e.Action,
            ActionLabel = AuditCatalog.LabelOf(e.Action),
            Area = string.IsNullOrEmpty(e.Area) ? AuditCatalog.AreaOf(e.Action) : e.Area!,
            ContractId = e.ContractId,
            ContractNo = known ? contracts[e.ContractId!.Value].No : null,
            ContractTitle = known ? contracts[e.ContractId!.Value].Title : null,
            Subject = string.IsNullOrWhiteSpace(e.Subject) ? null : e.Subject,
            Text = e.Text,
            Changes = AuditFormat.Read(e.DataJson)
        };
    }

    public async Task<PagedDto<AuditEventDto>> QueryAsync(AuditQuery query, CancellationToken cancellationToken = default)
    {
        query ??= new AuditQuery();
        var page = Math.Max(1, query.Page ?? 1);
        var pageSize = Math.Clamp(query.PageSize ?? 50, 1, 200);
        var events = await FilterAsync(query, cancellationToken);
        var total = await events.CountAsync(cancellationToken);
        var rows = await events
            .OrderByDescending(e => e.At)
            .ThenBy(e => e.Id)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(cancellationToken);
        return new PagedDto<AuditEventDto>
        {
            Items = await ToDtosAsync(rows, cancellationToken),
            Total = total,
            Page = page,
            PageSize = pageSize
        };
    }

    /// <summary>The distinct actions, change fields (from the newest 5000 events with changes) and acting users in the log.</summary>
    public async Task<AuditFacetsDto> FacetsAsync(CancellationToken cancellationToken = default)
    {
        var result = new AuditFacetsDto();
        var actions = await _db.AuditEvents.AsNoTracking().Select(e => e.Action).Distinct().ToListAsync(cancellationToken);
        result.Actions = actions
            .Select(a => new AuditActionFacetDto { Value = a, Label = AuditCatalog.LabelOf(a), Area = AuditCatalog.AreaOf(a) })
            .OrderBy(a => a.Label, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var users = await _db.AuditEvents.AsNoTracking()
            .Where(e => e.UserId != null)
            .Select(e => new { e.UserId, e.UserName })
            .Distinct()
            .ToListAsync(cancellationToken);
        var currentNames = (await _db.Users.AsNoTracking().Select(u => new { u.Id, u.Name }).ToListAsync(cancellationToken)).ToDictionary(u => u.Id, u => u.Name);
        result.Users = users
            .GroupBy(u => u.UserId!.Value)
            .Select(g => new AuditUserFacetDto { Id = g.Key, Name = currentNames.TryGetValue(g.Key, out var name) ? name : g.First().UserName })
            .OrderBy(u => u.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var data = await _db.AuditEvents.AsNoTracking()
            .Where(e => e.DataJson != null && e.DataJson != "" && e.DataJson != "[]")
            .OrderByDescending(e => e.At)
            .Select(e => e.DataJson)
            .Take(5000)
            .ToListAsync(cancellationToken);
        var fields = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var json in data)
        {
            foreach (var change in AuditFormat.Read(json))
            {
                if (!fields.ContainsKey(change.Field))
                {
                    // The label without a row prefix ("Mette Holm: Roles" -> "Roles").
                    var label = change.Label;
                    var cut = label.LastIndexOf(": ", StringComparison.Ordinal);
                    fields[change.Field] = cut >= 0 && cut + 2 < label.Length ? label.Substring(cut + 2) : label;
                }
            }
        }
        result.Fields = fields
            .Select(f => new AuditFieldFacetDto { Value = f.Key, Label = f.Value })
            .OrderBy(f => f.Label, StringComparer.OrdinalIgnoreCase)
            .ToList();
        return result;
    }

    /// <summary>A cell of the audit export: always quoted, with the formula-injection guard of the contract export.</summary>
    public static string Cell(string? value)
    {
        var text = value ?? "";
        if (text.Length > 0 && "=+-@\t\r".IndexOf(text[0]) >= 0)
        {
            text = "'" + text;
        }
        return "\"" + text.Replace("\"", "\"\"") + "\"";
    }

    public static readonly string[] ExportHeaders = { "When", "User", "Area", "Action", "Document no", "Document", "Subject", "Field", "From", "To", "Text" };

    /// <summary>CSV (UTF-8 with BOM, ";" separated, CRLF): one row per change; an event without changes gives one row.</summary>
    public async Task<byte[]> ExportCsvAsync(AuditQuery query, CancellationToken cancellationToken = default)
    {
        query ??= new AuditQuery();
        var events = await FilterAsync(query, cancellationToken);
        var rows = await events.OrderByDescending(e => e.At).ThenBy(e => e.Id).Take(MaxExportRows).ToListAsync(cancellationToken);
        var dtos = await ToDtosAsync(rows, cancellationToken);
        var csv = new StringBuilder();
        csv.Append(string.Join(";", ExportHeaders.Select(Cell))).Append("\r\n");
        var written = 0;
        foreach (var item in dtos)
        {
            var common = new[]
            {
                AuditFormat.DateTimeText(item.At), item.Who, item.Area, item.ActionLabel, item.ContractNo ?? "", item.ContractTitle ?? "", item.Subject ?? ""
            };
            if (item.Changes.Count == 0)
            {
                csv.Append(string.Join(";", common.Concat(new[] { "", "", "", item.Text }).Select(Cell))).Append("\r\n");
                written++;
            }
            else
            {
                foreach (var change in item.Changes)
                {
                    csv.Append(string.Join(";", common.Concat(new[] { change.Label, change.From ?? "", change.To ?? "", item.Text }).Select(Cell))).Append("\r\n");
                    written++;
                    if (written >= MaxExportRows)
                    {
                        break;
                    }
                }
            }
            if (written >= MaxExportRows)
            {
                break;
            }
        }
        return ContractQueryService.WithBom(csv.ToString());
    }

    public string ExportFileName() => "audit-log-" + _clock.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + ".csv";
}
