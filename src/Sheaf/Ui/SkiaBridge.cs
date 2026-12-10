using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using Sheaf.Core.Editing;
using Sheaf.Core.Rendering;
using Sheaf.Core.Scanning;
using SkiaSharp;

namespace Sheaf.Ui;

/// <summary>The core's shapes and pictures (Skia paths, turns and bitmaps) as the GDI+ ones this app draws with.</summary>
internal static class SkiaBridge
{
    /// <summary>The same path for GDI+; the Skia one is let go.</summary>
    public static GraphicsPath ToGdi(this SKPath path)
    {
        using (path) return Copy(path);
    }

    static GraphicsPath Copy(SKPath path)
    {
        var result = new GraphicsPath(path.FillType is SKPathFillType.EvenOdd or SKPathFillType.InverseEvenOdd ? FillMode.Alternate : FillMode.Winding);
        PointF current = default;
        foreach (PathPiece piece in PathPieces.Of(path))
        {
            switch (piece.Kind)
            {
                case PieceKind.Start:
                    result.StartFigure();
                    current = piece.A;
                    break;
                case PieceKind.Line:
                    result.AddLine(current, piece.A);
                    current = piece.A;
                    break;
                case PieceKind.Curve:
                    result.AddBezier(current, piece.A, piece.B, piece.C);
                    current = piece.C;
                    break;
                case PieceKind.Close:
                    result.CloseFigure();
                    break;
            }
        }
        return result;
    }

    /// <summary>The same turn for GDI+; null when there is none.</summary>
    public static Matrix? ToGdi(this SKMatrix? matrix) =>
        matrix is { } m ? new Matrix(m.ScaleX, m.SkewY, m.SkewX, m.ScaleY, m.TransX, m.TransY) : null;

    /// <summary>Skia and GDI+ both keep premultiplied pixels as BGRA, so a picture crosses in one copy.</summary>
    static SKImageInfo Premultiplied(int width, int height) => new(width, height, SKColorType.Bgra8888, SKAlphaType.Premul);

    /// <summary>The same picture for GDI+, in the format it draws fastest; the Skia one is let go.</summary>
    public static Bitmap ToGdi(this SKBitmap bitmap)
    {
        using (bitmap)
        {
            var result = new Bitmap(bitmap.Width, bitmap.Height, PixelFormat.Format32bppPArgb);
            BitmapData locked = result.LockBits(new Rectangle(0, 0, result.Width, result.Height), ImageLockMode.WriteOnly, PixelFormat.Format32bppPArgb);
            try
            {
                using SKPixmap source = bitmap.PeekPixels();
                source.ReadPixels(Premultiplied(result.Width, result.Height), locked.Scan0, locked.Stride);
            }
            finally
            {
                result.UnlockBits(locked);
            }
            return result;
        }
    }

    /// <summary>A Skia copy of a GDI+ picture; the GDI+ one stays the caller's.</summary>
    public static SKBitmap ToSkia(this Image image)
    {
        Bitmap bitmap = image as Bitmap ?? new Bitmap(image);
        try
        {
            var result = new SKBitmap(Premultiplied(bitmap.Width, bitmap.Height));
            BitmapData locked = bitmap.LockBits(new Rectangle(0, 0, bitmap.Width, bitmap.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppPArgb);
            try
            {
                using var source = new SKPixmap(result.Info, locked.Scan0, locked.Stride);
                source.ReadPixels(result.Info, result.GetPixels(), result.RowBytes);
            }
            finally
            {
                bitmap.UnlockBits(locked);
            }
            return result;
        }
        finally
        {
            if (!ReferenceEquals(bitmap, image)) bitmap.Dispose();
        }
    }

    /// <summary>A page drawn for GDI+, converted off the UI thread.</summary>
    public static async Task<Bitmap> RenderGdiAsync(this PdfPreview preview, int index, int widthPixels, CancellationToken cancel = default)
    {
        SKBitmap page = await preview.RenderAsync(index, widthPixels, cancel).ConfigureAwait(false);
        return page.ToGdi();
    }

    /// <summary>A GDI+ picture's pixels for the scanning code.</summary>
    public static Pixels ToPixels(this Bitmap bitmap)
    {
        BitmapData locked = bitmap.LockBits(new Rectangle(0, 0, bitmap.Width, bitmap.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            var data = new int[bitmap.Width * bitmap.Height];
            for (int y = 0; y < bitmap.Height; y++)
                Marshal.Copy(locked.Scan0 + y * locked.Stride, data, y * bitmap.Width, bitmap.Width);
            return new Pixels(bitmap.Width, bitmap.Height, data);
        }
        finally
        {
            bitmap.UnlockBits(locked);
        }
    }

    public static Bitmap ToGdi(this Pixels pixels)
    {
        var bitmap = new Bitmap(pixels.Width, pixels.Height, PixelFormat.Format32bppArgb);
        BitmapData locked = bitmap.LockBits(new Rectangle(0, 0, pixels.Width, pixels.Height), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
        try
        {
            for (int y = 0; y < pixels.Height; y++)
                Marshal.Copy(pixels.Data, y * pixels.Width, locked.Scan0 + y * locked.Stride, pixels.Width);
        }
        finally
        {
            bitmap.UnlockBits(locked);
        }
        return bitmap;
    }
}
