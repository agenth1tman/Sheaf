using Avalonia;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using SkiaSharp;

namespace Sheaf.UI.Editor;

/// <summary>A page picture and where it goes, from page points to the canvas.</summary>
/// <param name="Before">When the page only gained objects since its last picture: that picture, and one of just what was
/// added. Until the new picture's pixels come, the old pixels with the additions on top show it (see PageRaster).</param>
/// <param name="Slot">What the picture is of (its page): while a new picture's pixels are painted, the pixels last shown
/// for the same page stand in, rather than the whole page being drawn on the render thread.</param>
/// <param name="Heavy">A page with much on it: never drawn itself on the render thread (see PageRaster).</param>
public readonly record struct PlacedPicture(SKPicture Picture, SKMatrix Place, SKRect Shadow, (SKPicture Old, SKPicture Added)? Before = null, object? Slot = null, bool Heavy = false);

/// <summary>
/// What the canvas shows in one frame, handed to the render thread: the background, each page in view as a picture
/// already made on the UI thread, and the stroke being drawn. Nothing here changes once made, so the render thread
/// never reads the document while it is being edited.
/// </summary>
/// <param name="wet">A chunked stroke being written, drawn through its <see cref="WetLayer"/>; else null.</param>
/// <param name="inkInput">While a stroke is written, its number and when the oldest pen report this frame shows arrived (for <see cref="InkTiming"/>); else null.</param>
/// <param name="raster">The owner's pages kept as pixels, which draws them; null draws each page's picture.</param>
/// <param name="timed">The editor's own pages (not the page strip's), whose frames <see cref="InkTiming"/> times.</param>
/// <param name="liveAsPixels">The live picture stays the same from frame to frame (what is being moved), so it is drawn through <paramref name="raster"/> too.</param>
public sealed class PagesDrawing(Rect bounds, SKColor background, IReadOnlyList<PlacedPicture> pages, PlacedPicture? live,
    WetStroke? wet = null, (int Stroke, long Arrived)? inkInput = null, PageRaster? raster = null, bool timed = false,
    bool liveAsPixels = false) : ICustomDrawOperation
{
    static readonly SKColor Shadow = new(0, 0, 0, 60);

    public Rect Bounds { get; } = bounds;

    public bool HitTest(Point p) => Bounds.Contains(p);

    public bool Equals(ICustomDrawOperation? other) => false;

    public void Dispose()
    {
    }

    bool _counted;

    public void Render(ImmediateDrawingContext context)
    {
        long started = InkTiming.Now;
        if (context.TryGetFeature<ISkiaSharpApiLeaseFeature>() is not { } feature) return;
        using ISkiaSharpApiLease lease = feature.Lease();
        SKCanvas canvas = lease.SkCanvas;
        canvas.Save();
        canvas.ClipRect(new SKRect(0, 0, (float)Bounds.Width, (float)Bounds.Height));
        canvas.Clear(background);
        using var shadow = new SKPaint { Color = Shadow, IsAntialias = true, MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 3) };
        PageRaster? pixels = raster is not null && raster.Begin(lease.GrContext) ? raster : null;
        foreach (PlacedPicture page in pages)
        {
            canvas.DrawRect(SKRect.Inflate(page.Shadow, 0.5f, 0.5f), shadow);
            if (pixels is not null) pixels.Draw(canvas, page.Picture, page.Place, page.Before, slot: page.Slot, heavy: page.Heavy);
            else
            {
                canvas.Save();
                canvas.Concat(page.Place);
                // Cut at the page's edge, as its pixels are (inspector pictures draw this way and showed what lay past it).
                canvas.ClipRect(page.Picture.CullRect);
                canvas.DrawPicture(page.Picture);
                canvas.Restore();
            }
        }
        if (live is { } stroke)
        {
            // Something lifted off the others (a page picked up in the strip) casts a deeper, softer shadow.
            if (!stroke.Shadow.IsEmpty)
                using (var lifted = new SKPaint { Color = new SKColor(0, 0, 0, 80), IsAntialias = true, MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 9) })
                    canvas.DrawRect(SKRect.Create(stroke.Shadow.Left, stroke.Shadow.Top + 5, stroke.Shadow.Width, stroke.Shadow.Height), lifted);
            if (liveAsPixels && pixels is not null) pixels.Draw(canvas, stroke.Picture, stroke.Place, exact: true);
            else
            {
                canvas.Save();
                canvas.Concat(stroke.Place);
                canvas.DrawPicture(stroke.Picture);
                canvas.Restore();
            }
        }
        pixels?.End();
        if (wet is { } ink) ink.Layer.Draw(canvas, lease.GrContext, ink);
        canvas.Restore();
        if (timed) InkTiming.PagesDrawn(InkTiming.Since(started));
        // Counted once: the render thread may draw the same frame again later (something else on screen changed).
        if (inkInput is { } input && !_counted)
        {
            _counted = true;
            InkTiming.Drawn(input.Stroke, input.Arrived, InkTiming.Since(started));
        }
    }
}

/// <summary>
/// One frame of a chunked stroke being written: its kept chunks so far (they never change), the rest drawn this
/// frame only, where it goes and its transparency. Stroke tells strokes apart, so the layer starts afresh for a new one.
/// </summary>
public sealed record WetStroke(WetLayer Layer, int Stroke, SKPicture[] Chunks, SKPicture Rest, SKMatrix Place, float Alpha);

/// <summary>
/// The kept part of the stroke being written, drawn once into a picture of its own the size of the view (on the
/// graphics card when there is one), so each frame only puts that picture down and draws the short rest on top: the
/// cost of a frame stays the same however long the stroke gets. Used only on the render thread. It is made again from
/// the chunks when the view changes size or moves, which it doesn't while a pen writes.
/// </summary>
public sealed class WetLayer
{
    SKSurface? _surface;
    GRContext? _gpu;
    SKMatrix _map;
    SKSizeI _size;
    int _stroke = -1, _drawn;

    public void Draw(SKCanvas canvas, GRContext? gpu, WetStroke ink)
    {
        SKRectI device = canvas.DeviceClipBounds;
        if (device.Width <= 0 || device.Height <= 0) return;
        // Page points to the layer's own pixels: as the screen maps them, less where the view starts.
        SKMatrix map = SKMatrix.CreateTranslation(-device.Left, -device.Top).PreConcat(canvas.TotalMatrix.PreConcat(ink.Place));
        if (_surface is null || _gpu != gpu || _size != device.Size || _stroke != ink.Stroke || !Same(_map, map))
        {
            if (_surface is null || _gpu != gpu || _size != device.Size)
            {
                _surface?.Dispose();
                var info = new SKImageInfo(device.Width, device.Height, SKColorType.Rgba8888, SKAlphaType.Premul);
                _surface = (gpu is not null ? SKSurface.Create(gpu, false, info) : null) ?? SKSurface.Create(info);
                (_gpu, _size) = (gpu, device.Size);
            }
            _surface.Canvas.Clear(SKColors.Transparent);
            (_map, _stroke, _drawn) = (map, ink.Stroke, 0);
        }
        SKCanvas layer = _surface.Canvas;
        layer.Save();
        layer.SetMatrix(map);
        for (; _drawn < ink.Chunks.Length; _drawn++) layer.DrawPicture(ink.Chunks[_drawn]);
        layer.Restore();
        // A see-through pen: the kept part and the rest are drawn at full strength inside one layer of its transparency,
        // so where they meet doesn't darken.
        canvas.Save();
        if (ink.Alpha < 1)
            using (var paint = new SKPaint { Color = SKColors.White.WithAlpha((byte)Math.Round(Math.Clamp(ink.Alpha, 0, 1) * 255)) })
                canvas.SaveLayer(paint);
        canvas.Save();
        canvas.ResetMatrix();
        canvas.DrawSurface(_surface, device.Left, device.Top);
        canvas.Restore();
        canvas.Concat(ink.Place);
        canvas.DrawPicture(ink.Rest);
        if (ink.Alpha < 1) canvas.Restore();
        canvas.Restore();
    }

    static bool Same(SKMatrix a, SKMatrix b) =>
        Math.Abs(a.ScaleX - b.ScaleX) < 1e-4 && Math.Abs(a.ScaleY - b.ScaleY) < 1e-4 && Math.Abs(a.SkewX - b.SkewX) < 1e-4
        && Math.Abs(a.SkewY - b.SkewY) < 1e-4 && Math.Abs(a.TransX - b.TransX) < 0.01 && Math.Abs(a.TransY - b.TransY) < 0.01;
}
