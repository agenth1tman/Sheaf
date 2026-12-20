using Sheaf.Core.Editing;
using Sheaf.Core.Fonts;
using Sheaf.Shared.Drawing;
using SkiaSharp;

namespace Sheaf.Shared.Editing;

/// <summary>
/// The signature Fill &amp; Sign places: drawn on a pad, a name typed in a handwriting font, or a picture of a real one.
/// Each is one page object about the size of a signature on paper (180 by 60 points at most), kept in
/// <see cref="SignatureStore"/> and placed as a copy.
/// </summary>
public static class Signatures
{
    public const float Width = 180, Height = 60;

    /// <summary>The inks a signature can be in: black and a deep blue, as pens sign.</summary>
    public static readonly (string Name, int Argb)[] Inks = [("Black", unchecked((int)0xFF18181B)), ("Blue", unchecked((int)0xFF1D4ED8))];

    /// <summary>
    /// A signature from strokes drawn on a pad (in the pad's units), scaled to a signature's size with its shape kept;
    /// the line, <paramref name="padWidth"/> wide on the pad, scales with it (never thinner than a point). Null when
    /// nothing was drawn.
    /// </summary>
    public static PageObject? Drawn(IReadOnlyList<IReadOnlyList<PointF>> strokes, int ink, float padWidth)
    {
        var kept = strokes.Where(stroke => stroke.Count > 0).Select(stroke => stroke.ToList()).ToList();
        if (kept.Count == 0) return null;
        var item = new PageObject { Kind = MarkKind.Ink, StrokeColor = ink, Strokes = kept };
        item.FitToStrokes();
        float scale = Math.Min(Width / Math.Max(1, item.Width), Height / Math.Max(1, item.Height));
        item.StrokeWidth = Math.Max(1, padWidth * scale);
        item.Resize(new RectangleF(item.X, item.Y, Math.Max(1, item.Width * scale), Math.Max(1, item.Height * scale)));
        item.FitToStrokes(item.StrokeWidth);
        item.Offset(-item.X, -item.Y);
        return item;
    }

    /// <summary>A name typed in Sacramento, a handwriting font Sheaf carries (so it looks the same everywhere); null for no name.</summary>
    public static PageObject? Typed(string name, int ink)
    {
        name = name.Trim();
        if (name.Length == 0) return null;
        var item = new PageObject { Kind = MarkKind.Text, Text = name, FontFamily = EmbeddedFonts.PdfSignatureFamily, FontSize = 36, StrokeColor = ink };
        item.Width = PageDrawing.TextWidth(item) + 12;
        item.Height = item.FontSize * 1.5f;
        return item;
    }

    /// <summary>A photo or scan of a signature, 180 points wide in its own proportions; null when it isn't a picture Sheaf can read.</summary>
    public static PageObject? Picture(byte[] bytes)
    {
        byte[] fitted = ImageLook.Fit(bytes);
        var item = new PageObject { Kind = MarkKind.Image, ImageData = WithoutPaper(fitted) ?? fitted };
        if (PageDrawing.ImageOf(item) is not { } image || image.Width <= 0) return null;
        item.Width = Width;
        item.Height = Width * image.Height / image.Width;
        return item;
    }

    /// <summary>
    /// A photo or scan of a signature with its paper made see-through, so it sits on a form's line as ink does rather
    /// than as a grey card covering it: each pixel keeps its colour and is as opaque as it is dark between the paper's
    /// shade (most of the picture) and the ink's (its darkest few). Null when the picture has see-through parts of its
    /// own already, or shows no clear ink on paper (a photo of something else is left as it is).
    /// </summary>
    public static byte[]? WithoutPaper(byte[] bytes)
    {
        using SKData encoded = SKData.CreateCopy(bytes);
        using SKCodec? codec = SKCodec.Create(encoded);
        if (codec is null) return null;
        using SKBitmap? decoded = SKBitmap.Decode(codec);
        if (decoded is null || decoded.Width <= 0 || decoded.Height <= 0) return null;
        using SKBitmap pixels = decoded.Copy(SKColorType.Bgra8888);
        if (pixels is null) return null;
        int count = pixels.Width * pixels.Height;
        var shades = new int[256];
        Span<byte> data = pixels.GetPixelSpan();
        for (int i = 0; i < count; i++)
        {
            int at = i * 4;
            if (data[at + 3] < 250) return null;
            shades[Shade(data[at + 2], data[at + 1], data[at])]++;
        }
        int ink = Percentile(shades, count, 0.02), paper = Percentile(shades, count, 0.6);
        if (paper - ink < 60) return null;
        // From a little below the paper's shade (its grain and shadows go too) to a little above the ink's.
        float clear = paper - (paper - ink) * 0.15f, solid = ink + (paper - ink) * 0.25f;
        using var lifted = new SKBitmap(new SKImageInfo(pixels.Width, pixels.Height, SKColorType.Bgra8888, SKAlphaType.Unpremul));
        Span<byte> output = lifted.GetPixelSpan();
        for (int i = 0; i < count; i++)
        {
            int at = i * 4;
            float alpha = Math.Clamp((clear - Shade(data[at + 2], data[at + 1], data[at])) / (clear - solid), 0, 1);
            output[at] = data[at];
            output[at + 1] = data[at + 1];
            output[at + 2] = data[at + 2];
            output[at + 3] = (byte)Math.Round(alpha * 255);
        }
        return Core.Rendering.Pictures.Png(lifted);

        static int Shade(byte red, byte green, byte blue) => (red * 299 + green * 587 + blue * 114) / 1000;

        static int Percentile(int[] shades, int count, double share)
        {
            long wanted = (long)(count * share), seen = 0;
            for (int shade = 0; shade < 256; shade++)
                if ((seen += shades[shade]) > wanted) return shade;
            return 255;
        }
    }

    /// <summary>A copy of the kept signature to place on a page, an object of its own.</summary>
    public static PageObject ToPlace(PageObject signature)
    {
        PageObject copy = signature.Clone();
        copy.Id = Guid.NewGuid();
        copy.Group = null;
        copy.Name = "Signature";
        return copy;
    }

    /// <summary>Whether an object was placed as a signature (its name says so, for the layer list and screen readers).</summary>
    public static bool IsSignature(PageObject item) => item.Name == "Signature";
}
