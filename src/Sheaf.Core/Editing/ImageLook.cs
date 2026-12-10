using System.Drawing;
using Sheaf.Core.Rendering;
using SkiaSharp;

namespace Sheaf.Core.Editing;

/// <summary>
/// The picture of an image object: how it looks with rounded corners and opacity, and what cropping, turning or
/// flipping it leaves. Edits return new bytes, so undo simply keeps the old ones.
/// </summary>
public static class ImageLook
{
    /// <summary>The most pixels a placed picture keeps along its longer side: about 470 dpi across a whole page.</summary>
    public const int MaxSide = 4000;

    /// <summary>
    /// The picture made no bigger than <paramref name="maxSide"/> pixels along its longer side (photos turned the
    /// way their camera says), or the same bytes when it already fits or can't be read. A JPEG is decoded at a
    /// fraction of its size when that is still big enough, so a huge photo never sits whole in memory: a
    /// 20,000-pixel one would take most of a gigabyte.
    /// </summary>
    public static byte[] Fit(byte[] data, int maxSide = MaxSide)
    {
        using SKData encoded = SKData.CreateCopy(data);
        using SKCodec? codec = SKCodec.Create(encoded);
        if (codec is null) return data;
        int width = codec.Info.Width, height = codec.Info.Height;
        if (Math.Max(width, height) <= maxSide) return data;
        float scale = maxSide / (float)Math.Max(width, height);
        // The size is worked out before the photo is turned upright, so a sideways photo's sides swap after.
        int outWidth = Math.Max(1, (int)Math.Round(width * scale)), outHeight = Math.Max(1, (int)Math.Round(height * scale));
        SKSizeI read = codec.GetScaledDimensions(scale);
        if (read.Width < outWidth || read.Height < outHeight) read = new SKSizeI(width, height);
        var info = new SKImageInfo(read.Width, read.Height, SKColorType.Bgra8888,
            codec.Info.AlphaType == SKAlphaType.Opaque ? SKAlphaType.Opaque : SKAlphaType.Premul, SKColorSpace.CreateSrgb());
        using var decoded = new SKBitmap(info);
        if (codec.GetPixels(info, decoded.GetPixels()) is not (SKCodecResult.Success or SKCodecResult.IncompleteInput)) return data;
        using SKBitmap sized = Pictures.Resized(decoded, outWidth, outHeight);
        using SKBitmap upright = Pictures.Oriented(sized, codec.EncodedOrigin);
        return codec.EncodedFormat == SKEncodedImageFormat.Jpeg ? Pictures.Jpeg(upright, 90) : Pictures.Png(upright);
    }

    /// <summary>True when the picture shows differently from its plain bytes.</summary>
    public static bool IsStyled(PageObject item) => item.CornerRadius > 0 || item.Opacity < 1 || item.Tint >> 24 != 0;

    /// <summary>
    /// The bytes the PDF gets: corners and opacity are made part of the picture as transparency, since that is
    /// the one way PDFsharp can fade or round an image. Unchanged when there is nothing to apply.
    /// </summary>
    public static byte[] Bake(byte[] data, PageObject item)
    {
        if (!IsStyled(item)) return data;
        using SKBitmap source = Pictures.Decode(data);
        using SKBitmap styled = Render(source, item, int.MaxValue);
        return Pictures.Png(styled);
    }

    /// <summary>
    /// The picture with its corners rounded and its opacity applied, at most <paramref name="maxSide"/> pixels on
    /// its longer side. Corners are drawn with a smoothed edge rather than cut.
    /// </summary>
    public static SKBitmap Render(SKBitmap source, PageObject item, int maxSide)
    {
        float shrink = Math.Min(1f, maxSide / (float)Math.Max(source.Width, source.Height));
        int width = Math.Max(1, (int)Math.Round(source.Width * shrink)), height = Math.Max(1, (int)Math.Round(source.Height * shrink));
        SKBitmap result = Pictures.New(width, height);
        using var canvas = new SKCanvas(result);
        using var paint = new SKPaint { IsAntialias = true, Color = SKColors.White.WithAlpha((byte)Math.Round(255 * Math.Clamp(item.Opacity, 0, 1))) };
        if (item.Tint >> 24 != 0)
        {
            // Every pixel becomes the tint, keeping how see-through it is.
            Color tint = Color.FromArgb(item.Tint);
            paint.ColorFilter = SKColorFilter.CreateBlendMode(new SKColor(tint.R, tint.G, tint.B), SKBlendMode.SrcIn);
        }
        // The radius is in page points; the picture may be stretched, so each corner is an ellipse in pixels.
        float radiusX = item.CornerRadius * width / Math.Max(1f, item.Width), radiusY = item.CornerRadius * height / Math.Max(1f, item.Height);
        var box = new SKRect(0, 0, width, height);
        float rx = Math.Min(radiusX, width / 2f), ry = Math.Min(radiusY, height / 2f);
        if (rx >= 0.5f && ry >= 0.5f)
        {
            using var shape = new SKRoundRect(box, rx, ry);
            canvas.ClipRoundRect(shape, antialias: true);
        }
        using SKImage image = SKImage.FromBitmap(source);
        canvas.DrawImage(image, box, Pictures.Smooth(shrink), paint);
        return result;
    }

    /// <summary>The part of the picture inside <paramref name="part"/>, given as fractions of its width and height.</summary>
    public static byte[] Crop(byte[] data, RectangleF part)
    {
        using SKBitmap source = Pictures.Decode(data);
        var area = Rectangle.Round(new RectangleF(part.X * source.Width, part.Y * source.Height, part.Width * source.Width, part.Height * source.Height));
        area.Intersect(new Rectangle(0, 0, source.Width, source.Height));
        if (area.Width < 1 || area.Height < 1) return data;
        using var cropped = new SKBitmap();
        if (!source.ExtractSubset(cropped, new SKRectI(area.Left, area.Top, area.Right, area.Bottom))) return data;
        return Encode(cropped, data);
    }

    /// <summary>The picture turned a quarter clockwise, or anticlockwise.</summary>
    public static byte[] Turn(byte[] data, bool clockwise) => Transform(data, clockwise ? SKEncodedOrigin.RightTop : SKEncodedOrigin.LeftBottom);

    /// <summary>The picture mirrored left to right, or upside down.</summary>
    public static byte[] Flip(byte[] data, bool leftToRight) => Transform(data, leftToRight ? SKEncodedOrigin.TopRight : SKEncodedOrigin.BottomLeft);

    static byte[] Transform(byte[] data, SKEncodedOrigin change)
    {
        using SKBitmap source = Pictures.Decode(data);
        using SKBitmap changed = Pictures.Oriented(source, change);
        return Encode(changed, data);
    }

    /// <summary>Photos stay JPEG; anything else becomes PNG so transparency survives.</summary>
    static byte[] Encode(SKBitmap bitmap, byte[] original) => Pictures.IsJpeg(original) ? Pictures.Jpeg(bitmap, 92) : Pictures.Png(bitmap);
}
