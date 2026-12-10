using System.Drawing;
using System.Drawing.Imaging;
using Sheaf.Core.Rendering;
using SkiaSharp;

namespace Sheaf.Core.Tests;

/// <summary>The core works with Skia pictures; the tests draw and check pixels with GDI+, so pictures cross as PNG.</summary>
static class SkiaPictures
{
    public static SKBitmap ToSkia(this Bitmap bitmap)
    {
        using var png = new MemoryStream();
        bitmap.Save(png, ImageFormat.Png);
        return Pictures.Decode(png.ToArray());
    }

    /// <summary>The same picture for GDI+; the Skia one is let go.</summary>
    public static Bitmap ToGdi(this SKBitmap bitmap)
    {
        using (bitmap)
        {
            using var decoded = new Bitmap(new MemoryStream(Pictures.Png(bitmap)));
            return new Bitmap(decoded);
        }
    }

    public static async Task<Bitmap> RenderBitmapAsync(this PdfPreview preview, int index, int widthPixels) =>
        (await preview.RenderAsync(index, widthPixels)).ToGdi();
}
