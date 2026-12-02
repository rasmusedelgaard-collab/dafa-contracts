using System.Net.Http.Headers;
using System.Text;
using Dafa.Contracts.Core.Abstractions;
using Dafa.Contracts.Core.Domain;
using Dafa.Contracts.Core.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Dafa.Contracts.Infrastructure.Providers;

/// <summary>
/// TEST MODE (Notifications:Provider=Outbox). Notifications become rows shown in admin; nothing is sent.
/// Release 5: every row carries the final e-mail (branded HTML and plain-text part, rendered once,
/// here) with status Stored.
/// </summary>
public class OutboxNotifier : INotifier, IMailChannel, IMailResender
{
    protected readonly IAppDbContext Db;
    protected readonly IClock Clock;
    protected readonly EmailRenderer Renderer;

    public OutboxNotifier(IAppDbContext db, IClock clock, AppLinks? links = null)
    {
        Db = db;
        Clock = clock;
        Renderer = new EmailRenderer(db, links);
    }

    /// <summary>The status of a row that has just been recorded: Stored here, Queued where mail is really sent.</summary>
    protected virtual string InitialStatus => OutboxStatus.Stored;

    protected async Task<(OutboxMessage Message, RenderedEmail Email)> AddToOutboxAsync(Notification notification, CancellationToken cancellationToken)
    {
        var recipientId = notification.RecipientId;
        var email = await Db.Users.AsNoTracking()
            .Where(u => u.Id == recipientId)
            .Select(u => u.Email)
            .FirstOrDefaultAsync(cancellationToken);
        var subject = notification.Subject.Length > 400 ? notification.Subject.Substring(0, 400) : notification.Subject;
        var rendered = await Renderer.RenderAsync(notification.Kind, subject, notification.Body, notification.ContractId, notification.Data, cancellationToken);
        var eventName = NotificationCatalog.EventFor(notification.Kind);
        var message = new OutboxMessage
        {
            Id = Guid.NewGuid(),
            CreatedAt = Clock.UtcNow,
            RecipientId = notification.RecipientId,
            RecipientEmail = email ?? "",
            Kind = notification.Kind,
            Subject = subject,
            Body = notification.Body,
            ContractId = notification.ContractId,
            Channel = "Mail",
            Html = rendered.Html,
            TextBody = rendered.Text,
            Event = NotificationCatalog.Find(eventName) is null ? null : eventName,
            Status = InitialStatus
        };
        Db.OutboxMessages.Add(message);
        return (message, rendered);
    }

    public virtual async Task<bool> SendAsync(Notification notification, CancellationToken cancellationToken = default)
    {
        await AddToOutboxAsync(notification, cancellationToken);
        return true;
    }

    /// <summary>A copy of a stored message as a new row (same recipient, subject, HTML and text), pointing at the original.</summary>
    protected OutboxMessage CopyOf(OutboxMessage original)
    {
        var copy = new OutboxMessage
        {
            Id = Guid.NewGuid(),
            CreatedAt = Clock.UtcNow,
            RecipientId = original.RecipientId,
            RecipientEmail = original.RecipientEmail,
            Kind = original.Kind,
            Subject = original.Subject,
            Body = original.Body,
            ContractId = original.ContractId,
            Channel = "Mail",
            Html = original.Html,
            TextBody = original.TextBody,
            Event = original.Event,
            Status = InitialStatus,
            ResentFromId = original.Id
        };
        Db.OutboxMessages.Add(copy);
        return copy;
    }

    /// <summary>
    /// The parts of a stored message. Rows from before release 5 have no HTML: it is rendered now
    /// from the stored plain body, in the layout, and kept on the copy.
    /// </summary>
    protected async Task<RenderedEmail> PartsOfAsync(OutboxMessage message, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(message.Html) || string.IsNullOrEmpty(message.TextBody))
        {
            var rendered = await Renderer.RenderAsync(message.Kind, message.Subject, message.Body, message.ContractId, null, cancellationToken);
            message.Html = rendered.Html;
            message.TextBody = rendered.Text;
            return rendered;
        }
        var logo = await Renderer.MailLogoAsync(cancellationToken);
        return new RenderedEmail
        {
            Subject = message.Subject, Html = message.Html, Text = message.TextBody, LogoContent = logo?.Content, LogoContentType = logo?.ContentType
        };
    }

    public virtual async Task<OutboxMessage> ResendAsync(OutboxMessage original, CancellationToken cancellationToken = default)
    {
        var copy = CopyOf(original);
        await PartsOfAsync(copy, cancellationToken);
        return copy;
    }
}

/// <summary>
/// PRODUCTION MODE (Notifications:Provider=Graph). NOT exercised in the test environment.
/// Sends mail through Microsoft Graph from the mailbox in Notifications:Sender and keeps the
/// outbox row as a log (status Sent and DeliveredAt on success, Failed with the error otherwise).
/// Release 5: the message is sent in MIME format, so it has both parts (text/plain and
/// text/html) and the logo as an inline part.
/// </summary>
public sealed class GraphMailNotifier : OutboxNotifier
{
    private const string GraphScope = "https://graph.microsoft.com/.default";

    private readonly IHttpClientFactory _httpClientFactory;
    private readonly IAccessTokenProvider _tokens;
    private readonly IConfiguration _configuration;
    private readonly ILogger<GraphMailNotifier> _logger;

    public GraphMailNotifier(
        IAppDbContext db, IClock clock, IHttpClientFactory httpClientFactory, IAccessTokenProvider tokens,
        IConfiguration configuration, ILogger<GraphMailNotifier> logger, AppLinks? links = null) : base(db, clock, links)
    {
        _httpClientFactory = httpClientFactory;
        _tokens = tokens;
        _configuration = configuration;
        _logger = logger;
    }

    protected override string InitialStatus => OutboxStatus.Queued;

    /// <summary>Returns false when the mail could not be sent, so the reminder job tries again later.</summary>
    public override async Task<bool> SendAsync(Notification notification, CancellationToken cancellationToken = default)
    {
        var (message, rendered) = await AddToOutboxAsync(notification, cancellationToken);
        return await DeliverAsync(message, rendered, cancellationToken);
    }

    public override async Task<OutboxMessage> ResendAsync(OutboxMessage original, CancellationToken cancellationToken = default)
    {
        var copy = CopyOf(original);
        var parts = await PartsOfAsync(copy, cancellationToken);
        await DeliverAsync(copy, parts, cancellationToken);
        return copy;
    }

    private async Task<bool> DeliverAsync(OutboxMessage message, RenderedEmail rendered, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(message.RecipientEmail))
        {
            // Nobody to send to; retrying would not help.
            message.Status = OutboxStatus.Failed;
            message.Error = "The recipient has no e-mail address.";
            return true;
        }

        message.Attempts++;
        try
        {
            var sender = _configuration["Notifications:Sender"];
            if (string.IsNullOrWhiteSpace(sender))
            {
                throw new InvalidOperationException("Notifications:Sender must be configured.");
            }
            var host = sender.Contains('@') ? sender.Substring(sender.IndexOf('@') + 1) : "dafa-contracts.local";
            var mime = EmailLayout.BuildMime(sender, message.RecipientEmail, message.Subject, rendered, message.Id.ToString("N") + "@" + host, Clock.UtcNow);

            var client = _httpClientFactory.CreateClient("graph-mail");
            var token = await _tokens.GetTokenAsync(GraphScope, cancellationToken);
            using var request = new HttpRequestMessage(
                HttpMethod.Post, "https://graph.microsoft.com/v1.0/users/" + Uri.EscapeDataString(sender) + "/sendMail");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            // Graph takes a whole MIME message as base64 text with Content-Type text/plain.
            request.Content = new StringContent(Convert.ToBase64String(Encoding.UTF8.GetBytes(mime)), Encoding.ASCII, "text/plain");
            using var response = await client.SendAsync(request, cancellationToken);
            response.EnsureSuccessStatusCode();
            message.DeliveredAt = Clock.UtcNow;
            message.Status = OutboxStatus.Sent;
            message.Error = null;
            return true;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            // The outbox row stays without DeliveredAt so the failure is visible in admin.
            _logger.LogError(ex, "Sending mail to {Recipient} failed", message.RecipientEmail);
            message.Status = OutboxStatus.Failed;
            message.Error = ex.Message.Length > 1000 ? ex.Message.Substring(0, 1000) : ex.Message;
            return false;
        }
    }
}
