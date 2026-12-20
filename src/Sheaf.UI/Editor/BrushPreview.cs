using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Sheaf.Core.Editing;
using Sheaf.Shared;
using Sheaf.Shared.Drawing;
using Sheaf.Shared.Ink;
using SkiaSharp;

namespace Sheaf.UI.Editor;

/// <summary>
/// A stroke drawn with a brush as the pen would draw it: a hand's movement (slow into turns, fast on the straights)
/// played through the real <see cref="StrokeBuilder"/> and painted by the page's own drawing, so what the preview
/// shows is what the page will. Writing pens write a line of loops; brushes sweep an S.
/// </summary>
public static class BrushPreview
{
    /// <summary>A picture of the stroke, <paramref name="width"/> by <paramref name="height"/> DIPs at <paramref name="scale"/> pixels each.</summary>
    public static Bitmap Render(BrushInfo brush, InkFeel feel, int colour, float strokeWidth, float opacity, double width, double height, double scale)
    {
        int w = Math.Max(1, (int)Math.Ceiling(width * scale)), h = Math.Max(1, (int)Math.Ceiling(height * scale));
        using var surface = SKSurface.Create(new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Premul));
        SKCanvas canvas = surface.Canvas;
        canvas.Clear(SKColors.Transparent);
        canvas.Scale((float)scale);
        var item = new PageObject { Kind = MarkKind.Ink, StrokeColor = colour, StrokeWidth = strokeWidth, Opacity = opacity };
        BrushSet.Apply(item, brush);
        var builder = new StrokeBuilder(feel, pressure: false, ShapeGeometry.PenWidth(item));
        bool writing = brush.Set == BrushSet.Writing && brush.Kind != PenKind.Highlighter;
        double t = 0, pad = Math.Min(height * 0.5, ShapeGeometry.PenWidth(item) * 0.8 + 6);
        const int Steps = 160;
        for (int i = 0; i <= Steps; i++)
        {
            double f = i / (double)Steps, x, y, speed;
            if (writing)
            {
                // Loops like joined-up writing; the hand slows where they turn.
                double a = f * 7 * 2 * Math.PI;
                x = pad + f * (width - 2 * pad) + Math.Sin(a) * height * 0.12;
                y = height / 2 + Math.Cos(a) * (height / 2 - pad) * 0.8;
                speed = 0.25 + 1.1 * Math.Abs(Math.Sin(a));
            }
            else
            {
                x = pad + f * (width - 2 * pad);
                y = height / 2 + Math.Sin(f * Math.PI * 2) * (height / 2 - pad) * 0.7;
                speed = 0.3 + 1.1 * Math.Sin(f * Math.PI);
            }
            if (i == 0) builder.Begin(x, y, 0.5f, 0);
            else builder.Add(x, y, 0.5f, t);
            t += (width - 2 * pad) / Steps * (writing ? 3 : 1) / speed;
        }
        builder.End();
        item.Strokes = [[.. builder.Curve.Select(p => new System.Drawing.PointF((float)p.X, (float)p.Y))]];
        item.Pressures = builder.HasWidths ? [[.. builder.Curve.Select(p => p.Pressure)]] : [];
        item.FitToStrokes();
        // A textured brush is painted straight at this size: the page's way keeps a picture of it at three pixels a
        // point, nine times the work for a picture used once.
        if (BrushPainter.Paints(item)) BrushPainter.Paint(canvas, item);
        else PageDrawing.DrawObject(canvas, item);
        // Handed over as pixels (a PNG made and read back cost a few ms more), at 96 dpi so it is drawn whole.
        using SKPixmap pixels = surface.PeekPixels();
        return new Bitmap(Avalonia.Platform.PixelFormat.Bgra8888, Avalonia.Platform.AlphaFormat.Premul, pixels.GetPixels(), new PixelSize(w, h), new Vector(96, 96), pixels.RowBytes);
    }

    /// <summary>A preview of a kept pen, with its own feel, colour, width and opacity.</summary>
    public static Bitmap Render(PenPreset pen, double width, double height, double scale) =>
        Render(KeptPens.BrushOf(pen), KeptPens.FeelOf(pen), pen.Color, pen.Width, pen.Opacity, width, height, scale);
}

/// <summary>A pen drawn as in the case, its tip end showing, for the pen's settings and the library.</summary>
public sealed class PenIcon : Control
{
    public string Art { get; set; } = "ball";

    public Color Ink { get; set; } = Colors.Black;

    protected override Size MeasureOverride(Size availableSize) => new(22, 56);

    public override void Render(DrawingContext context)
    {
        double scale = Bounds.Width / PenArt.Width;
        using (context.PushClip(new Rect(Bounds.Size)))
        using (context.PushTransform(Matrix.CreateScale(scale, scale)))
            PenArt.Draw(context, Art, Ink);
    }
}
