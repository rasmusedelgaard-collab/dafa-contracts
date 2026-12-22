using System.Text.Json;
using System.Text.RegularExpressions;
using Dafa.Contracts.Core.Abstractions;

namespace Dafa.Contracts.Core.Services;

/// <summary>
/// TEST MODE assistant model (Assistant:Provider=Rules, the default). No external calls: picks one
/// function from keywords in the question (English and Danish) and answers with that function's
/// digest. It exists so the chat panel, the access filter, the audit log and the limits can be
/// tried on the test site without an AI service. Answers are mechanical by design.
/// </summary>
public sealed class RuleBasedAssistantModel : IAssistantModel
{
    public const string ProviderName = "Rules";

    public const string HelpText =
        "I can answer questions on the register: notice deadlines and renewals, obligations, approvals, "
        + "contract values, the details of one contract and what the documents say. For example:\n"
        + "- Which contracts have a notice deadline in the next 90 days?\n"
        + "- Which obligations are overdue?\n"
        + "- What is waiting for my approval?\n"
        + "- What is our annual supplier spend by legal entity?\n"
        + "- Show C-2026-0001\n"
        + "- Which contracts have a liability clause?";

    private static readonly Regex ContractNo = new(@"\b[Cc]-\d{4}-\d{3,5}\b", RegexOptions.Compiled);
    private static readonly Regex DaysAhead = new(@"(\d{1,4})\s*(days?|dage?|dagene)\b", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex MonthsAhead = new(@"(\d{1,2})\s*(months?|måned(?:er)?)\b", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex WithName = new(@"\b(?:with|med|from|fra)\s+([A-ZÆØÅ][\w&.\-]*(?:\s+[A-ZÆØÅ][\w&.\-]*){0,3})", RegexOptions.Compiled);

    /// <summary>Words that make a question one about the text of the documents.</summary>
    private static readonly string[] TextWords =
    {
        "clause", "klausul", "bestemmelse", "wording", "formulering", "in the text", "i teksten", "says about", "står der", "hvad står",
        "liability", "ansvar", "governing law", "lovvalg", "warranty", "garanti", "confidential", "fortrolig", "penalty", "konventionalbod",
        "force majeure", "indemn", "skadesløs", "termination for", "misligholdelse", "breach"
    };

    /// <summary>Question words that are not search words.</summary>
    private static readonly HashSet<string> RoutingWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "clause", "clauses", "klausul", "klausuler", "bestemmelse", "bestemmelser", "wording", "formulering", "text", "teksten", "says", "står",
        "which", "where", "show", "find", "contains", "indeholder", "hvor", "vis", "find", "documents", "dokumenter", "dokument", "document"
    };

    public string Name => ProviderName;

    public Task<AssistantModelReply> CompleteAsync(AssistantModelRequest request, CancellationToken cancellationToken = default)
    {
        var lastUser = request.Messages.FindLastIndex(m => m.Role == "user");
        if (lastUser < 0)
        {
            return Task.FromResult(new AssistantModelReply { Text = HelpText });
        }
        var results = request.Messages.Skip(lastUser + 1).Where(m => m.Role == "tool").ToList();
        if (results.Count > 0)
        {
            var text = string.Join("\n\n", results.Select(r => r.Digest ?? "").Where(d => d.Length > 0));
            return Task.FromResult(new AssistantModelReply { Text = text.Length > 0 ? text : "I found nothing that matches." });
        }

        var call = Route(request.Messages[lastUser].Content, request.Today);
        return Task.FromResult(call is null
            ? new AssistantModelReply { Text = "I did not understand that question in test mode.\n\n" + HelpText }
            : new AssistantModelReply { ToolCalls = { call } });
    }

    /// <summary>The function and arguments for a question, or null when no rule matches.</summary>
    public static AssistantToolCall? Route(string question, DateOnly today)
    {
        var q = question.ToLowerInvariant();
        bool Any(params string[] words) => words.Any(w => q.Contains(w, StringComparison.Ordinal));
        var mine = Regex.IsMatch(q, @"\b(my|mine|min|mine|mig)\b|\b(for|with|to) me\b|\bpå mig\b");
        var args = new Dictionary<string, object?>();
        AssistantToolCall Call(string name) => new() { Id = "rule-1", Name = name, ArgumentsJson = JsonSerializer.Serialize(args) };

        var number = ContractNo.Match(question);
        // Phase 2: questions on the text of the documents.
        if (number.Success && Any("summar", "opsummer", "resum", "sammenfat"))
        {
            args["contractNo"] = number.Value.ToUpperInvariant();
            return Call(AssistantTools.ReadContractText);
        }
        if (Any(TextWords))
        {
            var words = AssistantTools.Terms(Regex.Replace(question, @"\b[Cc]-\d{4}-\d{3,5}\b", " "))
                .Where(w => !RoutingWords.Contains(w))
                .ToList();
            if (words.Count > 0)
            {
                args["words"] = string.Join(" ", words);
                if (number.Success) args["contractNo"] = number.Value.ToUpperInvariant();
                return Call(AssistantTools.SearchContractText);
            }
        }
        if (number.Success)
        {
            args["contractNo"] = number.Value.ToUpperInvariant();
            return Call(AssistantTools.GetContract);
        }

        var counterparty = WithName.Match(question);
        if (counterparty.Success) args["counterparty"] = counterparty.Groups[1].Value.Trim();
        if (Any("customer", "kunde", "revenue", "omsætning", "sales", "salg")) args["category"] = "Customer";
        else if (Any("supplier", "leverandør", "spend", "forbrug", "indkøb")) args["category"] = "Supplier";

        if (Any("obligation", "forpligtelse", "task", "opgave"))
        {
            args.Remove("category");
            args["status"] = Any("overdue", "forfald", "overskred", "late", "for sent") ? "overdue" : Any("done", "completed", "udført", "afsluttet") ? "done" : "open";
            if (mine) args["responsible"] = "me";
            if (Horizon(q) is { } days) args["dueWithinDays"] = days;
            return Call(AssistantTools.ListObligations);
        }

        if (Any("approv", "godkend"))
        {
            return new AssistantToolCall
            {
                Id = "rule-1",
                Name = AssistantTools.ListApprovals,
                ArgumentsJson = JsonSerializer.Serialize(new Dictionary<string, object?> { ["scope"] = mine ? "mine" : "all" })
            };
        }

        if (Any("spend", "value", "værdi", "forbrug", "total", "sum", "revenue", "omsætning", "how much", "hvor meget", "portfolio", "portefølje"))
        {
            args["groupBy"] = Any("department", "afdeling") ? "department"
                : Any("type") ? "contractType"
                : Any("per supplier", "by supplier", "per leverandør", "per customer", "by customer", "per kunde", "counterpart") ? "counterparty"
                : Any("owner", "ejer") ? "owner"
                : "legalEntity";
            return Call(AssistantTools.PortfolioTotals);
        }

        if (Any("notice", "opsig", "renew", "forny", "deadline", "frist"))
        {
            args["noticeWithinDays"] = Horizon(q) ?? 90;
            args["sort"] = "notice";
            if (mine) args["owner"] = "me";
            return Call(AssistantTools.FindContracts);
        }

        if (Any("expir", "udløb", "ends", "ending", "slutter", "end date"))
        {
            args["endsBefore"] = today.AddDays(Horizon(q) ?? 90).ToString("yyyy-MM-dd");
            args["sort"] = "end";
            if (mine) args["owner"] = "me";
            return Call(AssistantTools.FindContracts);
        }

        if (counterparty.Success || Any("contract", "kontrakt", "aftale", "document", "dokument"))
        {
            if (mine) args["owner"] = "me";
            if (Any("change of control", "change-of-control")) args["changeOfControl"] = true;
            if (Any("auto-renew", "automatic", "automatisk")) args["autoRenew"] = true;
            return Call(AssistantTools.FindContracts);
        }
        return null;
    }

    private static int? Horizon(string q)
    {
        var days = DaysAhead.Match(q);
        if (days.Success) return int.Parse(days.Groups[1].Value);
        var months = MonthsAhead.Match(q);
        if (months.Success) return int.Parse(months.Groups[1].Value) * 30;
        if (q.Contains("quarter") || q.Contains("kvartal")) return 90;
        if (q.Contains("this year") || q.Contains("i år")) return 365;
        if (q.Contains("next month") || q.Contains("næste måned")) return 60;
        if (q.Contains("week") || q.Contains("uge")) return 7;
        return null;
    }
}
