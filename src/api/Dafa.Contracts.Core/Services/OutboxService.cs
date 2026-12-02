using System.Globalization;
using Dafa.Contracts.Core.Abstractions;
using Dafa.Contracts.Core.Common;
using Dafa.Contracts.Core.Domain;
using Dafa.Contracts.Core.Dtos;
using Microsoft.EntityFrameworkCore;

namespace Dafa.Contracts.Core.Services;

/// <summary>
/// Release 5: the administrators' view of the e-mails the app has produced (CONTRACT_V5 section
/// 6.3): a paged, filterable list, one message with its HTML and text parts, and "send again".
/// The API host restricts every route that uses this to role Admin; the HTML is only ever
/// returned inside JSON (the UI shows it in a sandboxed frame), never as a page of its own.
/// </summary>
public class OutboxService
{
    private readonly IAppDbContext _db;
    private readonly IClock _clock;
    private readonly AuditService _audit;
    private readonly IMailResender _resender;
    private readonly EmailRenderer _renderer;
    private readonly string _sender;

    public OutboxService(IAppDbContext db, IClock clock, AuditService audit, IMailResender resender, AppLinks? links = null, string? sender = null)
    {
        _db = db;
        _clock = clock;
        _audit = audit;
        _resender = resender;
        _renderer = new EmailRenderer(db, links);
        _sender = sender ?? "";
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

    /// <summary>The event of a row for the API: its notification event, Digest, or Other.</summary>
    public static string EventOf(OutboxMessage message)
    {
        if (!string.IsNullOrEmpty(message.Event) && NotificationCatalog.Find(message.Event) is not null)
        {
            return message.Event!;
        }
        var fromKind = NotificationCatalog.EventFor(message.Kind ?? "");
        if (NotificationCatalog.Find(fromKind) is not null)
        {
            return fromKind;
        }
        return message.Kind == "Digest" ? "Digest" : "Other";
    }

    public static string EventLabel(string eventName, string? kind)
    {
        if (eventName == "Digest") return "Digest";
        if (eventName == "Other") return string.IsNullOrWhiteSpace(kind) ? "Other" : TemplateCatalog.LabelFor(kind);
        return NotificationCatalog.Find(eventName)?.Label ?? eventName;
    }

    /// <summary>Stored status for the API. Rows from before release 5 say Stored; a delivery time means they were sent.</summary>
    public static string StatusOf(OutboxMessage message)
    {
        if (message.Status == OutboxStatus.Failed || message.Status == OutboxStatus.Queued || message.Status == OutboxStatus.Sent)
        {
            return message.Status;
        }
        return message.DeliveredAt is not null ? OutboxStatus.Sent : OutboxStatus.Stored;
    }

    private static void Fill(OutboxItemDto dto, OutboxMessage message, string recipientName, string? contractNo)
    {
        var eventName = EventOf(message);
        dto.Id = message.Id;
        dto.CreatedAt = message.CreatedAt;
        dto.SentAt = message.DeliveredAt;
        dto.RecipientId = message.RecipientId;
        dto.RecipientName = recipientName;
        dto.RecipientEmail = message.RecipientEmail;
        dto.Subject = message.Subject;
        dto.Event = eventName;
        dto.EventLabel = EventLabel(eventName, message.Kind);
        dto.Status = StatusOf(message);
        dto.Error = string.IsNullOrWhiteSpace(message.Error) ? null : message.Error;
        dto.Channel = "Email";
        dto.ContractId = message.ContractId;
        dto.ContractNo = contractNo;
        dto.ResentFromId = message.ResentFromId;
    }

    /// <summary>E-mail rows only: Teams rows of earlier releases are left out.</summary>
    private IQueryable<OutboxMessage> Mail() => _db.OutboxMessages.AsNoTracking().Where(m => m.Channel == null || m.Channel != "Teams");

    public async Task<PagedDto<OutboxItemDto>> ListAsync(OutboxQuery query, CancellationToken cancellationToken = default)
    {
        query ??= new OutboxQuery();
        var page = Math.Max(1, query.Page ?? 1);
        var pageSize = Math.Clamp(query.PageSize ?? 25, 1, 100);
        var messages = Mail();

        if (!string.IsNullOrWhiteSpace(query.Status))
        {
            var status = query.Status.Trim();
            if (!OutboxStatus.All.Contains(status))
            {
                throw new InputValidationException("status", "Use Queued, Sent, Failed or Stored.");
            }
            if (status == OutboxStatus.Sent)
            {
                messages = messages.Where(m => m.Status == OutboxStatus.Sent || (m.Status == OutboxStatus.Stored && m.DeliveredAt != null));
            }
            else if (status == OutboxStatus.Stored)
            {
                messages = messages.Where(m => m.Status == OutboxStatus.Stored && m.DeliveredAt == null);
            }
            else
            {
                messages = messages.Where(m => m.Status == status);
            }
        }
        if (!string.IsNullOrWhiteSpace(query.Event))
        {
            var eventName = query.Event.Trim();
            if (eventName == "Digest")
            {
                messages = messages.Where(m => m.Kind == "Digest");
            }
            else if (eventName == "Other")
            {
                var known = NotificationCatalog.All.Select(e => e.Event).ToList();
                var knownKinds = known.Concat(new[] { "Digest", ContractCalculations.ObligationKind, "ApprovalRejected", "ApprovalCompleted" }).ToList();
                messages = messages.Where(m => (m.Event == null || !known.Contains(m.Event)) && !knownKinds.Contains(m.Kind) && !m.Kind.StartsWith("Notice"));
            }
            else if (NotificationCatalog.Find(eventName) is null)
            {
                throw new InputValidationException("event", "Unknown event.");
            }
            else
            {
                // Rows from before release 5 have no event column: their kind tells.
                var kinds = new List<string> { eventName };
                if (eventName == NotificationCatalog.ObligationDue) kinds.Add(ContractCalculations.ObligationKind);
                if (eventName == NotificationCatalog.ApprovalDecided) { kinds.Add("ApprovalRejected"); kinds.Add("ApprovalCompleted"); }
                var notice = eventName == NotificationCatalog.NoticeReminder;
                messages = messages.Where(m => m.Event == eventName || (m.Event == null && (kinds.Contains(m.Kind) || (notice && m.Kind.StartsWith("Notice")))));
            }
        }
        var from = ParseDate(query.From, "from");
        var to = ParseDate(query.To, "to");
        if (from is not null)
        {
            // Days are business-time-zone days, as in the audit log (the UI shows local times).
            var start = AuditLogService.StartOfDayUtc(from.Value);
            messages = messages.Where(m => m.CreatedAt >= start);
        }
        if (to is not null)
        {
            var end = AuditLogService.StartOfDayUtc(to.Value.AddDays(1));
            messages = messages.Where(m => m.CreatedAt < end);
        }
        if (!string.IsNullOrWhiteSpace(query.Recipient))
        {
            var term = query.Recipient.Trim();
            var userIds = (await _db.Users.AsNoTracking().Where(u => u.Name.Contains(term)).Select(u => u.Id).Take(500).ToListAsync(cancellationToken))
                .Select(id => (Guid?)id).ToList();
            messages = messages.Where(m => m.RecipientEmail.Contains(term) || userIds.Contains(m.RecipientId));
        }
        if (!string.IsNullOrWhiteSpace(query.Q))
        {
            var term = query.Q.Trim();
            var userIds = (await _db.Users.AsNoTracking().Where(u => u.Name.Contains(term)).Select(u => u.Id).Take(500).ToListAsync(cancellationToken))
                .Select(id => (Guid?)id).ToList();
            messages = messages.Where(m => m.Subject.Contains(term) || m.RecipientEmail.Contains(term) || userIds.Contains(m.RecipientId));
        }

        var total = await messages.CountAsync(cancellationToken);
        // The list never loads the HTML or text parts.
        var projected = await messages
            .OrderByDescending(m => m.CreatedAt)
            .ThenBy(m => m.Id)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(m => new
            {
                m.Id, m.CreatedAt, m.DeliveredAt, m.RecipientId, m.RecipientEmail, m.Subject, m.Kind, m.Event, m.Status, m.Error,
                m.ContractId, m.ResentFromId, m.Attempts
            })
            .ToListAsync(cancellationToken);
        var rows = projected.Select(m => new OutboxMessage
        {
            Id = m.Id, CreatedAt = m.CreatedAt, DeliveredAt = m.DeliveredAt, RecipientId = m.RecipientId, RecipientEmail = m.RecipientEmail,
            Subject = m.Subject, Kind = m.Kind, Event = m.Event, Status = m.Status, Error = m.Error, ContractId = m.ContractId,
            ResentFromId = m.ResentFromId, Attempts = m.Attempts
        }).ToList();
        var names = await NamesAsync(rows, cancellationToken);
        var numbers = await ContractNumbersAsync(rows, cancellationToken);
        var items = new List<OutboxItemDto>();
        foreach (var row in rows)
        {
            var dto = new OutboxItemDto();
            Fill(dto, row, NameOf(names, row.RecipientId), NumberOf(numbers, row.ContractId));
            items.Add(dto);
        }
        return new PagedDto<OutboxItemDto> { Items = items, Total = total, Page = page, PageSize = pageSize };
    }

    private async Task<Dictionary<Guid, string>> NamesAsync(IEnumerable<OutboxMessage> rows, CancellationToken cancellationToken)
    {
        var ids = rows.Where(r => r.RecipientId is not null).Select(r => r.RecipientId!.Value).Distinct().ToList();
        if (ids.Count == 0)
        {
            return new Dictionary<Guid, string>();
        }
        return (await _db.Users.AsNoTracking().Where(u => ids.Contains(u.Id)).Select(u => new { u.Id, u.Name }).ToListAsync(cancellationToken))
            .ToDictionary(u => u.Id, u => u.Name);
    }

    private async Task<Dictionary<Guid, string>> ContractNumbersAsync(IEnumerable<OutboxMessage> rows, CancellationToken cancellationToken)
    {
        var ids = rows.Where(r => r.ContractId is not null).Select(r => r.ContractId!.Value).Distinct().ToList();
        if (ids.Count == 0)
        {
            return new Dictionary<Guid, string>();
        }
        return (await _db.Contracts.AsNoTracking().Where(c => ids.Contains(c.Id)).Select(c => new { c.Id, c.ContractNo }).ToListAsync(cancellationToken))
            .ToDictionary(c => c.Id, c => c.ContractNo);
    }

    private static string NameOf(Dictionary<Guid, string> names, Guid? id) => id is not null && names.TryGetValue(id.Value, out var name) ? name : "";

    private static string? NumberOf(Dictionary<Guid, string> numbers, Guid? id) => id is not null && numbers.TryGetValue(id.Value, out var number) ? number : null;

    /// <summary>
    /// One message with both parts. A row from before release 5 has no stored HTML: it is rendered
    /// from the stored plain body in the layout, so html is never empty. The logo part (cid:) is
    /// inlined as a data: address for display.
    /// </summary>
    public async Task<OutboxDetailDto> GetAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var message = await Mail().FirstOrDefaultAsync(m => m.Id == id, cancellationToken)
            ?? throw new NotFoundException("Message not found.");
        var html = message.Html;
        var text = message.TextBody;
        if (string.IsNullOrEmpty(html) || string.IsNullOrEmpty(text))
        {
            var rendered = await _renderer.RenderAsync(message.Kind, message.Subject, message.Body, message.ContractId, null, cancellationToken);
            html = string.IsNullOrEmpty(html) ? rendered.Html : html;
            text = string.IsNullOrEmpty(text) ? rendered.Text : text;
        }
        var logo = await _renderer.MailLogoAsync(cancellationToken);
        var names = await NamesAsync(new[] { message }, cancellationToken);
        var numbers = await ContractNumbersAsync(new[] { message }, cancellationToken);
        var recipientName = NameOf(names, message.RecipientId);
        var dto = new OutboxDetailDto
        {
            Html = EmailLayout.InlineLogo(html!, logo?.Content, logo?.ContentType),
            Text = text!,
            Attempts = message.Attempts
        };
        Fill(dto, message, recipientName, NumberOf(numbers, message.ContractId));
        var settings = await AppSettingsStore.LoadAsync(_db, cancellationToken);
        dto.Headers = new OutboxHeadersDto
        {
            From = _sender.Length > 0 ? settings.AppName + " <" + _sender + ">" : settings.AppName,
            To = recipientName.Length > 0 && message.RecipientEmail.Length > 0 ? recipientName + " <" + message.RecipientEmail + ">" : (recipientName.Length > 0 ? recipientName : message.RecipientEmail),
            ReplyTo = null,
            MessageId = dto.Status == OutboxStatus.Sent || dto.Status == OutboxStatus.Failed ? message.Id.ToString("N") : null,
            SentAt = message.DeliveredAt,
            Status = dto.Status,
            Error = dto.Error
        };
        return dto;
    }

    /// <summary>
    /// Sends a stored message again as a NEW row that points at the original. Refused (409) when the
    /// recipient is no longer active or has no e-mail address. Audited as outbox.resent.
    /// </summary>
    public async Task<OutboxItemDto> ResendAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var original = await Mail().FirstOrDefaultAsync(m => m.Id == id, cancellationToken)
            ?? throw new NotFoundException("Message not found.");
        AppUser? recipient = null;
        if (original.RecipientId is not null)
        {
            var recipientId = original.RecipientId.Value;
            recipient = await _db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == recipientId, cancellationToken);
        }
        if (recipient is not null && !recipient.IsActive)
        {
            throw new ConflictException(recipient.Name + " is no longer active.");
        }
        if (string.IsNullOrWhiteSpace(original.RecipientEmail))
        {
            throw new ConflictException((recipient?.Name ?? "The recipient") + " has no e-mail address.");
        }
        var copy = await _resender.ResendAsync(original, cancellationToken);
        var resent = _audit.Record("outbox.resent", "Sent the e-mail \"" + original.Subject + "\" again to " + (recipient?.Name ?? original.RecipientEmail), original.ContractId);
        resent.Subject = "E-mail: " + (original.Subject.Length > 280 ? original.Subject.Substring(0, 280) : original.Subject);
        await _db.SaveChangesAsync(cancellationToken);
        var numbers = await ContractNumbersAsync(new[] { copy }, cancellationToken);
        var dto = new OutboxItemDto();
        Fill(dto, copy, recipient?.Name ?? "", NumberOf(numbers, copy.ContractId));
        return dto;
    }
}
