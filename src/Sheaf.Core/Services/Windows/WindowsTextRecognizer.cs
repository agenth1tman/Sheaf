using System.Drawing;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using Sheaf.Core.Editing;
using Sheaf.Core.Ocr;
using Sheaf.Core.Rendering;
using SkiaSharp;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;

namespace Sheaf.Core.Services;

/// <summary>
/// Reads text in images with the text recognition built into Windows (Windows.Media.Ocr): offline, no download, in
/// the languages installed in Windows' language settings.
/// </summary>
public sealed class WindowsTextRecognizer : ITextRecognizer
{
    public IReadOnlyList<OcrLanguage> Languages =>
        [.. OcrEngine.AvailableRecognizerLanguages.Select(language => new OcrLanguage(language.LanguageTag, language.DisplayName))];

    public OcrLanguage? DefaultLanguage =>
        OcrEngine.TryCreateFromUserProfileLanguages() is { } engine ? new OcrLanguage(engine.RecognizerLanguage.LanguageTag, engine.RecognizerLanguage.DisplayName) : null;

    public async Task<List<PageWord>> ReadAsync(SKBitmap image, string? languageTag, CancellationToken cancel)
    {
        OcrEngine engine = (languageTag is null
            ? OcrEngine.TryCreateFromUserProfileLanguages()
            : OcrEngine.TryCreateFromLanguage(new Windows.Globalization.Language(languageTag)))
            ?? throw new ToolException("Windows has no text recognition for this language. Add a language with “Optical character recognition” in Windows Settings › Time & language › Language.");

        float scale = Math.Min(1f, OcrEngine.MaxImageDimension / (float)Math.Max(image.Width, image.Height));
        using SKBitmap? smaller = scale < 1f ? Pictures.Resized(image, (int)(image.Width * scale), (int)(image.Height * scale)) : null;
        using SoftwareBitmap bitmap = ToSoftwareBitmap(smaller ?? image);
        cancel.ThrowIfCancellationRequested();
        OcrResult result = await engine.RecognizeAsync(bitmap).AsTask(cancel).ConfigureAwait(false);

        var words = new List<PageWord>();
        foreach (OcrLine line in result.Lines)
            foreach (OcrWord word in line.Words)
            {
                var box = word.BoundingRect;
                words.Add(new PageWord(word.Text, new RectangleF((float)box.X / scale, (float)box.Y / scale, (float)box.Width / scale, (float)box.Height / scale)));
            }
        return words;
    }

    /// <summary>The same pixels as Windows takes them: BGRA, premultiplied.</summary>
    static SoftwareBitmap ToSoftwareBitmap(SKBitmap image)
    {
        var info = new SKImageInfo(image.Width, image.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
        var pixels = new byte[info.BytesSize];
        var pinned = GCHandle.Alloc(pixels, GCHandleType.Pinned);
        try
        {
            using SKPixmap source = image.PeekPixels();
            source.ReadPixels(info, pinned.AddrOfPinnedObject(), info.RowBytes);
        }
        finally
        {
            pinned.Free();
        }
        return SoftwareBitmap.CreateCopyFromBuffer(pixels.AsBuffer(), BitmapPixelFormat.Bgra8, image.Width, image.Height, BitmapAlphaMode.Premultiplied);
    }
}
