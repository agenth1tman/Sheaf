using PdfSharp.Drawing;
using Sheaf.Core.Rendering;
using SkiaSharp;

namespace Sheaf.Core.Pdf;

/// <summary>
/// Pictures as a PDF page takes them. The PDF library reads JPEG, PNG and BMP; any other picture (a GIF, a WebP, a
/// TIFF, an Office file's EMF drawing) is turned into a PNG first, so everything Sheaf took in before still goes
/// onto a page.
/// </summary>
public static class PdfImages
{
    public static XImage Open(byte[] data) => XImage.FromStream(new MemoryStream(Readable(data)));

    /// <summary>The picture's own bytes when the PDF library reads them, or the same picture as a PNG.</summary>
    public static byte[] Readable(byte[] data) => Pictures.IsJpeg(data) || IsPng(data) || IsBmp(data) ? data : ToPng(data);

    static bool IsPng(byte[] data) => data.Length > 8 && data[0] == 0x89 && data[1] == 'P' && data[2] == 'N' && data[3] == 'G';

    static bool IsBmp(byte[] data) => data.Length > 2 && data[0] == 'B' && data[1] == 'M';

    static byte[] ToPng(byte[] data)
    {
        if (Pictures.TryDecode(data) is { } bitmap)
            using (bitmap) return Pictures.Png(bitmap);
#if WINDOWS
        return WindowsToPng(data);
#else
        throw new ArgumentException("The picture can't be read.", nameof(data));
#endif
    }

#if WINDOWS
    /// <summary>TIFF and drawings (EMF, WMF), which Skia doesn't read, through Windows' own decoder.</summary>
    static byte[] WindowsToPng(byte[] data)
    {
        using var image = System.Drawing.Image.FromStream(new MemoryStream(data));
        using var png = new MemoryStream();
        // A drawing is drawn onto a picture of its own size; a TIFF is saved as it is.
        if (image is System.Drawing.Imaging.Metafile)
        {
            using var picture = new System.Drawing.Bitmap(Math.Max(1, image.Width), Math.Max(1, image.Height), System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            using (var g = System.Drawing.Graphics.FromImage(picture)) g.DrawImage(image, 0, 0, picture.Width, picture.Height);
            picture.Save(png, System.Drawing.Imaging.ImageFormat.Png);
        }
        else image.Save(png, System.Drawing.Imaging.ImageFormat.Png);
        return png.ToArray();
    }
#endif
}
