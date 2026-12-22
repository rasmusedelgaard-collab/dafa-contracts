using System.Globalization;
using System.Text.RegularExpressions;

namespace Dafa.Contracts.Core.Services;

/// <summary>
/// December 2026: the words and formats the free reader (<see cref="HeuristicExtraction"/>) knows,
/// for the contract languages of the group: English, Danish, German, Swedish, Norwegian, Polish and
/// Italian. To add a language, add its words to the lists below (and its OCR language data, see
/// Infrastructure/tessdata/README.md); nothing else needs to change.
/// </summary>
public static class ContractLexicon
{
    internal const RegexOptions Flags = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    internal static readonly TimeSpan Timeout = TimeSpan.FromSeconds(2);

    /// <summary>Languages by ISO 639-1 code, with the Tesseract language data name.</summary>
    public static readonly IReadOnlyDictionary<string, string> TesseractNames = new Dictionary<string, string>
    {
        ["en"] = "eng", ["da"] = "dan", ["de"] = "deu", ["sv"] = "swe", ["no"] = "nor", ["pl"] = "pol", ["it"] = "ita"
    };

    // ---------- language ----------

    /// <summary>Short, frequent words that tell the languages apart (Danish and Norwegian by spelling).</summary>
    private static readonly (string Code, string[] Words)[] StopWords =
    {
        ("en", new[] { "the", "and", "of", "to", "shall", "this", "agreement", "with", "for", "which", "by", "be", "any" }),
        ("da", new[] { "og", "af", "til", "at", "det", "ikke", "skal", "efter", "aftalen", "mellem", "hvis", "kan", "eller", "som", "fra", "på", "ved", "parterne" }),
        ("no", new[] { "og", "av", "til", "at", "det", "ikke", "skal", "etter", "avtalen", "mellom", "hvis", "kan", "eller", "som", "fra", "på", "ved", "partene" }),
        ("sv", new[] { "och", "att", "av", "till", "är", "inte", "ska", "skall", "enligt", "avtalet", "mellan", "om", "eller", "som", "från", "på", "för", "parterna" }),
        ("de", new[] { "und", "der", "die", "das", "ist", "nicht", "mit", "von", "zu", "für", "den", "dem", "des", "wird", "vertrag", "vertrages", "auf" }),
        ("pl", new[] { "i", "w", "z", "na", "nie", "się", "do", "oraz", "umowy", "jest", "przez", "od", "lub", "które", "strony", "dnia" }),
        ("it", new[] { "il", "la", "di", "che", "e", "per", "del", "della", "non", "sono", "contratto", "le", "dei", "delle", "al", "alla", "parti" })
    };

    /// <summary>The language of a text ("en", "da", ...), or "en" when the text is too short to tell.</summary>
    public static string DetectLanguage(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return "en";
        }
        var sample = text.Length > 6000 ? text.Substring(0, 6000) : text;
        var words = Regex.Matches(sample.ToLowerInvariant(), @"\p{L}+", RegexOptions.None, Timeout)
            .Select(m => m.Value)
            .GroupBy(w => w)
            .ToDictionary(g => g.Key, g => g.Count());
        var best = "en";
        var bestScore = 0;
        foreach (var (code, list) in StopWords)
        {
            var score = list.Sum(w => words.TryGetValue(w, out var n) ? n : 0);
            if (score > bestScore)
            {
                best = code;
                bestScore = score;
            }
        }
        return bestScore < 3 ? "en" : best;
    }

    // ---------- numbers and units ----------

    /// <summary>Numbers written as words, 1 to 12 and a few more, in every language.</summary>
    private static readonly Dictionary<string, int> NumberWords = new(StringComparer.OrdinalIgnoreCase)
    {
        // English
        ["one"] = 1, ["two"] = 2, ["three"] = 3, ["four"] = 4, ["five"] = 5, ["six"] = 6, ["seven"] = 7,
        ["eight"] = 8, ["nine"] = 9, ["ten"] = 10, ["eleven"] = 11, ["twelve"] = 12, ["eighteen"] = 18,
        ["twenty-four"] = 24, ["twenty four"] = 24, ["thirty"] = 30, ["thirty-six"] = 36, ["thirty six"] = 36, ["sixty"] = 60, ["ninety"] = 90,
        // Danish, Norwegian
        ["et"] = 1, ["tre"] = 3, ["fire"] = 4, ["fem"] = 5, ["seks"] = 6, ["syv"] = 7, ["sju"] = 7, ["otte"] = 8, ["åtte"] = 8,
        ["ti"] = 10, ["elleve"] = 11, ["tolv"] = 12, ["atten"] = 18, ["tredive"] = 30, ["tretti"] = 30, ["halvfems"] = 90, ["nitti"] = 90,
        // Swedish
        ["ett"] = 1, ["två"] = 2, ["fyra"] = 4, ["åtta"] = 8, ["nio"] = 9, ["tio"] = 10, ["elva"] = 11, ["trettio"] = 30, ["nittio"] = 90,
        // German
        ["ein"] = 1, ["eine"] = 1, ["einen"] = 1, ["einem"] = 1, ["einer"] = 1, ["zwei"] = 2, ["drei"] = 3, ["vier"] = 4, ["fünf"] = 5,
        ["sechs"] = 6, ["sieben"] = 7, ["acht"] = 8, ["neun"] = 9, ["zehn"] = 10, ["elf"] = 11, ["zwölf"] = 12, ["dreißig"] = 30, ["neunzig"] = 90,
        // Polish
        ["dwa"] = 2, ["dwóch"] = 2, ["dwie"] = 2, ["trzy"] = 3, ["trzech"] = 3, ["cztery"] = 4, ["czterech"] = 4,
        ["pięć"] = 5, ["pięciu"] = 5, ["sześć"] = 6, ["sześciu"] = 6, ["siedem"] = 7, ["osiem"] = 8, ["dziewięć"] = 9, ["dziesięć"] = 10,
        ["dwanaście"] = 12, ["dwunastu"] = 12, ["trzydzieści"] = 30, ["trzydziestu"] = 30, ["dziewięćdziesiąt"] = 90,
        // Italian
        ["un"] = 1, ["uno"] = 1, ["una"] = 1, ["due"] = 2, ["quattro"] = 4, ["cinque"] = 5, ["sei"] = 6, ["sette"] = 7, ["otto"] = 8,
        ["nove"] = 9, ["dieci"] = 10, ["undici"] = 11, ["dodici"] = 12, ["diciotto"] = 18, ["trenta"] = 30, ["novanta"] = 90,
        // Left out on purpose because they are common words elsewhere: "en" (da/no/sv 1), "to" (da/no 2),
        // "ni" (da/no 9), "sex" (sv 6), "jeden" (pl 1, German "each").
    };

    /// <summary>Regex alternatives for a number: digits or a number word.</summary>
    public static readonly string NumberPattern =
        @"(\d{1,4}|" + string.Join("|", NumberWords.Keys.OrderByDescending(k => k.Length).Select(k => Regex.Escape(k).Replace(@"\ ", @"[\s-]"))) + ")";

    public const string DayUnit = @"days?|dage?|dagen|dages|tage?n?|tagen|dagar|dagars|dager|dagers|dni|dnia|dzień|giorni|giorno|gg";
    // Scans read with OCR can lose the accents ("maneders", "miesiecy"), so both spellings are accepted.
    public const string MonthUnit = @"months?|m[åa]neds?|m[åa]neder|m[åa]neders|monate?n?|monats|monatig\w*|m[åa]nad(?:er|ers|s)?|m[åa]naders|miesi[ąa]c\w*|miesi[ęe]cy|miesi[ęe]czn\w*|mes[ei]";
    public const string YearUnit = @"years?|[åa]rs?|jahre?n?|jahres|j[äa]hrig\w*|lat|rok|roku|lata|roczn\w*|ann[oi]";

    /// <summary>A number, an optional "(3)", then a day, month or year unit (in group 2), "3-months" and "3-miesięcznym" included.</summary>
    public static readonly string PeriodPattern =
        NumberPattern + @"\s*(?:\(\d+\)\s*)?-?\s*(" + DayUnit + "|" + MonthUnit + "|" + YearUnit + @")\b'?";

    public static int? ParseNumber(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }
        var cleaned = Regex.Replace(value.Trim(), @"\s+", " ");
        if (int.TryParse(cleaned, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number))
        {
            return number;
        }
        return NumberWords.TryGetValue(cleaned.Replace('-', ' '), out var word) || NumberWords.TryGetValue(cleaned, out word) ? word : null;
    }

    /// <summary>Months in a period unit: 12 for years, 1 for months, null for days.</summary>
    public static int? MonthsPerUnit(string unit)
    {
        if (Regex.IsMatch(unit, "^(?:" + YearUnit + ")$", Flags, Timeout)) return 12;
        if (Regex.IsMatch(unit, "^(?:" + MonthUnit + ")$", Flags, Timeout)) return 1;
        return null;
    }

    /// <summary>Days in a period unit: 1, 30 or 365.</summary>
    public static int DaysPerUnit(string unit)
    {
        var months = MonthsPerUnit(unit);
        return months == 12 ? 365 : months == 1 ? 30 : 1;
    }

    // ---------- dates ----------

    /// <summary>Month names and common short forms, nominative and genitive (Polish), in every language.</summary>
    private static readonly Dictionary<string, int> Months = BuildMonths();

    private static Dictionary<string, int> BuildMonths()
    {
        var names = new[]
        {
            // 1..12, each line one language
            "january,february,march,april,may,june,july,august,september,october,november,december",
            "januar,februar,marts,april,maj,juni,juli,august,september,oktober,november,december",
            "januar,februar,märz,april,mai,juni,juli,august,september,oktober,november,dezember",
            "januari,februari,mars,april,maj,juni,juli,augusti,september,oktober,november,december",
            "januar,februar,mars,april,mai,juni,juli,august,september,oktober,november,desember",
            "stycznia,lutego,marca,kwietnia,maja,czerwca,lipca,sierpnia,września,października,listopada,grudnia",
            "styczeń,luty,marzec,kwiecień,maj,czerwiec,lipiec,sierpień,wrzesień,październik,listopad,grudzień",
            "gennaio,febbraio,marzo,aprile,maggio,giugno,luglio,agosto,settembre,ottobre,novembre,dicembre",
            // short forms
            "jan,feb,mar,apr,may,jun,jul,aug,sep,oct,nov,dec",
            "jan,feb,mär,apr,mai,jun,jul,aug,sept,okt,nov,dez",
            "jan,febr,mrt,apr,maj,jun,jul,aug,sep,okt,nov,des",
            "sty,lut,mar,kwi,maj,cze,lip,sie,wrz,paź,lis,gru",
            "gen,feb,mar,apr,mag,giu,lug,ago,set,ott,nov,dic",
            "januar,februar,maerz,april,mai,juni,juli,august,september,oktober,november,dezember"
        };
        var months = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in names)
        {
            var parts = line.Split(',');
            for (var i = 0; i < parts.Length; i++)
            {
                months.TryAdd(parts[i], i + 1);
            }
        }
        return months;
    }

    private static readonly string MonthPattern =
        "(?:" + string.Join("|", Months.Keys.OrderByDescending(k => k.Length).Select(Regex.Escape)) + ")";

    /// <summary>
    /// One date in any supported form: 2025-04-01, 01.04.2025, 1/4/2025, 04/01/2025, 1. april 2025,
    /// 1 kwietnia 2025 r., 1° aprile 2025, April 1, 2025. Use inside a larger pattern; the date is group "date".
    /// </summary>
    public static readonly string DatePattern =
        @"(?<date>\d{4}-\d{1,2}-\d{1,2}" +
        @"|\d{1,2}[./-]\d{1,2}[./-](?:\d{4}|\d{2}(?!\d))" +
        @"|\d{1,2}(?:\.|st|nd|rd|th|°|º|-?go|-?ego)?\s*(?:de\s+|di\s+)?" + MonthPattern + @"\.?,?\s+\d{4}" +
        @"|" + MonthPattern + @"\.?\s+\d{1,2}(?:st|nd|rd|th)?,?\s+\d{4})";

    /// <summary>A date read from the text. <see cref="Alternative"/> is set when the date can be read two ways (03/04/2026).</summary>
    public sealed record DateRead(DateOnly Date, DateOnly? Alternative, string Text);

    public static DateRead? ParseDate(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }
        var text = Regex.Replace(value.Trim(), @"\s+", " ");
        try
        {
            var iso = Regex.Match(text, @"^(\d{4})-(\d{1,2})-(\d{1,2})$", RegexOptions.None, Timeout);
            if (iso.Success)
            {
                return Make(Int(iso.Groups[1]), Int(iso.Groups[2]), Int(iso.Groups[3]), null, text);
            }
            var numeric = Regex.Match(text, @"^(\d{1,2})([./-])(\d{1,2})\2(\d{4}|\d{2})$", RegexOptions.None, Timeout);
            if (numeric.Success)
            {
                var a = Int(numeric.Groups[1]);
                var b = Int(numeric.Groups[3]);
                var year = Int(numeric.Groups[4]);
                if (year < 100) year += 2000;
                // Dots are always day.month (Europe). With / or -, a number over 12 settles it; otherwise
                // read it day first, as in Europe, and keep the US reading as the alternative.
                if (numeric.Groups[2].Value == "." || a > 12)
                {
                    return Make(year, b, a, null, text);
                }
                if (b > 12)
                {
                    return Make(year, a, b, null, text);
                }
                var alternative = a == b ? null : Valid(year, a, b);
                return Make(year, b, a, alternative, text);
            }
            var dayFirst = Regex.Match(text, @"^(\d{1,2})(?:\.|st|nd|rd|th|°|º|-?go|-?ego)?\s*(?:de\s+|di\s+)?(" + MonthPattern + @")\.?,?\s+(\d{4})$", Flags, Timeout);
            if (dayFirst.Success && Months.TryGetValue(dayFirst.Groups[2].Value, out var m1))
            {
                return Make(Int(dayFirst.Groups[3]), m1, Int(dayFirst.Groups[1]), null, text);
            }
            var monthFirst = Regex.Match(text, "^(" + MonthPattern + @")\.?\s+(\d{1,2})(?:st|nd|rd|th)?,?\s+(\d{4})$", Flags, Timeout);
            if (monthFirst.Success && Months.TryGetValue(monthFirst.Groups[1].Value, out var m2))
            {
                return Make(Int(monthFirst.Groups[3]), m2, Int(monthFirst.Groups[2]), null, text);
            }
        }
        catch (RegexMatchTimeoutException)
        {
        }
        return null;
    }

    private static int Int(Group group) => int.Parse(group.Value, CultureInfo.InvariantCulture);

    private static DateRead? Make(int year, int month, int day, DateOnly? alternative, string text)
    {
        var date = Valid(year, month, day);
        return date is null ? null : new DateRead(date.Value, alternative, text);
    }

    private static DateOnly? Valid(int year, int month, int day) =>
        year is >= 1990 and <= 2100 && month is >= 1 and <= 12 && day >= 1 && day <= DateTime.DaysInMonth(year, month)
            ? new DateOnly(year, month, day)
            : null;

    /// <summary>Words that introduce the start date ("in force", "effective").</summary>
    public const string StartWords =
        // English
        @"effective\s+date|effective\s+as\s+of|effective\s+from|commenc\w+\s+on|enters?\s+into\s+force\s+on|with\s+effect\s+from|start\s+date|" +
        // Danish
        @"træder\s+i\s+kraft|trådt\s+i\s+kraft|ikrafttræden\w*|gælder\s+fra|gældende\s+fra|med\s+virkning\s+fra|fra\s+og\s+med|startdato|" +
        // German
        @"tritt\s+(?:mit\s+Wirkung\s+)?(?:am|zum|ab|mit)|tritt\s+(?:\w+\s+){0,3}in\s+Kraft|in\s+Kraft\s+(?:ab|am|mit)|gilt\s+ab|mit\s+Wirkung\s+(?:zum|vom|ab)|beginnt\s+am|Vertragsbeginn|Beginn\s+am|" +
        // Swedish
        @"träder\s+i\s+kraft|gäller\s+från|från\s+och\s+med|med\s+verkan\s+från|startdatum|" +
        // Norwegian
        @"trer\s+i\s+kraft|gjelder\s+fra|med\s+virkning\s+fra|" +
        // Polish
        @"wchodzi\s+w\s+życie|obowiązuje\s+od|z\s+dniem|od\s+dnia|data\s+rozpoczęcia|" +
        // Italian
        @"entra\s+in\s+vigore|decorre\s+dal|a\s+decorrere\s+dal|con\s+effetto\s+dal|data\s+di\s+inizio|valido\s+dal";

    /// <summary>Words of the signing date, used for the start date only when no word above is found.</summary>
    public const string SignedWords =
        @"dated|made\s+on|entered\s+into\s+on|indgået\s+den|dateret|geschlossen\s+am|vom|ingånget\s+den|daterat|inngått\s+den|datert|zawarta\s+w\s+dniu|stipulato\s+(?:in\s+data\s+)?il|sottoscritto\s+il";

    /// <summary>Words that introduce the end date.</summary>
    public const string EndWords =
        // English
        @"expir\w+\s+on|terminat\w+\s+on|remain\w*\s+in\s+(?:force|effect)\s+until|until|ends?\s+on|end\s+date|" +
        // Danish
        @"løber\s+til|udløber|ophører|til\s+og\s+med|slutdato|indtil|gælder\s+til|" +
        // German
        @"endet\s+am|endet\s+mit\s+Ablauf\s+des|läuft\s+bis|bis\s+zum|Vertragsende|befristet\s+bis|" +
        // Swedish
        @"upphör|löper\s+till|gäller\s+till|till\s+och\s+med|slutdatum|" +
        // Norwegian
        @"utløper|løper\s+til|opphører|sluttdato|" +
        // Polish
        @"do\s+dnia|wygasa|obowiązuje\s+do|data\s+zakończenia|" +
        // Italian
        @"scade\s+il|fino\s+al|termina\s+il|data\s+di\s+scadenza|data\s+di\s+fine|scadenza";

    /// <summary>"Initial term of N years" and its translations; group 1 the number, group 2 the unit.</summary>
    public static readonly string TermPattern =
        @"(?:term|period|løbetid|periode|laufzeit|dauer|löptid|period|varighet|okres|czas\s+określony|durata|periodo)\s+(?:of|på|von|om|på|na|di)?\s*(?:\w+\s+){0,1}?" + PeriodPattern;

    /// <summary>"Successive periods of 12 months", "12 måneder ad gangen", "um jeweils ein Jahr", "per periodi di 12 mesi".</summary>
    public static readonly string[] RenewalPatterns =
    {
        @"(?:successive|additional|further|renewal|subsequent)\s+(?:periods?|terms?)\s+of\s+" + PeriodPattern,
        @"(?:forlænges|fornyes|forlenges|förlängs|förnyas|verlängert\s+sich|przedłuża\s+się|si\s+rinnova)(?:\s+\w+){0,3}?\s+(?:med|for|um|o|na|di|per)\s+(?:yderligere\s+|ytterligere\s+|ytterligare\s+|weitere\s+|jeweils\s+|kolejne\s+|ulteriori\s+|un\s+)?(?:periode[rn]?\s+(?:af|på)\s+|perioder\s+om\s+|okres\w*\s+|periodi\s+di\s+)?" + PeriodPattern,
        @"renew\w*\s+(?:automatically\s+)?for\s+(?:successive\s+|additional\s+|further\s+)?(?:periods?\s+of\s+|terms?\s+of\s+)?" + PeriodPattern,
        @"(?:perioder|periode|perioden)\s+(?:af|på)\s+" + PeriodPattern,
        PeriodPattern + @"\s+(?:ad\s+gangen|av\s+gangen|i\s+taget|åt\s+gången)",
        @"(?:um|für)\s+(?:jeweils\s+)?(?:weitere\s+)?" + PeriodPattern,
        @"(?:med|för)\s+(?:ytterligare\s+)?" + PeriodPattern + @"\s+(?:i\s+taget|åt\s+gången)",
        @"(?:kolejne|następne)\s+(?:okresy?\s+)?" + PeriodPattern,
        @"(?:per\s+(?:ulteriori\s+)?periodi\s+di|di\s+ulteriori)\s+" + PeriodPattern
    };

    // ---------- notice, renewal, law, other clauses ----------

    public const string NoticeWords =
        @"notice|varsel|varsling|opsigelse\w*|opsiges|k[üu]ndigungsfrist\w*|k[üu]ndigung\w*|gek[üu]ndigt|k[üu]ndbar|upps[äa]gning\w*|s[äa]gas\s+upp|oppsigelse\w*|sies\s+opp|wypowiedzeni\w*|preavviso|disdett\w*|recesso";

    /// <summary>Automatic renewal in every language; a negation in or just before the match ("does not", "ikke") cancels it.</summary>
    public static readonly string[] AutoRenewPatterns =
    {
        @"automatic(?:ally)?\s+(?:be\s+)?renew|auto[- ]?renew|renew(?:s|ed)?\s+automatically|tacit(?:ly)?\s+renew|successive\s+(?:periods?|terms?)|shall\s+be\s+extended\s+automatically",
        @"(?:forlænges|fornyes|forlænger\s+sig)(?:\s+\w+){0,2}?\s+(?:automatisk|stiltiende)|(?:automatisk|stiltiende)\s+(?:forlængelse|fornyelse)",
        @"verlängert\s+sich(?:\s+\w+){0,3}?\s+(?:automatisch|stillschweigend|jeweils|um)|(?:automatische|stillschweigende)\s+Verlängerung",
        @"(?:förlängs|förnyas)(?:\s+\w+){0,2}?\s+(?:automatiskt|därefter|med)|automatisk\s+förlängning",
        @"(?:forlenges|fornyes)(?:\s+\w+){0,2}?\s+(?:automatisk|stilltiende)|automatisk\s+(?:forlengelse|fornyelse)",
        @"przedłuża\s+się(?:\s+\w+){0,2}?\s+(?:automatycznie|na\s+kolejn\w+)|automatyczn\w+\s+przedłużeni\w+|ulega\s+(?:automatycznemu\s+)?przedłużeniu",
        @"si\s+rinnova(?:\s+\w+){0,2}?\s+(?:tacitamente|automaticamente|di\s+anno)|tacito\s+rinnovo|rinnovo\s+(?:tacito|automatico)|rinnovat\w+\s+(?:tacitamente|automaticamente)"
    };

    public const string Negation = @"\b(?:not|no|never|ikke|ej|inte|nicht|kein\w*|nie|non)\b";

    /// <summary>Governing law phrases in every language, mapped to the law.</summary>
    public static readonly (string Pattern, string Law)[] LawPhrases =
    {
        (@"dansk\w*\s+ret\b|Danish\s+law|laws?\s+of\s+Denmark|dänisch\w*\s+Recht|dansk\s+rätt|dansk\s+rett|praw\w*\s+duńsk\w*|(?:legge|diritto)\s+danese", "Danish law"),
        (@"svensk\w*\s+(?:rätt|lag)\b|Swedish\s+law|laws?\s+of\s+Sweden|schwedisch\w*\s+Recht|svensk\s+ret\b|svensk\s+rett|praw\w*\s+szwedzk\w*|(?:legge|diritto)\s+svedese", "Swedish law"),
        (@"norsk\w*\s+(?:rett|lov)\b|Norwegian\s+law|laws?\s+of\s+Norway|norwegisch\w*\s+Recht|norsk\s+ret\b|norsk\s+rätt|praw\w*\s+norwesk\w*|(?:legge|diritto)\s+norvegese", "Norwegian law"),
        (@"deutsch\w*\s+Recht|Recht\s+der\s+Bundesrepublik|German\s+law|laws?\s+of\s+Germany|tysk\s+(?:ret|rätt|rett)\b|praw\w*\s+niemieck\w*|(?:legge|diritto)\s+tedesc\w*", "German law"),
        (@"praw\w*\s+polsk\w*|Rzeczypospolitej\s+Polskiej|Polish\s+law|laws?\s+of\s+Poland|polnisch\w*\s+Recht|polsk\s+(?:ret|rätt|rett)\b|(?:legge|diritto)\s+polacc\w*", "Polish law"),
        (@"legge\s+italiana|diritto\s+italiano|legislazione\s+italiana|Italian\s+law|laws?\s+of\s+Italy|italienisch\w*\s+Recht|italiensk\s+(?:ret|rätt|rett)\b|praw\w*\s+włosk\w*", "Italian law"),
        (@"English\s+law|laws?\s+of\s+England|engelsk\s+(?:ret|rätt|rett)\b|englisch\w*\s+Recht|praw\w*\s+angielsk\w*|(?:legge|diritto)\s+inglese", "English law"),
        (@"Swiss\s+law|laws?\s+of\s+Switzerland|schweizerisch\w*\s+Recht|schweizisk\s+(?:ret|rätt|rett)\b|praw\w*\s+szwajcarsk\w*|(?:legge|diritto)\s+svizzer\w*", "Swiss law"),
        (@"Dutch\s+law|laws?\s+of\s+the\s+Netherlands|niederländisch\w*\s+Recht|hollandsk\s+ret\b|nederländsk\s+rätt|nederlandsk\s+rett|praw\w*\s+holendersk\w*|(?:legge|diritto)\s+olandese", "Dutch law"),
        (@"Chinese\s+law|laws?\s+of\s+the\s+People's\s+Republic\s+of\s+China|PRC\s+law|chinesisch\w*\s+Recht|kinesisk\s+(?:ret|rätt|rett)\b|praw\w*\s+chińsk\w*|(?:legge|diritto)\s+cinese", "Chinese law"),
        (@"laws?\s+of\s+(?:the\s+State\s+of\s+)?New\s+York|New\s+York\s+law", "New York law"),
        (@"laws?\s+of\s+(?:the\s+State\s+of\s+)?Delaware|Delaware\s+law", "Delaware law")
    };

    public const string LiabilityWords = @"liabilit\w+|ansvar\w*|haftung\w*|odpowiedzialno\w+|responsabilit\w+";
    public const string LimitWords =
        @"shall\s+not\s+exceed|limited\s+to|capped\s+at|not\s+exceed|begrænset\s+til|max(?:imalt|imum)?|højst|begränsa\w*\s+till|begrenset\s+til|beschränkt\s+auf|begrenzt\s+auf|höchstens|ograniczon\w+\s+do|nie\s+(?:może\s+)?przekracza\w*|limitat\w+\s+a|non\s+(?:potrà|può)\s+superare|massim\w+\s+di";

    public const string ChangeOfControlPattern =
        @"change\s+(?:of|in)\s+control|ejerskifte|kontrolskifte|ændring\w*\s+(?:af|i)\s+(?:den\s+)?(?:bestemmende\s+indflydelse|kontrol\w*)|Kontrollwechsel|Wechsel\s+der\s+Kontrolle|Gesellschafterwechsel|ägarförändring|ägarbyte|ägarskifte|ändrad\s+kontroll|eierskifte|endring\s+(?:av|i)\s+kontroll\w*|kontrollskifte|zmian\w+\s+kontroli|zmian\w+\s+(?:struktury\s+)?właściciel\w*|cambio\s+di\s+controllo|mutamento\s+del(?:l')?\s*controllo|cambiamento\s+(?:di|del)\s+controllo";

    public const string ExclusivityPattern = @"\b(?:exclusiv(?:e|ity)|eksklusiv\w*|eneret\w*|enerett\w*|eneforhandl\w*|exklusiv\w*|ausschließlich\w*|alleinvertrieb\w*|ensamrätt\w*|wyłączno\w+|esclusiv\w+)\b";
    public const string NonExclusivePattern = @"non[- ]exclusive|ikke[- ]eksklusiv|ikke\s+eneret|nicht[- ](?:exklusiv|ausschließlich)|icke[- ]exklusiv|inte\s+exklusiv|niewyłączn\w+|non\s+esclusiv\w+";

    public const string IndexPattern =
        @"consumer\s+price\s+index|net\s+price\s+index|\bCPI\b|\bHICP\b|index[- ]linked|adjust\w*[^.]{0,60}?\bindex\b|\bindex\w*\s+(?:regulat|adjust)|" +
        @"nettoprisindeks|forbrugerprisindeks|prisindeks|indeksreguler\w*|reguleres\s+\w*\s*efter\s+\w*indeks|Verbraucherpreisindex|\bVPI\b|Preisindex|indexiert|Wertsicherung|konsumentprisindex|indexreglering|indexera\w*|konsumprisindeks|indeksregulering|wskaźnik\w*\s+cen|inflacj\w*|indeksacj\w*|waloryzacj\w*|indice\s+(?:dei\s+prezzi|ISTAT|FOI)|\bISTAT\b|indicizza\w*|rivalutazion\w*";

    public const string PriceWords = @"prices?|fees?|rates?|charges?|pris\w*|preis\w*|vergütung|ceny|cen[ay]?|wynagrodzeni\w*|prezz\w+|tariff\w*|corrispettiv\w*";
    public const string IncreaseWords = @"increase\w*|adjust\w*|rais\w*|forhøj\w*|reguler\w*|stig\w*|erhöh\w*|anpass\w*|höj\w*|øk\w*|juster\w*|podwyż\w*|wzro\w*|aument\w*|adegu\w*";
    public const string PercentWords = @"%|procent|prozent|per\s*cent|percent|proc\.?|per\s+cento";

    public const string InvoiceWords = @"invoice\w*|faktur\w*|rechnung\w*|fattur\w*|räkning";
    public const string WithinWords = @"within|inden\s+for|indenfor|innen|inom|innerhalb\s+von|binnen|w\s+terminie|w\s+ciągu|entro";
    public const string NetWords = @"net|netto|netto\s+kasse|netto\s+kassa|rein\s+netto|netti";
    public const string CurrentMonthWords = @"løbende\s+måned|løpende\s+måned|löpande\s+månad|laufende[rn]?\s+Monat|current\s+month|end\s+of\s+month|fine\s+mese|koniec\s+miesiąca";

    // ---------- parties and titles ----------

    /// <summary>Labels of party lines ("Supplier: ...") in every language.</summary>
    public const string PartyLabels =
        // English
        @"supplier|customer|vendor|buyer|seller|purchaser|contractor|client|service\s+provider|provider|licensor|licensee|landlord|tenant|lessor|lessee|consultant|distributor|party\s+[a-d1-4]|" +
        // Danish, Norwegian
        @"kunde|køber|kjøper|leverandør|sælger|selger|udlejer|utleier|lejer|leietaker|leasinggiver|leasingtager|rådgiver|konsulent|entreprenør|bygherre|forhandler|licensgiver|licenstager|oppdragsgiver|part\s+[a-d1-4]|" +
        // German
        @"auftraggeber(?:in)?|auftragnehmer(?:in)?|lieferant|käufer(?:in)?|verkäufer(?:in)?|vermieter(?:in)?|mieter(?:in)?|lizenzgeber(?:in)?|lizenznehmer(?:in)?|dienstleister|berater|partei\s+[a-d1-4]|vertragspartner|" +
        // Swedish
        @"leverantör(?:en)?|kund(?:en)?|köpare(?:n)?|säljare(?:n)?|hyresvärd(?:en)?|hyresgäst(?:en)?|beställare(?:n)?|uppdragsgivare(?:n)?|konsult(?:en)?|" +
        // Polish
        @"dostawca|zamawiający|wykonawca|klient|kupujący|sprzedający|wynajmujący|najemca|zleceniodawca|zleceniobiorca|licencjodawca|licencjobiorca|usługodawca|usługobiorca|strona\s+[a-d1-4]|" +
        // Italian
        @"fornitore|cliente|committente|appaltatore|acquirente|venditore|locatore|conduttore|licenziante|licenziatario|prestatore|parte\s+[a-d1-4]";

    /// <summary>"between X and Y" in every language: the word before, the word between, and words that end a name.</summary>
    public static readonly (string Between, string And)[] BetweenAnd =
    {
        ("between", "and"), ("mellem", "og"), ("mellom", "og"), ("mellan", "och"), ("zwischen", "und"),
        ("pomiędzy", "(?:a|oraz)"), ("między", "(?:a|oraz)"), ("tra", "e"), ("fra", "e")
    };

    public const string NameEndWords =
        @"hereinafter|a\s+company|herefter|heretter|i\s+det\s+følgende|nedan\s+kallad|nachfolgend|im\s+Folgenden|vertreten|zwan\w+|z\s+siedzibą|di\s+seguito|in\s+persona|con\s+sede|CVR|KRS|NIP|P\.\s*IVA|org\.?\s*nr|HRB";

    /// <summary>Lines that are not the title: banners, drafts, footers, in every language.</summary>
    public const string BannerPattern =
        @"not\s+a\s+real|fictional|fiktiv\w*|\btest\s*document|testdokument|ikke\s+en\s+rigtig|\bsample\b|\beksempel\b|confidential|fortrolig|\bdraft\b|\budkast\b|\bpage\s+\d|\bside\s+\d|" +
        @"\bentwurf\b|vertraulich|\bmuster\b|\bseite\s+\d|\butkast\b|konfidentiell|konfidensiell|\bsida\s+\d|\bprojekt\b|poufne|\bwzór\b|\bstrona\s+\d|\bbozza\b|riservat\w*|fac[- ]?simile|\bpagina\s+\d";

    /// <summary>Words a contract title holds, alone or at the end of a word ("samarbejdsaftale", "Liefervertrag").</summary>
    public const string TitleWords =
        @"agreement|contract|lease|addendum|amendment|nda|" +
        @"aftale|kontrakt|overenskomst|tillæg|allonge|avtale|avtal|tillägg|tillegg|" +
        @"vertrag|vereinbarung|nachtrag|" +
        @"umowa|umowy|aneks|porozumienie|" +
        @"contratto|accordo|convenzione";

    // ---------- amounts and currencies ----------

    public const string CurrencyCodes = @"DKK|EUR|USD|SEK|NOK|GBP|PLN|CHF|CNY";
    public const string CurrencySymbols = @"kr\.?|€|\$|£|zł|zl|euro|eur|złotych|zlotych|kroner|kronor|danske\s+kroner";
    private const string Multipliers = @"mio\.?|mln\.?|mill\.?|million\w*|millioner|miljoner|millionen|milioni?|milionów|mia\.?|mrd\.?|bn|billion";

    /// <summary>An amount next to its currency: "DKK 2.250.000", "480,000 EUR", "€ 1 234,56", "10 000,00 zł", "DKK 2,5 mio.".</summary>
    public static readonly string AmountPattern =
        @"(?:(?<c1>" + CurrencyCodes + "|" + CurrencySymbols + @")\s*)?" +
        @"(?<n>\d{1,3}(?:[.,'\u00A0\u202F ]\d{3})+(?:[.,]\d{1,2})?|\d+(?:[.,]\d{1,2})?)(?:,-|,–|\.-)?" +
        @"(?:\s*(?<x>" + Multipliers + @"))?" +
        @"(?:\s*(?<c2>" + CurrencyCodes + "|" + CurrencySymbols + "))?";

    public const string AnnualWords =
        @"annual\w*|per\s+(?:year|annum)|yearly|a\s+year|each\s+year|årlig\w*|om\s+året|pr\.?\s*år|per\s+år|om\s+året|jährlich\w*|pro\s+Jahr|im\s+Jahr|Jahres\w*|årligen|rocznie|roczn\w+|na\s+rok|w\s+skali\s+roku|annu[oa]\w*|all'anno|l'anno|per\s+anno|ogni\s+anno";
    public const string TotalWords =
        @"total\w*|contract\s+value|aggregate|samlet|samlede|aftaleværdi\w*|kontraktværdi\w*|i\s+alt|gesamt\w*|Vertragswert\w*|Auftragswert\w*|Gesamtwert\w*|totalt|avtalsvärde\w*|kontraktsvärde\w*|avtaleverdi\w*|kontraktsverdi\w*|łączn\w+|całkowit\w+|wartość\s+umowy|wartości\s+umowy|valore\s+(?:complessivo|totale|del\s+contratto)|importo\s+(?:complessivo|totale)";
    /// <summary>Amounts that are not the contract value: liability caps, discounts, penalties, thresholds.</summary>
    public const string NotValueWords =
        @"liabilit\w*|ansvar\w*|haftung|odpowiedzialno\w*|responsabilit\w*|rabat\w*|discount\w*|bonus|penalt\w*|\bbod\b|bøde\w*|Vertragsstrafe|\bkara\b|kar\w+\s+umown\w+|penal\w*|over\s*$|above\s*$|exceed\w*|über\s*$|överstig\w*|over\s+$|powyżej|oltre|\bcap\b|insurance|forsikring|Versicherung|försäkring|ubezpiecz\w*|assicura\w*|deposit\w*|depositum|garanti\w*|Garantie|gwarancj\w*|kaution|kaucj\w*|cauzion\w*";

    /// <summary>The ISO code of a currency code or symbol; "kr" depends on the language of the document.</summary>
    public static string? CurrencyCode(string? token, string language)
    {
        if (string.IsNullOrWhiteSpace(token))
        {
            return null;
        }
        var t = Regex.Replace(token.Trim().TrimEnd('.').ToLowerInvariant(), @"\s+", " ");
        return t switch
        {
            "dkk" or "eur" or "usd" or "sek" or "nok" or "gbp" or "pln" or "chf" or "cny" => t.ToUpperInvariant(),
            "€" or "euro" => "EUR",
            "$" => "USD",
            "£" => "GBP",
            "zł" or "zl" or "złotych" or "zlotych" => "PLN",
            "danske kroner" => "DKK",
            "kronor" => "SEK",
            "kr" or "kroner" => language switch { "sv" => "SEK", "no" => "NOK", "da" => "DKK", _ => t == "kroner" ? "DKK" : null },
            _ => null
        };
    }

    /// <summary>
    /// A number in any common format: 2.250.000 and 2,250,000 (thousands), 1.234,56 and 1,234.56,
    /// 1 234,56, 1'234.56. Returns null when it is not a number.
    /// </summary>
    public static decimal? ParseAmount(string? value, string? multiplier = null)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }
        var s = Regex.Replace(value.Trim(), @"[\s\u00A0\u202F']", "");
        var lastDot = s.LastIndexOf('.');
        var lastComma = s.LastIndexOf(',');
        string normal;
        if (lastDot >= 0 && lastComma >= 0)
        {
            // Both: the last one is the decimal mark.
            var dec = lastDot > lastComma ? '.' : ',';
            var group = dec == '.' ? ',' : '.';
            normal = s.Replace(group.ToString(), "").Replace(dec, '.');
        }
        else if (lastDot >= 0 || lastComma >= 0)
        {
            var mark = lastDot >= 0 ? '.' : ',';
            var count = s.Count(ch => ch == mark);
            var after = s.Length - s.LastIndexOf(mark) - 1;
            // One mark followed by exactly three digits, or several marks: thousands. Otherwise decimals.
            normal = count > 1 || after == 3 ? s.Replace(mark.ToString(), "") : s.Replace(mark, '.');
        }
        else
        {
            normal = s;
        }
        if (!decimal.TryParse(normal, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var number))
        {
            return null;
        }
        var factor = multiplier?.Trim().ToLowerInvariant() switch
        {
            null or "" => 1m,
            var m when m.StartsWith("mia", StringComparison.Ordinal) || m.StartsWith("mrd", StringComparison.Ordinal) || m == "bn" || m.StartsWith("billion", StringComparison.Ordinal) => 1_000_000_000m,
            _ => 1_000_000m
        };
        return number * factor;
    }
}
