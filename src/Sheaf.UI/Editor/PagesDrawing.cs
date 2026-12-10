using Avalonia;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using SkiaSharp;

namespace Sheaf.UI.Editor;

/// <summary>A page picture and where it goes, from page points to the canvas.</summary>
public readonly record struct PlacedPicture(SKPicture Picture, SKMatrix Place, SKRect Shadow);

/// <summary>
/// What the canvas shows in one frame, handed to the render thread: the background, each page in view as a picture
/// already made on the UI thread, and the stroke being drawn. Nothing here changes once made, so the render thread
/// never reads the document while it is being edited.
/// </summary>
public sealed class PagesDrawing(Rect bounds, SKColor background, IReadOnlyList<PlacedPicture> pages, PlacedPicture? live) : ICustomDrawOperation
{
    static readonly SKColor Shadow = new(0, 0, 0, 60);

    public Rect Bounds { get; } = bounds;

    public bool HitTest(Point p) => Bounds.Contains(p);

    public bool Equals(ICustomDrawOperation? other) => false;

    public void Dispose()
    {
    }

    public void Render(ImmediateDrawingContext context)
    {
        if (context.TryGetFeature<ISkiaSharpApiLeaseFeature>() is not { } feature) return;
        using ISkiaSharpApiLease lease = feature.Lease();
        SKCanvas canvas = lease.SkCanvas;
        canvas.Save();
        canvas.ClipRect(new SKRect(0, 0, (float)Bounds.Width, (float)Bounds.Height));
        canvas.Clear(background);
        using var shadow = new SKPaint { Color = Shadow, IsAntialias = true, MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 3) };
        foreach (PlacedPicture page in pages)
        {
            canvas.DrawRect(SKRect.Inflate(page.Shadow, 0.5f, 0.5f), shadow);
            canvas.Save();
            canvas.Concat(page.Place);
            canvas.DrawPicture(page.Picture);
            canvas.Restore();
        }
        if (live is { } stroke)
        {
            canvas.Save();
            canvas.Concat(stroke.Place);
            canvas.DrawPicture(stroke.Picture);
            canvas.Restore();
        }
        canvas.Restore();
    }
}
