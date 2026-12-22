using System.Text.RegularExpressions;
using Dafa.Contracts.Core.Abstractions;

namespace Dafa.Contracts.Core.Services;

/// <summary>
/// December 2026 (multi-document upload): suggests whether a file is a main contract, an appendix,
/// an amendment or something else, from its file name and the start of its text. Keywords in
/// English, Danish, German, Swedish, Norwegian, Polish and Italian. Used by the test-mode analyzer and as the fallback of the Azure OpenAI analyzer.
/// Only a suggestion: the user confirms every role before anything is saved.
/// </summary>
public static class DocumentRoleDetector
{
    private const RegexOptions Flags = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(1);

    // "Appendix 2", "Bilag B", "Schedule 3", "Annex 1", "Exhibit A", "Underbilag 2.1".
    private const string AppendixWords = @"bilaga|(?:under)?bilag|appendix|annex|schedule|exhibit|attachment|anlage|anhang|bilaga|vedlegg|załącznik|zalacznik|allegato|annesso";
    // "Amendment 1", "Addendum No. 2", "Tillæg 3", "Allonge 1", "Side letter", "Change order".
    private const string AmendmentWords = @"amendment|addendum|tillæg|tillaeg|allonge|side\s+letter|change\s+order|ændringsaftale|aendringsaftale|supplement|" +
        @"nachtrag|änderungsvereinbarung|ergänzungsvereinbarung|tilläggsavtal|tillägg|ändringsavtal|tillegg|endringsavtale|aneks|atto\s+(?:integrativo|modificativo)|modifica";
    private const string NumberPart = @"(?:\s*(?:no\.?|nr\.?|number|nummer|numer|n\.|n°|#)?\s*([0-9]{1,3}(?:\.[0-9]{1,2})?|[A-Z](?![a-z])))?";
    // "to the Master Supply Agreement dated ...", "til Rammeaftale om levering ...".
    private const string ParentPart =
        @"\s*(?:to|til|of|for|af|vedr\.?|vedrørende|under|zu[mr]?|zur|till|do|al|alla|allo|del|della|dello)\s+(?:the\s+|den\s+|det\s+|dem\s+|der\s+|des\s+|il\s+|la\s+|lo\s+|l')?(.{4,120}?)" +
        @"(?:\s+dated|\s+dateret|\s+vom|\s+daterat|\s+datert|\s+z\s+dnia|\s+del\s+\d|\s+af\s+\d|\s+of\s+\d|\s+between|\s+mellem|\s+zwischen|\s+mellan|\s+mellom|\s+między|\s+pomiędzy|\s+tra\s|\s*[,.;:(\n]|$)";

    private static readonly string[] OtherWords =
    {
        "approval log", "godkendelseslog", "invoice", "faktura", "purchase order", "indkøbsordre", "price list", "prisliste",
        "rechnung", "bestellung", "preisliste", "inköpsorder", "prislista", "innkjøpsordre", "zamówienie", "cennik", "fattura", "ordine d'acquisto", "listino prezzi"
    };

    public static DocumentRoleSuggestion Detect(string? text, string fileName)
    {
        var name = Path.GetFileNameWithoutExtension(fileName ?? "").Replace('_', ' ').Replace('-', ' ');
        var head = HeadOf(text);

        // 1. The first lines of the text: the strongest signal.
        var fromText = FromHeading(head);
        if (fromText is not null)
        {
            fromText.Confidence = 0.85;
            return fromText;
        }

        // 2. The file name: "Bilag 2 - SLA.pdf", "Amendment 1 Nordisk Plast.pdf".
        var fromName = FromHeading(name);
        if (fromName is not null)
        {
            fromName.Confidence = 0.7;
            fromName.Reason = "The file name says " + Quote(name) + ".";
            return fromName;
        }

        foreach (var word in OtherWords)
        {
            if (head.StartsWith(word, StringComparison.OrdinalIgnoreCase) || name.Contains(word, StringComparison.OrdinalIgnoreCase))
            {
                return new DocumentRoleSuggestion { Kind = "Other", Confidence = 0.6, Reason = "It looks like " + Quote(word) + ", not a contract." };
            }
        }

        // 3. Nothing says appendix or amendment: most likely a main contract, but not certain.
        var looksLikeContract = Regex.IsMatch(head, @"(?<!\p{L})\p{L}*?(?:agreement|contract|aftale|kontrakt|lease|nda|fortrolighed|vertrag|vereinbarung|avtal|avtale|umowa|umowy|contratto|accordo)(?!\p{L})", Flags, Timeout);
        return new DocumentRoleSuggestion
        {
            Kind = "Main",
            Confidence = looksLikeContract ? 0.7 : 0.4,
            Reason = looksLikeContract ? "It reads like a contract and does not say it is an appendix or amendment." : "Nothing in the file says what it is."
        };
    }

    /// <summary>The first ~600 characters, whitespace collapsed.</summary>
    private static string HeadOf(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return "";
        }
        var head = text.Length > 1500 ? text.Substring(0, 1500) : text;
        head = Regex.Replace(head, @"\s+", " ").Trim();
        return head.Length > 600 ? head.Substring(0, 600) : head;
    }

    private static DocumentRoleSuggestion? FromHeading(string head)
    {
        if (head.Length == 0)
        {
            return null;
        }
        try
        {
            // Only near the start: "Appendix 2 to ..." in the middle of a main contract is a reference.
            var start = head.Length > 160 ? head.Substring(0, 160) : head;
            var amendment = Regex.Match(start, @"(?:^|[^\p{L}])(" + AmendmentWords + ")" + NumberPart, Flags, Timeout);
            var appendix = Regex.Match(start, @"(?:^|[^\p{L}])(" + AppendixWords + ")" + NumberPart, Flags, Timeout);
            Match? hit = null;
            string kind = "";
            if (amendment.Success && (!appendix.Success || amendment.Index <= appendix.Index))
            {
                hit = amendment;
                kind = "Amendment";
            }
            else if (appendix.Success)
            {
                hit = appendix;
                kind = "Appendix";
            }
            // A heading starts the document; "see Appendix 2" further on is a reference.
            if (hit is null || hit.Index > 40)
            {
                return null;
            }
            var number = hit.Groups[2].Success && hit.Groups[2].Value.Length > 0 ? hit.Groups[2].Value.ToUpperInvariant() : null;
            var rest = head.Substring(Math.Min(head.Length, hit.Index + hit.Length));
            var parent = Regex.Match(rest, "^" + ParentPart, Flags, Timeout);
            var parentTitle = parent.Success ? Clean(parent.Groups[1].Value) : null;
            var said = head.Substring(hit.Index, Math.Min(head.Length - hit.Index, hit.Length + (parent.Success ? parent.Length : 0))).Trim();
            return new DocumentRoleSuggestion
            {
                Kind = kind,
                Number = number,
                ParentTitle = parentTitle,
                Reason = "The document says " + Quote(said) + "."
            };
        }
        catch (RegexMatchTimeoutException)
        {
            return null;
        }
    }

    private static string? Clean(string value)
    {
        var cleaned = value.Trim().Trim(',', ';', ':', '"', '\'', '.').Trim();
        return cleaned.Length < 4 ? null : cleaned;
    }

    private static string Quote(string value)
    {
        var v = value.Trim();
        return "\u201C" + (v.Length > 90 ? v.Substring(0, 90).TrimEnd() + "\u2026" : v) + "\u201D";
    }
}
