using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using SkiaSharp;

namespace Sheaf.UI.Controls;

/// <summary>
/// A frosted picture of what lies behind a sheet or dialog: the screen drawn once, small, blurred and its colours
/// lifted, as the glass behind the editor's bars is. Made when the sheet opens and shown stretched behind it, so the
/// frost costs nothing per frame while the sheet moves.
/// </summary>
public static class Backdrop
{
    /// <summary>A blurred picture of <paramref name="source"/> at a quarter of its size; null when it can't be drawn.</summary>
    public static Bitmap? Frost(Visual source, double scale = 0.25, float blur = 6, float saturation = 1.6f)
    {
        var size = new PixelSize((int)Math.Ceiling(source.Bounds.Width * scale), (int)Math.Ceiling(source.Bounds.Height * scale));
        if (size.Width < 2 || size.Height < 2) return null;
        try
        {
            using var drawn = new RenderTargetBitmap(size, new Vector(96 * scale, 96 * scale));
            drawn.Render(source);
            PixelFormat format = drawn.Format ?? PixelFormats.Bgra8888;
            SKColorType type = format == PixelFormats.Rgba8888 ? SKColorType.Rgba8888 : SKColorType.Bgra8888;
            var info = new SKImageInfo(size.Width, size.Height, type, SKAlphaType.Premul);
            int stride = info.RowBytes, bytes = stride * size.Height;
            IntPtr pixels = Marshal.AllocHGlobal(bytes);
            try
            {
                drawn.CopyPixels(new PixelRect(size), pixels, bytes, stride);
                using var plain = new SKBitmap();
                plain.InstallPixels(info, pixels, stride);
                // At 96 DPI: drawn stretched, a picture of another DPI would be cut to a corner of itself.
                var frosted = new WriteableBitmap(size, new Vector(96, 96), format, AlphaFormat.Premul);
                using (ILockedFramebuffer target = frosted.Lock())
                using (var surface = SKSurface.Create(new SKImageInfo(size.Width, size.Height, type, SKAlphaType.Premul), target.Address, target.RowBytes))
                using (var paint = new SKPaint { ImageFilter = SKImageFilter.CreateBlur(blur, blur, SKShaderTileMode.Clamp), ColorFilter = Saturate(saturation) })
                {
                    // The view's own background may be clear (the wall is drawn by the window): the wall's colour goes first.
                    surface.Canvas.Clear(Wall(source));
                    surface.Canvas.DrawBitmap(plain, 0, 0, paint);
                    surface.Canvas.Flush();
                }
                return frosted;
            }
            finally
            {
                Marshal.FreeHGlobal(pixels);
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException or ArgumentException)
        {
            Shared.ActivityLog.Error("drawing the frost behind a sheet", ex);
            return null;
        }
    }

    static SKColor Wall(Visual source)
    {
        object? found = null;
        if (source is Avalonia.Controls.Control control) control.TryFindResource("ChromeColor", control.ActualThemeVariant, out found);
        if (found is not Avalonia.Media.Color) return SKColors.Gray;
        var wall = (Avalonia.Media.Color)found;
        return new SKColor(wall.R, wall.G, wall.B, wall.A);
    }

    /// <summary>A colour filter that lifts saturation, as the glass's does (1 leaves colours as they are).</summary>
    static SKColorFilter Saturate(float s)
    {
        const float r = 0.2126f, g = 0.7152f, b = 0.0722f;
        float i = 1 - s;
        return SKColorFilter.CreateColorMatrix(
        [
            i * r + s, i * g, i * b, 0, 0,
            i * r, i * g + s, i * b, 0, 0,
            i * r, i * g, i * b + s, 0, 0,
            0, 0, 0, 1, 0,
        ]);
    }
}
