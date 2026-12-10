using SkiaSharp;

namespace Sheaf.Core.Rendering;

/// <summary>
/// Reading, scaling, turning and saving pictures with Skia, the same on every platform. Pixels are kept as
/// 32-bit BGRA, the order Windows and Android both use, so they pass to the system without reshuffling.
/// </summary>
public static class Pictures
{
    /// <summary>The picture in <paramref name="data"/>, as stored (a photo's camera turn is not applied).</summary>
    public static SKBitmap Decode(byte[] data) =>
        TryDecode(data) ?? throw new ArgumentException("The picture can't be read.", nameof(data));

    /// <summary>The picture in <paramref name="data"/>, or null when Skia doesn't read its format.</summary>
    public static SKBitmap? TryDecode(byte[] data)
    {
        using SKData encoded = SKData.CreateCopy(data);
        using SKCodec? codec = SKCodec.Create(encoded);
        return codec is null || SKBitmap.Decode(codec) is not { } bitmap ? null : Bgra(bitmap);
    }

    /// <summary>The picture in the file at <paramref name="path"/>, as stored.</summary>
    public static SKBitmap Decode(string path) => Decode(File.ReadAllBytes(path));

    /// <summary>True when the bytes are a JPEG, which edits keep as JPEG.</summary>
    public static bool IsJpeg(byte[] data) => data.Length > 2 && data[0] == 0xFF && data[1] == 0xD8;

    /// <summary>The same picture in BGRA, the given one when it already is.</summary>
    static SKBitmap Bgra(SKBitmap bitmap)
    {
        if (bitmap.ColorType == SKColorType.Bgra8888) return bitmap;
        using (bitmap)
        {
            var copy = new SKBitmap(new SKImageInfo(bitmap.Width, bitmap.Height, SKColorType.Bgra8888,
                bitmap.AlphaType == SKAlphaType.Opaque ? SKAlphaType.Opaque : SKAlphaType.Premul));
            using SKPixmap source = bitmap.PeekPixels();
            source.ReadPixels(copy.Info, copy.GetPixels(), copy.RowBytes);
            return copy;
        }
    }

    public static byte[] Jpeg(SKBitmap bitmap, int quality)
    {
        // JPEG keeps no transparency; see-through parts become white rather than black.
        if (bitmap.AlphaType != SKAlphaType.Opaque)
        {
            using SKBitmap flat = New(bitmap.Width, bitmap.Height, opaque: true);
            using (var canvas = new SKCanvas(flat))
            {
                canvas.Clear(SKColors.White);
                canvas.DrawBitmap(bitmap, 0, 0);
            }
            return Encode(flat, SKEncodedImageFormat.Jpeg, quality);
        }
        return Encode(bitmap, SKEncodedImageFormat.Jpeg, quality);
    }

    public static byte[] Png(SKBitmap bitmap) => Encode(bitmap, SKEncodedImageFormat.Png, 100);

    static byte[] Encode(SKBitmap bitmap, SKEncodedImageFormat format, int quality)
    {
        using SKData data = bitmap.Encode(format, quality) ?? throw new InvalidOperationException("The picture can't be saved.");
        return data.ToArray();
    }

    /// <summary>An empty BGRA picture, clear or (for <paramref name="opaque"/>) black.</summary>
    public static SKBitmap New(int width, int height, bool opaque = false) =>
        new(new SKImageInfo(Math.Max(1, width), Math.Max(1, height), SKColorType.Bgra8888, opaque ? SKAlphaType.Opaque : SKAlphaType.Premul));

    /// <summary>
    /// Sampling that keeps a picture smooth at <paramref name="scale"/>: averaged through smaller copies when it
    /// shrinks (so fine detail doesn't sparkle), bicubic when it grows. The bicubic passes through every pixel, so
    /// a picture drawn at its own size stays exactly as it was.
    /// </summary>
    public static SKSamplingOptions Smooth(float scale) =>
        scale < 1 ? new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear) : new SKSamplingOptions(SKCubicResampler.CatmullRom);

    /// <summary>The picture, or the part of it in <paramref name="area"/>, drawn smoothly at a new size.</summary>
    public static SKBitmap Resized(SKBitmap source, int width, int height, SKRectI? area = null)
    {
        SKRect from = area ?? new SKRectI(0, 0, source.Width, source.Height);
        SKBitmap result = New(width, height, source.AlphaType == SKAlphaType.Opaque);
        using var canvas = new SKCanvas(result);
        using SKImage image = SKImage.FromBitmap(source);
        canvas.DrawImage(image, from, new SKRect(0, 0, result.Width, result.Height), Smooth(Math.Min(width / from.Width, height / from.Height)));
        return result;
    }

    /// <summary>How many quarter turns clockwise a photo needs to stand upright.</summary>
    public static int QuarterTurns(SKEncodedOrigin origin) => origin switch
    {
        SKEncodedOrigin.BottomRight or SKEncodedOrigin.BottomLeft => 2,
        SKEncodedOrigin.RightTop or SKEncodedOrigin.LeftTop => 1,
        SKEncodedOrigin.LeftBottom or SKEncodedOrigin.RightBottom => 3,
        _ => 0,
    };

    /// <summary>
    /// The picture turned and mirrored the way <paramref name="origin"/> says, as a camera records it: RightTop is a
    /// quarter turn clockwise, LeftBottom anticlockwise, TopRight a mirror left to right, BottomLeft upside down.
    /// </summary>
    public static SKBitmap Oriented(SKBitmap source, SKEncodedOrigin origin)
    {
        int w = source.Width, h = source.Height;
        bool sideways = origin is SKEncodedOrigin.LeftTop or SKEncodedOrigin.RightTop or SKEncodedOrigin.RightBottom or SKEncodedOrigin.LeftBottom;
        // Where each source pixel lands: x' = ScaleX·x + SkewX·y + TransX, y' = SkewY·x + ScaleY·y + TransY.
        SKMatrix map = origin switch
        {
            SKEncodedOrigin.TopRight => new SKMatrix(-1, 0, w, 0, 1, 0, 0, 0, 1),
            SKEncodedOrigin.BottomRight => new SKMatrix(-1, 0, w, 0, -1, h, 0, 0, 1),
            SKEncodedOrigin.BottomLeft => new SKMatrix(1, 0, 0, 0, -1, h, 0, 0, 1),
            SKEncodedOrigin.LeftTop => new SKMatrix(0, 1, 0, 1, 0, 0, 0, 0, 1),
            SKEncodedOrigin.RightTop => new SKMatrix(0, -1, h, 1, 0, 0, 0, 0, 1),
            SKEncodedOrigin.RightBottom => new SKMatrix(0, -1, h, -1, 0, w, 0, 0, 1),
            SKEncodedOrigin.LeftBottom => new SKMatrix(0, 1, 0, -1, 0, w, 0, 0, 1),
            _ => SKMatrix.Identity,
        };
        SKBitmap result = New(sideways ? h : w, sideways ? w : h, source.AlphaType == SKAlphaType.Opaque);
        using var canvas = new SKCanvas(result);
        canvas.SetMatrix(map);
        canvas.DrawBitmap(source, 0, 0);
        return result;
    }
}
