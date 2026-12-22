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
/// Tesseract (Danish and English); pages with real text keep that text. Bounded like the rest of
/// the extraction: at most <see cref="MaxPages"/> pages are recognised, within the caller's time budget.
///
/// Settings: Ocr:Enabled (default true), Ocr:TessdataPath (default the tessdata folder next to the app),
/// Ocr:Languages (default "dan+eng"). When the engine cannot start on the server (missing native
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
    private static string _languages = "dan+eng";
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
            _languages = string.IsNullOrWhiteSpace(languages) ? "dan+eng" : languages.Trim();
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
            var path = TessdataPath;
            return _languages.Split('+', StringSplitOptions.RemoveEmptyEntries)
                .All(l => File.Exists(Path.Combine(path, l + ".traineddata")));
        }
    }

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
        Engine engine;
        try
        {
            engine = new Engine(TessdataPath, _languages, EngineMode.Default);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // DllNotFoundException, TypeInitializationException, bad language data: off until restart.
            _broken = true;
            LastError = ex.GetType().Name + ": " + (ex.InnerException?.Message ?? ex.Message);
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
            return new OcrResult(text.ToString(), pages, recognised, truncated);
        }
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

public sealed record OcrResult(string Text, int Pages, int RecognisedPages, bool Truncated);
