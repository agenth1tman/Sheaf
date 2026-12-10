using System.Runtime.InteropServices;
using Sheaf.Core.Rendering;
using SkiaSharp;

namespace Sheaf.Core.Scanning;

/// <summary>The pixels of an image as 32-bit ARGB values in one array, for fast work pixel by pixel.</summary>
public sealed class Pixels(int width, int height, int[] data)
{
    public int Width { get; } = width;
    public int Height { get; } = height;
    public int[] Data { get; } = data;

    /// <summary>How the values lie in memory: one int per pixel, blue in the low byte, alpha not multiplied in.</summary>
    SKImageInfo Info => new(Width, Height, SKColorType.Bgra8888, SKAlphaType.Unpremul);

    public static Pixels From(SKBitmap bitmap)
    {
        var pixels = new Pixels(bitmap.Width, bitmap.Height, new int[bitmap.Width * bitmap.Height]);
        GCHandle pinned = GCHandle.Alloc(pixels.Data, GCHandleType.Pinned);
        try { using SKPixmap source = bitmap.PeekPixels(); source.ReadPixels(pixels.Info, pinned.AddrOfPinnedObject(), bitmap.Width * 4); }
        finally { pinned.Free(); }
        return pixels;
    }

    /// <summary>A smaller copy whose longest side is at most <paramref name="longest"/> pixels, averaged when shrinking.</summary>
    public static Pixels Shrunk(SKBitmap bitmap, int longest)
    {
        float scale = Math.Min(1f, longest / (float)Math.Max(bitmap.Width, bitmap.Height));
        if (scale >= 1f) return From(bitmap);
        using SKBitmap small = Pictures.Resized(bitmap, Math.Max(1, (int)(bitmap.Width * scale)), Math.Max(1, (int)(bitmap.Height * scale)));
        return From(small);
    }

    public SKBitmap ToSkia()
    {
        var bitmap = new SKBitmap(Info);
        Marshal.Copy(Data, 0, bitmap.GetPixels(), Data.Length);
        return bitmap;
    }

    public static int Luma(int argb) => (((argb >> 16) & 0xFF) * 299 + ((argb >> 8) & 0xFF) * 587 + (argb & 0xFF) * 114) / 1000;

    public static int Rgb(int r, int g, int b) =>
        unchecked((int)0xFF000000) | (Math.Clamp(r, 0, 255) << 16) | (Math.Clamp(g, 0, 255) << 8) | Math.Clamp(b, 0, 255);
}
