using System.Drawing;
using Sheaf.Core.Editing;
using Sheaf.Core.Ocr;
using SkiaSharp;

namespace Sheaf.Core.Services;

/// <summary>Draws the pages of PDFs with the system's own PDF engine.</summary>
public interface IPdfRenderer
{
    /// <summary>Opens a PDF; throws <see cref="ToolException"/> (or <see cref="PasswordException"/>) when it can't.</summary>
    Task<IPdfPages> OpenAsync(string path, string? password);
}

/// <summary>An open PDF's pages. Draws one page at a time; callers wait their turn.</summary>
public interface IPdfPages : IDisposable
{
    int PageCount { get; }

    /// <summary>Page size in points as it is displayed, with the page's own rotation applied.</summary>
    SizeF PageSize(int index);

    /// <summary>The page drawn <paramref name="widthPixels"/> wide, as BGRA.</summary>
    Task<SKBitmap> RenderAsync(int index, int widthPixels, CancellationToken cancel);
}

/// <summary>Reads printed text in pictures (OCR), in the languages the system has.</summary>
public interface ITextRecognizer
{
    IReadOnlyList<OcrLanguage> Languages { get; }

    /// <summary>The language the system would pick for the person using it, or null when there is none.</summary>
    OcrLanguage? DefaultLanguage { get; }

    /// <summary>The words in a picture, with boxes in its pixels; throws <see cref="ToolException"/> when the language can't be read.</summary>
    Task<List<PageWord>> ReadAsync(SKBitmap image, string? languageTag, CancellationToken cancel);
}

/// <summary>Reads handwriting from pen strokes, in the languages the system has.</summary>
public interface IHandwritingRecognizer
{
    bool Available { get; }

    /// <summary>The words in these strokes (which have some height to them), with boxes in page points.</summary>
    Task<List<PageWord>> ReadAsync(IReadOnlyList<PageObject> writing, CancellationToken cancel);
}

/// <summary>The fonts installed on the system, for text people add to their documents.</summary>
public interface ISystemFonts
{
    /// <summary>Each installed face's full name ("Arial Bold") and its file.</summary>
    Dictionary<string, string> Installed();
}

/// <summary>
/// What each platform does its own way: drawing PDF pages, reading text and handwriting, and finding fonts. Windows
/// gets its own from the start; another platform's app sets its own before it opens anything.
/// </summary>
public static class PlatformServices
{
#if WINDOWS
    public static IPdfRenderer Pdf { get; set; } = new WindowsPdfRenderer();
    public static ITextRecognizer Text { get; set; } = new WindowsTextRecognizer();
    public static IHandwritingRecognizer Handwriting { get; set; } = new WindowsHandwritingRecognizer();
    public static ISystemFonts Fonts { get; set; } = new WindowsSystemFonts();
#else
    public static IPdfRenderer Pdf { get; set; } = new NoPdfRenderer();
    public static ITextRecognizer Text { get; set; } = new NoTextRecognizer();
    public static IHandwritingRecognizer Handwriting { get; set; } = new NoHandwritingRecognizer();
    public static ISystemFonts Fonts { get; set; } = new NoSystemFonts();
#endif
}

/// <summary>Stands in until a platform sets its renderer.</summary>
public sealed class NoPdfRenderer : IPdfRenderer
{
    public Task<IPdfPages> OpenAsync(string path, string? password) =>
        throw new ToolException("PDF pages can’t be drawn on this device yet.");
}

/// <summary>A system with no text recognition: no languages, and reading says so.</summary>
public sealed class NoTextRecognizer : ITextRecognizer
{
    public IReadOnlyList<OcrLanguage> Languages => [];

    public OcrLanguage? DefaultLanguage => null;

    public Task<List<PageWord>> ReadAsync(SKBitmap image, string? languageTag, CancellationToken cancel) =>
        throw new ToolException("Text recognition isn’t available on this device.");
}

/// <summary>A system with no handwriting recognition: nothing is read.</summary>
public sealed class NoHandwritingRecognizer : IHandwritingRecognizer
{
    public bool Available => false;

    public Task<List<PageWord>> ReadAsync(IReadOnlyList<PageObject> writing, CancellationToken cancel) => Task.FromResult(new List<PageWord>());
}

/// <summary>A system whose fonts aren't looked up: only Sheaf's own and those people add.</summary>
public sealed class NoSystemFonts : ISystemFonts
{
    public Dictionary<string, string> Installed() => [];
}
