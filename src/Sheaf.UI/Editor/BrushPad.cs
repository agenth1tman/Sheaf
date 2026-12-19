using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Sheaf.Core.Editing;
using Sheaf.Shared.Drawing;
using Sheaf.Shared.Ink;
using SkiaSharp;

namespace Sheaf.UI.Editor;

/// <summary>
/// Brush Studio's pad: draw on it and the strokes go through the real engine (the brush's feel, its widths and its
/// look), so it shows exactly what the page will. Changing a setting draws the strokes already there again in the
/// new look; their shape and widths stay as they were drawn.
/// </summary>
public sealed class BrushPad : Control
{
    readonly List<PageObject> _strokes = [];
    StrokeBuilder? _builder;
    PageObject? _live;
    WriteableBitmap? _bitmap;
    BrushInfo _brush;
    int _colour;

    public BrushPad(BrushInfo brush, int colour)
    {
        _brush = brush;
        _colour = colour;
        ClipToBounds = true;
        Cursor = new Cursor(StandardCursorType.Cross);
    }

    /// <summary>A brush to draw with from now on; strokes already drawn take its look.</summary>
    public void Use(BrushInfo brush)
    {
        _brush = brush;
        foreach (PageObject stroke in _strokes)
        {
            BrushSet.Apply(stroke, brush);
            stroke.StrokeWidth = brush.Width;
            stroke.Opacity = brush.Opacity;
        }
        RedrawSoon();
    }

    public void Clear()
    {
        _strokes.Clear();
        RedrawSoon();
    }

    double _last;

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        PointerPoint p = e.GetCurrentPoint(this);
        _live = new PageObject { Kind = MarkKind.Ink, StrokeColor = _colour, StrokeWidth = _brush.Width, Opacity = _brush.Opacity };
        BrushSet.Apply(_live, _brush);
        _builder = new StrokeBuilder(_brush.Feel, e.Pointer.Type == PointerType.Pen, ShapeGeometry.PenWidth(_live));
        _last = PageCanvas.InputTime;
        _builder.Begin(p.Position.X, p.Position.Y, p.Properties.Pressure, _last);
        e.Pointer.Capture(this);
        e.Handled = true;
        Sync();
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_builder is null) return;
        // Timed on a fine clock and spread over the time since the last move, as the page does (see PageCanvas.InputTime).
        IReadOnlyList<PointerPoint> points = e.GetIntermediatePoints(this);
        double now = PageCanvas.InputTime;
        for (int i = 0; i < points.Count; i++)
            _builder.Add(points[i].Position.X, points[i].Position.Y, points[i].Properties.Pressure, _last + (now - _last) * (i + 1) / points.Count);
        _last = now;
        Sync();
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_builder is null || _live is null) return;
        _builder.End();
        Sync();
        if (_live.Strokes[0].Count > 1) _strokes.Add(_live);
        _builder = null;
        _live = null;
        e.Pointer.Capture(null);
        RedrawSoon();
    }

    /// <summary>The stroke being drawn, from the builder: its finished curve and the rest up to the pen.</summary>
    void Sync()
    {
        if (_builder is null || _live is null) return;
        IEnumerable<InkPoint> points = _builder.Ended ? _builder.Curve : _builder.Curve.Concat(_builder.Tail());
        List<InkPoint> all = [.. points];
        _live.Strokes = [[.. all.Select(p => new System.Drawing.PointF((float)p.X, (float)p.Y))]];
        _live.Pressures = _builder.HasWidths ? [[.. all.Select(p => p.Pressure)]] : [];
        RedrawSoon();
    }

    bool _redrawing;

    /// <summary>
    /// Draws the pad again once, at the next frame: a pen reports up to 200 times a second and a slider being dragged
    /// changes the brush as often, and drawing every stroke again for each was far more than a frame can show.
    /// </summary>
    void RedrawSoon()
    {
        if (_redrawing) return;
        if (TopLevel.GetTopLevel(this) is not { } top)
        {
            Redraw();
            return;
        }
        _redrawing = true;
        top.RequestAnimationFrame(_ =>
        {
            _redrawing = false;
            Redraw();
        });
    }

    void Redraw()
    {
        double scale = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;
        int w = Math.Max(1, (int)(Bounds.Width * scale)), h = Math.Max(1, (int)(Bounds.Height * scale));
        if (_bitmap is null || _bitmap.PixelSize.Width != w || _bitmap.PixelSize.Height != h)
        {
            _bitmap?.Dispose();
            _bitmap = new WriteableBitmap(new PixelSize(w, h), new Vector(96 * scale, 96 * scale), PixelFormat.Bgra8888, AlphaFormat.Premul);
        }
        using (ILockedFramebuffer buffer = _bitmap.Lock())
        {
            var info = new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Premul);
            using SKSurface surface = SKSurface.Create(info, buffer.Address, buffer.RowBytes);
            SKCanvas canvas = surface.Canvas;
            canvas.Clear(SKColors.White);
            canvas.Scale((float)scale);
            foreach (PageObject stroke in _strokes) PageDrawing.DrawObject(canvas, stroke);
            if (_live is { Strokes: [{ Count: > 0 }] }) PageDrawing.DrawLive(canvas, _live);
            canvas.Flush();
        }
        InvalidateVisual();
    }

    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        Redraw();
    }

    public override void Render(DrawingContext context)
    {
        if (_bitmap is not null) context.DrawImage(_bitmap, new Rect(Bounds.Size));
    }
}
