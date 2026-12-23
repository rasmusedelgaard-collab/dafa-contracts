using System.Globalization;
using System.Text.Json;
using Dafa.Contracts.Core.Abstractions;
using Dafa.Contracts.Core.Common;
using Dafa.Contracts.Core.Domain;
using Dafa.Contracts.Core.Dtos;
using Microsoft.EntityFrameworkCore;

namespace Dafa.Contracts.Core.Services;

/// <summary>The outcome of one assistant function: JSON for the model, a digest, and the contracts it returned.</summary>
public sealed class AssistantToolResult
{
    public string Json { get; set; } = "{}";
    public string Digest { get; set; } = "";
    public List<AssistantCitationDto> Contracts { get; set; } = new();
}

/// <summary>
/// The read-only functions the assistant's model may call (AI assistant, phase 1: register data).
/// Every function starts from <see cref="ContractFilterEngine.RunAsync"/>, which applies the access
/// filter for the signed-in user, so a contract the user cannot open is never returned. Nothing
/// here writes to the database.
/// </summary>
public class AssistantTools
{
    public const string FindContracts = "find_contracts";
    public const string PortfolioTotals = "portfolio_totals";
    public const string GetContract = "get_contract";
    public const string ListObligations = "list_obligations";
    public const string ListApprovals = "list_approvals";
    // Phase 2: the text of the documents (OCR text from multi-document upload, DocumentTexts).
    public const string SearchContractText = "search_contract_text";
    public const string ReadContractText = "read_contract_text";

    public const int MaxPassages = 8;
    public const int PassageCharacters = 700;
    public const int MaxReadCharacters = 30000;

    private const int MaxListed = 50;

    private readonly IAppDbContext _db;
    private readonly IContractAccessService _access;
    private readonly ICurrentUser _currentUser;
    private readonly IClock _clock;

    public AssistantTools(IAppDbContext db, IContractAccessService access, ICurrentUser currentUser, IClock clock)
    {
        _db = db;
        _access = access;
        _currentUser = currentUser;
        _clock = clock;
    }

    private const string ContractFilterProperties =
        "\"text\":{\"type\":\"string\",\"description\":\"Words in the title, contract number or counterparty\"},"
        + "\"counterparty\":{\"type\":\"string\",\"description\":\"Supplier or customer name, or part of it\"},"
        + "\"legalEntity\":{\"type\":\"string\",\"description\":\"DAFA legal entity name, or part of it, e.g. 'Sverige'\"},"
        + "\"department\":{\"type\":\"string\",\"description\":\"Department name, e.g. Purchasing\"},"
        + "\"contractType\":{\"type\":\"string\",\"description\":\"Contract type name, or part of it, e.g. 'Insurance'\"},"
        + "\"category\":{\"type\":\"string\",\"enum\":[\"Supplier\",\"Customer\",\"Other\"]},"
        + "\"status\":{\"type\":\"string\",\"enum\":[\"Draft\",\"InApproval\",\"Approved\",\"Active\",\"NoticeGiven\",\"Expired\",\"Terminated\"]},"
        + "\"owner\":{\"type\":\"string\",\"description\":\"Document owner's name, or 'me'\"},"
        + "\"noticeWithinDays\":{\"type\":\"integer\",\"description\":\"Notice deadline from today up to this many days ahead\"},"
        + "\"noticeBefore\":{\"type\":\"string\",\"description\":\"Notice deadline on or before this date, yyyy-MM-dd\"},"
        + "\"endsAfter\":{\"type\":\"string\",\"description\":\"End date on or after, yyyy-MM-dd\"},"
        + "\"endsBefore\":{\"type\":\"string\",\"description\":\"End date on or before, yyyy-MM-dd\"},"
        + "\"autoRenew\":{\"type\":\"boolean\"},"
        + "\"changeOfControl\":{\"type\":\"boolean\",\"description\":\"Has a change-of-control clause\"},"
        + "\"minAnnualValueDkk\":{\"type\":\"number\"},"
        + "\"includeEnded\":{\"type\":\"boolean\",\"description\":\"Also expired and terminated contracts (default false)\"}";

    public static List<AssistantToolSpec> Specs() => new()
    {
        new AssistantToolSpec
        {
            Name = FindContracts,
            Description = "Find contracts in the register that the user can open. Returns up to 50, with the total count and total annual value in DKK.",
            ParametersJson = "{\"type\":\"object\",\"properties\":{" + ContractFilterProperties
                + ",\"sort\":{\"type\":\"string\",\"enum\":[\"notice\",\"end\",\"value\",\"title\"]},\"limit\":{\"type\":\"integer\"}}}"
        },
        new AssistantToolSpec
        {
            Name = PortfolioTotals,
            Description = "Count and sum annual and total contract values in DKK, grouped. Use for spend, revenue and portfolio questions.",
            ParametersJson = "{\"type\":\"object\",\"properties\":{" + ContractFilterProperties
                + ",\"groupBy\":{\"type\":\"string\",\"enum\":[\"legalEntity\",\"department\",\"contractType\",\"category\",\"counterparty\",\"owner\",\"status\"]}},\"required\":[\"groupBy\"]}"
        },
        new AssistantToolSpec
        {
            Name = GetContract,
            Description = "All register details of one contract: dates, notice, renewal, values, key terms, obligations, documents and approval status.",
            ParametersJson = "{\"type\":\"object\",\"properties\":{\"contractNo\":{\"type\":\"string\",\"description\":\"Contract number, e.g. C-2026-0012\"},"
                + "\"title\":{\"type\":\"string\",\"description\":\"Title or counterparty when the number is not known\"}}}"
        },
        new AssistantToolSpec
        {
            Name = ListObligations,
            Description = "Obligations (tasks) on contracts the user can open: description, due date, responsible person, status.",
            ParametersJson = "{\"type\":\"object\",\"properties\":{"
                + "\"status\":{\"type\":\"string\",\"enum\":[\"open\",\"overdue\",\"done\",\"all\"],\"description\":\"Default open\"},"
                + "\"dueWithinDays\":{\"type\":\"integer\"},"
                + "\"responsible\":{\"type\":\"string\",\"description\":\"Responsible person's name, or 'me'\"},"
                + "\"contractNo\":{\"type\":\"string\"},\"counterparty\":{\"type\":\"string\"},\"legalEntity\":{\"type\":\"string\"},\"department\":{\"type\":\"string\"}}}"
        },
        new AssistantToolSpec
        {
            Name = ListApprovals,
            Description = "Contracts waiting for approval that the user can open, with whom each is waiting and for how many days.",
            ParametersJson = "{\"type\":\"object\",\"properties\":{\"scope\":{\"type\":\"string\",\"enum\":[\"mine\",\"all\"],\"description\":\"mine = waiting for the user; default all\"}}}"
        },
        new AssistantToolSpec
        {
            Name = SearchContractText,
            Description = "Search the text of the documents (main documents, appendices, amendments; the version in force only) of contracts the user can open. "
                + "Returns passages around the words found, with contract number and document. Give words in both Danish and English when the documents may be in either, "
                + "e.g. 'liability ansvar ansvarsbegrænsning'. Also tells how many documents have no readable text.",
            ParametersJson = "{\"type\":\"object\",\"properties\":{\"words\":{\"type\":\"string\",\"description\":\"Words to look for; a passage matches any of them, more matches rank higher\"},"
                + "\"contractNo\":{\"type\":\"string\",\"description\":\"Only this contract\"}," + ContractFilterProperties + "},\"required\":[\"words\"]}"
        },
        new AssistantToolSpec
        {
            Name = ReadContractText,
            Description = "Read the text of one contract's documents in force (main document first, then appendices by number), for summaries and questions that need the whole text. "
                + "Long texts are cut; use search_contract_text for specific clauses.",
            ParametersJson = "{\"type\":\"object\",\"properties\":{\"contractNo\":{\"type\":\"string\"},"
                + "\"document\":{\"type\":\"string\",\"description\":\"Only documents whose title or file name contains this, e.g. 'SLA' or 'Appendix 3'\"}},\"required\":[\"contractNo\"]}"
        }
    };

    public async Task<AssistantToolResult> RunAsync(AssistantToolCall call, CancellationToken cancellationToken = default)
    {
        JsonElement args;
        try
        {
            using var document = JsonDocument.Parse(string.IsNullOrWhiteSpace(call.ArgumentsJson) ? "{}" : call.ArgumentsJson);
            args = document.RootElement.Clone();
        }
        catch (JsonException)
        {
            return Error("The arguments were not valid JSON.");
        }
        if (args.ValueKind != JsonValueKind.Object)
        {
            return Error("The arguments must be a JSON object.");
        }

        return call.Name switch
        {
            FindContracts => await FindAsync(args, cancellationToken),
            PortfolioTotals => await TotalsAsync(args, cancellationToken),
            GetContract => await GetAsync(args, cancellationToken),
            ListObligations => await ObligationsAsync(args, cancellationToken),
            ListApprovals => await ApprovalsAsync(args, cancellationToken),
            SearchContractText => await SearchTextAsync(args, cancellationToken),
            ReadContractText => await ReadTextAsync(args, cancellationToken),
            _ => Error("Unknown function " + call.Name + ".")
        };
    }

    // ---------- the accessible contracts ----------

    private async Task<FilteredContracts> AccessibleAsync(CancellationToken cancellationToken) =>
        await new ContractFilterEngine(_db, _access, _currentUser, _clock).RunAsync(new ContractFilter(), true, cancellationToken);

    private List<Contract> Apply(FilteredContracts all, JsonElement args)
    {
        var reference = all.Reference;
        var today = _clock.Today;
        IEnumerable<Contract> items = all.Items;

        if (!Bool(args, "includeEnded").GetValueOrDefault() && Str(args, "status") is not ("Expired" or "Terminated"))
        {
            items = items.Where(c => c.Status != ContractStatus.Expired && c.Status != ContractStatus.Terminated);
        }
        var text = Str(args, "text");
        if (text is not null)
        {
            items = items.Where(c => Has(c.Title, text) || Has(c.ContractNo, text) || Has(c.CounterpartyName, text));
        }
        var counterparty = Str(args, "counterparty");
        if (counterparty is not null) items = items.Where(c => Has(c.CounterpartyName, counterparty));
        var entity = Str(args, "legalEntity");
        if (entity is not null) items = items.Where(c => Has(reference.Entity(c.EntityId), entity));
        var department = Str(args, "department");
        if (department is not null) items = items.Where(c => Has(reference.Department(c.DepartmentId), department));
        var type = Str(args, "contractType");
        if (type is not null) items = items.Where(c => Has(reference.Type(c.TypeId), type));
        var category = Str(args, "category");
        if (category is not null)
        {
            var side = CategoryToSide(category);
            if (side is not null) items = items.Where(c => reference.Side(c) == side);
        }
        var status = Str(args, "status");
        if (status is not null && Enum.TryParse<ContractStatus>(status, true, out var parsedStatus))
        {
            items = items.Where(c => c.Status == parsedStatus);
        }
        var owner = Str(args, "owner");
        if (owner is not null)
        {
            items = IsMe(owner)
                ? items.Where(c => c.OwnerId == all.Profile.UserId)
                : items.Where(c => Has(reference.UserName(c.OwnerId), owner));
        }
        var noticeWithin = Int(args, "noticeWithinDays");
        if (noticeWithin is not null)
        {
            var until = today.AddDays(Math.Max(0, noticeWithin.Value));
            items = items.Where(c => ContractCalculations.ListNoticeDeadline(c) is { } d && d >= today && d <= until);
        }
        var noticeBefore = Date(args, "noticeBefore");
        if (noticeBefore is not null)
        {
            items = items.Where(c => ContractCalculations.ListNoticeDeadline(c) is { } d && d >= today && d <= noticeBefore.Value);
        }
        var endsAfter = Date(args, "endsAfter");
        if (endsAfter is not null) items = items.Where(c => c.EndDate is { } e && e >= endsAfter.Value);
        var endsBefore = Date(args, "endsBefore");
        if (endsBefore is not null) items = items.Where(c => c.EndDate is { } e && e <= endsBefore.Value);
        var autoRenew = Bool(args, "autoRenew");
        if (autoRenew is not null) items = items.Where(c => c.AutoRenew == autoRenew.Value);
        var changeOfControl = Bool(args, "changeOfControl");
        if (changeOfControl is not null) items = items.Where(c => (c.ChangeOfControl ?? false) == changeOfControl.Value);
        var minValue = Dec(args, "minAnnualValueDkk");
        if (minValue is not null) items = items.Where(c => reference.AnnualDkk(c) >= minValue.Value);
        return items.ToList();
    }

    // ---------- functions ----------

    private async Task<AssistantToolResult> FindAsync(JsonElement args, CancellationToken cancellationToken)
    {
        var all = await AccessibleAsync(cancellationToken);
        var items = Apply(all, args);
        var reference = all.Reference;
        items = (Str(args, "sort") ?? "") switch
        {
            "end" => items.OrderBy(c => c.EndDate ?? DateOnly.MaxValue).ToList(),
            "value" => items.OrderByDescending(c => reference.AnnualDkk(c)).ToList(),
            "title" => items.OrderBy(c => c.Title, StringComparer.OrdinalIgnoreCase).ToList(),
            _ => items.OrderBy(c => ContractCalculations.ListNoticeDeadline(c) ?? DateOnly.MaxValue).ThenBy(c => c.EndDate ?? DateOnly.MaxValue).ToList()
        };
        var limit = Math.Clamp(Int(args, "limit") ?? 20, 1, MaxListed);
        var shown = items.Take(limit).ToList();
        var annual = items.Sum(c => reference.AnnualDkk(c));
        var payload = new
        {
            today = _clock.Today,
            total = items.Count,
            shown = shown.Count,
            totalAnnualValueDkk = Math.Round(annual),
            contracts = shown.Select(c => Compact(c, reference)).ToList()
        };

        string digest;
        if (items.Count == 0)
        {
            digest = "I found no contracts that match, among the contracts you can open.";
        }
        else
        {
            var lines = shown.Take(10).Select(c => "- " + Line(c, reference));
            digest = "I found " + Plural(items.Count, "contract") + " (annual value " + Dkk(annual) + ")."
                + "\n" + string.Join("\n", lines)
                + (items.Count > 10 ? "\n…and " + (items.Count - 10) + " more." : "");
        }
        return Result(payload, digest, shown, reference);
    }

    private async Task<AssistantToolResult> TotalsAsync(JsonElement args, CancellationToken cancellationToken)
    {
        var all = await AccessibleAsync(cancellationToken);
        var items = Apply(all, args);
        var reference = all.Reference;
        var groupBy = Str(args, "groupBy") ?? "legalEntity";
        Func<Contract, string> key = groupBy switch
        {
            "department" => c => reference.Department(c.DepartmentId),
            "contractType" => c => reference.Type(c.TypeId),
            "category" => c => SideToCategory(reference.Side(c)),
            "counterparty" => c => string.IsNullOrWhiteSpace(c.CounterpartyName) ? "(none)" : c.CounterpartyName,
            "owner" => c => reference.UserName(c.OwnerId),
            "status" => c => c.Status.ToString(),
            _ => c => reference.Entity(c.EntityId)
        };
        var groups = items.GroupBy(key)
            .Select(g => new
            {
                name = g.Key.Length == 0 ? "(none)" : g.Key,
                count = g.Count(),
                annualValueDkk = Math.Round(g.Sum(c => reference.AnnualDkk(c))),
                totalValueDkk = Math.Round(g.Sum(c => reference.TotalDkk(c)))
            })
            .OrderByDescending(g => g.annualValueDkk).ThenBy(g => g.name)
            .Take(25)
            .ToList();
        var annual = items.Sum(c => reference.AnnualDkk(c));
        var payload = new { today = _clock.Today, groupBy, contracts = items.Count, annualValueDkk = Math.Round(annual), groups };
        var digest = items.Count == 0
            ? "I found no contracts that match, among the contracts you can open."
            : Plural(items.Count, "contract") + ", annual value " + Dkk(annual) + " in total, by " + GroupLabel(groupBy) + ":\n"
              + string.Join("\n", groups.Take(10).Select(g => "- " + g.name + ": " + Dkk(g.annualValueDkk) + " a year (" + Plural(g.count, "contract") + ")"));
        var cited = items.OrderByDescending(c => reference.AnnualDkk(c)).Take(10).ToList();
        return Result(payload, digest, cited, reference);
    }

    private async Task<AssistantToolResult> GetAsync(JsonElement args, CancellationToken cancellationToken)
    {
        var all = await AccessibleAsync(cancellationToken);
        var reference = all.Reference;
        var number = Str(args, "contractNo");
        var title = Str(args, "title");
        Contract? contract = null;
        if (number is not null)
        {
            contract = all.Items.FirstOrDefault(c => string.Equals(c.ContractNo, number, StringComparison.OrdinalIgnoreCase))
                ?? all.Items.FirstOrDefault(c => Has(c.ContractNo, number));
        }
        if (contract is null && title is not null)
        {
            contract = all.Items.Where(c => Has(c.Title, title) || Has(c.CounterpartyName, title))
                .OrderBy(c => c.Status is ContractStatus.Expired or ContractStatus.Terminated ? 1 : 0)
                .FirstOrDefault();
        }
        if (contract is null)
        {
            return Error("No contract you can open matches " + (number ?? title ?? "that") + ".");
        }

        var obligations = await _db.Obligations.AsNoTracking().Where(o => o.ContractId == contract.Id).ToListAsync(cancellationToken);
        // Document version control: only the version in force of each document.
        var documents = await _db.Documents.AsNoTracking().Where(d => d.ContractId == contract.Id && d.IsCurrent)
            .Select(d => new { d.Name, d.Kind, d.Version, d.Number, d.Title, d.Status }).ToListAsync(cancellationToken);
        var pending = await PendingStepsAsync(new[] { contract.Id }, cancellationToken);
        var today = _clock.Today;
        var payload = new
        {
            today,
            contract = Compact(contract, reference),
            details = new
            {
                contract.NoticePeriodDays,
                contract.RenewalMonths,
                renewalDecision = contract.RenewalDecision?.ToString(),
                contract.PaymentTerms,
                contract.PriceAdjustment,
                contract.GoverningLaw,
                contract.LiabilityCap,
                contract.LiabilityCapMonths,
                contract.Exclusivity,
                contract.SignedDate,
                contract.Summary,
                delegateName = Name(reference, contract.DelegateId),
                responsibleName = Name(reference, contract.ResponsibleId)
            },
            obligations = obligations.Select(o => ObligationRow(o, contract, reference, today)).ToList(),
            documents = documents.OrderBy(d => d.Kind).ThenBy(d => d.Number)
                .Select(d => new { d.Name, kind = d.Kind.ToString(), d.Number, d.Title, d.Version, status = d.Status.ToString() }).ToList(),
            waitingForApprovalFrom = pending.Select(p => reference.UserName(p.ApproverId)).ToList()
        };
        var digest = Line(contract, reference)
            + (contract.NoticePeriodDays is { } n ? "\nNotice period: " + n + " days." : "")
            + (contract.AutoRenew ? " Renews automatically" + (contract.RenewalMonths is { } m ? " by " + m + " months" : "") + "." : "")
            + (obligations.Count > 0 ? "\nObligations: " + string.Join("; ", obligations.Select(o => o.Description + (o.DueDate is { } d ? " (due " + Day(d) + ")" : ""))) + "." : "");
        return Result(payload, digest, new List<Contract> { contract }, reference);
    }

    private async Task<AssistantToolResult> ObligationsAsync(JsonElement args, CancellationToken cancellationToken)
    {
        var all = await AccessibleAsync(cancellationToken);
        var reference = all.Reference;
        var contracts = Apply(all, ContractArgsForObligations(args));
        var number = Str(args, "contractNo");
        if (number is not null) contracts = contracts.Where(c => Has(c.ContractNo, number)).ToList();
        var byId = contracts.ToDictionary(c => c.Id);
        var ids = byId.Keys.ToList();
        var rows = await _db.Obligations.AsNoTracking().Where(o => ids.Contains(o.ContractId)).ToListAsync(cancellationToken);
        var today = _clock.Today;
        var status = (Str(args, "status") ?? "open").ToLowerInvariant();
        IEnumerable<Obligation> selected = status switch
        {
            "done" => rows.Where(o => o.Status == ObligationStatus.Done),
            "overdue" => rows.Where(o => o.Status == ObligationStatus.Open && o.DueDate is { } d && d < today),
            "all" => rows,
            _ => rows.Where(o => o.Status == ObligationStatus.Open)
        };
        var within = Int(args, "dueWithinDays");
        if (within is not null)
        {
            var until = today.AddDays(Math.Max(0, within.Value));
            selected = selected.Where(o => o.DueDate is { } d && d <= until);
        }
        var responsible = Str(args, "responsible");
        if (responsible is not null)
        {
            selected = IsMe(responsible)
                ? selected.Where(o => o.ResponsibleId == all.Profile.UserId)
                : selected.Where(o => Has(reference.UserName(o.ResponsibleId), responsible));
        }
        var list = selected.OrderBy(o => o.DueDate ?? DateOnly.MaxValue).ToList();
        var shown = list.Take(MaxListed).ToList();
        var payload = new
        {
            today,
            total = list.Count,
            obligations = shown.Select(o => ObligationRow(o, byId[o.ContractId], reference, today)).ToList()
        };
        var digest = list.Count == 0
            ? "I found no " + (status == "all" ? "" : status + " ") + "obligations that match, on the contracts you can open."
            : "I found " + Plural(list.Count, (status is "open" or "overdue" or "done" ? status + " " : "") + "obligation") + ":\n"
              + string.Join("\n", shown.Take(10).Select(o =>
              {
                  var c = byId[o.ContractId];
                  return "- " + o.Description + (o.DueDate is { } d ? ", due " + Day(d) + (o.Status == ObligationStatus.Open && d < today ? " (overdue)" : "") : "")
                      + ", " + reference.UserName(o.ResponsibleId) + " (" + c.ContractNo + " " + c.CounterpartyName + ")";
              }))
              + (list.Count > 10 ? "\n…and " + (list.Count - 10) + " more." : "");
        var cited = shown.Select(o => byId[o.ContractId]).DistinctBy(c => c.Id).Take(10).ToList();
        return Result(payload, digest, cited, reference);
    }

    private async Task<AssistantToolResult> ApprovalsAsync(JsonElement args, CancellationToken cancellationToken)
    {
        var all = await AccessibleAsync(cancellationToken);
        var reference = all.Reference;
        var me = all.Profile.UserId;
        var accessible = all.Items.ToDictionary(c => c.Id);
        var ids = accessible.Keys.ToList();
        var steps = await PendingStepsAsync(ids, cancellationToken);
        // The current approver of a pending step can read the contract too (brief section 3), so the
        // user's own queue is complete: those contracts come back from the access filter.
        if (string.Equals(Str(args, "scope"), "mine", StringComparison.OrdinalIgnoreCase))
        {
            steps = steps.Where(s => s.ApproverId == me).ToList();
        }
        var now = _clock.UtcNow;
        var rows = steps.GroupBy(s => s.ContractId)
            .Where(g => accessible.ContainsKey(g.Key))
            .Select(g =>
            {
                var c = accessible[g.Key];
                var since = g.Min(s => s.ActivatedAt) ?? now;
                return new
                {
                    contract = c,
                    waitingWith = g.Select(s => reference.UserName(s.ApproverId) + (string.IsNullOrWhiteSpace(s.RoleLabel) ? "" : " (" + s.RoleLabel + ")")).ToList(),
                    waitingDays = Math.Max(0, (int)(now - since).TotalDays),
                    waitingForYou = g.Any(s => s.ApproverId == me)
                };
            })
            .OrderByDescending(r => r.waitingDays)
            .ToList();
        var payload = new
        {
            total = rows.Count,
            approvals = rows.Take(MaxListed).Select(r => new
            {
                r.contract.ContractNo,
                r.contract.Title,
                counterparty = r.contract.CounterpartyName,
                r.waitingWith,
                r.waitingDays,
                r.waitingForYou,
                link = "/contracts/" + r.contract.Id
            }).ToList()
        };
        var digest = rows.Count == 0
            ? "Nothing is waiting for approval" + (string.Equals(Str(args, "scope"), "mine", StringComparison.OrdinalIgnoreCase) ? " with you." : " on the contracts you can open.")
            : Plural(rows.Count, "contract") + " waiting for approval:\n"
              + string.Join("\n", rows.Take(10).Select(r => "- " + r.contract.ContractNo + " " + r.contract.Title + ": waiting with "
                  + string.Join(", ", r.waitingWith) + " for " + Plural(r.waitingDays, "day")));
        return Result(payload, digest, rows.Take(10).Select(r => r.contract).ToList(), reference);
    }

    // ---------- phase 2: document text ----------

    private static readonly HashSet<string> StopWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "the", "and", "for", "with", "that", "this", "what", "which", "does", "contract", "contracts", "clause", "clauses", "about", "have", "has", "our", "are", "any", "all", "in", "of", "on", "to", "is", "a", "an", "or",
        "der", "det", "den", "som", "og", "for", "med", "hvad", "hvilke", "hvilken", "står", "kontrakt", "kontrakten", "kontrakter", "aftale", "aftalen", "aftaler", "klausul", "klausulen", "om", "har", "vores", "vi", "er", "en", "et", "i", "på", "til", "af"
    };

    /// <summary>Search words: lower case, at least 3 characters, no stop words, at most 8.</summary>
    public static List<string> Terms(string? words) =>
        System.Text.RegularExpressions.Regex.Split((words ?? "").ToLowerInvariant(), @"[^\p{L}\p{N}\-]+")
            .Select(w => w.Trim('-'))
            .Where(w => w.Length >= 3 && !StopWords.Contains(w))
            .Distinct()
            .Take(8)
            .ToList();

    private sealed record CurrentDocument(Guid Id, Guid ContractId, string Name, DocumentKind Kind, int? Number, string? Title, int Version, DocumentVersionStatus Status, string? TextStatus);

    private async Task<List<CurrentDocument>> CurrentDocumentsAsync(IReadOnlyCollection<Guid> contractIds, CancellationToken cancellationToken)
    {
        var ids = contractIds.ToList();
        var rows = await (from d in _db.Documents.AsNoTracking()
                          join t in _db.DocumentTexts.AsNoTracking() on d.Id equals t.DocumentId into texts
                          from t in texts.DefaultIfEmpty()
                          where ids.Contains(d.ContractId) && d.IsCurrent && d.Kind != DocumentKind.ApprovalLog
                          select new CurrentDocument(d.Id, d.ContractId, d.Name, d.Kind, d.Number, d.Title, d.Version, d.Status, t == null ? null : t.Status))
            .ToListAsync(cancellationToken);
        return rows.OrderBy(d => d.Kind == DocumentKind.Main ? 0 : d.Kind == DocumentKind.Appendix ? 1 : d.Kind == DocumentKind.Amendment ? 2 : 3)
            .ThenBy(d => d.Number ?? int.MaxValue).ThenBy(d => d.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static string DocumentLabel(CurrentDocument d) =>
        d.Kind switch
        {
            DocumentKind.Main => "Main document",
            DocumentKind.Appendix => "Appendix" + (d.Number is { } n ? " " + n.ToString("00") : ""),
            DocumentKind.Amendment => "Amendment" + (d.Number is { } a ? " " + a : ""),
            _ => "Document"
        } + (string.IsNullOrWhiteSpace(d.Title) ? "" : " – " + d.Title) + " (" + d.Name + ", v" + d.Version + ")";

    private static bool HasText(CurrentDocument d) => d.TextStatus == "Indexed";

    private async Task<AssistantToolResult> SearchTextAsync(JsonElement args, CancellationToken cancellationToken)
    {
        var terms = Terms(Str(args, "words"));
        if (terms.Count == 0) return Error("Give at least one word of three letters or more to look for.");
        var all = await AccessibleAsync(cancellationToken);
        var reference = all.Reference;
        var number = Str(args, "contractNo");
        var filterArgs = args;
        if (number is not null && !Bool(args, "includeEnded").HasValue)
        {
            var copy = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(args.GetRawText()) ?? new();
            copy["includeEnded"] = JsonSerializer.SerializeToElement(true);
            filterArgs = JsonSerializer.SerializeToElement(copy);
        }
        var contracts = Apply(all, filterArgs);
        if (number is not null) contracts = contracts.Where(c => string.Equals(c.ContractNo, number, StringComparison.OrdinalIgnoreCase) || Has(c.ContractNo, number)).ToList();
        var byId = contracts.ToDictionary(c => c.Id);
        var documents = await CurrentDocumentsAsync(byId.Keys, cancellationToken);
        var readable = documents.Where(HasText).ToList();
        var noText = documents.Where(d => !HasText(d)).ToList();
        var readableIds = readable.Select(d => d.Id).ToList();

        // Score each document by how many of the words it contains (in SQL), then read only the best.
        var scores = new Dictionary<Guid, int>();
        foreach (var term in terms)
        {
            var value = term;
            var hits = await _db.DocumentTexts.AsNoTracking()
                .Where(t => readableIds.Contains(t.DocumentId) && t.NormalizedText.Contains(value))
                .Select(t => t.DocumentId).ToListAsync(cancellationToken);
            foreach (var id in hits) scores[id] = scores.GetValueOrDefault(id) + 1;
        }
        var best = scores.OrderByDescending(x => x.Value).Take(MaxPassages).Select(x => x.Key).ToList();
        var texts = await _db.DocumentTexts.AsNoTracking().Where(t => best.Contains(t.DocumentId))
            .Select(t => new { t.DocumentId, t.Text, t.NormalizedText }).ToListAsync(cancellationToken);
        var byDocument = readable.ToDictionary(d => d.Id);

        var passages = new List<(CurrentDocument Doc, Contract Contract, string Text, int Score)>();
        foreach (var id in best)
        {
            var text = texts.FirstOrDefault(t => t.DocumentId == id);
            if (text is null) continue;
            var doc = byDocument[id];
            foreach (var window in Windows(text.Text, text.NormalizedText, terms, 2))
            {
                passages.Add((doc, byId[doc.ContractId], window, scores[id]));
            }
        }
        passages = passages.Take(MaxPassages).ToList();
        var noTextNote = noText.Count == 0 ? null
            : noText.Count + " document" + (noText.Count == 1 ? " has" : "s have") + " no readable text yet (scans waiting for OCR, or files that are not PDF or Word)";
        var payload = new
        {
            words = terms,
            documentsSearched = readable.Count,
            documentsWithoutText = noText.Count,
            passages = passages.Select(p => new
            {
                p.Contract.ContractNo,
                contractTitle = p.Contract.Title,
                counterparty = p.Contract.CounterpartyName,
                document = DocumentLabel(p.Doc),
                status = p.Doc.Status.ToString(),
                passage = p.Text,
                link = "/contracts/" + p.Contract.Id
            }).ToList(),
            note = noTextNote
        };
        var digest = passages.Count == 0
            ? "I found none of these words (" + string.Join(", ", terms) + ") in the " + Plural(readable.Count, "document") + " I could read."
            : "I found these passages (" + string.Join(", ", terms) + "):\n"
              + string.Join("\n", passages.Take(5).Select(p => "- " + p.Contract.ContractNo + ", " + DocumentLabel(p.Doc) + ": \"" + Cut(p.Text, 300) + "\""));
        if (noTextNote is not null) digest += "\n" + noTextNote + ".";
        return Result(payload, digest, passages.Select(p => p.Contract).DistinctBy(c => c.Id), reference);
    }

    private async Task<AssistantToolResult> ReadTextAsync(JsonElement args, CancellationToken cancellationToken)
    {
        var number = Str(args, "contractNo");
        if (number is null) return Error("Give the contract number.");
        var all = await AccessibleAsync(cancellationToken);
        var reference = all.Reference;
        var contract = all.Items.FirstOrDefault(c => string.Equals(c.ContractNo, number, StringComparison.OrdinalIgnoreCase))
            ?? all.Items.FirstOrDefault(c => Has(c.ContractNo, number));
        if (contract is null) return Error("No contract you can open matches " + number + ".");
        var documents = await CurrentDocumentsAsync(new[] { contract.Id }, cancellationToken);
        var only = Str(args, "document");
        if (only is not null)
        {
            documents = documents.Where(d => Has(d.Title, only) || Has(d.Name, only) || Has(DocumentLabel(d), only)).ToList();
        }
        var readable = documents.Where(HasText).ToList();
        var ids = readable.Select(d => d.Id).ToList();
        var texts = await _db.DocumentTexts.AsNoTracking().Where(t => ids.Contains(t.DocumentId))
            .Select(t => new { t.DocumentId, t.Text }).ToListAsync(cancellationToken);
        // Share the budget: each document gets an equal part, unused room goes to the next.
        var budget = MaxReadCharacters;
        var parts = new List<object>();
        var digestParts = new List<string>();
        for (var i = 0; i < readable.Count; i++)
        {
            var doc = readable[i];
            var text = texts.FirstOrDefault(t => t.DocumentId == doc.Id)?.Text ?? "";
            var share = budget / (readable.Count - i);
            var cut = text.Length > share;
            var part = cut ? text.Substring(0, share) : text;
            budget -= part.Length;
            parts.Add(new { document = DocumentLabel(doc), status = doc.Status.ToString(), characters = text.Length, cut, text = part });
            digestParts.Add("- " + DocumentLabel(doc) + ": \"" + Cut(text, 400) + "\"");
        }
        var noText = documents.Where(d => !HasText(d)).Select(DocumentLabel).ToList();
        var payload = new { contract = Compact(contract, reference), documents = parts, documentsWithoutText = noText };
        var digest = readable.Count == 0
            ? "I have no readable text for " + contract.ContractNo + (documents.Count == 0 ? " (no documents)." : " yet (" + string.Join("; ", noText) + ").")
            : contract.ContractNo + " " + contract.Title + ", the documents in force begin:\n" + string.Join("\n", digestParts)
              + (noText.Count > 0 ? "\nNo readable text yet: " + string.Join("; ", noText) + "." : "");
        return Result(payload, digest, new List<Contract> { contract }, reference);
    }

    /// <summary>Up to <paramref name="max"/> passages around the places where most search words occur close together.</summary>
    public static List<string> Windows(string text, string normalized, IReadOnlyList<string> terms, int max)
    {
        var positions = new List<(int At, string Term)>();
        foreach (var term in terms)
        {
            var at = 0;
            var found = 0;
            while (found < 50 && (at = normalized.IndexOf(term, at, StringComparison.Ordinal)) >= 0)
            {
                positions.Add((at, term));
                at += term.Length;
                found++;
            }
        }
        if (positions.Count == 0) return new List<string>();
        positions.Sort((a, b) => a.At.CompareTo(b.At));
        // Rank each position by the number of different words within one passage after it.
        var ranked = positions
            .Select(p => (p.At, Distinct: positions.Where(q => q.At >= p.At && q.At < p.At + PassageCharacters - 200).Select(q => q.Term).Distinct().Count()))
            .OrderByDescending(x => x.Distinct).ThenBy(x => x.At)
            .ToList();
        var result = new List<string>();
        var taken = new List<int>();
        foreach (var (at, _) in ranked)
        {
            if (result.Count >= max) break;
            if (taken.Any(t => Math.Abs(t - at) < PassageCharacters)) continue;
            taken.Add(at);
            var start = Math.Max(0, at - 200);
            var length = Math.Min(PassageCharacters, text.Length - start);
            if (length <= 0) continue;
            var window = text.Substring(start, length);
            result.Add((start > 0 ? "…" : "") + window + (start + length < text.Length ? "…" : ""));
        }
        return result;
    }

    private static string Cut(string value, int max) => value.Length <= max ? value : value.Substring(0, max) + "…";

    private Task<List<ApprovalStep>> PendingStepsAsync(IReadOnlyCollection<Guid> contractIds, CancellationToken cancellationToken)
    {
        var ids = contractIds.ToList();
        return _db.ApprovalSteps.AsNoTracking()
            .Where(s => s.Status == ApprovalStepStatus.Pending && ids.Contains(s.ContractId))
            .ToListAsync(cancellationToken);
    }

    // ---------- shaping ----------

    private static JsonElement ContractArgsForObligations(JsonElement args)
    {
        var keep = new[] { "counterparty", "legalEntity", "department" };
        var dictionary = new Dictionary<string, object?> { ["includeEnded"] = true };
        foreach (var name in keep)
        {
            if (Str(args, name) is { } value) dictionary[name] = value;
        }
        return JsonSerializer.SerializeToElement(dictionary);
    }

    private object Compact(Contract c, ReferenceData reference) => new
    {
        c.ContractNo,
        c.Title,
        counterparty = c.CounterpartyName,
        category = SideToCategory(reference.Side(c)),
        type = reference.Type(c.TypeId),
        legalEntity = reference.Entity(c.EntityId),
        department = reference.Department(c.DepartmentId),
        owner = reference.UserName(c.OwnerId),
        status = c.Status.ToString(),
        c.StartDate,
        c.EndDate,
        noticeDeadline = ContractCalculations.ListNoticeDeadline(c),
        c.AutoRenew,
        c.AnnualValue,
        c.Currency,
        annualValueDkk = Math.Round(reference.AnnualDkk(c)),
        c.ChangeOfControl,
        link = "/contracts/" + c.Id
    };

    private static object ObligationRow(Obligation o, Contract c, ReferenceData reference, DateOnly today) => new
    {
        o.Description,
        o.DueDate,
        o.FrequencyMonths,
        status = o.Status.ToString(),
        overdue = o.Status == ObligationStatus.Open && o.DueDate is { } d && d < today,
        responsible = reference.UserName(o.ResponsibleId),
        c.ContractNo,
        contractTitle = c.Title,
        counterparty = c.CounterpartyName
    };

    private static string Line(Contract c, ReferenceData reference)
    {
        var notice = ContractCalculations.ListNoticeDeadline(c);
        var parts = new List<string> { c.ContractNo + " " + c.Title };
        if (!string.IsNullOrWhiteSpace(c.CounterpartyName) && !Has(c.Title, c.CounterpartyName)) parts.Add(c.CounterpartyName);
        parts.Add(reference.Entity(c.EntityId));
        if (notice is { } n) parts.Add("notice by " + Day(n));
        else if (c.EndDate is { } e) parts.Add("ends " + Day(e));
        else parts.Add("open-ended");
        if (c.AnnualValue is not null) parts.Add(Dkk(reference.AnnualDkk(c)) + " a year");
        return string.Join(", ", parts.Where(p => !string.IsNullOrWhiteSpace(p)));
    }

    private static AssistantToolResult Result(object payload, string digest, IEnumerable<Contract> contracts, ReferenceData reference) => new()
    {
        Json = JsonSerializer.Serialize(payload, JsonDefaults.Options),
        Digest = digest,
        Contracts = contracts.Select(c => new AssistantCitationDto
        {
            ContractId = c.Id,
            ContractNo = c.ContractNo,
            Title = c.Title,
            Counterparty = c.CounterpartyName
        }).ToList()
    };

    private static AssistantToolResult Error(string message) => new()
    {
        Json = JsonSerializer.Serialize(new { error = message }, JsonDefaults.Options),
        Digest = message
    };

    public static ContractSide? CategoryToSide(string category) => category.Trim().ToLowerInvariant() switch
    {
        "supplier" or "buy" => ContractSide.Buy,
        "customer" or "sell" => ContractSide.Sell,
        "other" or "neutral" => ContractSide.Neutral,
        _ => null
    };

    public static string SideToCategory(ContractSide side) => side switch
    {
        ContractSide.Sell => "Customer",
        ContractSide.Neutral => "Other",
        _ => "Supplier"
    };

    private static string GroupLabel(string groupBy) => groupBy switch
    {
        "department" => "department",
        "contractType" => "contract type",
        "category" => "contract category",
        "counterparty" => "counterparty",
        "owner" => "document owner",
        "status" => "status",
        _ => "legal entity"
    };

    private static string Name(ReferenceData reference, Guid? id) => id is null ? "" : reference.UserName(id);

    private static bool IsMe(string value) => value.Trim().ToLowerInvariant() is "me" or "mig" or "i" or "myself";

    private static bool Has(string? value, string term) =>
        !string.IsNullOrEmpty(value) && value.Contains(term.Trim(), StringComparison.OrdinalIgnoreCase);

    public static string Day(DateOnly date) => date.ToString("d MMM yyyy", CultureInfo.InvariantCulture);

    public static string Dkk(decimal amount) => "DKK " + Math.Round(amount).ToString("#,##0", CultureInfo.InvariantCulture);

    private static string Plural(int count, string noun) => count + " " + noun + (count == 1 ? "" : "s");

    // ---------- argument readers ----------

    private static string? Str(JsonElement args, string name) =>
        args.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(v.GetString())
            ? v.GetString()!.Trim()
            : null;

    private static int? Int(JsonElement args, string name)
    {
        if (!args.TryGetProperty(name, out var v)) return null;
        if (v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out var d)) return (int)Math.Round(d);
        if (v.ValueKind == JsonValueKind.String && int.TryParse(v.GetString(), out var i)) return i;
        return null;
    }

    private static decimal? Dec(JsonElement args, string name)
    {
        if (!args.TryGetProperty(name, out var v)) return null;
        if (v.ValueKind == JsonValueKind.Number && v.TryGetDecimal(out var d)) return d;
        if (v.ValueKind == JsonValueKind.String && decimal.TryParse(v.GetString(), NumberStyles.Number, CultureInfo.InvariantCulture, out var s)) return s;
        return null;
    }

    private static bool? Bool(JsonElement args, string name)
    {
        if (!args.TryGetProperty(name, out var v)) return null;
        return v.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            JsonValueKind.String when bool.TryParse(v.GetString(), out var b) => b,
            _ => null
        };
    }

    private static DateOnly? Date(JsonElement args, string name) =>
        Str(args, name) is { } s && DateOnly.TryParseExact(s, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;
}
