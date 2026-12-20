using System.Drawing;
using Sheaf.Core;
using Sheaf.Core.Editing;
using Sheaf.Core.Rendering;
using Sheaf.Shared.Drawing;
using SkiaSharp;

namespace Sheaf.Shared.Editing;

/// <summary>
/// Pictures as documents: a PNG or JPEG opened to draw on, or a blank image started at a size; and pages drawn back out
/// as pictures. A pixel is ¾ of a point, so a picture exports at the size it came in.
/// </summary>
public static class ImageDocuments
{
    public const float PointsPerPixel = 0.75f;

    /// <summary>The most pixels a blank image can have each way.</summary>
    public const int LargestSide = 10000;

    public const int White = unchecked((int)0xFFFFFFFF), SeeThrough = 0x00FFFFFF;

    /// <summary>How sharp a PDF's pages are drawn when they are exported as pictures.</summary>
    public const int PageDpi = 200;

    /// <summary>Common picture sizes in pixels, for a blank image.</summary>
    public static readonly IReadOnlyList<(string Name, int Width, int Height)> Sizes =
    [
        ("Full HD", 1920, 1080), ("4K", 3840, 2160), ("HD", 1280, 720), ("Square post", 1080, 1080),
        ("Portrait post", 1080, 1350), ("Story", 1080, 1920), ("Link preview", 1200, 630), ("Header", 1500, 500),
        ("A4 at 150 dpi", 1240, 1754), ("A4 at 300 dpi", 2480, 3508),
    ];

    /// <summary>Whether a file is a picture Sheaf opens as an image document.</summary>
    public static bool IsPicture(string path) => Path.GetExtension(path).ToLowerInvariant() is ".png" or ".jpg" or ".jpeg";

    /// <summary>Whether pictures saved to this path are JPEGs (else PNGs).</summary>
    public static bool IsJpeg(string path) => Path.GetExtension(path).ToLowerInvariant() is ".jpg" or ".jpeg";

    /// <summary>
    /// A document for drawing on a picture: one page the picture's size, with the picture on it as an object that can
    /// be moved, cropped or recoloured like any other. A picture with see-through parts keeps them: its page has no
    /// paper behind it, so it exports as it came in. A photo is turned the way its camera says first.
    /// </summary>
    public static EditDocument FromPicture(byte[] data, string workFolder)
    {
        byte[] fitted = Upright(ImageLook.Fit(data));
        using SKBitmap bitmap = Pictures.TryDecode(fitted) ?? throw new ToolException("This picture can’t be read. It may be damaged, or not a PNG or JPEG.");
        float width = Math.Max(1, bitmap.Width) * PointsPerPixel, height = Math.Max(1, bitmap.Height) * PointsPerPixel;
        EditDocument document = DocumentStore.CreateBlank(workFolder, width, height);
        document.Pages[0].Background = HasSeeThroughPixels(bitmap) ? SeeThrough : White;
        document.Pages[0].Objects.Add(new PageObject { Kind = MarkKind.Image, ImageData = fitted, Bounds = new RectangleF(0, 0, width, height) });
        return document;
    }

    /// <summary>A blank image of <paramref name="width"/> × <paramref name="height"/> pixels on <paramref name="background"/> (ARGB; see-through when clear).</summary>
    public static EditDocument Blank(int width, int height, int background, string workFolder)
    {
        width = Math.Clamp(width, 1, LargestSide);
        height = Math.Clamp(height, 1, LargestSide);
        EditDocument document = DocumentStore.CreateBlank(workFolder, width * PointsPerPixel, height * PointsPerPixel);
        document.Pages[0].Background = background >> 24 == 0 ? SeeThrough : background | unchecked((int)0xFF000000);
        return document;
    }

    /// <summary>A photo's bytes with its camera turn applied (most viewers do it, so it is what people expect to see), or the same bytes.</summary>
    public static byte[] Upright(byte[] data)
    {
        using SKData encoded = SKData.CreateCopy(data);
        using SKCodec? codec = SKCodec.Create(encoded);
        if (codec is null || codec.EncodedOrigin is SKEncodedOrigin.TopLeft) return data;
        using SKBitmap? stored = Pictures.TryDecode(data);
        if (stored is null) return data;
        using SKBitmap upright = Pictures.Oriented(stored, codec.EncodedOrigin);
        return codec.EncodedFormat == SKEncodedImageFormat.Jpeg ? Pictures.Jpeg(upright, 92) : Pictures.Png(upright);
    }

    /// <summary>Whether any pixel of a picture is less than solid (a PNG can carry alpha and use none of it).</summary>
    public static bool HasSeeThroughPixels(SKBitmap picture)
    {
        if (picture.AlphaType == SKAlphaType.Opaque) return false;
        using SKPixmap pixels = picture.PeekPixels();
        ReadOnlySpan<byte> bytes = pixels.GetPixelSpan();
        int across = picture.Width * 4;
        for (int y = 0; y < picture.Height; y++)
        {
            ReadOnlySpan<byte> row = bytes.Slice(y * pixels.RowBytes, across);
            // BGRA or RGBA: the alpha is the fourth byte either way.
            for (int x = 3; x < across; x += 4)
                if (row[x] < 255) return true;
        }
        return false;
    }

    /// <summary>A page's size in pixels as it shows (turned pages sideways).</summary>
    public static (int Width, int Height) PixelSize(PageEntry entry)
    {
        bool sideways = entry.Rotation is 90 or 270;
        float width = sideways ? entry.Height : entry.Width, height = sideways ? entry.Width : entry.Height;
        return (Math.Max(1, (int)Math.Round(width / PointsPerPixel)), Math.Max(1, (int)Math.Round(height / PointsPerPixel)));
    }

    /// <summary>
    /// A blank page drawn at its own size in pixels with everything on it, the way the saved PDF shows it but without
    /// the screen's grey checks: a see-through page stays see-through (or white, for a JPEG, which has no see-through).
    /// </summary>
    public static SKBitmap Render(PageEntry entry, bool keepSeeThrough)
    {
        var (width, height) = PixelSize(entry);
        SKBitmap bitmap = Pictures.New(width, height);
        using var canvas = new SKCanvas(bitmap);
        var target = new SKRect(0, 0, width, height);
        if (PageDrawing.IsSeeThrough(entry))
        {
            canvas.Clear(keepSeeThrough ? SKColors.Transparent : SKColors.White);
            canvas.Save();
            canvas.Concat(PageDrawing.Transform(entry, target));
            foreach (PageObject item in entry.Objects)
                if (!item.Hidden) PageDrawing.DrawObject(canvas, item);
            canvas.Restore();
        }
        else PageDrawing.DrawPage(canvas, entry, null, target);
        return bitmap;
    }

    /// <summary>A picture as PNG (see-through kept) or JPEG (white behind what is see-through).</summary>
    public static byte[] Encode(SKBitmap picture, bool jpeg) => jpeg ? Pictures.Jpeg(picture, 92) : Pictures.Png(picture);

    /// <summary>An image document's page as a file's bytes: drawn at its own size, PNG or JPEG.</summary>
    public static byte[] Export(PageEntry entry, bool jpeg)
    {
        using SKBitmap picture = Render(entry, keepSeeThrough: !jpeg);
        return Encode(picture, jpeg);
    }

    /// <summary>
    /// A PDF's pages as pictures at <see cref="PageDpi"/>, drawn as any PDF reader would show the saved file:
    /// <paramref name="flattened"/> is the document saved flattened (objects become part of the page). Each page's
    /// bytes go to <paramref name="written"/> as it is made, so a long document never sits in memory whole.
    /// </summary>
    public static async Task ExportPagesAsync(string flattened, bool jpeg, Func<int, int, byte[], Task> written, CancellationToken cancel = default)
    {
        using PdfPreview preview = await PdfPreview.OpenAsync(flattened).ConfigureAwait(false);
        int count = preview.PageCount;
        for (int i = 0; i < count; i++)
        {
            SizeF points = preview.GetPageSize(i);
            byte[] bytes;
            using (SKBitmap page = await preview.RenderAsync(i, (int)Math.Max(1, Math.Round(points.Width / 72f * PageDpi)), cancel).ConfigureAwait(false))
                bytes = Encode(page, jpeg);
            await written(i, count, bytes).ConfigureAwait(false);
        }
    }

    /// <summary>The name of one of several pictures exported together: "Name 1.png", "Name 2.png"…; one alone keeps the name.</summary>
    public static string NumberedName(string baseName, int index, int count, bool jpeg) =>
        (count == 1 ? baseName : $"{baseName} {index + 1}") + (jpeg ? ".jpg" : ".png");
}
