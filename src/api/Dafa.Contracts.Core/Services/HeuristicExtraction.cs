using System.Globalization;
using System.Text.RegularExpressions;
using Dafa.Contracts.Core.Abstractions;
using Dafa.Contracts.Core.Domain;

namespace Dafa.Contracts.Core.Services;

/// <summary>
/// Regex and keyword extraction from contract text. Used by the test-mode analyzer and as the
/// fallback of the Azure OpenAI analyzer. Results are suggestions the user accepts one by one.
/// </summary>
public static class HeuristicExtraction
{
    private const RegexOptions RegexFlags = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    private static readonly TimeSpan RegexTimeout = TimeSpan.FromSeconds(2);

    /// <summary>
    /// Reads the fields of a contract from its text. December 2026: in English, Danish, German, Swedish,
    /// Norwegian, Polish and Italian, with dates, amounts and currencies in their local formats; the
    /// words are in <see cref="ContractLexicon"/>. A date that can be read two ways (03/04/2026) is
    /// suggested with a note asking the user to check it.
    /// </summary>
    public static ContractAnalysis Analyze(string? rawText, string fileName, int pages)
    {
        var analysis = new ContractAnalysis { Pages = pages };
        var text = Normalize(rawText);
        if (text.Length < 40)
        {
            analysis.Summary = "No readable text was found in the file. If it is a scanned document, enter the fields manually.";
            return analysis;
        }
        var language = ContractLexicon.DetectLanguage(text);

        var title = FindTitle(text, fileName);
        Suggest(analysis, "title", title, 0.5);

        analysis.Parties = FindParties(text);
        var counterparty = analysis.Parties.FirstOrDefault(p => !IsOwnName(p, null));
        Suggest(analysis, "counterpartyName", counterparty, 0.6);

        var start = FindDate(text, ContractLexicon.StartWords) ?? FindDate(text, ContractLexicon.SignedWords);
        SuggestDate(analysis, "startDate", start, 0.6);
        var startDate = start?.Date;

        var end = FindDate(text, ContractLexicon.EndWords);
        DateOnly? endDate = end?.Date;
        var termMonths = FindPeriodMonths(text, ContractLexicon.TermPattern);
        if (endDate is null && startDate is not null && termMonths is not null)
        {
            endDate = startDate.Value.AddMonths(termMonths.Value).AddDays(-1);
            end = new ContractLexicon.DateRead(endDate.Value, null, "");
        }
        if (end is not null && endDate is not null && (startDate is null || endDate.Value > startDate.Value))
        {
            SuggestDate(analysis, "endDate", end, 0.55);
        }
        else
        {
            endDate = null;
        }

        var noticeDays = FindNoticeDays(text);
        Suggest(analysis, "noticePeriodDays", noticeDays?.ToString(CultureInfo.InvariantCulture), 0.65);

        var autoRenew = FindAutoRenew(text);
        Suggest(analysis, "autoRenew", autoRenew ? "true" : "false", autoRenew ? 0.75 : 0.4);
        int? renewalMonths = null;
        if (autoRenew)
        {
            renewalMonths = ContractLexicon.RenewalPatterns.Select(p => FindPeriodMonths(text, p)).FirstOrDefault(m => m is not null);
            Suggest(analysis, "renewalMonths", renewalMonths?.ToString(CultureInfo.InvariantCulture), 0.6);
        }

        var law = FindGoverningLaw(text);
        Suggest(analysis, "governingLaw", law, 0.7);

        var liabilityCap = FindFirst(text,
            "(?:" + ContractLexicon.LiabilityWords + @")[^.]{0,200}?(?:" + ContractLexicon.LimitWords + @")\s+((?:[^.;\n]|\n(?!\s*\n)|(?<=\d)\.(?=\d)|(?<=\b(?:pr|kr|ca|inkl|ekskl|excl|incl|nr|bzw|ggf|zł|r|tys|mln|mio|zzgl|ca|ok|ecc))\.){3,140})");
        if (liabilityCap is not null)
        {
            liabilityCap = Regex.Replace(liabilityCap, @"\s+", " ", RegexOptions.None, RegexTimeout).Trim();
        }
        Suggest(analysis, "liabilityCap", liabilityCap, 0.55);
        int? capMonths = null;
        if (liabilityCap is not null)
        {
            capMonths = FindPeriodMonths(liabilityCap, ContractLexicon.PeriodPattern);
        }

        var changeOfControl = Matches(text, ContractLexicon.ChangeOfControlPattern);
        Suggest(analysis, "changeOfControl", changeOfControl ? "true" : "false", changeOfControl ? 0.8 : 0.45);

        Suggest(analysis, "paymentTerms", FindPaymentTerms(text), 0.55);

        var (annual, total) = FindValues(text, language);
        if (annual is not null)
        {
            Suggest(analysis, "annualValue", FormatAmount(annual.Value.Value), 0.5);
        }
        if (total is not null)
        {
            Suggest(analysis, "totalValue", FormatAmount(total.Value.Value), 0.5);
        }
        var currency = annual?.Currency ?? total?.Currency
            ?? FindFirst(text, @"\b(" + ContractLexicon.CurrencyCodes + @")\b")?.ToUpperInvariant()
            ?? ContractLexicon.CurrencyCode(FindFirst(text, @"\d\s*(" + ContractLexicon.CurrencySymbols + @")(?!\p{L})"), language)
            ?? ContractLexicon.CurrencyCode(FindFirst(text, @"(?<!\p{L})(" + ContractLexicon.CurrencySymbols + @")\s*\d"), language);
        Suggest(analysis, "currency", currency, 0.5);

        // Price adjustment
        string? priceAdjustment = null;
        var fixedIncrease = FindFirst(text,
            "(?:" + ContractLexicon.PriceWords + @")[^.]{0,120}?(?:" + ContractLexicon.IncreaseWords + @")[^.]{0,60}?(\d{1,2}(?:[.,]\d{1,2})?)\s*(?:" + ContractLexicon.PercentWords + ")");
        var indexLinked = Matches(text, ContractLexicon.IndexPattern);
        if (indexLinked)
        {
            priceAdjustment = "Index-linked";
        }
        else if (fixedIncrease is not null)
        {
            priceAdjustment = "Fixed increase of " + fixedIncrease + "% per year";
        }
        Suggest(analysis, "priceAdjustment", priceAdjustment, 0.5);

        var exclusive = Matches(text, ContractLexicon.ExclusivityPattern) && !Matches(text, ContractLexicon.NonExclusivePattern);
        if (exclusive)
        {
            Suggest(analysis, "exclusivity", "Exclusivity clause found", 0.5);
        }

        analysis.Deviations = FindDeviations(law, liabilityCap, capMonths, autoRenew, renewalMonths, indexLinked, fixedIncrease);
        analysis.Summary = BuildSummary(title, counterparty, startDate, endDate, noticeDays, autoRenew, renewalMonths, law, changeOfControl);
        return analysis;
    }


    /// <summary>Deviations from the DAFA standard position (placeholder standard until Legal confirms it).</summary>
    public static List<Deviation> FindDeviations(
        string? governingLaw, string? liabilityCap, int? capMonths, bool autoRenew, int? renewalMonths,
        bool indexLinked, string? fixedIncreasePercent)
    {
        var deviations = new List<Deviation>();
        const string capStandard = "Liability cap of at least 12 months' fees";
        if (capMonths is not null && capMonths.Value < 12)
        {
            deviations.Add(new Deviation { Severity = DeviationSeverity.High, Text = "Liability is capped at " + capMonths.Value + " months, below the standard.", Standard = capStandard });
        }
        else if (capMonths is not null)
        {
            deviations.Add(new Deviation { Severity = DeviationSeverity.None, Text = "Liability cap of " + capMonths.Value + " months.", Standard = capStandard });
        }
        else if (liabilityCap is not null)
        {
            deviations.Add(new Deviation { Severity = DeviationSeverity.Low, Text = "Liability cap found but not expressed in months: " + Shorten(liabilityCap, 90), Standard = capStandard });
        }

        const string renewalStandard = "Automatic renewal for at most 12 months at a time";
        if (autoRenew && renewalMonths is not null && renewalMonths.Value > 12)
        {
            deviations.Add(new Deviation { Severity = DeviationSeverity.Medium, Text = "Renews automatically for " + renewalMonths.Value + " months at a time.", Standard = renewalStandard });
        }
        else if (autoRenew && renewalMonths is not null)
        {
            deviations.Add(new Deviation { Severity = DeviationSeverity.None, Text = "Renews automatically for " + renewalMonths.Value + " months at a time.", Standard = renewalStandard });
        }

        const string priceStandard = "Price changes only by a published index";
        if (!indexLinked && fixedIncreasePercent is not null)
        {
            deviations.Add(new Deviation { Severity = DeviationSeverity.Medium, Text = "Price increase of " + fixedIncreasePercent + "% that is not linked to an index.", Standard = priceStandard });
        }
        else if (indexLinked)
        {
            deviations.Add(new Deviation { Severity = DeviationSeverity.None, Text = "Price adjustment follows an index.", Standard = priceStandard });
        }

        const string lawStandard = "Governing law stated (Danish law preferred)";
        if (governingLaw is null)
        {
            deviations.Add(new Deviation { Severity = DeviationSeverity.Medium, Text = "No governing law clause was found.", Standard = lawStandard });
        }
        else
        {
            deviations.Add(new Deviation { Severity = DeviationSeverity.None, Text = "Governing law: " + governingLaw + ".", Standard = lawStandard });
        }

        return deviations.OrderBy(d => (int)d.Severity).ToList();
    }

    // ---------- helpers ----------

    private static string Normalize(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return "";
        }
        var cleaned = text.Replace(' ', ' ').Replace('’', '\'').Replace('“', '"').Replace('”', '"');
        cleaned = Regex.Replace(cleaned, @"[ \t\r\f]+", " ", RegexOptions.None, RegexTimeout);
        // Keep the analysis bounded on very large files.
        return cleaned.Length > 400000 ? cleaned.Substring(0, 400000) : cleaned.Trim();
    }

    private static void Suggest(ContractAnalysis analysis, string field, string? value, double confidence, string? note = null)
    {
        if (!string.IsNullOrWhiteSpace(value))
        {
            analysis.Suggestions.Add(new FieldSuggestion { Field = field, Value = value.Trim(), Confidence = confidence, Note = note });
        }
    }

    private static string? FindFirst(string text, string pattern)
    {
        try
        {
            var match = Regex.Match(text, pattern, RegexFlags | RegexOptions.Singleline, RegexTimeout);
            if (match.Success && match.Groups.Count > 1)
            {
                var value = match.Groups[1].Value.Trim();
                return value.Length == 0 ? null : value;
            }
        }
        catch (RegexMatchTimeoutException)
        {
        }
        return null;
    }


    private static bool Matches(string text, string pattern)
    {
        try
        {
            return Regex.IsMatch(text, pattern, RegexFlags, RegexTimeout);
        }
        catch (RegexMatchTimeoutException)
        {
            return false;
        }
    }

    /// <summary>The first date after one of <paramref name="words"/> ("træder i kraft den 1. april 2025").</summary>
    private static ContractLexicon.DateRead? FindDate(string text, string words)
    {
        try
        {
            foreach (Match match in Regex.Matches(text, @"(?:" + words + @")\D{0,40}?" + ContractLexicon.DatePattern, RegexFlags, RegexTimeout))
            {
                var date = ContractLexicon.ParseDate(match.Groups["date"].Value);
                if (date is not null)
                {
                    return date;
                }
            }
        }
        catch (RegexMatchTimeoutException)
        {
        }
        return null;
    }

    public static DateOnly? ParseDate(string? value) => ContractLexicon.ParseDate(value)?.Date;

    public static int? ParseNumber(string? value) => ContractLexicon.ParseNumber(value);

    private static void SuggestDate(ContractAnalysis analysis, string field, ContractLexicon.DateRead? date, double confidence)
    {
        if (date is null)
        {
            return;
        }
        string? note = null;
        if (date.Alternative is not null)
        {
            var culture = CultureInfo.InvariantCulture;
            note = "Check this date: \u201C" + date.Text + "\u201D can mean " + date.Date.ToString("d MMMM yyyy", culture)
                + " or " + date.Alternative.Value.ToString("d MMMM yyyy", culture) + ".";
            confidence = 0.3;
        }
        Suggest(analysis, field, FormatDate(date.Date), confidence, note);
    }

    private static string FormatDate(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>"N years/months" in any language: group 1 the number, group 2 the unit. Months, or null.</summary>
    private static int? FindPeriodMonths(string text, string pattern)
    {
        try
        {
            foreach (Match match in Regex.Matches(text, pattern, RegexFlags | RegexOptions.Singleline, RegexTimeout))
            {
                var number = ContractLexicon.ParseNumber(match.Groups[1].Value);
                var perUnit = ContractLexicon.MonthsPerUnit(match.Groups[2].Value);
                if (number is > 0 && perUnit is not null)
                {
                    return number.Value * perUnit.Value;
                }
            }
        }
        catch (RegexMatchTimeoutException)
        {
        }
        return null;
    }

    private const string TerminationWords = @"terminat|opsig|ophør|kündig|uppsäg|oppsig|wypowied|rozwiąz|recess|disdett|cancel|sagt\s+op|siges\s+op|sägas\s+upp|sies\s+opp";
    private const string CureWords = @"(?:within|inden\s+for|indenfor|innen|inom|innerhalb(?:\s+von)?|binnen|w\s+ciągu|w\s+terminie|entro)\s*$";

    /// <summary>
    /// The notice period in days: "6 months' notice", "3 måneders varsel", "Kündigungsfrist von drei
    /// Monaten", "3-miesięcznego okresu wypowiedzenia", "preavviso di 3 mesi". A period in a sentence
    /// about termination wins; "within 30 days of notice" (a cure period) does not count.
    /// </summary>
    private static int? FindNoticeDays(string text)
    {
        try
        {
            var hits = new List<(int Index, int Days, bool Termination)>();
            var patterns = new[]
            {
                ContractLexicon.PeriodPattern + @"[^.\n]{0,40}?(?:" + ContractLexicon.NoticeWords + ")",
                @"(?:" + ContractLexicon.NoticeWords + @")[^.\n]{0,60}?" + ContractLexicon.PeriodPattern
            };
            foreach (var pattern in patterns)
            {
                foreach (Match match in Regex.Matches(text, pattern, RegexFlags, RegexTimeout))
                {
                    var number = ContractLexicon.ParseNumber(match.Groups[1].Value);
                    if (number is null or <= 0)
                    {
                        continue;
                    }
                    var numberAt = match.Groups[1].Index;
                    var before = text.Substring(Math.Max(0, numberAt - 25), numberAt - Math.Max(0, numberAt - 25));
                    if (Regex.IsMatch(before, CureWords, RegexFlags, RegexTimeout))
                    {
                        continue;
                    }
                    var from = Math.Max(0, match.Index - 120);
                    var around = text.Substring(from, Math.Min(text.Length, match.Index + match.Length + 60) - from);
                    hits.Add((match.Index, number.Value * ContractLexicon.DaysPerUnit(match.Groups[2].Value), Regex.IsMatch(around, TerminationWords, RegexFlags, RegexTimeout)));
                }
            }
            var best = hits.OrderBy(h => h.Termination ? 0 : 1).ThenBy(h => h.Index).FirstOrDefault();
            return hits.Count == 0 ? null : best.Days;
        }
        catch (RegexMatchTimeoutException)
        {
            return null;
        }
    }

    /// <summary>Automatic renewal; "forlænges ikke automatisk" or "does not renew automatically" is no.</summary>
    private static bool FindAutoRenew(string text)
    {
        try
        {
            foreach (var pattern in ContractLexicon.AutoRenewPatterns)
            {
                foreach (Match match in Regex.Matches(text, pattern, RegexFlags, RegexTimeout))
                {
                    var from = Math.Max(0, match.Index - 25);
                    var window = text.Substring(from, match.Index + match.Length - from);
                    if (!Regex.IsMatch(window, ContractLexicon.Negation, RegexFlags, RegexTimeout))
                    {
                        return true;
                    }
                }
            }
        }
        catch (RegexMatchTimeoutException)
        {
        }
        return false;
    }

    private static string? FindGoverningLaw(string text)
    {
        try
        {
            var best = ContractLexicon.LawPhrases
                .Select(l => (Match: Regex.Match(text, l.Pattern, RegexFlags, RegexTimeout), l.Law))
                .Where(x => x.Match.Success)
                .OrderBy(x => x.Match.Index)
                .FirstOrDefault();
            if (best.Law is not null)
            {
                return best.Law;
            }
        }
        catch (RegexMatchTimeoutException)
        {
            return null;
        }
        var clause = FindFirst(text, @"(governed\s+by[^.]{0,160}|governing\s+law[^.]{0,160}|subject\s+to\s+the\s+laws?\s+of[^.]{0,80}|construed\s+in\s+accordance\s+with[^.]{0,120})");
        var country = clause is null ? null : FindFirst(clause, @"laws?\s+of\s+(?:the\s+)?([A-Z][A-Za-z]+(?:\s+[A-Z][A-Za-z]+){0,3})");
        return country is null ? null : "Law of " + country;
    }

    /// <summary>
    /// Payment terms: "30 days net", "netto 30 dage", "løbende måned + 30 dage", "30 Tage netto",
    /// "w terminie 30 dni od daty doręczenia faktury", "30 giorni data fattura".
    /// </summary>
    private static string? FindPaymentTerms(string text)
    {
        var current = FindFirst(text, @"(?:" + ContractLexicon.CurrentMonthWords + @")\s*\+\s*(\d{1,3})\s*(?:" + ContractLexicon.DayUnit + @")\b");
        if (current is not null)
        {
            return "Current month + " + current + " days";
        }
        var days = FindFirst(text, @"(?:" + ContractLexicon.WithinWords + @")\s+(\d{1,3})\s*(?:\(\w+\)\s*)?(?:" + ContractLexicon.DayUnit + @")\b[^.]{0,60}?(?:" + ContractLexicon.InvoiceWords + ")")
            ?? FindFirst(text, @"\b(?:" + ContractLexicon.NetWords + @")\s*(\d{1,3})\s*(?:" + ContractLexicon.DayUnit + @")\b")
            ?? FindFirst(text, @"\b(\d{1,3})\s*(?:" + ContractLexicon.DayUnit + @")\s+(?:" + ContractLexicon.NetWords + @")\b")
            ?? FindFirst(text, @"\b(\d{1,3})\s*(?:" + ContractLexicon.DayUnit + @")\s+(?:from|after|efter|nach|ab|från|etter|fra|od|dalla|data)\b[^.]{0,40}?(?:" + ContractLexicon.InvoiceWords + ")");
        return days is null ? null : "Net " + days + " days";
    }

    private readonly record struct Amount(decimal Value, string? Currency);

    /// <summary>
    /// The annual and the total contract value: the first amount with a currency whose sentence says
    /// "annual" (årlig, jährlich, rocznie, annuo, ...) or "total" (samlet, Gesamt, łączna, complessivo, ...).
    /// Liability caps, discounts, penalties and thresholds are skipped.
    /// </summary>
    private static (Amount? Annual, Amount? Total) FindValues(string text, string language)
    {
        Amount? annual = null;
        Amount? total = null;
        var scan = text.Length > 60000 ? text.Substring(0, 60000) : text;
        try
        {
            foreach (Match match in Regex.Matches(scan, ContractLexicon.AmountPattern, RegexFlags, RegexTimeout))
            {
                var code = match.Groups["c1"].Success ? match.Groups["c1"].Value : match.Groups["c2"].Success ? match.Groups["c2"].Value : null;
                if (code is null)
                {
                    continue;
                }
                var value = ContractLexicon.ParseAmount(match.Groups["n"].Value, match.Groups["x"].Success ? match.Groups["x"].Value : null);
                if (value is null || value < 1000)
                {
                    continue;
                }
                var from = Math.Max(0, match.Index - 160);
                var before = scan.Substring(from, match.Index - from);
                var boundary = Regex.Matches(before, @"[.;!?]\s+(?=\p{Lu})|\n\s*\n", RegexOptions.None, RegexTimeout).LastOrDefault();
                if (boundary is not null)
                {
                    before = before.Substring(boundary.Index + boundary.Length);
                }
                var afterEnd = Math.Min(scan.Length, match.Index + match.Length + 40);
                var after = scan.Substring(match.Index + match.Length, afterEnd - match.Index - match.Length);
                var cut = Regex.Match(after, @"[.;!?]\s+\p{Lu}|\n", RegexOptions.None, RegexTimeout);
                if (cut.Success)
                {
                    after = after.Substring(0, cut.Index);
                }
                var near = before.Length > 60 ? before.Substring(before.Length - 60) : before;
                if (Regex.IsMatch(near, ContractLexicon.NotValueWords, RegexFlags, RegexTimeout))
                {
                    continue;
                }
                var amount = new Amount(value.Value, ContractLexicon.CurrencyCode(code, language));
                var annualAt = LastIndex(before, ContractLexicon.AnnualWords);
                var totalAt = LastIndex(before, ContractLexicon.TotalWords);
                var annualAfter = Regex.IsMatch(after, @"^\W{0,3}(?:" + ContractLexicon.AnnualWords + ")", RegexFlags, RegexTimeout);
                if (annualAfter || (annualAt >= 0 && annualAt > totalAt))
                {
                    annual ??= amount;
                }
                else if (totalAt >= 0)
                {
                    total ??= amount;
                }
                if (annual is not null && total is not null)
                {
                    break;
                }
            }
        }
        catch (RegexMatchTimeoutException)
        {
        }
        return (annual, total);
    }

    private static int LastIndex(string text, string pattern)
    {
        var last = Regex.Matches(text, pattern, RegexFlags, RegexTimeout).LastOrDefault();
        return last is null ? -1 : last.Index;
    }

    private static string FormatAmount(decimal value) => value.ToString("0.##", CultureInfo.InvariantCulture);

    // ---------- parties ----------

    /// <summary>
    /// Every party the text names: the two names of a "between X and Y" sentence (in any language,
    /// the group's own name last), then the names on party lines ("Supplier: Nordlys Data ApS, ...",
    /// "Kunde: ...", "Auftragnehmer: ...", "Zamawiający: ...", "Fornitore: ...").
    /// </summary>
    private static List<string> FindParties(string text)
    {
        var parties = new List<string>();
        var head = text.Length > 4000 ? text.Substring(0, 4000) : text;
        try
        {
            parties.AddRange(FindCounterpartySentence(head));
            foreach (Match match in Regex.Matches(
                head,
                @"^[ \t]*(?:" + ContractLexicon.PartyLabels + @")[ \t]*:[ \t]*([^\n]{2,160})",
                RegexFlags | RegexOptions.Multiline,
                RegexTimeout))
            {
                var name = PartyName(match.Groups[1].Value);
                if (name is not null && !parties.Contains(name, StringComparer.OrdinalIgnoreCase))
                {
                    parties.Add(name);
                }
            }
        }
        catch (RegexMatchTimeoutException)
        {
        }
        return parties;
    }

    private static string? PartyName(string line)
    {
        var cut = Regex.Split(line, @",|\(|;|\s+(?:" + ContractLexicon.NameEndWords + @")\b|\s+reg\.|\s+org\.", RegexFlags, RegexTimeout)[0];
        return Empty(CleanParty(cut));
    }

    private static List<string> FindCounterpartySentence(string head)
    {
        var end = @"(?:\s*\(|,|\s+(?:" + ContractLexicon.NameEndWords + @")\b|\.(?=\s+\p{Lu}\p{Ll})|\.$|\n)";
        foreach (var (between, and) in ContractLexicon.BetweenAnd)
        {
            var match = Regex.Match(
                head,
                @"\b" + between + @"[:\s]+(?:\(1\)\s*)?(.{2,120}?)" + end + @"[\s\S]{0,400}?\b" + and + @"\b[:\s]+(?:\(2\)\s*)?(.{2,120}?)" + end,
                RegexFlags,
                RegexTimeout);
            if (!match.Success)
            {
                continue;
            }
            // The second party first, as before, unless it is the group's own name.
            var names = new[] { Empty(CleanParty(match.Groups[2].Value)), Empty(CleanParty(match.Groups[1].Value)) }
                .Where(n => n is not null)
                .Select(n => n!)
                .ToList();
            if (names.Count > 0)
            {
                return names.OrderBy(n => IsOwnName(n, null) ? 1 : 0).ToList();
            }
        }
        return new List<string>();
    }

    // ---------- title ----------

    private static string? FindTitle(string text, string fileName)
    {
        var lines = text.Split('\n')
            .Select(l => l.Trim())
            .Where(l => l.Length > 0 && !Regex.IsMatch(l, ContractLexicon.BannerPattern, RegexFlags, RegexTimeout))
            .ToList();
        // A title line near the top: "IT Service and Support Agreement", "Leverance- og samarbejdsaftale",
        // "Liefervertrag", "Umowa dostawy", "Contratto di fornitura".
        var titleLine = lines.Take(8).FirstOrDefault(l =>
            l.Length is >= 3 and <= 90
            && !l.Contains(':')
            && !l.EndsWith('.')
            && l.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length <= 10
            && char.IsLetter(l[0])
            && Regex.IsMatch(l, @"(?<!\p{L})\p{L}*?(?:" + ContractLexicon.TitleWords + @")(?!\p{L})", RegexFlags, RegexTimeout));
        if (titleLine is not null)
        {
            return ToSentenceCase(titleLine);
        }
        var head = string.Join("\n", lines);
        head = head.Length > 600 ? head.Substring(0, 600) : head;
        var match = Regex.Match(head, @"\b((?:[A-Z][A-Za-z&\-]*\s+){0,5}(?:AGREEMENT|Agreement|CONTRACT|Contract|NDA|LEASE|Lease|ADDENDUM|Addendum))\b", RegexOptions.CultureInvariant, RegexTimeout);
        if (match.Success)
        {
            var title = match.Groups[1].Value.Trim();
            if (title.Length >= 3 && title.Length <= 90)
            {
                return ToSentenceCase(title);
            }
        }
        var name = Path.GetFileNameWithoutExtension(fileName ?? "").Replace('_', ' ').Replace('-', ' ').Trim();
        return name.Length == 0 ? null : name;
    }


    /// <summary>
    /// True for a name of the group itself: anything with "DAFA" in it, or one of the legal entity
    /// names given (case and spacing ignored, either name containing the other).
    /// </summary>
    public static bool IsOwnName(string name, IReadOnlyCollection<string>? ownNames)
    {
        if (name.Contains("DAFA", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }
        if (ownNames is null || ownNames.Count == 0)
        {
            return false;
        }
        var key = NameKey(name);
        return key.Length >= 3 && ownNames.Select(NameKey).Any(own => own.Length >= 3 && (own.Contains(key) || key.Contains(own)));
    }

    private static string NameKey(string value) =>
        Regex.Replace(value.ToLowerInvariant(), @"[^\p{L}\p{Nd}]+", " ", RegexOptions.None, RegexTimeout).Trim();

    private static string CleanParty(string value)
    {
        var cleaned = value.Replace("\n", " ").Trim().Trim(',', ';', ':', '"', '\'').Trim();
        // "der Nordwerk GmbH", "the Supplier Ltd", "la Rossi S.r.l.": no leading article.
        cleaned = Regex.Replace(cleaned, @"^(?:the|der|die|das|den|dem|des|il|la|lo|l'|i|la\s+società|la\s+ditta|firma|spółką|spółka)\s+", "", RegexFlags, RegexTimeout);
        // OCR reads the Polish "Sp. z o.o." as "Sp. z 0.0.".
        cleaned = Regex.Replace(cleaned, @"\bz\s*[o0]\.\s*[o0]\.", "z o.o.", RegexFlags, RegexTimeout);
        return cleaned.Length > 100 ? cleaned.Substring(0, 100).Trim() : cleaned;
    }

    private static string? Empty(string value) => value.Length < 2 ? null : value;

    private static string ToSentenceCase(string value)
    {
        if (value.Any(char.IsLower))
        {
            return value;
        }
        var lower = value.ToLowerInvariant();
        return char.ToUpperInvariant(lower[0]) + lower.Substring(1);
    }

    private static string Shorten(string value, int max) =>
        value.Length <= max ? value : value.Substring(0, max).TrimEnd() + "...";

    private static string BuildSummary(
        string? title, string? counterparty, DateOnly? startDate, DateOnly? endDate, int? noticeDays,
        bool autoRenew, int? renewalMonths, string? law, bool changeOfControl)
    {
        var culture = CultureInfo.InvariantCulture;
        var parts = new List<string>();
        var subject = string.IsNullOrWhiteSpace(title) ? "The document" : title!;
        parts.Add(counterparty is null ? subject + "." : subject + " with " + counterparty + ".");

        if (startDate is not null && endDate is not null)
        {
            parts.Add("It runs from " + startDate.Value.ToString("d MMM yyyy", culture) + " to " + endDate.Value.ToString("d MMM yyyy", culture) + ".");
        }
        else if (startDate is not null)
        {
            parts.Add("It starts on " + startDate.Value.ToString("d MMM yyyy", culture) + "; no end date was found.");
        }

        if (autoRenew)
        {
            parts.Add(renewalMonths is null
                ? "It renews automatically."
                : "It renews automatically for " + renewalMonths.Value + " months at a time.");
        }
        if (noticeDays is not null)
        {
            parts.Add("The notice period is " + noticeDays.Value + " days.");
        }
        if (law is not null)
        {
            parts.Add("Governing law: " + law + ".");
        }
        if (changeOfControl)
        {
            parts.Add("It contains a change of control clause.");
        }
        return string.Join(" ", parts);
    }
}
