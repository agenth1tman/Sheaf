using System.Drawing;
using SkiaSharp;

namespace Sheaf.Core.Editing;

/// <summary>
/// Paints drawings made with a textured brush (<see cref="BrushLook.Textured"/>): the stroke's passes in one layer,
/// blurred for a soft edge or set wandering for a wet one, then worn through by the grain, as paper's tooth shows
/// through charcoal or wax. The grain is a pattern fixed to the page, so strokes laid over each other share it as
/// they do on paper. The screen, the saved PDF (a picture of the stroke, <see cref="Picture"/>) and Sheaf 1.2 all paint
/// through here, so they look the same.
/// </summary>
public static class BrushPainter
{
    /// <summary>
    /// The picture resolution a textured stroke is saved at in a PDF, in dots per inch: sharp in other apps to about
    /// 280 % zoom. Grain compresses poorly, so 300 dpi doubled the file (a long charcoal stroke about 210 KB against 110).
    /// Sheaf itself always paints from the stored stroke, at any zoom.
    /// </summary>
    public const float PictureDpi = 200;

    public static bool Paints(PageObject item) => item.Kind == MarkKind.Ink && item.Brush is { Textured: true };

    /// <summary>The pixels per point a finished textured stroke is kept at for the screen: sharp to about 300 % zoom.</summary>
    public const float KeptScale = 3;

    // Finished textured strokes as pictures, with the stamp of what they were painted from. Painting grain and soft
    // edges costs a millisecond or two a stroke, too much to do for every stroke of a page on every frame.
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<PageObject, KeptStroke> Kept = new();

    sealed record KeptStroke((long, int) Stamp, SKImage Image, SKRect Bounds);

    /// <summary>
    /// Draws a finished drawing from a kept picture of it (made the first time, and again whenever it changes), so a
    /// page of charcoal or airbrush draws as quickly as a page of pens.
    /// </summary>
    public static void PaintKept(SKCanvas canvas, PageObject item)
    {
        (long, int) stamp = ShapeGeometry.InkStamp(item);
        KeptStroke? kept;
        lock (Kept)
            if (Kept.TryGetValue(item, out kept) && kept.Stamp != stamp)
            {
                // Rubbed out as the eraser moves: the last picture, cut to what is left of the drawing, until it lifts.
                if (Rubbing)
                {
                    DrawCut(canvas, item, kept);
                    return;
                }
                kept = null;
            }
        if (kept is null)
        {
            List<InkPiece> pieces = ShapeGeometry.InkPieces(item);
            if (pieces.Count == 0) return;
            SKRect bounds = Bounds(pieces, Reach(item));
            // Never more than about 16 million pixels for one stroke: a huge one is kept a little softer.
            float scale = Math.Min(KeptScale, MathF.Sqrt(16_000_000f / Math.Max(1, bounds.Width * bounds.Height)));
            int width = Math.Max(1, (int)Math.Ceiling(bounds.Width * scale)), height = Math.Max(1, (int)Math.Ceiling(bounds.Height * scale));
            using var surface = SKSurface.Create(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Premul));
            if (surface is null)
            {
                Paint(canvas, item);
                return;
            }
            surface.Canvas.Clear(SKColors.Transparent);
            surface.Canvas.Scale(width / bounds.Width, height / bounds.Height);
            surface.Canvas.Translate(-bounds.Left, -bounds.Top);
            Paint(surface.Canvas, item);
            kept = new KeptStroke(stamp, surface.Snapshot(), bounds);
            lock (Kept) Kept.AddOrUpdate(item, kept);
        }
        canvas.DrawImage(kept.Image, kept.Bounds, new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
    }

    /// <summary>
    /// While an eraser rubs (true), a textured drawing it changes is drawn from its last kept picture cut to its new
    /// shape, instead of painted afresh on every move of the eraser (25 to 30 ms for a long crayon stroke, each move);
    /// it is painted afresh once, when this is false again and the page is drawn.
    /// </summary>
    public static bool Rubbing { get; set; }

    /// <summary>The kept picture drawn only where the drawing still is: each pass stroked a little wider than it is drawn.</summary>
    static void DrawCut(SKCanvas canvas, PageObject item, KeptStroke kept)
    {
        List<InkPiece> pieces = ShapeGeometry.InkPieces(item);
        if (pieces.Count == 0) return;
        float spill = Math.Max(2, Reach(item) - ShapeGeometry.PenWidth(item) * 0.5f);
        using var shape = new SKPath();
        using var pen = new SKPaint { Style = SKPaintStyle.Stroke, StrokeCap = SKStrokeCap.Round, StrokeJoin = SKStrokeJoin.Round };
        using var line = new SKPath();
        foreach (InkPiece piece in pieces)
        {
            line.Reset();
            line.MoveTo(piece.Points[0].X, piece.Points[0].Y);
            for (int i = 1; i < piece.Points.Length; i++) line.LineTo(piece.Points[i].X, piece.Points[i].Y);
            pen.StrokeWidth = piece.Width + 2 * spill;
            using SKPath outline = pen.GetFillPath(line);
            shape.AddPath(outline);
        }
        canvas.Save();
        canvas.ClipPath(shape, antialias: true);
        canvas.DrawImage(kept.Image, kept.Bounds, new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
        canvas.Restore();
    }

    /// <summary>Paints the drawing in page points.</summary>
    public static void Paint(SKCanvas canvas, PageObject item) => Paint(canvas, item, item.Strokes, item.Pressures, item.Opacity);

    /// <summary>Paints some strokes in the drawing's brush (a stroke still being written, say), at an opacity.</summary>
    public static void Paint(SKCanvas canvas, PageObject item, IReadOnlyList<List<PointF>> strokes, IReadOnlyList<List<float>> pressures, float opacity)
    {
        BrushLook look = item.Brush ?? new BrushLook();
        List<InkPiece> pieces = ShapeGeometry.InkPieces(item, strokes, pressures);
        if (pieces.Count == 0) return;
        SKRect bounds = Bounds(pieces, Reach(item));
        using (var whole = new SKPaint { Color = SKColors.White.WithAlpha((byte)Math.Round(Math.Clamp(opacity, 0, 1) * 255)) })
            canvas.SaveLayer(bounds, whole);
        // Wax breaks rather than fades: the stroke worn by the tooth is cut at a threshold, so its middle stays solid
        // with specks of paper while its softer edge breaks up raggedly, as a crayon skips over paper.
        bool breaks = look.Grain == BrushGrain.Wax && look.GrainAmount > 0;
        if (breaks)
            using (var cut = new SKPaint { ColorFilter = Breaking(look.GrainAmount) })
                canvas.SaveLayer(bounds, cut);
        using (SKImageFilter? edge = breaks && look.Edge == BrushEdge.Hard ? WaxEdge(ShapeGeometry.PenWidth(item)) : EdgeFilter(look, ShapeGeometry.PenWidth(item)))
        using (var layer = new SKPaint { ImageFilter = edge })
            canvas.SaveLayer(bounds, layer);
        using (var pen = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeJoin = SKStrokeJoin.Round })
        using (var path = new SKPath())
        {
            SKColor colour = new((uint)item.StrokeColor);
            foreach (InkPiece piece in pieces)
            {
                pen.Color = colour.WithAlpha((byte)Math.Round(255 * Math.Clamp(piece.Alpha, 0, 1)));
                pen.StrokeWidth = piece.Width;
                pen.StrokeCap = piece.Square ? SKStrokeCap.Square : SKStrokeCap.Round;
                path.Reset();
                path.MoveTo(piece.Points[0].X, piece.Points[0].Y);
                for (int i = 1; i < piece.Points.Length; i++) path.LineTo(piece.Points[i].X, piece.Points[i].Y);
                canvas.DrawPath(path, pen);
            }
            // A wash pools deeper along its middle.
            if (look.Edge == BrushEdge.Wet)
                foreach (InkPiece piece in pieces)
                {
                    pen.Color = colour.WithAlpha(70);
                    pen.StrokeWidth = piece.Width * 0.5f;
                    path.Reset();
                    path.MoveTo(piece.Points[0].X, piece.Points[0].Y);
                    for (int i = 1; i < piece.Points.Length; i++) path.LineTo(piece.Points[i].X, piece.Points[i].Y);
                    canvas.DrawPath(path, pen);
                }
        }
        canvas.Restore();
        if (look.Grain != BrushGrain.None && look.GrainAmount > 0)
            using (SKShader noise = Grain(look, out SKColorFilter wear))
            using (wear)
            using (var tooth = new SKPaint { Shader = noise, ColorFilter = wear, BlendMode = SKBlendMode.DstIn })
                canvas.DrawRect(bounds, tooth);
        if (breaks) canvas.Restore();
        canvas.Restore();
    }

    /// <summary>The soft edge wax is drawn with before it breaks: the tooth wears through it more the further out it is.</summary>
    static SKImageFilter WaxEdge(float width) => SKImageFilter.CreateBlur(Math.Max(0.35f, width * 0.16f), Math.Max(0.35f, width * 0.16f));

    /// <summary>Turns how much of the stroke the tooth left into all or nothing, with a short ramp between.</summary>
    static SKColorFilter Breaking(float amount)
    {
        float steep = 1 + 3f * Math.Clamp(amount, 0, 1), at = 0.5f;
        return SKColorFilter.CreateColorMatrix([
            1, 0, 0, 0, 0,
            0, 1, 0, 0, 0,
            0, 0, 1, 0, 0,
            0, 0, 0, steep, 0.5f - steep * at,
        ]);
    }

    /// <summary>
    /// The stroke as a picture for a PDF: its bounds in page points and PNG bytes at <see cref="PictureDpi"/>. Null for
    /// a drawing with nothing to paint.
    /// </summary>
    public static (RectangleF Bounds, byte[] Png)? Picture(PageObject item, float dpi = PictureDpi)
    {
        List<InkPiece> pieces = ShapeGeometry.InkPieces(item);
        if (pieces.Count == 0) return null;
        SKRect bounds = Bounds(pieces, Reach(item));
        float scale = dpi / 72;
        int width = Math.Clamp((int)Math.Ceiling(bounds.Width * scale), 1, 8000), height = Math.Clamp((int)Math.Ceiling(bounds.Height * scale), 1, 8000);
        using var surface = SKSurface.Create(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Premul));
        SKCanvas canvas = surface.Canvas;
        canvas.Clear(SKColors.Transparent);
        canvas.Scale(width / bounds.Width, height / bounds.Height);
        canvas.Translate(-bounds.Left, -bounds.Top);
        Paint(canvas, item);
        using SKImage image = surface.Snapshot();
        using SKData data = image.Encode(SKEncodedImageFormat.Png, 100);
        return (new RectangleF(bounds.Left, bounds.Top, bounds.Width, bounds.Height), data.ToArray());
    }

    /// <summary>How far past its passes a brush can reach: half its widest pass, its blur and its wandering edge.</summary>
    static float Reach(PageObject item)
    {
        float width = ShapeGeometry.PenWidth(item);
        return item.Brush?.Edge switch
        {
            BrushEdge.Soft => width * (0.6f + item.Brush.Softness * 1.2f),
            BrushEdge.Wet => width * 0.6f + 8,
            _ => width * (item.Brush?.Bristles > 0 ? 1.6f : 0.6f),
        } + 2;
    }

    static SKRect Bounds(List<InkPiece> pieces, float reach)
    {
        float left = float.MaxValue, top = float.MaxValue, right = float.MinValue, bottom = float.MinValue;
        foreach (InkPiece piece in pieces)
            foreach (PointF p in piece.Points)
            {
                left = Math.Min(left, p.X);
                top = Math.Min(top, p.Y);
                right = Math.Max(right, p.X);
                bottom = Math.Max(bottom, p.Y);
            }
        return new SKRect(left - reach, top - reach, right + reach, bottom + reach);
    }

    /// <summary>A soft edge is a blur over part of the width; a wet one wanders with low noise and blurs a little.</summary>
    static SKImageFilter? EdgeFilter(BrushLook look, float width) => look.Edge switch
    {
        BrushEdge.Soft => SKImageFilter.CreateBlur(Math.Max(0.5f, width * look.Softness * 0.45f), Math.Max(0.5f, width * look.Softness * 0.45f)),
        BrushEdge.Wet => SKImageFilter.CreateDisplacementMapEffect(SKColorChannel.R, SKColorChannel.G, 7,
            SKImageFilter.CreateShader(SKShader.CreatePerlinNoiseFractalNoise(0.035f, 0.035f, 2, 5)), SKImageFilter.CreateBlur(0.5f, 0.5f)),
        _ => null,
    };

    /// <summary>
    /// The grain: fractal noise whose red turns into how much of the stroke stays (1 minus a share of the noise), so
    /// the darker patches of the noise become the paper showing through. <paramref name="wear"/> does the turning.
    /// </summary>
    static SKShader Grain(BrushLook look, out SKColorFilter wear)
    {
        // Frequency across and down (per page point), octaves, and how sharply the noise wears through.
        (float fx, float fy, int octaves, float sharp, float keep) = look.Grain switch
        {
            BrushGrain.Paper => (1.4f, 1.4f, 2, 2.6f, 2.15f),
            BrushGrain.Charcoal => (0.75f, 0.75f, 3, 4.2f, 2.75f),
            // Wax: the paper's tooth, the same every way, so a stroke reads alike in any direction (it used to be
            // stretched across the page, which striped strokes like a bar code); the threshold above does the breaking.
            BrushGrain.Wax => (0.9f, 0.9f, 4, 1.85f, 1.68f),
            BrushGrain.Canvas => (0.5f, 1.6f, 2, 2.2f, 2.0f),
            _ => (2.2f, 2.2f, 1, 6f, 3.4f),
        };
        float amount = Math.Clamp(look.GrainAmount, 0, 1), scale = Math.Max(0.1f, look.GrainScale);
        float k = sharp * amount, c = 1 + (keep - 1) * amount;
        wear = SKColorFilter.CreateColorMatrix([
            0, 0, 0, 0, 0,
            0, 0, 0, 0, 0,
            0, 0, 0, 0, 0,
            -k, 0, 0, 0, c,
        ]);
        return SKShader.CreatePerlinNoiseFractalNoise(fx / scale, fy / scale, octaves, (int)look.Grain * 7 + 3);
    }
}
