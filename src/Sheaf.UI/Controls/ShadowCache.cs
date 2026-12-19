using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;

namespace Sheaf.UI.Controls;

/// <summary>
/// Soft shadows drawn once and kept as pictures. A blurred shadow is costly to draw (each of Home's covers, spines
/// and ledges and its sidebar has one), and anything moving over them (a sheet fading in) redraws them all every
/// frame: drawn afresh that held Home to 31 frames a second, kept as pictures it runs at the screen's rate. A picture
/// is made for each size, corner and shadow, at the screen's scale, and the least used go when there are many.
/// </summary>
public static class ShadowCache
{
    const int Kept = 160;

    static readonly Dictionary<string, (RenderTargetBitmap Picture, Rect Bounds)> Pictures = [];
    static readonly LinkedList<string> Used = new();

    /// <summary>Draws <paramref name="shadows"/> of <paramref name="shape"/>, outside it only, as Avalonia would.</summary>
    public static void Draw(DrawingContext context, Visual owner, RoundedRect shape, BoxShadows shadows)
    {
        if (shadows.Count == 0 || shape.Rect.Width <= 0 || shape.Rect.Height <= 0) return;
        double scaling = TopLevel.GetTopLevel(owner)?.RenderScaling ?? 1;
        // Kept relative to the shape's own corner, so the same shadow serves wherever the shape stands.
        var local = new RoundedRect(new Rect(shape.Rect.Size), shape.RadiiTopLeft, shape.RadiiTopRight, shape.RadiiBottomRight, shape.RadiiBottomLeft);
        string key = FormattableString.Invariant($"{local.Rect.Width:0.##}x{local.Rect.Height:0.##}|{shape.RadiiTopLeft}|{shape.RadiiTopRight}|{shape.RadiiBottomRight}|{shape.RadiiBottomLeft}|{shadows}|{scaling:0.###}");
        if (!Pictures.TryGetValue(key, out var kept))
        {
            Rect bounds = Reach(local.Rect, shadows);
            var size = new PixelSize(Math.Max(1, (int)Math.Ceiling(bounds.Width * scaling)), Math.Max(1, (int)Math.Ceiling(bounds.Height * scaling)));
            var picture = new RenderTargetBitmap(size, new Vector(96 * scaling, 96 * scaling));
            using (DrawingContext drawing = picture.CreateDrawingContext())
            using (drawing.PushTransform(Matrix.CreateTranslation(-bounds.X, -bounds.Y)))
                drawing.DrawRectangle(null, null, local, shadows);
            kept = (picture, bounds);
            Pictures[key] = kept;
            Used.AddFirst(key);
            while (Used.Count > Kept)
            {
                string oldest = Used.Last!.Value;
                Used.RemoveLast();
                if (Pictures.Remove(oldest, out var gone)) gone.Picture.Dispose();
            }
        }
        else if (Used.First?.Value != key)
        {
            Used.Remove(key);
            Used.AddFirst(key);
        }
        Rect at = kept.Bounds.Translate(shape.Rect.Position);
        context.DrawImage(kept.Picture, new Rect(kept.Picture.Size), at);
    }

    /// <summary>How far the shadows reach round a shape: each one's offset, spread and blur.</summary>
    static Rect Reach(Rect shape, BoxShadows shadows)
    {
        Rect reach = shape;
        foreach (BoxShadow shadow in shadows)
        {
            double grow = Math.Max(0, shadow.Spread) + shadow.Blur + 2;
            reach = reach.Union(shape.Inflate(grow).Translate(new Vector(shadow.OffsetX, shadow.OffsetY)));
        }
        return reach;
    }
}
