using Sheaf.Core.Editing;
using Sheaf.Core.Services;
using SkiaSharp;

namespace Sheaf.Core.Ocr;

/// <summary>An OCR language the system has installed.</summary>
public sealed record OcrLanguage(string Tag, string Name);

/// <summary>Reads text in images with the platform's own recognition (<see cref="PlatformServices.Text"/>): offline, in the languages it has.</summary>
public static class TextRecognizer
{
    public static IReadOnlyList<OcrLanguage> Languages => PlatformServices.Text.Languages;

    /// <summary>The language the system would pick from the user's language list, or null when none can be read.</summary>
    public static OcrLanguage? DefaultLanguage => PlatformServices.Text.DefaultLanguage;

    /// <summary>The words in an image, with boxes in the image's pixels.</summary>
    public static Task<List<PageWord>> ReadAsync(SKBitmap image, string? languageTag, CancellationToken cancel = default) =>
        PlatformServices.Text.ReadAsync(image, languageTag, cancel);
}
