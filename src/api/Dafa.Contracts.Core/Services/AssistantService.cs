using System.Text.Json;
using Dafa.Contracts.Core.Abstractions;
using Dafa.Contracts.Core.Common;
using Dafa.Contracts.Core.Domain;
using Dafa.Contracts.Core.Dtos;
using Microsoft.EntityFrameworkCore;

namespace Dafa.Contracts.Core.Services;

/// <summary>Assistant settings (AppSettings key "assistant"), with defaults.</summary>
public static class AssistantSettingsStore
{
    public const string Key = "assistant";
    public const int MaxDailyLimit = 1000;

    public static async Task<AssistantSettingsDto> LoadAsync(IAppDbContext db, CancellationToken cancellationToken = default)
    {
        var settings = new AssistantSettingsDto();
        var row = await db.AppSettings.AsNoTracking().FirstOrDefaultAsync(s => s.Key == Key, cancellationToken);
        if (row is null || string.IsNullOrWhiteSpace(row.Value))
        {
            return settings;
        }
        try
        {
            var stored = JsonSerializer.Deserialize<AssistantSettingsDto>(row.Value, JsonDefaults.Options);
            if (stored is not null)
            {
                settings.Enabled = stored.Enabled;
                settings.DailyQuestionLimit = Math.Clamp(stored.DailyQuestionLimit, 0, MaxDailyLimit);
                settings.Roles = Normalize(stored.Roles);
            }
        }
        catch (JsonException)
        {
            // A damaged document falls back to the defaults.
        }
        return settings;
    }

    public static List<string> Normalize(IEnumerable<string>? roles) =>
        (roles ?? Enumerable.Empty<string>())
            .Select(r => AppSettingsStore.Roles.FirstOrDefault(known => string.Equals(known, r?.Trim(), StringComparison.OrdinalIgnoreCase)))
            .Where(r => r is not null)
            .Select(r => r!)
            .Distinct()
            .OrderBy(r => Array.IndexOf(AppSettingsStore.Roles, r))
            .ToList();

    public static bool IsAllowed(AssistantSettingsDto settings, AccessProfile profile) =>
        settings.Roles.Any(name => Enum.TryParse<AppRole>(name, out var role) && profile.HasRole(role));
}

/// <summary>
/// AI assistant, phase 1 (December 2026): answers questions on the register data. The model only
/// sees what <see cref="AssistantTools"/> returns, and those functions run as the signed-in user
/// through the access filter. Read-only: nothing the assistant does changes data. Each question is
/// written to the audit log (action assistant.asked) with the functions used and the contracts returned.
/// </summary>
public class AssistantService
{
    public const string AskedAction = "assistant.asked";
    public const int MaxQuestionLength = 2000;
    public const int MaxHistory = 12;
    public const int MaxRounds = 4;
    public const int MaxCallsPerRound = 4;
    public const int MaxToolResultCharacters = 40000;

    public const string SystemPrompt =
        "You are the assistant in DAFADocs, the contract register of DAFA Group, a Danish manufacturer with nine legal entities. "
        + "Answer questions about the contracts using only the functions provided; never invent contracts, dates or values. "
        + "The functions only return contracts the user is allowed to open; if nothing comes back, say that you found nothing among the contracts they can open. "
        + "Cite every contract you mention by its contract number, e.g. C-2026-0012. "
        + "Answer in the language of the question (Danish or English), briefly and factually: a direct answer first, then a short list if needed. "
        + "Values are in DKK unless stated. Dates as d MMM yyyy. "
        + "You can only read: if asked to change, approve, upload or send something, say where in DAFADocs the user can do it. "
        + "You do not give legal advice: state what the register and the documents say. "
        + "For questions about what a contract says (clauses, terms, obligations in the text), use search_contract_text with words in both Danish and English, "
        + "and read_contract_text for summaries. Quote the passage you rely on briefly and name the contract number and the document (e.g. Appendix 03 – SLA). "
        + "Only the version in force of each document is searched. If the text and the register disagree, say so. "
        + "If documents have no readable text yet, say that the answer may be incomplete.";

    private readonly IAppDbContext _db;
    private readonly ICurrentUser _currentUser;
    private readonly IClock _clock;
    private readonly AuditService _audit;
    private readonly AssistantTools _tools;
    private readonly IAssistantModel _model;

    public AssistantService(IAppDbContext db, ICurrentUser currentUser, IClock clock, AuditService audit, AssistantTools tools, IAssistantModel model)
    {
        _db = db;
        _currentUser = currentUser;
        _clock = clock;
        _audit = audit;
        _tools = tools;
        _model = model;
    }

    public async Task<AssistantStatusDto> StatusAsync(CancellationToken cancellationToken = default)
    {
        var profile = await _currentUser.GetProfileAsync(cancellationToken);
        var settings = await AssistantSettingsStore.LoadAsync(_db, cancellationToken);
        var allowed = AssistantSettingsStore.IsAllowed(settings, profile);
        return new AssistantStatusDto
        {
            Enabled = settings.Enabled,
            Allowed = allowed,
            DailyQuestionLimit = settings.DailyQuestionLimit,
            RemainingToday = settings.DailyQuestionLimit == 0 ? null : Math.Max(0, settings.DailyQuestionLimit - await AskedTodayAsync(profile.UserId, cancellationToken)),
            Provider = _model.Name
        };
    }

    public async Task<AssistantAnswerDto> AskAsync(AssistantAskInput input, CancellationToken cancellationToken = default)
    {
        var profile = await _currentUser.GetProfileAsync(cancellationToken);
        var settings = await AssistantSettingsStore.LoadAsync(_db, cancellationToken);
        if (!settings.Enabled)
        {
            throw new FeatureOffException("The assistant is turned off. An administrator can turn it on in Settings > AI assistant.");
        }
        if (!AssistantSettingsStore.IsAllowed(settings, profile))
        {
            throw new NotPermittedException("The assistant is not turned on for your role.");
        }

        var history = (input?.Messages ?? new List<AssistantChatMessageDto>())
            .Where(m => m is not null && (m.Role == "user" || m.Role == "assistant") && !string.IsNullOrWhiteSpace(m.Content))
            .ToList();
        if (history.Count == 0 || history[^1].Role != "user")
        {
            throw new InputValidationException("messages", "Ask a question.");
        }
        var question = history[^1].Content.Trim();
        if (question.Length > MaxQuestionLength)
        {
            throw new InputValidationException("messages", "Keep the question under " + MaxQuestionLength + " characters.");
        }

        int? remaining = null;
        if (settings.DailyQuestionLimit > 0)
        {
            var asked = await AskedTodayAsync(profile.UserId, cancellationToken);
            if (asked >= settings.DailyQuestionLimit)
            {
                throw new AppException(429, "Daily limit reached",
                    "You have asked " + settings.DailyQuestionLimit + " questions today, which is the daily limit. It resets at midnight (UTC).");
            }
            remaining = settings.DailyQuestionLimit - asked - 1;
        }

        var request = new AssistantModelRequest
        {
            SystemPrompt = SystemPrompt + " Today is " + _clock.Today.ToString("yyyy-MM-dd") + ". The user is " + profile.Name + ".",
            Today = _clock.Today,
            Tools = AssistantTools.Specs(),
            Messages = history.TakeLast(MaxHistory)
                .Select(m => new AssistantModelMessage { Role = m.Role, Content = Cut(m.Content.Trim(), MaxQuestionLength) })
                .ToList()
        };

        var returned = new List<AssistantCitationDto>();
        var functions = new List<string>();
        var digests = new List<string>();
        string? answer = null;
        for (var round = 0; round < MaxRounds && answer is null; round++)
        {
            AssistantModelReply reply;
            try
            {
                reply = await _model.CompleteAsync(request, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex) when (ex is not AppException)
            {
                throw new ExternalCallException("The assistant could not answer right now. Try again in a minute.");
            }

            if (reply.ToolCalls.Count == 0)
            {
                answer = reply.Text;
                break;
            }
            var calls = reply.ToolCalls.Take(MaxCallsPerRound).ToList();
            request.Messages.Add(new AssistantModelMessage { Role = "assistant", Content = reply.Text ?? "", ToolCalls = calls });
            foreach (var call in calls)
            {
                var result = await _tools.RunAsync(call, cancellationToken);
                functions.Add(call.Name);
                digests.Add(result.Digest);
                returned.AddRange(result.Contracts);
                request.Messages.Add(new AssistantModelMessage
                {
                    Role = "tool",
                    ToolCallId = call.Id,
                    Content = Cut(result.Json, MaxToolResultCharacters),
                    Digest = result.Digest
                });
            }
        }
        if (string.IsNullOrWhiteSpace(answer))
        {
            answer = digests.Count > 0 ? string.Join("\n\n", digests) : "I could not find an answer to that.";
        }
        answer = answer.Trim();

        var citations = Cite(answer, returned);
        var data = JsonSerializer.Serialize(new
        {
            provider = _model.Name,
            functions,
            contracts = citations.Select(c => c.ContractNo).ToList()
        }, JsonDefaults.Options);
        var auditEvent = _audit.Record(AskedAction, "Asked the assistant: " + Cut(question.ReplaceLineEndings(" "), 300), null, data);
        auditEvent.Subject = "AI assistant";
        await _db.SaveChangesAsync(cancellationToken);

        return new AssistantAnswerDto { Answer = answer, Citations = citations, RemainingToday = remaining, Provider = _model.Name };
    }

    public Task<AssistantSettingsDto> GetSettingsAsync(CancellationToken cancellationToken = default) =>
        AssistantSettingsStore.LoadAsync(_db, cancellationToken);

    public async Task<AssistantSettingsDto> UpdateSettingsAsync(AssistantSettingsDto input, CancellationToken cancellationToken = default)
    {
        if (input is null) throw new InputValidationException("settings", "Settings are missing.");
        if (input.DailyQuestionLimit < 0 || input.DailyQuestionLimit > AssistantSettingsStore.MaxDailyLimit)
        {
            throw new InputValidationException("dailyQuestionLimit", "The daily limit must be between 0 (no limit) and " + AssistantSettingsStore.MaxDailyLimit + ".");
        }
        var stored = new AssistantSettingsDto
        {
            Enabled = input.Enabled,
            DailyQuestionLimit = input.DailyQuestionLimit,
            Roles = AssistantSettingsStore.Normalize(input.Roles)
        };
        var row = await _db.AppSettings.FirstOrDefaultAsync(s => s.Key == AssistantSettingsStore.Key, cancellationToken);
        if (row is null)
        {
            row = new AppSetting { Key = AssistantSettingsStore.Key };
            _db.AppSettings.Add(row);
        }
        row.Value = JsonDefaults.Write(stored);
        row.UpdatedAt = _clock.UtcNow;
        _audit.Record("settings.assistant", "Updated AI assistant settings: " + (stored.Enabled ? "on" : "off")
            + ", daily limit " + (stored.DailyQuestionLimit == 0 ? "none" : stored.DailyQuestionLimit.ToString())
            + ", roles " + (stored.Roles.Count == 0 ? "none" : string.Join(", ", stored.Roles)));
        await _db.SaveChangesAsync(cancellationToken);
        return stored;
    }

    private async Task<int> AskedTodayAsync(Guid userId, CancellationToken cancellationToken)
    {
        var start = _clock.UtcNow.Date;
        return await _db.AuditEvents.AsNoTracking()
            .CountAsync(e => e.UserId == userId && e.Action == AskedAction && e.At >= start, cancellationToken);
    }

    /// <summary>
    /// The contracts the answer names by number, in the order named; when it names none, the first
    /// ones the functions returned. Only contracts the functions returned (so the caller can open them).
    /// </summary>
    public static List<AssistantCitationDto> Cite(string answer, IReadOnlyList<AssistantCitationDto> returned)
    {
        var distinct = returned.GroupBy(c => c.ContractId).Select(g => g.First()).ToList();
        var named = distinct
            .Select(c => (c, at: answer.IndexOf(c.ContractNo, StringComparison.OrdinalIgnoreCase)))
            .Where(x => x.c.ContractNo.Length > 0 && x.at >= 0)
            .OrderBy(x => x.at)
            .Select(x => x.c)
            .ToList();
        return (named.Count > 0 ? named : distinct).Take(10).ToList();
    }

    private static string Cut(string value, int max) => value.Length <= max ? value : value.Substring(0, max) + "…";
}
