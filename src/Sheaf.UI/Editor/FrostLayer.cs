using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using Avalonia.Threading;
using Sheaf.Shared.Design;
using Sheaf.UI.Theme;
using SkiaSharp;

namespace Sheaf.UI.Editor;

/// <summary>
/// Frosted glass for the bars floating over the page (the dock, its strip, the selection and find bars), as the
/// Atelier mock-ups have it: behind each bar, inside its rounded shape, the page blurred and its colours lifted, with
/// the bar's soft shadow outside it; the bar itself lays its see-through tint (the Glass colour) and hairline on top.
/// Frosted, never Liquid Glass: no lensing or refraction.
/// <para>
/// The blurred page is a small picture painted on another thread from the page pictures the canvas already keeps
/// (<see cref="PageCanvas.FrostScene"/>), for the view and a reach round it, as the performance rules ask: never on
/// the UI thread (painting the whole view there took 8 to 13 ms, longer than a 200 Hz frame), and not while a pen
/// writes. While the view scrolls, flings or zooms, the last picture is moved and stretched with a page it shows
/// (pinned to that page's place), so the glass keeps up at the screen's rate; a fresh one is painted at once when the
/// view has gone past what the picture holds, has zoomed well away from it, or shows pages it lacks, and once the page
/// has changed and the view rested. (Before, the glass went clear whenever the zoom differed from the picture's and
/// wherever a scroll passed its reach, and a fresh picture waited for the view to rest: it flickered off and on.)
/// </para>
/// </summary>
public sealed class FrostLayer : Control
{
    /// <summary>The blurred picture's size against the canvas: blur hides the detail lost.</summary>
    const float Scale = 0.25f;

    /// <summary>How far round the view the picture reaches, so it can slide with a scroll before it is made again.</summary>
    const float Reach = 400;

    /// <summary>How far the zoom may stretch the picture before a sharper one is painted (blur hides the rest).</summary>
    const double MostStretch = 0.2;

    /// <summary>How long the view rests before a fresh picture is made.</summary>
    static readonly TimeSpan Settled = TimeSpan.FromMilliseconds(80);

    // Touched at every frame the canvas draws: a rest timer, not a timer stopped and started each time.
    readonly RestTimer _renew;
    PageCanvas? _canvas;
    readonly List<Control> _bars = [];
    // Replaced, never disposed here: the render thread may still be drawing the last one.
    SKImage? _frost;
    SKRect _region;
    // The page the picture is pinned to, where it was on the canvas when painted, and the pages it shows.
    int _anchor = -1, _first = -1, _last = -1;
    SKMatrix _anchorPlace;
    bool _painting, _again, _stale;

    public FrostLayer()
    {
        IsHitTestVisible = false;
        _renew = new RestTimer(Settled, Renew);
        // A bar shown, hidden, moved or resized (the strip rebuilt for another tool): drawn again where it is now.
        LayoutUpdated += (_, _) => InvalidateVisual();
    }

    /// <summary>Puts glass behind <paramref name="bars"/> (siblings above this layer), showing <paramref name="canvas"/> through it.</summary>
    public void Attach(PageCanvas canvas, params Control[] bars)
    {
        _canvas = canvas;
        _bars.AddRange(bars);
        canvas.Drawn += (_, _) => Soon();
        // A scroll is followed at once by sliding the picture; a fresh one comes when the view rests.
        canvas.Scrolled += (_, _) => InvalidateVisual();
        canvas.ViewChanged += (_, _) => InvalidateVisual();
        Palettes.Changed += (_, _) => Soon();
    }

    /// <summary>Glass behind something that floats for a while: a popover or menu, open over the page.</summary>
    public void Add(Control surface)
    {
        if (_bars.Contains(surface)) return;
        _bars.Add(surface);
        surface.PropertyChanged += Follow;
        Watch(surface);
        Soon();
        InvalidateVisual();
    }

    public void Remove(Control surface)
    {
        surface.PropertyChanged -= Follow;
        if (_watched.Remove(surface, out Transform? transform)) transform.Changed -= Moved;
        if (_bars.Remove(surface)) InvalidateVisual();
    }

    // A popover's transform is one object changed in place as it moves (no new one each frame), which changes no
    // property of the popover: its own change is listened for.
    readonly Dictionary<Control, Transform> _watched = [];

    void Watch(Control surface)
    {
        if (_watched.Remove(surface, out Transform? old)) old.Changed -= Moved;
        if (surface.RenderTransform is not Transform transform) return;
        transform.Changed += Moved;
        _watched[surface] = transform;
    }

    void Moved(object? sender, EventArgs e) => InvalidateVisual();

    /// <summary>
    /// A popover growing in or sinking away changes only its transform and opacity, which lay nothing out, so this layer
    /// wasn't drawn again: its glass and shadow stayed full size behind a card that shrank and faded, then vanished at
    /// once as it closed. Now they follow it frame by frame.
    /// </summary>
    void Follow(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == Visual.RenderTransformProperty && sender is Control surface) Watch(surface);
        if (e.Property == Visual.RenderTransformProperty || e.Property == Visual.OpacityProperty || e.Property == Visual.IsVisibleProperty)
            InvalidateVisual();
    }

    /// <summary>Something changed: a fresh picture once things have rested a moment.</summary>
    void Soon() => _renew.Touch();

    /// <summary>The picture can't stand in any longer: a fresh one as soon as the one being painted (if any) is done.</summary>
    void RenewNow()
    {
        if (_painting) _again = true;
        else Dispatcher.UIThread.Post(Renew, DispatcherPriority.Background);
    }

    void Renew()
    {
        _renew.Stop();
        if (_canvas is null) return;
        // While a pen writes nothing else is drawn; the page under the bars is caught up once it lifts.
        if (_canvas.IsWriting)
        {
            _renew.Touch();
            return;
        }
        if (_painting)
        {
            _again = true;
            return;
        }
        if (Bars().Count == 0)
        {
            _stale = true;
            return;
        }
        // The view, with room round it to slide.
        var region = new SKRect(-Reach, -Reach, (float)Bounds.Width + Reach, (float)Bounds.Height + Reach);
        var (background, pages, first, last) = _canvas.FrostScene(Reach);
        SKMatrix anchorPlace = _canvas.PagePlace(first) ?? SKMatrix.Identity;
        float blur = (float)Atelier.GlassBlur, saturation = (float)Palettes.GlassSaturation, dim = (float)Palettes.GlassDim;
        _painting = true;
        _stale = false;
        Task.Run(() => Paint(background, pages, region, blur, saturation, dim)).ContinueWith(done =>
        {
            _painting = false;
            if (done.Status == TaskStatus.RanToCompletion && done.Result is { } fresh)
            {
                _frost = fresh;
                _region = region;
                (_anchor, _anchorPlace, _first, _last) = (first, anchorPlace, first, last);
                InvalidateVisual();
            }
            if (_again)
            {
                _again = false;
                Renew();
            }
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    /// <summary>
    /// The visible bars and popovers, where they are in this layer (as they are drawn, so a popover still growing into
    /// place is matched), with their corner radius and how far faded in they are.
    /// </summary>
    List<(SKRect Rect, float Radius, float Alpha)> Bars()
    {
        var bars = new List<(SKRect, float, float)>();
        foreach (Control bar in _bars)
        {
            if (!bar.IsEffectivelyVisible || bar.Opacity <= 0 || bar.TranslatePoint(default, this) is not { } at
                || bar.TranslatePoint(new Point(bar.Bounds.Width, bar.Bounds.Height), this) is not { } far) continue;
            double radius = bar switch
            {
                Border border => border.CornerRadius.TopLeft,
                Avalonia.Controls.Primitives.TemplatedControl templated => templated.CornerRadius.TopLeft,
                _ => 0,
            };
            // Scaled with the popover as it grows in.
            double scale = Math.Abs(far.X - at.X) / Math.Max(1, bar.Bounds.Width);
            bars.Add((new SKRect((float)at.X, (float)at.Y, (float)far.X, (float)far.Y), (float)(radius * scale), (float)bar.Opacity));
        }
        return bars;
    }

    /// <summary>
    /// The canvas's <paramref name="region"/> small, blurred, its colours lifted and its brightness kept to
    /// <paramref name="dim"/> (on a worker thread).
    /// </summary>
    static SKImage? Paint(SKColor background, List<(SKPicture Picture, SKMatrix Place)> pages, SKRect region, float blur, float saturation, float dim)
    {
        var info = new SKImageInfo(Math.Max(1, (int)Math.Ceiling(region.Width * Scale)), Math.Max(1, (int)Math.Ceiling(region.Height * Scale)),
            SKColorType.Rgba8888, SKAlphaType.Premul);
        using SKSurface? sharp = SKSurface.Create(info);
        using SKSurface? soft = SKSurface.Create(info);
        if (sharp is null || soft is null) return null;
        SKCanvas canvas = sharp.Canvas;
        canvas.Clear(background);
        canvas.Scale(Scale);
        canvas.Translate(-region.Left, -region.Top);
        canvas.ClipRect(region);
        foreach ((SKPicture picture, SKMatrix place) in pages)
        {
            canvas.Save();
            canvas.Concat(place);
            canvas.DrawPicture(picture);
            canvas.Restore();
        }
        using SKImage small = sharp.Snapshot();
        // Saturation through the usual luminance weights: 1 leaves the colour, more lifts it, as backdrop-filter does;
        // then every channel scaled by the dim.
        float s = saturation, r = 0.2126f * (1 - s), g = 0.7152f * (1 - s), b = 0.0722f * (1 - s), d = dim;
        using var frosting = new SKPaint
        {
            ImageFilter = SKImageFilter.CreateBlur(blur * Scale, blur * Scale, SKShaderTileMode.Clamp),
            ColorFilter = SKColorFilter.CreateColorMatrix([(r + s) * d, g * d, b * d, 0, 0, r * d, (g + s) * d, b * d, 0, 0, r * d, g * d, (b + s) * d, 0, 0, 0, 0, 0, 1, 0]),
        };
        soft.Canvas.Clear(new SKColor((byte)(background.Red * d), (byte)(background.Green * d), (byte)(background.Blue * d)));
        soft.Canvas.DrawImage(small, 0, 0, frosting);
        return soft.Snapshot();
    }

    public override void Render(DrawingContext context)
    {
        if (_canvas is null) return;
        // Nothing yet, or made while no bar showed: one comes shortly.
        if (_frost is null || _stale) Soon();
        if (_frost is null) return;
        List<(SKRect Rect, float Radius, float Alpha)> glass = Bars();
        if (glass.Count == 0) return;
        // Where the picture sits now: moved and stretched as the page it is pinned to has been since it was painted.
        SKRect target = _region;
        double stretch = 1;
        if (_anchor >= 0 && _canvas.PagePlace(_anchor) is { } now && _anchorPlace.TryInvert(out SKMatrix back))
        {
            SKMatrix moved = now.PreConcat(back);
            target = moved.MapRect(_region);
            stretch = target.Width / Math.Max(1, _region.Width);
        }
        // Nearly past what the picture holds, zoomed well away from it, or showing pages it lacks: a fresh one now,
        // while this one carries on standing in. Asked for half its reach early: asked for only once a bar had gone
        // past its edge, a quick scroll showed the dark desk at the dock's foot until the fresh one came.
        var (first, last) = _canvas.PagesInView();
        bool lacking = first >= 0 && (_first < 0 || first < _first || last > _last);
        var shown = new SKRect(0, 0, (float)Bounds.Width, (float)Bounds.Height);
        bool past = glass.Any(g => SKRect.Intersect(g.Rect, shown) is { IsEmpty: false } seen && !target.Contains(SKRect.Inflate(seen, Reach / 2, Reach / 2)));
        if (lacking || Math.Abs(stretch - 1) > MostStretch || past) RenewNow();
        Color shadow = Application.Current?.Resources.TryGetResource("ShadowColor", null, out object? found) == true && found is Color c ? c : Colors.Black;
        // With transparency off the bars are solid: only their shadows are drawn here.
        context.Custom(new FrostDrawing(new Rect(Bounds.Size), _frost, target, glass, new SKColor(shadow.R, shadow.G, shadow.B)));
    }

    // Each bar's shadows drawn once as pixels, by its size (to 8 DIPs; drawn stretched to the exact size) and kept:
    // blurring two shadows for every bar at every frame (a popover growing in draws them all again) cost the render
    // thread about 2 ms a frame. Not disposed when let go: a picture of the window may still be drawing one.
    static readonly Dictionary<(int W, int H, int Radius, int Scale, uint Colour, GRContext? Gpu), SKImage> Shadows = [];
    const float ShadowMargin = 40;

    static SKImage? ShadowOf(SKRect rect, float radius, float scale, SKColor colour, GRContext? gpu)
    {
        int w = Math.Max(8, (int)MathF.Ceiling(rect.Width / 8) * 8), h = Math.Max(8, (int)MathF.Ceiling(rect.Height / 8) * 8);
        var key = (w, h, (int)MathF.Round(radius), (int)MathF.Round(scale * 100), (uint)colour, gpu);
        lock (Shadows)
        {
            if (Shadows.TryGetValue(key, out SKImage? kept)) return kept;
            if (Shadows.Count > 64) Shadows.Clear();
            var info = new SKImageInfo((int)MathF.Ceiling((w + 2 * ShadowMargin) * scale), (int)MathF.Ceiling((h + 2 * ShadowMargin) * scale),
                SKColorType.Rgba8888, SKAlphaType.Premul);
            using SKSurface? surface = SKSurface.Create(info);
            if (surface is null) return null;
            SKCanvas canvas = surface.Canvas;
            canvas.Clear(SKColors.Transparent);
            canvas.Scale(scale);
            canvas.Translate(ShadowMargin, ShadowMargin);
            var shape = new SKRect(0, 0, w, h);
            // The mock-ups' shadow: a wide soft one well below, and a tight one close under.
            using (var wide = new SKPaint { Color = colour.WithAlpha(72), IsAntialias = true, MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 10) })
            using (var low = new SKRoundRect(SKRect.Inflate(shape, -10, -10), Math.Max(0, radius - 10)))
            {
                low.Offset(0, 10);
                canvas.DrawRoundRect(low, wide);
            }
            using (var close = new SKPaint { Color = colour.WithAlpha(31), IsAntialias = true, MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 2.5f) })
            using (var under = new SKRoundRect(SKRect.Inflate(shape, -2, -2), Math.Max(0, radius - 2)))
            {
                under.Offset(0, 2);
                canvas.DrawRoundRect(under, close);
            }
            SKImage made = surface.Snapshot();
            // Kept on the graphics card when there is one, so it isn't sent there again at every frame.
            if (gpu is not null && made.ToTextureImage(gpu) is { } texture)
            {
                made.Dispose();
                made = texture;
            }
            return Shadows[key] = made;
        }
    }

    /// <summary>The glass drawn on the render thread: shadows outside each bar's shape, the frosted page inside it.</summary>
    sealed class FrostDrawing(Rect bounds, SKImage? frost, SKRect target, List<(SKRect Rect, float Radius, float Alpha)> glass, SKColor shadow)
        : ICustomDrawOperation
    {
        public Rect Bounds { get; } = bounds;

        public bool HitTest(Point p) => false;

        public bool Equals(ICustomDrawOperation? other) => false;

        public void Dispose()
        {
        }

        public void Render(ImmediateDrawingContext context)
        {
            if (context.TryGetFeature<ISkiaSharpApiLeaseFeature>() is not { } feature) return;
            using ISkiaSharpApiLease lease = feature.Lease();
            SKCanvas canvas = lease.SkCanvas;
            var sampling = new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.None);
            float scale = Math.Max(1, canvas.TotalMatrix.ScaleX);
            using var fade = new SKPaint();
            foreach ((SKRect rect, float radius, float alpha) in glass)
            {
                using var shape = new SKRoundRect(rect, radius);
                fade.Color = SKColors.White.WithAlpha((byte)(255 * alpha));
                // Shadows only outside the bar, so the see-through glass isn't darkened by its own shadow. Under glass
                // at full strength the frosted page drawn next covers the shadow's inside anyway (it is opaque), so
                // only a bar fading in or out, or a solid one, needs it cut away: a clip per bar at every frame.
                bool covered = frost is not null && alpha >= 0.99f;
                if (!covered)
                {
                    canvas.Save();
                    canvas.ClipRoundRect(shape, SKClipOperation.Difference, antialias: true);
                }
                if (ShadowOf(rect, radius, scale, shadow, lease.GrContext) is { } kept)
                    canvas.DrawImage(kept, SKRect.Inflate(rect, ShadowMargin, ShadowMargin), sampling, fade);
                if (!covered) canvas.Restore();
                if (frost is null) continue;
                // The frosted page as the fill of the bar's shape, not drawn through a clip. Past the picture's edge (a
                // quick scroll ahead of the fresh one) its edge runs on, blurred as it is, rather than the dark desk
                // showing as black boxes under the dock.
                using var page = frost.ToShader(SKShaderTileMode.Clamp, SKShaderTileMode.Clamp, sampling,
                    SKMatrix.CreateScaleTranslation(target.Width / frost.Width, target.Height / frost.Height, target.Left, target.Top));
                using var fill = new SKPaint { Shader = page, IsAntialias = true, Color = SKColors.White.WithAlpha((byte)(255 * alpha)) };
                canvas.DrawRoundRect(shape, fill);
            }
        }
    }
}
