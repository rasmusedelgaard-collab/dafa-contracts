using Dafa.Contracts.Core.Abstractions;
using Dafa.Contracts.Core.Services;
using Dafa.Contracts.Infrastructure.Providers;

namespace Dafa.Contracts.Tests;

/// <summary>
/// December 2026: the free reader in the group's contract languages (English, Danish, German,
/// Swedish, Norwegian, Polish, Italian), with local date, amount and currency formats.
/// </summary>
public class InternationalFormatsTests
{
    private static string? Value(ContractAnalysis analysis, string field) =>
        analysis.Suggestions.FirstOrDefault(s => s.Field == field)?.Value;

    [Theory]
    [InlineData("2025-04-01", "2025-04-01")]
    [InlineData("01.04.2025", "2025-04-01")]
    [InlineData("1.4.25", "2025-04-01")]
    [InlineData("1. april 2025", "2025-04-01")]
    [InlineData("1. März 2025", "2025-03-01")]
    [InlineData("1 kwietnia 2025", "2025-04-01")]
    [InlineData("31 października 2026", "2026-10-31")]
    [InlineData("1° aprile 2025", "2025-04-01")]
    [InlineData("1 augusti 2025", "2025-08-01")]
    [InlineData("1. desember 2025", "2025-12-01")]
    [InlineData("April 1, 2025", "2025-04-01")]
    [InlineData("15/04/2025", "2025-04-15")]
    [InlineData("04/15/2025", "2025-04-15")]
    public void Dates_InEveryFormat(string text, string expected)
    {
        var date = ContractLexicon.ParseDate(text);
        Assert.NotNull(date);
        Assert.Equal(expected, date!.Date.ToString("yyyy-MM-dd"));
        Assert.Null(date.Alternative);
    }

    [Fact]
    public void ADateThatCanBeReadTwoWays_IsFlaggedForTheUser()
    {
        var analysis = HeuristicExtraction.Analyze(
            "Supply Agreement\nThis agreement is effective from 03/04/2026 and is governed by Danish law. It ends on 31/12/2027.", "a.pdf", 1);

        var start = analysis.Suggestions.Single(s => s.Field == "startDate");
        Assert.Equal("2026-04-03", start.Value);
        Assert.Contains("3 April 2026", start.Note);
        Assert.Contains("4 March 2026", start.Note);
        Assert.True(start.Confidence < 0.5);
        Assert.Null(analysis.Suggestions.Single(s => s.Field == "endDate").Note);
    }

    [Theory]
    [InlineData("2.250.000", null, 2250000)]
    [InlineData("1,440,000", null, 1440000)]
    [InlineData("1.234,56", null, 1234.56)]
    [InlineData("1,234.56", null, 1234.56)]
    [InlineData("1 234,56", null, 1234.56)]
    [InlineData("1'234.50", null, 1234.5)]
    [InlineData("480000", null, 480000)]
    [InlineData("2,5", "mio.", 2500000)]
    public void Amounts_InEveryFormat(string text, string? multiplier, double expected)
    {
        Assert.Equal((decimal)expected, ContractLexicon.ParseAmount(text, multiplier));
    }

    [Fact]
    public void Danish_DatesValuesNoticeAndNoRenewal()
    {
        var analysis = HeuristicExtraction.Analyze(string.Join("\n",
            "Leverance- og samarbejdsaftale",
            "Kunde: Vestkyst Byg & Anlæg A/S, Industrivej 7, 6700 Esbjerg, CVR 11223344",
            "Leverandør: DAFA [testenhed], Danmark",
            "Aftalen træder i kraft den 1. april 2025 og løber til den 31. marts 2027.",
            "Aftalen forlænges ikke automatisk.",
            "Aftalen kan opsiges af hver part med 3 måneders varsel til udgangen af et kvartal.",
            "Forventet årlig omsætning er DKK 2.250.000 ekskl. moms. Samlet forventet aftaleværdi for perioden er DKK 4.500.000 ekskl. moms.",
            "Kunden opnår en volumenrabat på 3 % ved en årlig omsætning over DKK 2.000.000.",
            "Betalingsbetingelser: løbende måned + 30 dage.",
            "DAFA's samlede ansvar er begrænset til DKK 500.000 pr. kalenderår.",
            "Aftalen er underlagt dansk ret."), "scan.pdf", 2);

        Assert.Equal("Vestkyst Byg & Anlæg A/S", Value(analysis, "counterpartyName"));
        Assert.Equal("2025-04-01", Value(analysis, "startDate"));
        Assert.Equal("2027-03-31", Value(analysis, "endDate"));
        Assert.Equal("false", Value(analysis, "autoRenew"));
        Assert.Equal("90", Value(analysis, "noticePeriodDays"));
        Assert.Equal("2250000", Value(analysis, "annualValue"));
        Assert.Equal("4500000", Value(analysis, "totalValue"));
        Assert.Equal("DKK", Value(analysis, "currency"));
        Assert.Equal("Current month + 30 days", Value(analysis, "paymentTerms"));
        Assert.Equal("DKK 500.000 pr. kalenderår", Value(analysis, "liabilityCap"));
        Assert.Equal("Danish law", Value(analysis, "governingLaw"));
    }

    [Fact]
    public void German()
    {
        var analysis = HeuristicExtraction.Analyze(string.Join("\n",
            "Liefervertrag",
            "zwischen der Nordwerk GmbH, Hamburg (nachfolgend Lieferant)",
            "und der DAFA Deutschland GmbH (nachfolgend Kunde).",
            "§1 Der Vertrag tritt am 01.03.2025 in Kraft und endet am 28.02.2028.",
            "§2 Er verlängert sich automatisch um jeweils 12 Monate, wenn er nicht mit einer Frist von drei Monaten zum Vertragsende gekündigt wird.",
            "§3 Die jährliche Vergütung beträgt EUR 250.000,00 zzgl. MwSt.",
            "Zahlungsziel: 30 Tage netto.",
            "§4 Es gilt deutsches Recht."), "x.pdf", 1);

        Assert.Equal("Liefervertrag", Value(analysis, "title"));
        Assert.Equal("Nordwerk GmbH", Value(analysis, "counterpartyName"));
        Assert.Equal("2025-03-01", Value(analysis, "startDate"));
        Assert.Equal("2028-02-28", Value(analysis, "endDate"));
        Assert.Equal("true", Value(analysis, "autoRenew"));
        Assert.Equal("12", Value(analysis, "renewalMonths"));
        Assert.Equal("90", Value(analysis, "noticePeriodDays"));
        Assert.Equal("250000", Value(analysis, "annualValue"));
        Assert.Equal("EUR", Value(analysis, "currency"));
        Assert.Equal("Net 30 days", Value(analysis, "paymentTerms"));
        Assert.Equal("German law", Value(analysis, "governingLaw"));
    }

    [Fact]
    public void Swedish()
    {
        var analysis = HeuristicExtraction.Analyze(string.Join("\n",
            "Leveransavtal",
            "Leverantör: Norrlands Gummi AB, org.nr 556677-8899, Umeå",
            "Köpare: DAFA Sverige AB",
            "Avtalet träder i kraft den 1 januari 2025 och gäller till den 31 december 2026.",
            "Därefter förlängs avtalet automatiskt med 12 månader i taget om det inte sägs upp med en uppsägningstid om sex månader.",
            "Det årliga värdet är 1 500 000 kr. Betalning sker 30 dagar netto.",
            "Svensk lag ska tillämpas på avtalet."), "x.pdf", 1);

        Assert.Equal("Norrlands Gummi AB", Value(analysis, "counterpartyName"));
        Assert.Equal("2025-01-01", Value(analysis, "startDate"));
        Assert.Equal("2026-12-31", Value(analysis, "endDate"));
        Assert.Equal("true", Value(analysis, "autoRenew"));
        Assert.Equal("12", Value(analysis, "renewalMonths"));
        Assert.Equal("1500000", Value(analysis, "annualValue"));
        Assert.Equal("SEK", Value(analysis, "currency"));
        Assert.Equal("Swedish law", Value(analysis, "governingLaw"));
    }

    [Fact]
    public void Norwegian()
    {
        var analysis = HeuristicExtraction.Analyze(string.Join("\n",
            "Rammeavtale om levering",
            "Leverandør: Fjord Tetning AS, org.nr. 912 345 678, Bergen",
            "Kunde: DAFA Norge AS",
            "Avtalen trer i kraft 1. mars 2025 og utløper 28. februar 2027.",
            "Avtalen kan sies opp med tre måneders skriftlig varsel.",
            "Samlet avtaleverdi er NOK 3,2 mill. Avtalen er underlagt norsk rett."), "x.pdf", 1);

        Assert.Equal("Rammeavtale om levering", Value(analysis, "title"));
        Assert.Equal("Fjord Tetning AS", Value(analysis, "counterpartyName"));
        Assert.Equal("2025-03-01", Value(analysis, "startDate"));
        Assert.Equal("2027-02-28", Value(analysis, "endDate"));
        Assert.Equal("90", Value(analysis, "noticePeriodDays"));
        Assert.Equal("3200000", Value(analysis, "totalValue"));
        Assert.Equal("NOK", Value(analysis, "currency"));
        Assert.Equal("Norwegian law", Value(analysis, "governingLaw"));
    }

    [Fact]
    public void Polish()
    {
        var analysis = HeuristicExtraction.Analyze(string.Join("\n",
            "Umowa dostawy uszczelek",
            "zawarta w dniu 15 stycznia 2025 r. pomiędzy:",
            "Dostawca: Bałtyk Plast Sp. z o.o., ul. Portowa 3, 80-001 Gdańsk",
            "Zamawiający: DAFA Polska Sp. z o.o., Warszawa",
            "§1 Umowa wchodzi w życie z dniem 1 lutego 2025 r. i obowiązuje do dnia 31 stycznia 2027 r.",
            "§2 Każda ze stron może rozwiązać umowę z zachowaniem 3-miesięcznego okresu wypowiedzenia.",
            "§3 Łączna wartość umowy wynosi 1.200.000,00 zł netto.",
            "Wynagrodzenie płatne w terminie 30 dni od daty doręczenia faktury.",
            "§4 Umowa podlega prawu polskiemu."), "x.pdf", 1);

        Assert.Equal("Umowa dostawy uszczelek", Value(analysis, "title"));
        Assert.Equal("Bałtyk Plast Sp. z o.o.", Value(analysis, "counterpartyName"));
        Assert.Equal("2025-02-01", Value(analysis, "startDate"));
        Assert.Equal("2027-01-31", Value(analysis, "endDate"));
        Assert.Equal("90", Value(analysis, "noticePeriodDays"));
        Assert.Equal("1200000", Value(analysis, "totalValue"));
        Assert.Equal("PLN", Value(analysis, "currency"));
        Assert.Equal("Net 30 days", Value(analysis, "paymentTerms"));
        Assert.Equal("Polish law", Value(analysis, "governingLaw"));
    }

    [Fact]
    public void Italian()
    {
        var analysis = HeuristicExtraction.Analyze(string.Join("\n",
            "Contratto di fornitura",
            "tra Rossi Guarnizioni S.r.l., con sede in Milano (il Fornitore)",
            "e DAFA Italia S.r.l. (il Cliente).",
            "Art. 1 Il contratto entra in vigore il 1° aprile 2025 e scade il 31 marzo 2027.",
            "Art. 2 Il contratto non si rinnova tacitamente.",
            "Art. 3 Preavviso di 6 mesi per il recesso.",
            "Art. 4 Il valore complessivo del contratto è di € 480.000,00.",
            "Pagamento a 60 giorni data fattura.",
            "Art. 5 Il presente contratto è regolato dalla legge italiana."), "x.pdf", 1);

        Assert.Equal("Contratto di fornitura", Value(analysis, "title"));
        Assert.Equal("Rossi Guarnizioni S.r.l.", Value(analysis, "counterpartyName"));
        Assert.Equal("2025-04-01", Value(analysis, "startDate"));
        Assert.Equal("2027-03-31", Value(analysis, "endDate"));
        Assert.Equal("false", Value(analysis, "autoRenew"));
        Assert.Equal("180", Value(analysis, "noticePeriodDays"));
        Assert.Equal("480000", Value(analysis, "totalValue"));
        Assert.Equal("EUR", Value(analysis, "currency"));
        Assert.Equal("Net 60 days", Value(analysis, "paymentTerms"));
        Assert.Equal("Italian law", Value(analysis, "governingLaw"));
    }

    [Theory]
    [InlineData("Anlage 3 zum Liefervertrag vom 1. März 2025", "Appendix", "3")]
    [InlineData("Nachtrag Nr. 2 zum Liefervertrag", "Amendment", "2")]
    [InlineData("Bilaga 1 till Leveransavtal", "Appendix", "1")]
    [InlineData("Vedlegg 2 til Rammeavtale", "Appendix", "2")]
    [InlineData("Załącznik nr 4 do Umowy dostawy", "Appendix", "4")]
    [InlineData("Aneks nr 1 do Umowy dostawy", "Amendment", "1")]
    [InlineData("Allegato 2 al Contratto di fornitura", "Appendix", "2")]
    public void DocumentRoles_InEveryLanguage(string heading, string kind, string number)
    {
        var role = DocumentRoleDetector.Detect(heading + "\nDie Parteien vereinbaren Folgendes.", "x.pdf");
        Assert.Equal(kind, role.Kind);
        Assert.Equal(number, role.Number);
    }

    [Fact]
    public async Task PolishScan_IsReadInPolish()
    {
        Assert.True(OcrReader.Available, "OCR language data should be copied next to the tests: " + OcrReader.TessdataPath);
        var bytes = await File.ReadAllBytesAsync(Path.Combine(AppContext.BaseDirectory, "Fixtures", "scanned-polish.pdf"));

        var analysis = await new HeuristicContractAnalyzer().AnalyzeAsync("skan.pdf", bytes);

        Assert.True(analysis.Ocr, "OCR did not run: " + (OcrReader.LastError ?? "no engine error"));
        Assert.Equal("pl", ContractLexicon.DetectLanguage(analysis.Text));
        Assert.Equal("Bałtyk Plast Sp. z o.o.", Value(analysis, "counterpartyName"));
        Assert.Equal("2025-02-01", Value(analysis, "startDate"));
        Assert.Equal("PLN", Value(analysis, "currency"));
    }
}
