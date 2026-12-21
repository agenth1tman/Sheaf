using Avalonia.Threading;
using SkiaSharp;

namespace Sheaf.UI.Editor;

/// <summary>
/// Page pictures kept as pixels at the size they show, so a page with much ink costs one image a frame while the view
/// scrolls or a pen writes over it, instead of every stroke on it drawn again. Used only on the render thread.
/// <para>
/// A page picture never changes once made (a changed page is a new picture), so its pixels stay right for as long as
/// the zoom stays the same. They are painted on another thread from the picture, one painting at a time for each page,
/// then handed to the graphics card once, and the owner is asked for a frame to show them. Until a page has pixels it
/// is drawn from its picture as before. While the zoom changes (a pinch, a zoom glide, a side panel sliding the page
/// over) the last pixels are stretched to fit, as notebook apps do, and sharp ones are painted once the zoom has held
/// still for <see cref="Steady"/>. (Painted at every new zoom, each page was painted again and sent to the graphics
/// card several times a second during a panel slide, which made frames late.) A page bigger on screen than
/// <see cref="MostPixels"/> (zoomed far in) is always drawn from its picture: only a corner of it shows then, and the
/// pixels would cost too much memory.
/// </para>
/// </summary>
public sealed class PageRaster
{
    /// <summary>The largest page kept as pixels: about a 4K screen's worth (32 MB).</summary>
    const long MostPixels = 8_300_000;

    /// <summary>How many pixels of pages out of view are kept, for scrolling back: about six A4 pages at fit width (64 MB).</summary>
    const long KeptOutOfView = 16_000_000;

    /// <summary>The most drawing steps something turned by hand may take to be drawn itself each frame (a few hundred strokes).</summary>
    const int ExactMost = 3000;

    /// <summary>How long the zoom holds still before pages are painted sharp at it.</summary>
    static readonly TimeSpan Steady = TimeSpan.FromMilliseconds(90);

    sealed class Entry
    {
        public SKImage? Image;
        // The zoom asked for lately and since when, so a zoom still changing only stretches the pixels it has.
        public Key Wanted;
        public long WantedSince;
        public Key ImageKey;
        public SKPointI Origin;
        public Task<SKImage?>? Painting;
        public Key PaintingKey;
        public SKPointI PaintingOrigin;
        public long Used;
    }

    /// <summary>How the page maps to the screen's pixels, less where it is: pixels made for one key fit any place.</summary>
    readonly record struct Key(float ScaleX, float SkewX, float SkewY, float ScaleY)
    {
        public static Key Of(SKMatrix m) => new(m.ScaleX, m.SkewX, m.SkewY, m.ScaleY);

        public bool Near(Key other) =>
            Math.Abs(ScaleX - other.ScaleX) < 1e-4 && Math.Abs(SkewX - other.SkewX) < 1e-4
            && Math.Abs(SkewY - other.SkewY) < 1e-4 && Math.Abs(ScaleY - other.ScaleY) < 1e-4;

        public SKMatrix Matrix => new(ScaleX, SkewX, 0, SkewY, ScaleY, 0, 0, 0, 1);
    }

    readonly Dictionary<SKPicture, Entry> _entries = new(ReferenceEqualityComparer.Instance);
    // A page picture made by adding objects to an earlier one: that one, and a picture of what was added.
    readonly Dictionary<SKPicture, (SKPicture Old, SKPicture Added)> _before = new(ReferenceEqualityComparer.Instance);
    // For each page (its slot), the picture last drawn from its own pixels: they stand in for a newer picture's.
    readonly Dictionary<object, SKPicture> _shown = new(ReferenceEqualityComparer.Instance);
    readonly Action _redraw;
    GRContext? _gpu;
    long _frame;
    int _thread;
    volatile bool _clear;

    /// <param name="redraw">Asks the owner for a frame (on the UI thread): pixels it can use have been painted.</param>
    public PageRaster(Action redraw) => _redraw = redraw;

    /// <summary>Lets every kept page go (a document closed): done on the render thread at its next frame.</summary>
    public void Clear() => _clear = true;

    /// <summary>
    /// A frame begins: pages drawn in it are marked as in use. False when it is drawn on another thread than the one
    /// the pages were kept for (a picture of the window taken by the inspector): the caller draws the pictures then.
    /// </summary>
    public bool Begin(GRContext? gpu)
    {
        int thread = Environment.CurrentManagedThreadId;
        if (_thread == 0) _thread = thread;
        else if (_thread != thread) return false;
        _frame++;
        if (_clear || gpu != _gpu)
        {
            _clear = false;
            foreach (Entry entry in _entries.Values) Let(entry);
            _entries.Clear();
            _before.Clear();
            _shown.Clear();
            _gpu = gpu;
        }
        return true;
    }

    /// <summary>
    /// Draws <paramref name="picture"/> through the canvas's matrix then <paramref name="place"/>, from its pixels when
    /// they are ready for this zoom.
    /// </summary>
    /// <remarks>
    /// <paramref name="before"/> names the picture this one was made from by adding objects (a stroke just written) and
    /// a picture of what was added: until this picture's own pixels are painted, the earlier pixels are drawn with the
    /// addition on top, which costs a stroke rather than the whole page.
    /// </remarks>
    /// <param name="exact">Something turned or stretched by hand: pixels made at another angle or size are not
    /// stretched to fit (turned with it, its lines went jagged until it was let go), but the picture is drawn itself
    /// when it isn't too much to draw each frame, and smoothed more when it is.</param>
    /// <param name="slot">What the picture is of (its page). Until this picture's pixels are painted, and when it isn't an
    /// earlier one with more on top (an undo, an erasing, a page seen for the first time after its paper), the pixels
    /// last shown for the same slot stand in. Drawing a dense page itself meanwhile held the render thread 50 to 170 ms
    /// (after each undo, and for the page strip after every stroke), with everything else on screen stopped; this way
    /// the change shows as late as it did and nothing else waits.</param>
    /// <param name="heavy">A page with much on it: with nothing to stand in, it shows as bare paper until its pixels
    /// come, as a PDF reader's pages do, rather than being drawn itself (half a second, in a notebook's opening).</param>
    public void Draw(SKCanvas canvas, SKPicture picture, SKMatrix place, (SKPicture Old, SKPicture Added)? before = null, bool exact = false,
        object? slot = null, bool heavy = false)
    {
        if (before is { } earlier) _before[picture] = earlier;
        SKMatrix total = canvas.TotalMatrix.PreConcat(place);
        var key = Key.Of(total);
        SKRect bounds = key.Matrix.MapRect(picture.CullRect);
        var origin = new SKPointI((int)Math.Floor(bounds.Left), (int)Math.Floor(bounds.Top));
        var size = new SKSizeI((int)Math.Ceiling(bounds.Right) - origin.X, (int)Math.Ceiling(bounds.Bottom) - origin.Y);
        if (size.Width <= 0 || size.Height <= 0 || (long)size.Width * size.Height > MostPixels)
        {
            DrawPicture(canvas, picture, place);
            return;
        }
        if (!_entries.TryGetValue(picture, out Entry? entry)) _entries[picture] = entry = new Entry();
        entry.Used = _frame;
        Collect(entry);
        long now = System.Diagnostics.Stopwatch.GetTimestamp();
        if (!entry.Wanted.Near(key))
        {
            entry.Wanted = key;
            entry.WantedSince = now;
        }
        bool steady = System.Diagnostics.Stopwatch.GetElapsedTime(entry.WantedSince, now) >= Steady;
        if (entry.Painting is null && entry.Image is not null && !entry.ImageKey.Near(key) && !steady) AskAgainSoon();
        if (entry.Painting is null && (entry.Image is null || (!entry.ImageKey.Near(key) && steady)))
        {
            entry.PaintingKey = key;
            entry.PaintingOrigin = origin;
            SKMatrix map = SKMatrix.CreateTranslation(-origin.X, -origin.Y).PreConcat(key.Matrix);
            entry.Painting = Task.Run(() => Paint(picture, map, size));
            entry.Painting.ContinueWith(_ => Dispatcher.UIThread.Post(_redraw), TaskScheduler.Default);
        }
        if (entry.Image is null)
        {
            if (DrawFromBefore(canvas, picture, place, key, 0) || DrawShown(canvas, slot, total)) return;
            if (!heavy && picture.ApproximateOperationCount <= ExactMost) DrawPicture(canvas, picture, place);
            else
            {
                canvas.Save();
                canvas.Concat(place);
                canvas.DrawRect(picture.CullRect, Paper);
                canvas.Restore();
            }
            return;
        }
        _before.Remove(picture);
        if (slot is not null)
        {
            // The pixels that stood in for this picture's have no use now.
            if (_shown.TryGetValue(slot, out SKPicture? last) && !ReferenceEquals(last, picture) && _entries.Remove(last, out Entry? old)) Let(old);
            _shown[slot] = picture;
        }
        if (entry.ImageKey.Near(key))
        {
            canvas.Save();
            canvas.ResetMatrix();
            float x = total.TransX + entry.Origin.X, y = total.TransY + entry.Origin.Y;
            // On whole pixels (as the canvas places pages) the pixels go down one for one; between them, smoothed.
            bool whole = Math.Abs(x - MathF.Round(x)) < 0.01f && Math.Abs(y - MathF.Round(y)) < 0.01f;
            if (whole) canvas.DrawImage(entry.Image, MathF.Round(x), MathF.Round(y));
            else canvas.DrawImage(entry.Image, x, y, new SKSamplingOptions(SKFilterMode.Linear));
            canvas.Restore();
            return;
        }
        if (exact && picture.ApproximateOperationCount <= ExactMost)
        {
            DrawPicture(canvas, picture, place);
            return;
        }
        // Pixels made for another zoom, stretched to fit: page points to those pixels, then on through this frame's matrix.
        if (!entry.ImageKey.Matrix.TryInvert(out SKMatrix back)) return;
        canvas.Save();
        canvas.SetMatrix(total.PreConcat(back).PreConcat(SKMatrix.CreateTranslation(entry.Origin.X, entry.Origin.Y)));
        canvas.DrawImage(entry.Image, 0, 0, exact ? new SKSamplingOptions(SKCubicResampler.Mitchell) : new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.None));
        canvas.Restore();
    }

    /// <summary>
    /// Draws a picture from the pixels of the one it was made from, at this zoom, with what was added on top; through a
    /// few such steps when strokes came faster than their pixels. False when there are no such pixels.
    /// </summary>
    bool DrawFromBefore(SKCanvas canvas, SKPicture picture, SKMatrix place, Key key, int depth)
    {
        if (depth > 8 || !_before.TryGetValue(picture, out var earlier)) return false;
        bool drawn = false;
        if (_entries.TryGetValue(earlier.Old, out Entry? old))
        {
            old.Used = _frame;
            Collect(old);
            if (old.Image is not null && old.ImageKey.Near(key))
            {
                SKMatrix total = canvas.TotalMatrix.PreConcat(place);
                canvas.Save();
                canvas.ResetMatrix();
                canvas.DrawImage(old.Image, MathF.Round(total.TransX + old.Origin.X), MathF.Round(total.TransY + old.Origin.Y));
                canvas.Restore();
                drawn = true;
            }
        }
        if (!drawn && !DrawFromBefore(canvas, earlier.Old, place, key, depth + 1)) return false;
        DrawPicture(canvas, earlier.Added, place, picture.CullRect);
        return true;
    }

    /// <summary>
    /// Draws the pixels last shown for a slot (kept in use meanwhile), stretched to this frame's zoom when they were
    /// made for another. False when the slot has shown none.
    /// </summary>
    bool DrawShown(SKCanvas canvas, object? slot, SKMatrix total)
    {
        if (slot is null || !_shown.TryGetValue(slot, out SKPicture? last) || !_entries.TryGetValue(last, out Entry? entry) || entry.Image is null) return false;
        if (!entry.ImageKey.Matrix.TryInvert(out SKMatrix back)) return false;
        entry.Used = _frame;
        canvas.Save();
        if (entry.ImageKey.Near(Key.Of(total)))
        {
            canvas.ResetMatrix();
            canvas.DrawImage(entry.Image, MathF.Round(total.TransX + entry.Origin.X), MathF.Round(total.TransY + entry.Origin.Y));
        }
        else
        {
            canvas.SetMatrix(total.PreConcat(back).PreConcat(SKMatrix.CreateTranslation(entry.Origin.X, entry.Origin.Y)));
            canvas.DrawImage(entry.Image, 0, 0, new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.None));
        }
        canvas.Restore();
        return true;
    }

    static readonly SKPaint Paper = new() { Color = SKColors.White };

    bool _asking;

    /// <summary>A frame once the zoom has held still, to paint the pages sharp at it (nothing else may ask for one).</summary>
    void AskAgainSoon()
    {
        if (_asking) return;
        _asking = true;
        Task.Delay(Steady + TimeSpan.FromMilliseconds(10)).ContinueWith(_ =>
        {
            _asking = false;
            Dispatcher.UIThread.Post(_redraw);
        }, TaskScheduler.Default);
    }

    /// <summary>A frame ends: pages long out of view, past what is kept for scrolling back, let their pixels go.</summary>
    public void End()
    {
        // Most frames every kept page was drawn and there is nothing to let go: found out without making the lists
        // below, which were made (and thrown away) two hundred times a second while a page scrolled.
        bool unused = false;
        foreach (Entry entry in _entries.Values)
            if (entry.Used != _frame)
            {
                unused = true;
                break;
            }
        if (!unused && _before.Count == 0) return;
        long kept = 0;
        foreach (var (picture, entry) in _entries.Where(pair => pair.Value.Used != _frame).OrderByDescending(pair => pair.Value.Used).ToList())
        {
            kept += entry.Image is { } image ? (long)image.Width * image.Height : 0;
            // One with no pixels yet (its page changed before they came) goes too, and its painting with it.
            if (entry.Image is not null && kept <= KeptOutOfView) continue;
            Let(entry);
            _entries.Remove(picture);
        }
        // Steps back to pictures no longer kept can't be drawn from.
        foreach (SKPicture gone in _before.Where(pair => !_entries.ContainsKey(pair.Key) && !_entries.ContainsKey(pair.Value.Old)).Select(pair => pair.Key).ToList())
            _before.Remove(gone);
        foreach (object gone in _shown.Where(pair => !_entries.ContainsKey(pair.Value)).Select(pair => pair.Key).ToList())
            _shown.Remove(gone);
    }

    /// <summary>
    /// Places a page's matrix on whole pixels of the screen, so its pixels go down one for one, sharp:
    /// <paramref name="originX"/> and <paramref name="originY"/> are where the control is in the window, in DIPs, and <paramref name="scaling"/> the
    /// screen's pixels per DIP. Moves the page by under half a pixel.
    /// </summary>
    public static SKMatrix OnPixels(SKMatrix place, double originX, double originY, double scaling)
    {
        if (scaling <= 0) return place;
        place.TransX = (float)(Math.Round((originX + place.TransX) * scaling) / scaling - originX);
        place.TransY = (float)(Math.Round((originY + place.TransY) * scaling) / scaling - originY);
        return place;
    }

    static void Let(Entry entry)
    {
        entry.Image?.Dispose();
        // A painting still under way is let go when it finishes: it holds only its own pixels.
        if (entry.Painting is { } painting)
            painting.ContinueWith(done => { if (done.Status == TaskStatus.RanToCompletion) done.Result?.Dispose(); }, TaskScheduler.Default);
    }

    /// <summary>Takes pixels painted since the last frame, onto the graphics card when there is one.</summary>
    void Collect(Entry entry)
    {
        if (entry.Painting is not { IsCompleted: true } painting) return;
        entry.Painting = null;
        SKImage? painted = painting.Status == TaskStatus.RanToCompletion ? painting.Result : null;
        if (painted is null) return;
        SKImage image = painted;
        if (_gpu is not null && painted.ToTextureImage(_gpu) is { } texture)
        {
            image = texture;
            painted.Dispose();
        }
        entry.Image?.Dispose();
        (entry.Image, entry.ImageKey, entry.Origin) = (image, entry.PaintingKey, entry.PaintingOrigin);
    }

    static SKImage? Paint(SKPicture picture, SKMatrix map, SKSizeI size)
    {
        var info = new SKImageInfo(size.Width, size.Height, SKColorType.Rgba8888, SKAlphaType.Premul);
        using SKSurface? surface = SKSurface.Create(info);
        if (surface is null) return null;
        surface.Canvas.Clear(SKColors.Transparent);
        surface.Canvas.SetMatrix(map);
        surface.Canvas.DrawPicture(picture);
        surface.Canvas.Flush();
        return surface.Snapshot();
    }

    static void DrawPicture(SKCanvas canvas, SKPicture picture, SKMatrix place, SKRect? cut = null)
    {
        canvas.Save();
        canvas.Concat(place);
        // Cut to the picture's bounds as its pixels are (a page's edge, as in the saved PDF), so nothing past them
        // shows until the pixels come and then goes.
        canvas.ClipRect(cut ?? picture.CullRect);
        canvas.DrawPicture(picture);
        canvas.Restore();
    }
}
