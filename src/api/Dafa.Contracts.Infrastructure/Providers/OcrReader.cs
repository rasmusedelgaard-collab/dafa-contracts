using System.Text;
using TesseractOCR;
using TesseractOCR.Enums;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Content;

namespace Dafa.Contracts.Infrastructure.Providers;

/// <summary>
/// December 2026: free text recognition (OCR) for scanned PDFs, with Tesseract on this server.
/// No file or text leaves the server and there is no cost per page.
///
/// A scanned PDF holds one picture per page. The largest picture of each page is handed to
/// Tesseract; pages with real text keep that text. December 2026: seven languages (English, Danish,
/// German, Swedish, Norwegian, Polish, Italian). Reading with all seven at once is slow, so the first
/// scanned page is read in English, the language is told from that text, and every page is then read
/// with that language plus English. Bounded like the rest of
/// the extraction: at most <see cref="MaxPages"/> pages are recognised, within the caller's time budget.
///
/// Settings: Ocr:Enabled (default true), Ocr:TessdataPath (default the tessdata folder next to the app),
/// Ocr:Languages (default all seven: "eng+dan+deu+swe+nor+pol+ita"; a language without its file is skipped). When the engine cannot start on the server (missing native
/// library, no language data), OCR switches itself off and scans get no text, as before.
/// </summary>
public static class OcrReader
{
    public const int MaxPages = 30;

    public const string ScanNote =
        "The file is a scan. Its text was read with text recognition (OCR), so check the suggestions against the document.";
    public const string ScanTruncatedNote =
        "The file is a scan. Text recognition (OCR) read the first " + "30" + " pages only, so check the suggestions against the document.";
    public const string NoOcrNote =
        "The file is a scan without readable text, so there are no suggestions. Enter the fields manually.";

    private static readonly object Gate = new();
    private static bool _enabled = true;
    public const string DefaultLanguages = "eng+dan+deu+swe+nor+pol+ita";
    private static string _languages = DefaultLanguages;
    private static string? _tessdataPath;
    private static bool _broken;

    /// <summary>Why the engine could not start, for logs and diagnostics. Null while it works.</summary>
    public static string? LastError { get; private set; }

    /// <summary>Set once at startup from configuration.</summary>
    public static void Configure(bool enabled, string? tessdataPath, string? languages)
    {
        lock (Gate)
        {
            _enabled = enabled;
            _tessdataPath = string.IsNullOrWhiteSpace(tessdataPath) ? null : tessdataPath;
            _languages = string.IsNullOrWhiteSpace(languages) ? DefaultLanguages : languages.Trim();
            _broken = false;
            LastError = null;
        }
    }

    public static string TessdataPath => _tessdataPath ?? Path.Combine(AppContext.BaseDirectory, "tessdata");

    /// <summary>True when OCR is switched on, has language data and has not failed to start.</summary>
    public static bool Available
    {
        get
        {
            if (!_enabled || _broken)
            {
                return false;
            }
            return Languages.Count > 0;
        }
    }

    /// <summary>The configured languages that have their language data file.</summary>
    public static IReadOnlyList<string> Languages =>
        _languages.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(l => File.Exists(Path.Combine(TessdataPath, l + ".traineddata")))
            .ToList();

    /// <summary>
    /// Recognises the text of the pages of <paramref name="document"/> that have no text of their own.
    /// Returns null when OCR is not available. Throws OperationCanceledException at the deadline.
    /// </summary>
    public static OcrResult? Read(PdfDocument document, CancellationToken cancellationToken)
    {
        if (!Available)
        {
            return null;
        }
        var languages = Languages;
        var chosen = languages.Count <= 2 ? string.Join("+", languages) : ChooseLanguages(document, languages, cancellationToken);
        if (chosen is null)
        {
            return null;
        }
        var engine = StartEngine(chosen);
        if (engine is null)
        {
            return null;
        }

        using (engine)
        {
            var text = new StringBuilder();
            var pages = 0;
            var recognised = 0;
            var truncated = false;
            foreach (var page in document.GetPages())
            {
                cancellationToken.ThrowIfCancellationRequested();
                pages++;
                var own = string.Join(" ", page.GetWords().Select(w => w.Text));
                if (own.Trim().Length > 0)
                {
                    text.AppendLine(own);
                    continue;
                }
                if (recognised >= MaxPages)
                {
                    truncated = true;
                    break;
                }
                var image = PageImage(page);
                if (image is null)
                {
                    continue;
                }
                recognised++;
                try
                {
                    using var pix = TesseractOCR.Pix.Image.LoadFromMemory(image);
                    using var result = engine.Process(pix);
                    text.AppendLine(result.Text);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    // A picture Leptonica cannot decode: the page has no text.
                }
                if (text.Length >= TextExtractor.MaxCharacters)
                {
                    truncated = true;
                    break;
                }
            }
            return new OcrResult(text.ToString(), pages, recognised, truncated, chosen);
        }
    }

    private static Engine? StartEngine(string languages)
    {
        try
        {
            return new Engine(TessdataPath, languages, EngineMode.Default);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // DllNotFoundException, TypeInitializationException, bad language data: off until restart.
            _broken = true;
            LastError = ex.GetType().Name + ": " + (ex.InnerException?.Message ?? ex.Message);
            return null;
        }
    }

    /// <summary>
    /// Reads the first scanned page with one base language (English when it is installed), tells the
    /// language of the document from that text and returns "language+English". Null when the engine cannot start.
    /// </summary>
    private static string? ChooseLanguages(PdfDocument document, IReadOnlyList<string> languages, CancellationToken cancellationToken)
    {
        var basis = languages.Contains("eng") ? "eng" : languages[0];
        var image = document.GetPages()
            .Where(p => string.Join(" ", p.GetWords().Select(w => w.Text)).Trim().Length == 0)
            .Select(PageImage)
            .FirstOrDefault(i => i is not null);
        if (image is null)
        {
            return basis;
        }
        cancellationToken.ThrowIfCancellationRequested();
        var engine = StartEngine(basis);
        if (engine is null)
        {
            return null;
        }
        string sample;
        using (engine)
        {
            try
            {
                using var pix = TesseractOCR.Pix.Image.LoadFromMemory(image);
                using var result = engine.Process(pix);
                sample = result.Text;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return basis;
            }
        }
        var code = Dafa.Contracts.Core.Services.ContractLexicon.DetectLanguage(sample);
        var tesseract = Dafa.Contracts.Core.Services.ContractLexicon.TesseractNames.TryGetValue(code, out var name) ? name : basis;
        return tesseract == basis || !languages.Contains(tesseract) ? basis : tesseract + "+" + basis;
    }

    /// <summary>The bytes of the largest picture on the page, in a format Leptonica reads (PNG, JPEG, TIFF).</summary>
    private static byte[]? PageImage(UglyToad.PdfPig.Content.Page page)
    {
        IPdfImage? largest = null;
        foreach (var image in page.GetImages())
        {
            if (largest is null || (long)image.WidthInSamples * image.HeightInSamples > (long)largest.WidthInSamples * largest.HeightInSamples)
            {
                largest = image;
            }
        }
        if (largest is null || largest.WidthInSamples < 200 || largest.HeightInSamples < 200)
        {
            return null;
        }
        if (largest.TryGetPng(out var png))
        {
            return png;
        }
        // JPEG (DCTDecode) and JPEG 2000 pictures are stored as complete files; Leptonica reads JPEG.
        var raw = largest.RawBytes.ToArray();
        return raw.Length > 3 && raw[0] == 0xFF && raw[1] == 0xD8 ? raw : null;
    }
}

/// <summary>The recognised text; <see cref="Languages"/> the Tesseract languages used ("dan+eng").</summary>
public sealed record OcrResult(string Text, int Pages, int RecognisedPages, bool Truncated, string Languages = "");
