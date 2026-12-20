using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Sheaf.Core.Editing;
using Sheaf.Shared.Editing;
using SkiaSharp;

namespace Sheaf.UI.Editor;

/// <summary>
/// The pointer over the page shows the tool in hand: a small dot for a pen (where the ink will land), a ring for the
/// eraser, a cross for shapes, lines and the Path Pen, the text cursor for text, a hand for moving the page, and the
/// arrow for choosing. Windows only: Android has no pointer to show for a pen or finger.
/// </summary>
public partial class PageCanvas
{
    static Cursor? _dot;
    // The eraser's ring, by its size across on screen in pixels: it shows how much the eraser takes.
    static readonly Dictionary<int, Cursor> Rings = [];

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        // The tool chosen before the page showed (the pen, usually) shows from the start.
        ShowToolCursor();
        BrushPainter.KeptMade += OnKeptMade;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        BrushPainter.KeptMade -= OnKeptMade;
    }

    /// <summary>Which pointer shows over the page ("dot", "ring", "text", "hand", "arrow" or "cross"), for the inspector.</summary>
    public string CursorName { get; private set; } = "arrow";

    void ShowToolCursor()
    {
        if (OperatingSystem.IsAndroid()) return;
        CursorName = _tool switch
        {
            EditTool.Draw => "dot",
            EditTool.EraseArea or EditTool.EraseStroke => "ring",
            EditTool.Text or EditTool.Highlight or EditTool.Underline or EditTool.Strikeout => "text",
            EditTool.Hand => "hand",
            EditTool.Select or EditTool.Lasso or EditTool.VertexSelect => "arrow",
            EditTool.Zoom => "zoom",
            _ => "cross",
        };
        Cursor = CursorName switch
        {
            "dot" => _dot ??= Painted(DrawDot),
            "ring" => Ring(),
            "text" => new Cursor(StandardCursorType.Ibeam),
            "hand" => new Cursor(StandardCursorType.Hand),
            "arrow" => Cursor.Default,
            "zoom" => _magnifier ??= Painted(DrawMagnifier),
            _ => new Cursor(StandardCursorType.Cross),
        };
    }

    static Cursor? _magnifier;

    /// <summary>The Zoom tool: a magnifying glass with a plus, dark in a white halo; its hot spot is the lens's middle.</summary>
    static void DrawMagnifier(SKCanvas canvas, float size)
    {
        float c = size / 2, r = size * 0.22f, unit = size / 24;
        using var halo = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = Math.Max(3, unit * 3.4f), Color = SKColors.White.WithAlpha(230), StrokeCap = SKStrokeCap.Round };
        using var ink = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = Math.Max(1.4f, unit * 1.5f), Color = new SKColor(0x20, 0x20, 0x22), StrokeCap = SKStrokeCap.Round };
        foreach (SKPaint paint in new[] { halo, ink })
        {
            canvas.DrawCircle(c, c, r, paint);
            float handle = r * 0.7071f;
            canvas.DrawLine(c + handle, c + handle, c + r * 1.9f, c + r * 1.9f, paint);
            canvas.DrawLine(c - r * 0.5f, c, c + r * 0.5f, c, paint);
            canvas.DrawLine(c, c - r * 0.5f, c, c + r * 0.5f, paint);
        }
    }

    /// <summary>The ink's landing point: dark with a white edge, so it shows on paper and on dark pages alike.</summary>
    static void DrawDot(SKCanvas canvas, float size)
    {
        float centre = size / 2;
        using var edge = new SKPaint { IsAntialias = true, Color = SKColors.White.WithAlpha(230) };
        using var ink = new SKPaint { IsAntialias = true, Color = new SKColor(0x20, 0x20, 0x22) };
        canvas.DrawCircle(centre, centre, size * 0.16f, edge);
        canvas.DrawCircle(centre, centre, size * 0.1f, ink);
    }

    /// <summary>
    /// The precise eraser as a ring as wide as it rubs at this zoom (between 12 and 96 DIPs, the most a pointer can
    /// be); the stroke eraser, which takes whatever it touches, as a small one.
    /// </summary>
    Cursor Ring()
    {
        double across = _tool == EditTool.EraseArea ? _eraserSize * _zoom : 12;
        int dips = (int)Math.Round(Math.Clamp(across, 12, 96));
        if (!Rings.TryGetValue(dips, out Cursor? ring))
            Rings[dips] = ring = Painted((canvas, size) => DrawRing(canvas, size, size * dips / (dips + 6f)), dips + 6);
        return ring;
    }

    /// <summary>The eraser's rubbing edge: a ring <paramref name="across"/> wide, dark inside a white halo.</summary>
    static void DrawRing(SKCanvas canvas, float size, float across)
    {
        float centre = size / 2, unit = size / 24;
        using var halo = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = Math.Max(2.5f, unit * 2.6f), Color = SKColors.White.WithAlpha(220) };
        using var ring = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = Math.Max(1.2f, unit * 1.2f), Color = new SKColor(0x20, 0x20, 0x22) };
        canvas.DrawCircle(centre, centre, across / 2 - 1, halo);
        canvas.DrawCircle(centre, centre, across / 2 - 1, ring);
    }

    /// <summary>A cursor <paramref name="dips"/> across drawn at the screen's scale, its hot spot in the middle; the arrow if it can't be made.</summary>
    Cursor Painted(Action<SKCanvas, float> draw, int dips = 24)
    {
        try
        {
            double scaling = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;
            int size = (int)Math.Round(dips * Math.Max(1, scaling));
            using var surface = SKSurface.Create(new SKImageInfo(size, size, SKColorType.Rgba8888, SKAlphaType.Premul));
            surface.Canvas.Clear(SKColors.Transparent);
            draw(surface.Canvas, size);
            using SKImage image = surface.Snapshot();
            using SKData png = image.Encode(SKEncodedImageFormat.Png, 100);
            using var stream = new MemoryStream(png.ToArray());
            return new Cursor(new Bitmap(stream), new PixelPoint(size / 2, size / 2));
        }
        catch (Exception ex) when (ex is NotSupportedException or PlatformNotSupportedException or InvalidOperationException)
        {
            return Cursor.Default;
        }
    }
}
