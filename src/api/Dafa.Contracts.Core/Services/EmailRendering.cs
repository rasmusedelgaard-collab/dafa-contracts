using System.Globalization;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Dafa.Contracts.Core.Abstractions;
using Dafa.Contracts.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace Dafa.Contracts.Core.Services;

/// <summary>One row of the facts table of an e-mail.</summary>
public sealed record EmailFact(string Label, string Value);

/// <summary>Everything the e-mail layout needs. Every text here is PLAIN text; the layout encodes it.</summary>
public sealed class EmailModel
{
    public string AppName { get; set; } = "DAFADocs";
    public string Subject { get; set; } = "";
    /// <summary>The rendered body: plain text. A blank line starts a new paragraph, a newline a new line.</summary>
    public string Body { get; set; } = "";
    /// <summary>Absolute address of the contract (or page) the message is about; null = no button.</summary>
    public string? ActionUrl { get; set; }
    public string ActionLabel { get; set; } = "Open in DAFADocs";
    public List<EmailFact> Facts { get; set; } = new();
    /// <summary>"You receive this e-mail because ...": the part after "because".</summary>
    public string Reason { get; set; } = "of your notification settings";
    /// <summary>Absolute address of the user's notification settings; null = no link.</summary>
    public string? PreferencesUrl { get; set; }
    /// <summary>True when the organisation's logo is sent with the message (as the inline part cid:dafa-logo).</summary>
    public bool HasLogo { get; set; }
}

/// <summary>The two parts of an e-mail, and the logo that travels with the HTML part.</summary>
public sealed class RenderedEmail
{
    public string Subject { get; set; } = "";
    public string Html { get; set; } = "";
    public string Text { get; set; } = "";
    public byte[]? LogoContent { get; set; }
    public string? LogoContentType { get; set; }
}

/// <summary>
/// Release 5: the branded HTML e-mail (CONTRACT_V5 section 6.1) and its plain-text alternative.
/// Safe by construction: the layout is fixed markup written here; every value that comes from a
/// user, a contract or an administrator's template is plain text and is HTML-encoded on its way
/// in (WebUtility.HtmlEncode); the only links are http(s) addresses, encoded as attributes.
/// No script, no form, no external resource: styles are inline, the layout is tables, and the
/// logo is the inline part "cid:dafa-logo" of the same message (never a remote address, so there
/// is nothing a mail client has to fetch and nothing that can track the reader).
/// </summary>
public static class EmailLayout
{
    public const string LogoContentId = "dafa-logo";
    public const string LogoSource = "cid:" + LogoContentId;
    /// <summary>The brand colour of the header band and the button (the app's primary colour).</summary>
    public const string BrandColor = "#00456c";

    private const string Font = "font-family:'Segoe UI',Helvetica,Arial,sans-serif;";

    private static readonly Regex UrlPattern = new(@"https?://[^\s<>""']+", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, TimeSpan.FromSeconds(2));

    public static string Encode(string? text) => WebUtility.HtmlEncode(text ?? "");

    /// <summary>Only absolute http and https addresses become links or buttons.</summary>
    public static bool IsSafeUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            return false;
        }
        return uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps;
    }

    /// <summary>One line of plain text as HTML: encoded, with http(s) addresses as links.</summary>
    private static string LineToHtml(string line)
    {
        var html = new StringBuilder();
        var position = 0;
        List<Match> matches;
        try
        {
            // Materialised here, so a pattern time-out is caught and the line is simply shown without links.
            matches = UrlPattern.Matches(line).Cast<Match>().ToList();
        }
        catch (RegexMatchTimeoutException)
        {
            return Encode(line);
        }
        foreach (var match in matches)
        {
            var url = match.Value;
            // Sentence punctuation after an address is not part of it.
            while (url.Length > 0 && ".,;:!?)".IndexOf(url[url.Length - 1]) >= 0)
            {
                url = url.Substring(0, url.Length - 1);
            }
            if (!IsSafeUrl(url))
            {
                continue;
            }
            html.Append(Encode(line.Substring(position, match.Index - position)));
            html.Append("<a href=\"").Append(Encode(url)).Append("\" style=\"color:").Append(BrandColor).Append(";text-decoration:underline;\">")
                .Append(Encode(url)).Append("</a>");
            position = match.Index + url.Length;
        }
        html.Append(Encode(line.Substring(position)));
        return html.ToString();
    }

    /// <summary>Plain text as paragraphs: a blank line starts a new paragraph, a single newline is a line break.</summary>
    public static string BodyToHtml(string? body)
    {
        var text = (body ?? "").Replace("\r\n", "\n").Replace('\r', '\n').Trim();
        var html = new StringBuilder();
        foreach (var paragraph in Regex.Split(text, @"\n[ \t]*\n+"))
        {
            if (paragraph.Trim().Length == 0)
            {
                continue;
            }
            var lines = paragraph.Split('\n').Select(l => LineToHtml(l.TrimEnd()));
            html.Append("<p style=\"margin:0 0 14px 0;").Append(Font).Append("font-size:15px;line-height:22px;color:#1d2733;\">")
                .Append(string.Join("<br>", lines)).Append("</p>");
        }
        return html.ToString();
    }

    public static RenderedEmail Render(EmailModel model)
    {
        var appName = string.IsNullOrWhiteSpace(model.AppName) ? "DAFADocs" : model.AppName.Trim();
        var actionUrl = IsSafeUrl(model.ActionUrl) ? model.ActionUrl : null;
        var preferencesUrl = IsSafeUrl(model.PreferencesUrl) ? model.PreferencesUrl : null;
        var facts = model.Facts.Where(f => !string.IsNullOrWhiteSpace(f.Value)).ToList();

        var html = new StringBuilder();
        html.Append("<!DOCTYPE html>\n<html lang=\"en\">\n<head>\n<meta charset=\"utf-8\">\n")
            .Append("<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">\n")
            .Append("<meta name=\"color-scheme\" content=\"light\">\n<meta name=\"supported-color-schemes\" content=\"light\">\n")
            .Append("<title>").Append(Encode(model.Subject)).Append("</title>\n</head>\n")
            .Append("<body style=\"margin:0;padding:0;background-color:#f4f6f9;\">\n")
            .Append("<table role=\"presentation\" width=\"100%\" cellpadding=\"0\" cellspacing=\"0\" border=\"0\" style=\"background-color:#f4f6f9;\">\n<tr><td align=\"center\" style=\"padding:24px 12px;\">\n")
            .Append("<table role=\"presentation\" width=\"600\" cellpadding=\"0\" cellspacing=\"0\" border=\"0\" style=\"width:100%;max-width:600px;background-color:#ffffff;border:1px solid #e3e8ee;\">\n");

        // Header band: the logo when there is one, and the app name.
        html.Append("<tr><td style=\"background-color:").Append(BrandColor).Append(";padding:18px 28px;\">")
            .Append("<table role=\"presentation\" cellpadding=\"0\" cellspacing=\"0\" border=\"0\"><tr>");
        if (model.HasLogo)
        {
            html.Append("<td style=\"padding-right:14px;vertical-align:middle;\"><img src=\"").Append(LogoSource)
                .Append("\" alt=\"\" height=\"32\" style=\"display:block;height:32px;max-width:180px;border:0;background-color:#ffffff;padding:4px;\"></td>");
        }
        html.Append("<td style=\"vertical-align:middle;").Append(Font).Append("font-size:17px;font-weight:bold;color:#ffffff;\">")
            .Append(Encode(appName)).Append("</td></tr></table></td></tr>\n");

        // Heading and body.
        html.Append("<tr><td style=\"padding:28px 28px 8px 28px;\">")
            .Append("<h1 style=\"margin:0 0 16px 0;").Append(Font).Append("font-size:21px;line-height:28px;font-weight:bold;color:#1d2733;\">")
            .Append(Encode(model.Subject)).Append("</h1>\n")
            .Append(BodyToHtml(model.Body))
            .Append("</td></tr>\n");

        // Key facts.
        if (facts.Count > 0)
        {
            html.Append("<tr><td style=\"padding:4px 28px 12px 28px;\">")
                .Append("<table role=\"presentation\" width=\"100%\" cellpadding=\"0\" cellspacing=\"0\" border=\"0\" style=\"border:1px solid #e3e8ee;\">\n");
            for (var i = 0; i < facts.Count; i++)
            {
                var border = i == 0 ? "" : "border-top:1px solid #e3e8ee;";
                html.Append("<tr><td width=\"36%\" style=\"").Append(border).Append("padding:9px 12px;background-color:#f4f6f9;").Append(Font)
                    .Append("font-size:13px;color:#5b6672;vertical-align:top;\">").Append(Encode(facts[i].Label)).Append("</td>")
                    .Append("<td style=\"").Append(border).Append("padding:9px 12px;").Append(Font)
                    .Append("font-size:14px;color:#1d2733;vertical-align:top;\">").Append(Encode(facts[i].Value)).Append("</td></tr>\n");
            }
            html.Append("</table></td></tr>\n");
        }

        // Button.
        if (actionUrl is not null)
        {
            html.Append("<tr><td style=\"padding:10px 28px 26px 28px;\">")
                .Append("<table role=\"presentation\" cellpadding=\"0\" cellspacing=\"0\" border=\"0\"><tr><td style=\"background-color:").Append(BrandColor)
                .Append(";border-radius:8px;\"><a href=\"").Append(Encode(actionUrl)).Append("\" style=\"display:inline-block;padding:11px 22px;").Append(Font)
                .Append("font-size:15px;font-weight:bold;color:#ffffff;text-decoration:none;\">").Append(Encode(model.ActionLabel)).Append("</a></td></tr></table>")
                .Append("</td></tr>\n");
        }
        else
        {
            html.Append("<tr><td style=\"padding:0 28px 14px 28px;font-size:1px;line-height:1px;\">&nbsp;</td></tr>\n");
        }

        // Footer: why you got this, and where to change it.
        html.Append("<tr><td style=\"padding:16px 28px 20px 28px;border-top:1px solid #e3e8ee;").Append(Font)
            .Append("font-size:12px;line-height:18px;color:#5b6672;\">")
            .Append("You receive this e-mail because ").Append(Encode(model.Reason.TrimEnd('.'))).Append(". ");
        if (preferencesUrl is not null)
        {
            html.Append("<a href=\"").Append(Encode(preferencesUrl)).Append("\" style=\"color:").Append(BrandColor)
                .Append(";text-decoration:underline;\">Change your notification settings</a>");
        }
        else
        {
            html.Append("You can change this under My settings in ").Append(Encode(appName)).Append('.');
        }
        html.Append("<br>Sent by ").Append(Encode(appName)).Append(". Please do not reply to this message.")
            .Append("</td></tr>\n</table>\n</td></tr>\n</table>\n</body>\n</html>\n");

        // The plain-text alternative.
        var text = new StringBuilder();
        text.Append(model.Subject.Trim()).Append("\r\n\r\n");
        text.Append((model.Body ?? "").Replace("\r\n", "\n").Replace('\r', '\n').Trim().Replace("\n", "\r\n")).Append("\r\n");
        if (facts.Count > 0)
        {
            text.Append("\r\n");
            foreach (var fact in facts)
            {
                text.Append(fact.Label).Append(": ").Append(fact.Value).Append("\r\n");
            }
        }
        if (actionUrl is not null)
        {
            text.Append("\r\n").Append(model.ActionLabel).Append(": ").Append(actionUrl).Append("\r\n");
        }
        text.Append("\r\n-- \r\nYou receive this e-mail because ").Append(model.Reason.TrimEnd('.')).Append(".\r\n");
        if (preferencesUrl is not null)
        {
            text.Append("Change your notification settings: ").Append(preferencesUrl).Append("\r\n");
        }
        text.Append("Sent by ").Append(appName).Append(".\r\n");

        return new RenderedEmail { Subject = model.Subject, Html = html.ToString(), Text = text.ToString() };
    }

    /// <summary>
    /// The stored HTML with the logo part inlined as a data: address, for showing a message in the
    /// administration (a sandboxed frame cannot resolve cid:). Without a logo the reference becomes a
    /// transparent pixel, so nothing is ever fetched.
    /// </summary>
    public static string InlineLogo(string html, byte[]? logo, string? contentType)
    {
        if (string.IsNullOrEmpty(html) || html.IndexOf(LogoSource, StringComparison.Ordinal) < 0)
        {
            return html ?? "";
        }
        var source = logo is not null && logo.Length > 0 && !string.IsNullOrEmpty(contentType)
            ? "data:" + contentType + ";base64," + Convert.ToBase64String(logo)
            : "data:image/gif;base64,R0lGODlhAQABAAAAACH5BAEKAAEALAAAAAABAAEAAAICTAEAOw==";
        return html.Replace(LogoSource, source, StringComparison.Ordinal);
    }

    /// <summary>
    /// A complete MIME message: multipart/alternative (text/plain, then text/html), wrapped in
    /// multipart/related with the logo as an inline part when there is one. Bodies are base64, so
    /// any character and any line length is safe.
    /// </summary>
    public static string BuildMime(string from, string to, string subject, RenderedEmail email, string messageId, DateTime sentAtUtc)
    {
        var alternative = "alt_" + Guid.NewGuid().ToString("N");
        var related = "rel_" + Guid.NewGuid().ToString("N");
        var hasLogo = email.LogoContent is not null && email.LogoContent.Length > 0 && !string.IsNullOrEmpty(email.LogoContentType)
            && email.Html.IndexOf(LogoSource, StringComparison.Ordinal) >= 0;
        var mime = new StringBuilder();
        mime.Append("MIME-Version: 1.0\r\n");
        mime.Append("Date: ").Append(sentAtUtc.ToString("ddd, dd MMM yyyy HH:mm:ss", CultureInfo.InvariantCulture)).Append(" +0000\r\n");
        mime.Append("Message-ID: <").Append(HeaderValue(messageId)).Append(">\r\n");
        mime.Append("From: ").Append(HeaderValue(from)).Append("\r\n");
        mime.Append("To: ").Append(HeaderValue(to)).Append("\r\n");
        mime.Append("Subject: ").Append(EncodedWord(subject)).Append("\r\n");
        if (hasLogo)
        {
            mime.Append("Content-Type: multipart/related; boundary=\"").Append(related).Append("\"; type=\"multipart/alternative\"\r\n\r\n");
            mime.Append("--").Append(related).Append("\r\n");
        }
        mime.Append("Content-Type: multipart/alternative; boundary=\"").Append(alternative).Append("\"\r\n\r\n");
        mime.Append("--").Append(alternative).Append("\r\n");
        mime.Append("Content-Type: text/plain; charset=utf-8\r\nContent-Transfer-Encoding: base64\r\n\r\n");
        mime.Append(Base64Lines(Encoding.UTF8.GetBytes(email.Text))).Append("\r\n");
        mime.Append("--").Append(alternative).Append("\r\n");
        mime.Append("Content-Type: text/html; charset=utf-8\r\nContent-Transfer-Encoding: base64\r\n\r\n");
        mime.Append(Base64Lines(Encoding.UTF8.GetBytes(email.Html))).Append("\r\n");
        mime.Append("--").Append(alternative).Append("--\r\n");
        if (hasLogo)
        {
            mime.Append("--").Append(related).Append("\r\n");
            mime.Append("Content-Type: ").Append(HeaderValue(email.LogoContentType!)).Append("\r\n");
            mime.Append("Content-Transfer-Encoding: base64\r\nContent-ID: <").Append(LogoContentId).Append(">\r\nContent-Disposition: inline; filename=\"logo\"\r\n\r\n");
            mime.Append(Base64Lines(email.LogoContent!)).Append("\r\n");
            mime.Append("--").Append(related).Append("--\r\n");
        }
        return mime.ToString();
    }

    /// <summary>A header value on one line: no line breaks (header injection), no control characters.</summary>
    private static string HeaderValue(string value)
    {
        var builder = new StringBuilder();
        foreach (var ch in value ?? "")
        {
            builder.Append(char.IsControl(ch) ? ' ' : ch);
        }
        return builder.ToString().Trim();
    }

    /// <summary>RFC 2047 encoded words (UTF-8, base64), in pieces short enough for one header line each.</summary>
    private static string EncodedWord(string value)
    {
        var clean = HeaderValue(value);
        var parts = new List<string>();
        var index = 0;
        while (index < clean.Length)
        {
            var take = Math.Min(30, clean.Length - index);
            // Never split a surrogate pair.
            if (index + take < clean.Length && char.IsHighSurrogate(clean[index + take - 1]))
            {
                take--;
            }
            parts.Add("=?utf-8?B?" + Convert.ToBase64String(Encoding.UTF8.GetBytes(clean.Substring(index, take))) + "?=");
            index += take;
        }
        return parts.Count == 0 ? "" : string.Join("\r\n ", parts);
    }

    private static string Base64Lines(byte[] bytes) => Convert.ToBase64String(bytes, Base64FormattingOptions.InsertLineBreaks);
}

/// <summary>
/// Builds the e-mail for a notification: the app name and logo from the settings, the facts of the
/// contract it is about, the button to the contract (App:BaseUrl) and the footer.
/// </summary>
public class EmailRenderer
{
    private readonly IAppDbContext _db;
    private readonly AppLinks _links;

    public EmailRenderer(IAppDbContext db, AppLinks? links = null)
    {
        _db = db;
        _links = links ?? new AppLinks();
    }

    private string? Absolute(string path)
    {
        var baseUrl = (_links.BaseUrl ?? "").Trim().TrimEnd('/');
        return baseUrl.Length == 0 ? null : baseUrl + path;
    }

    /// <summary>The logo that can travel in an e-mail: the full logo when it is a PNG or JPEG (mail programs do not show SVG or WebP reliably).</summary>
    public async Task<BrandingAsset?> MailLogoAsync(CancellationToken cancellationToken = default)
    {
        var logo = await _db.BrandingAssets.AsNoTracking().FirstOrDefaultAsync(a => a.Kind == BrandingService.FullKind, cancellationToken);
        if (logo is null || logo.Content is null || logo.Content.Length == 0)
        {
            return null;
        }
        return logo.ContentType == LogoRules.Png || logo.ContentType == LogoRules.Jpeg ? logo : null;
    }

    public static string ReasonFor(string eventName) => eventName switch
    {
        NotificationCatalog.NoticeReminder => "you receive the reminders of this document",
        NotificationCatalog.AnnualReview => "you receive the reminders of this document",
        NotificationCatalog.Escalation => "you are the owner of this document and no renewal decision has been recorded",
        NotificationCatalog.ObligationDue => "you are responsible for this task or obligation",
        NotificationCatalog.ApprovalRequested => "an approval is waiting for you",
        NotificationCatalog.ApprovalDelegated => "an approval was handed to you",
        NotificationCatalog.ApprovalDecided => "you are on a document whose approval was decided",
        NotificationCatalog.Mention => "you were mentioned in a comment",
        NotificationCatalog.DataCompletionRequested => "you were asked to complete the data of this document",
        NotificationCatalog.FollowUpRequested => "you are the owner of this document and were asked to follow up on it",
        NotificationCatalog.SignatureRequested => "you were asked to sign this document",
        NotificationCatalog.SignatureCompleted => "you are on a document that has been signed",
        NotificationCatalog.SignatureDeclined => "you are on a document whose signature request was not completed",
        NotificationCatalog.SyncFailed => "you are an administrator",
        NotificationCatalog.ImportFinished => "you are an administrator",
        "Digest" => "you have chosen a daily or weekly summary",
        "StorageProblem" => "you are an administrator",
        _ => "of your role on a document or your notification settings"
    };

    /// <summary>
    /// Renders a message. <paramref name="data"/> carries the event's extra values (deadline, ...);
    /// <paramref name="contract"/> may be given by callers that have it (previews use a sample).
    /// </summary>
    public async Task<RenderedEmail> RenderAsync(
        string kind, string subject, string body, Guid? contractId, IReadOnlyDictionary<string, string>? data,
        CancellationToken cancellationToken = default)
    {
        var settings = await AppSettingsStore.LoadAsync(_db, cancellationToken);
        var eventName = NotificationCatalog.EventFor(kind ?? "");
        var model = new EmailModel
        {
            AppName = settings.AppName,
            Subject = subject ?? "",
            Body = body ?? "",
            Reason = ReasonFor(eventName),
            PreferencesUrl = Absolute("/preferences"),
            ActionLabel = "Open in " + (string.IsNullOrWhiteSpace(settings.AppName) ? "DAFADocs" : settings.AppName)
        };
        if (contractId is not null)
        {
            var id = contractId.Value;
            var contract = _db.Contracts.Local.FirstOrDefault(c => c.Id == id)
                ?? await _db.Contracts.AsNoTracking().FirstOrDefaultAsync(c => c.Id == id, cancellationToken);
            if (contract is not null)
            {
                var entityId = contract.EntityId;
                var entityName = await _db.LegalEntities.AsNoTracking().Where(e => e.Id == entityId).Select(e => e.Name).FirstOrDefaultAsync(cancellationToken);
                model.Facts.Add(new EmailFact("Document no", contract.ContractNo));
                model.Facts.Add(new EmailFact("Document", contract.Title));
                model.Facts.Add(new EmailFact("Counterparty", contract.CounterpartyName));
                model.Facts.Add(new EmailFact("Legal entity", entityName ?? ""));
                var path = NotificationRouting.LinkFor(eventName, contract.Id) ?? "/contracts/" + contract.Id;
                model.ActionUrl = Absolute(path);
                if (path == "/approvals")
                {
                    model.ActionLabel = "Open my approvals";
                }
            }
        }
        if (data is not null && data.TryGetValue("deadline", out var deadline) && !string.IsNullOrWhiteSpace(deadline))
        {
            model.Facts.Add(new EmailFact(eventName is NotificationCatalog.ObligationDue or NotificationCatalog.FollowUpRequested ? "Due" : "Notice deadline", deadline));
        }
        var logo = await MailLogoAsync(cancellationToken);
        model.HasLogo = logo is not null;
        var rendered = EmailLayout.Render(model);
        rendered.LogoContent = logo?.Content;
        rendered.LogoContentType = logo?.ContentType;
        return rendered;
    }

    /// <summary>The preview of an administrator's template with sample values (no database rows needed for the facts).</summary>
    public async Task<RenderedEmail> RenderSampleAsync(string eventName, string subject, string body, IReadOnlyDictionary<string, string> samples, CancellationToken cancellationToken = default)
    {
        var settings = await AppSettingsStore.LoadAsync(_db, cancellationToken);
        string Sample(string key) => samples.TryGetValue(key, out var value) ? value : "";
        var model = new EmailModel
        {
            AppName = settings.AppName,
            Subject = subject ?? "",
            Body = body ?? "",
            Reason = ReasonFor(eventName),
            PreferencesUrl = Absolute("/preferences") ?? "https://contracts.example/preferences",
            ActionLabel = "Open in " + (string.IsNullOrWhiteSpace(settings.AppName) ? "DAFADocs" : settings.AppName)
        };
        var info = NotificationCatalog.Find(eventName);
        if (info is not null && info.Placeholders.Contains("contract.no"))
        {
            model.Facts.Add(new EmailFact("Document no", Sample("contract.no")));
            model.Facts.Add(new EmailFact("Document", Sample("contract.title")));
            model.Facts.Add(new EmailFact("Counterparty", Sample("contract.counterparty")));
            model.Facts.Add(new EmailFact("Legal entity", Sample("contract.entity")));
            model.ActionUrl = Sample("contract.url");
        }
        if (info is not null && info.Placeholders.Contains("deadline"))
        {
            model.Facts.Add(new EmailFact(eventName is NotificationCatalog.ObligationDue or NotificationCatalog.FollowUpRequested ? "Due" : "Notice deadline", Sample("deadline")));
        }
        var logo = await MailLogoAsync(cancellationToken);
        model.HasLogo = logo is not null;
        var rendered = EmailLayout.Render(model);
        rendered.LogoContent = logo?.Content;
        rendered.LogoContentType = logo?.ContentType;
        return rendered;
    }
}
