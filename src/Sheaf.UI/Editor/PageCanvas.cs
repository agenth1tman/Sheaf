using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Sheaf.Core.Editing;
using Sheaf.Shared;
using Sheaf.Shared.Drawing;
using Sheaf.Shared.Design;
using Sheaf.Shared.Editing;
using Sheaf.Shared.Ink;
using Sheaf.UI.Theme;
using SkiaSharp;

namespace Sheaf.UI.Editor;

/// <summary>
/// The document as one column of pages, for writing on with a pen, a finger or a mouse. Pages are drawn as pictures
/// made once per change (<see cref="PageDrawing.Record(PageEntry, SKImage?, Func{PageObject, bool}?, IReadOnlyList{DrawnField}?)"/>), so scrolling, zooming and writing only replay them.
/// One finger or the mouse wheel scrolls, two fingers pinch to zoom; a pen always writes, and fingers write too
/// until a pen has been used (then they only scroll, so a resting palm draws nothing).
/// </summary>
public sealed partial class PageCanvas : Control
{
    const double Gap = 16;
    public const double MinimumZoom = 0.25, MaximumZoom = 6;

    EditDocument? _document;
    PageImages? _images;
    readonly List<Rect> _pages = [];
    double _zoom = 1, _offsetX, _offsetY, _contentWidth, _contentHeight;
    bool _fitWidth = true;

    // Each page's picture with what it was made from: the page's version (moved on by every change) and its image.
    readonly Dictionary<PageEntry, Kept> _pictures = new(ReferenceEqualityComparer.Instance);

    /// <summary>
    /// A page's picture and what it was made from: the page's version and image, the objects in it, and (when the page
    /// had only gained objects since the picture before) that picture and one of just the new objects.
    /// </summary>
    readonly record struct Kept(long Version, SKImage? Image, SKPicture Picture, PageObject[] Objects, (SKPicture Old, SKPicture Added)? Before = null, int Depth = 0);

    /// <summary>How many objects make a page heavy: one never drawn itself on the render thread (see PageRaster).</summary>
    const int HeavyObjects = 250;

    /// <summary>Whether a page has so much on it that it is only ever shown from its pixels.</summary>
    public bool IsHeavy(int page) => _document is not null && page >= 0 && page < _document.Pages.Count && _document.Pages[page].Objects.Count > HeavyObjects;

    /// <summary>Whether <paramref name="now"/> starts with the very objects of <paramref name="before"/> (by reference, not by value).</summary>
    static bool SameStart(PageObject[] now, PageObject[] before)
    {
        for (int i = 0; i < before.Length; i++)
            if (!ReferenceEquals(now[i], before[i])) return false;
        return true;
    }

    /// <summary>How many additions a page picture is built from before it is drawn afresh in one piece.</summary>
    const int MostNested = 24;

    /// <summary>
    /// The page's picture made again, with what it was made from. When the page has only gained objects since
    /// <paramref name="earlier"/> (a stroke written, a shape placed), the new picture is the earlier one with the new
    /// objects drawn over it, which costs only them to make (drawing a dense page afresh took about 48 ms after every
    /// stroke); after <see cref="MostNested"/> such steps it is drawn afresh.
    /// </summary>
    Kept Remake(PageEntry entry, long version, SKImage? image, Kept? earlier)
    {
        // Textured drawings not yet kept as pictures are painted on a worker meanwhile (see Unkept).
        BrushPainter.PaintLater = true;
        try { return RemakeNow(entry, version, image, earlier); }
        finally { BrushPainter.PaintLater = false; }
    }

    Kept RemakeNow(PageEntry entry, long version, SKImage? image, Kept? earlier)
    {
        PageObject[] objects = [.. entry.Objects.Where(item => !item.Hidden && !_moving.Contains(item) && item != Editing && !_glidingSet.Contains(item))];
        // Only added to: everything that was there is still there, first, and the same.
        if (earlier is { } old && old.Image == image && objects.Length > old.Objects.Length && old.Objects.Length > 0 && SameStart(objects, old.Objects))
        {
            SKPicture added = PageDrawing.RecordObjects(entry, objects[old.Objects.Length..]);
            if (old.Depth < MostNested)
                return new Kept(version, image, PageDrawing.Over(old.Picture, added), objects, (old.Picture, added), old.Depth + 1);
            return new Kept(version, image, PageDrawing.Record(entry, image, item => !_moving.Contains(item) && item != Editing && !_glidingSet.Contains(item), FieldsDrawn(entry)), objects, (old.Picture, added));
        }
        return new Kept(version, image, PageDrawing.Record(entry, image, item => !_moving.Contains(item) && item != Editing && !_glidingSet.Contains(item), FieldsDrawn(entry)), objects);
    }
    readonly Dictionary<PageEntry, long> _versions = new(ReferenceEqualityComparer.Instance);
    long _nextVersion;

    // The pages in view kept as pixels (drawn on the render thread), and where the canvas is on the screen's pixels, so
    // pages are placed on whole pixels (both read at each frame).
    readonly PageRaster _raster;
    double _scaling = 1, _originX, _originY;

    public PageCanvas()
    {
        _raster = new PageRaster(InvalidateVisual);
        InitContextMenu();
        Focusable = true;
        ClipToBounds = true;
    }

    // Settings -----------------------------------------------------------------------------------------

    /// <summary>What a press on the page does. Leaving the Path Pen ends the path it was placing; leaving Vertex Select lets its points go.</summary>
    public EditTool Tool
    {
        get => _tool;
        set
        {
            if (value == _tool) return;
            if (_tool == EditTool.PenPath && _penPath.IsActive) FinishPenPath(closed: false);
            if (_tool == EditTool.VertexSelect) _anchors.Clear();
            _tool = value;
            ShowToolCursor();
            InvalidateVisual();
        }
    }

    EditTool _tool = EditTool.Draw;

    /// <summary>The styles new objects are made in; the pen's colour, width and kind are in <see cref="Shared.Editing.ToolStyles.Ink"/>.</summary>
    public ToolStyles ToolStyles { get; set; } = new(PageDrawing.TextWidth);

    /// <summary>How wide the eraser is, in points.</summary>
    /// <summary>How wide the precise eraser rubs, in points; the pointer's ring shows it at the page's zoom.</summary>
    public float EraserSize
    {
        get => _eraserSize;
        set
        {
            _eraserSize = value;
            ShowToolCursor();
        }
    }

    float _eraserSize = 16;

    /// <summary>Fingers scroll and zoom rather than write, once a pen has been used.</summary>
    public bool PenOnly { get; set; } = true;

    /// <summary>A pen has written on this device, so <see cref="PenOnly"/> applies.</summary>
    public bool PenSeen { get; set; }

    // Events ---------------------------------------------------------------------------------------------

    /// <summary>
    /// An edit is about to start: the owner keeps an undo step. It gives the one page the edit will change, so the
    /// step need only copy that page (see <see cref="EditHistory.Push(EditDocument, int)"/>); anything the edit changes is on it.
    /// </summary>
    public event EventHandler<int>? BeforeChange;

    /// <summary>An edit that began with <see cref="BeforeChange"/> changed nothing after all: the owner drops the step.</summary>
    public event EventHandler? NothingChanged;

    /// <summary>A page changed; the owner saves and updates what shows it.</summary>
    public event EventHandler<int>? Changed;

    public event EventHandler? SelectionChanged;

    public event EventHandler? ZoomChanged;

    /// <summary>The view moved along the document.</summary>
    public event EventHandler? Scrolled;

    /// <summary>The pages were laid out again: a document opened, pages added, removed or turned.</summary>
    public event EventHandler? Laid;

    public EditDocument? Document => _document;

    /// <summary>
    /// A page's picture as the canvas last made it, or made now (small, from its page image if one is kept): for the
    /// page strip, which draws the same pictures smaller.
    /// </summary>
    public SKPicture? PictureOf(int page)
    {
        if (_document is null || page < 0 || page >= _document.Pages.Count) return null;
        PageEntry entry = _document.Pages[page];
        long version = _versions.GetValueOrDefault(entry);
        if (_pictures.TryGetValue(entry, out var kept) && kept.Version == version) return kept.Picture;
        SKImage? image = _images?.Get(entry, 240);
        if (version == 0 && !_syncNext) return MadeSoon(entry, version, image)?.Picture ?? Paper(entry, image);
        _making.Remove(entry);
        kept = Remake(entry, version, image, null);
        _pictures[entry] = kept;
        return kept.Picture;
    }

    // Page pictures being made on a worker thread: a page seen for the first time (a document opened, a page scrolled
    // into view, the strip showing it) or whose PDF picture has just come. Recording a page of dense ink took 50 to
    // 120 ms on the UI thread, which stalled the notebook-open flight and each scroll onto a new page. Until it is made,
    // the page shows its paper (first time) or its last picture.
    readonly Dictionary<PageEntry, (long Version, SKImage? Image, Task<Kept> Making)> _making = new(ReferenceEqualityComparer.Instance);
    readonly Dictionary<PageEntry, (SKImage? Image, SKPicture Picture)> _paper = new(ReferenceEqualityComparer.Instance);
    // Set when the document is shown again (undo, redo, pages moved): the next frame makes its pictures at once, so
    // nothing already written disappears for a moment.
    bool _syncNext;

    /// <summary>
    /// The page's picture made on a worker thread: the made one when it is ready (and then kept), else null, starting
    /// it if it isn't under way.
    /// </summary>
    Kept? MadeSoon(PageEntry entry, long version, SKImage? image)
    {
        if (_making.TryGetValue(entry, out var making))
        {
            if (making.Version == version && making.Image == image)
            {
                if (!making.Making.IsCompleted) return null;
                _making.Remove(entry);
                if (making.Making.Status == TaskStatus.RanToCompletion)
                {
                    Kept made = making.Making.Result;
                    _pictures[entry] = made;
                    _paper.Remove(entry);
                    return made;
                }
            }
            else _making.Remove(entry);
        }
        // What to draw is chosen here, on the UI thread; only the drawing goes to the worker.
        PageObject[] objects = [.. entry.Objects.Where(item => !item.Hidden && !_moving.Contains(item) && item != Editing && !_glidingSet.Contains(item))];
        IReadOnlyList<DrawnField>? fields = FieldsDrawn(entry);
        Task<Kept> task = Task.Run(() => new Kept(version, image, PageDrawing.Record(entry, image, objects, fields), objects));
        task.ContinueWith(_ => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            InvalidateVisual();
            PicturesMade?.Invoke(this, EventArgs.Empty);
        }), TaskScheduler.Default);
        _making[entry] = (version, image, task);
        return null;
    }

    // Pages whose picture painted a textured drawing as it is, its kept picture not yet made: recorded again on a
    // worker once it is (BrushPainter.KeptMade), so the page draws from the kept picture from then on.
    readonly HashSet<PageEntry> _unkept = new(ReferenceEqualityComparer.Instance);

    void OnKeptMade(PageObject item) => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
    {
        foreach (var (entry, kept) in _pictures)
            if (Array.Exists(kept.Objects, other => ReferenceEquals(other, item)))
            {
                _unkept.Add(entry);
                InvalidateVisual();
            }
    });

    /// <summary>The page's paper (and PDF picture) alone, while its own picture is made: kept, so its pixels are too.</summary>
    SKPicture Paper(PageEntry entry, SKImage? image)
    {
        if (_paper.TryGetValue(entry, out var paper) && paper.Image == image) return paper.Picture;
        SKPicture picture = PageDrawing.Record(entry, image, (IReadOnlyList<PageObject>)[]);
        _paper[entry] = (image, picture);
        return picture;
    }

    /// <summary>A page picture made on a worker thread has come.</summary>
    public event EventHandler? PicturesMade;

    /// <summary>Whether every page in view shows its own picture (not its paper while the picture is made).</summary>
    public bool PagesInViewReady
    {
        get
        {
            if (_document is null) return true;
            for (int i = 0; i < _pages.Count && i < _document.Pages.Count; i++)
            {
                Rect shown = Shown(i);
                if (shown.Bottom < 0 || shown.Top > Bounds.Height) continue;
                PageEntry entry = _document.Pages[i];
                if (!_pictures.TryGetValue(entry, out var kept) || kept.Version != _versions.GetValueOrDefault(entry)) return false;
            }
            return true;
        }
    }

    /// <summary>A pen wrote for the first time.</summary>
    public event EventHandler? PenUsed;

    // The document ---------------------------------------------------------------------------------------

    public void Load(EditDocument document, PageImages images)
    {
        EndObjectGlide();
        if (_images is not null) _images.Ready -= OnImageReady;
        _document = document;
        _images = images;
        _images.Ready += OnImageReady;
        _pictures.Clear();
        _unkept.Clear();
        _raster.Clear();
        _selection.Clear();
        _anchors.Clear();
        _penPath.Cancel();
        _penPreview = null;
        _fitWidth = true;
        // Another document: the ruler and its kin are put away.
        _desk.Show(InstrumentKind.None);
        _deskDrawn = InstrumentKind.None;
        Lay();
        InvalidateVisual();
    }

    /// <summary>Shows another version of the document (undo, redo), keeping the place in it.</summary>
    public void Reload(EditDocument document)
    {
        EndObjectGlide();
        _document = document;
        // Pages the versions share (all but the ones the step copied) keep their pictures, which follow each page's own
        // version: making every page in view again took 20 ms or more on a dense notebook at every undo.
        var shown = new HashSet<PageEntry>(document.Pages, ReferenceEqualityComparer.Instance);
        foreach (PageEntry gone in _pictures.Keys.Where(entry => !shown.Contains(entry)).ToList()) _pictures.Remove(gone);
        _syncNext = true;
        _selection.Clear();
        _anchors.Clear();
        SelectionChanged?.Invoke(this, EventArgs.Empty);
        Lay();
        InvalidateVisual();
    }

    /// <summary>A page changed from outside the canvas (its paper, an object from a panel): it draws again.</summary>
    public void PageChanged(int page)
    {
        if (_document is null || page < 0 || page >= _document.Pages.Count) return;
        _versions[_document.Pages[page]] = ++_nextVersion;
        InvalidateVisual();
    }

    /// <summary>
    /// The pages were added, removed, moved or turned: they are laid out again. Only a change to pages themselves
    /// (<paramref name="pagesChanged"/>: turned) makes their pictures again; added, moved or removed pages keep theirs,
    /// as making every page in view again at once stalled a dense notebook.
    /// </summary>
    public void PagesChanged(bool pagesChanged = true)
    {
        if (pagesChanged) _pictures.Clear();
        _syncNext = true;
        Lay();
        InvalidateVisual();
    }

    void OnImageReady(object? sender, EventArgs e) => InvalidateVisual();

    public int PageCount => _document?.Pages.Count ?? 0;

    /// <summary>A stroke, an erasing, a move or a resize is under way: work that would change the page waits for it.</summary>
    public bool IsInteracting => _gesture is not (Gesture.None or Gesture.Panning) || Editing is not null;

    /// <summary>The page most of the view shows.</summary>
    public int CurrentPage
    {
        get
        {
            double middle = _offsetY + Bounds.Height / 3;
            for (int i = 0; i < _pages.Count; i++)
                if (_pages[i].Bottom + Gap / 2 >= middle) return i;
            return Math.Max(0, _pages.Count - 1);
        }
    }

    public void GoToPage(int page)
    {
        if (page < 0 || page >= _pages.Count) return;
        _offsetY = _pages[page].Top - Gutter;
        Clamp();
        InvalidateVisual();
        // What shows the page in view (the page pill, the strip) follows; a notebook opening at its last page said page 1.
        Scrolled?.Invoke(this, EventArgs.Empty);
    }

    SpringMotion? _turn;

    /// <summary>
    /// Goes to a page the way a turn does: the pages glide there on a spring and settle, rather than jump. A touch,
    /// the wheel or a flick catches it where it is. With reduced motion it jumps.
    /// </summary>
    public void TurnToPage(int page)
    {
        if (page < 0 || page >= _pages.Count) return;
        if (Motion.Reduced)
        {
            GoToPage(page);
            return;
        }
        StopGlide();
        double was = _offsetY;
        _offsetY = _pages[page].Top - Gutter;
        Clamp();
        double target = _offsetY;
        _offsetY = was;
        _turn = new SpringMotion(this, MotionTokens.Glide, y => ScrollTo(_offsetX, y), was);
        _turn.Target = target;
    }

    // Layout and zoom ------------------------------------------------------------------------------------

    /// <summary>Room around the pages: less on a phone, where every point of width counts.</summary>
    double Gutter => Bounds.Width < 600 ? 8 : 24;

    public double Zoom => _zoom;

    Thickness _insets;

    /// <summary>
    /// The room the cards floating over the canvas take at its edges (the page strip, the Style panel, the dock): the
    /// pages fit and centre between them, and the last page scrolls up clear of the dock.
    /// </summary>
    public Thickness Insets
    {
        get => _insets;
        set
        {
            if (_insets == value) return;
            bool top = value.Top != _insets.Top;
            _insets = value;
            // The same place in the document stays at the top while the pages re-fit (a panel sliding in or out
            // changes the zoom of a page fitted to the width), as when the window changes size; a new top inset
            // (the top bar laid out) starts the pages below it instead.
            double along = _contentHeight > 0 && !top ? _offsetY / _contentHeight : -1;
            Lay();
            if (along >= 0)
            {
                _offsetY = along * _contentHeight;
                Clamp();
            }
            InvalidateVisual();
        }
    }

    void Lay()
    {
        _pages.Clear();
        if (_document is null || _document.Pages.Count == 0)
        {
            _contentWidth = _contentHeight = 0;
            _nextSheet = null;
            return;
        }
        double widest = _document.Pages.Max(page => PageOperations.DisplaySize(page).Width);
        // The pages fit and centre in the room between the floating cards (Insets), and can still scroll under them.
        double between = Math.Max(1, Bounds.Width - _insets.Left - _insets.Right);
        if (_fitWidth && Bounds.Width > 0) _zoom = Math.Clamp((between - 2 * Gutter) / widest, MinimumZoom, MaximumZoom);
        double band = widest * _zoom + 2 * Gutter;
        _contentWidth = band + _insets.Left + _insets.Right;
        double room = Math.Max(band, between), y = Gutter + _insets.Top;
        foreach (PageEntry entry in _document.Pages)
        {
            Gdi.SizeF size = PageOperations.DisplaySize(entry);
            double width = size.Width * _zoom, height = size.Height * _zoom;
            _pages.Add(new Rect(_insets.Left + (room - width) / 2, y, width, height));
            y += height + Gap;
        }
        y = LayNextSheet(y);
        _contentHeight = y - Gap + Gutter + _insets.Bottom;
        Clamp();
        Laid?.Invoke(this, EventArgs.Empty);
    }

    void Clamp()
    {
        _offsetX = Math.Clamp(_offsetX, 0, Math.Max(0, _contentWidth - Bounds.Width));
        _offsetY = Math.Clamp(_offsetY, 0, Math.Max(0, _contentHeight - Bounds.Height));
        ViewChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Where the view is in the document, or how big the document is, may have changed: for scroll bars.</summary>
    public event EventHandler? ViewChanged;

    public double ContentWidth => _contentWidth;

    public double ContentHeight => _contentHeight;

    public double OffsetX => _offsetX;

    public double OffsetY => _offsetY;

    /// <summary>Moves the view to a place in the document, as a scroll bar does.</summary>
    public void ScrollTo(double x, double y)
    {
        _offsetX = x;
        _offsetY = y;
        Clamp();
        InvalidateVisual();
        Scrolled?.Invoke(this, EventArgs.Empty);
    }

    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        // Keep the same spot of the page at the top as the width changes (turning a tablet).
        double along = _contentHeight > 0 ? _offsetY / _contentHeight : 0;
        Lay();
        _offsetY = along * _contentHeight;
        Clamp();
        InvalidateVisual();
    }

    /// <summary>Zooms to <paramref name="zoom"/> (points to device-independent pixels) keeping <paramref name="about"/> where it is.</summary>
    public void ZoomTo(double zoom, Point? about = null)
    {
        zoom = Math.Clamp(zoom, MinimumZoom, MaximumZoom);
        Point anchor = about ?? new Point(Bounds.Width / 2, Bounds.Height / 2);
        double fx = (anchor.X + _offsetX) / Math.Max(1, _contentWidth), fy = (anchor.Y + _offsetY) / Math.Max(1, _contentHeight);
        _fitWidth = false;
        _zoom = zoom;
        Lay();
        _offsetX = fx * _contentWidth - anchor.X;
        _offsetY = fy * _contentHeight - anchor.Y;
        Clamp();
        InvalidateVisual();
        // The eraser's ring is as wide as it rubs at the new zoom.
        ShowToolCursor();
        ZoomChanged?.Invoke(this, EventArgs.Empty);
    }

    public void FitWidth()
    {
        _fitWidth = true;
        Lay();
        InvalidateVisual();
        // The eraser's ring is as wide as it rubs at the new zoom.
        ShowToolCursor();
        ZoomChanged?.Invoke(this, EventArgs.Empty);
    }

    public void ScrollBy(double dx, double dy)
    {
        _offsetX += dx;
        _offsetY += dy;
        Clamp();
        InvalidateVisual();
        Scrolled?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Where a page shows, in the canvas's own coordinates.</summary>
    Rect Shown(int page) => _pages[page].Translate(new Vector(-_offsetX, -_offsetY));

    SKMatrix PageToCanvas(int page)
    {
        Rect r = Shown(page);
        return PageRaster.OnPixels(PageDrawing.Transform(_document!.Pages[page], new SKRect((float)r.Left, (float)r.Top, (float)r.Right, (float)r.Bottom)),
            _originX, _originY, _scaling);
    }

    /// <summary>The page under a point of the canvas (or the nearest above or below it), and the point on it in page points.</summary>
    bool ToPage(Point point, out int page, out Gdi.PointF at)
    {
        page = -1;
        at = default;
        if (_document is null || _pages.Count == 0) return false;
        double y = point.Y + _offsetY;
        page = _pages.FindIndex(rect => y <= rect.Bottom + Gap / 2);
        if (page < 0) page = _pages.Count - 1;
        at = ToPagePoint(page, point);
        return true;
    }

    Gdi.PointF ToPagePoint(int page, Point point)
    {
        if (!PageToCanvas(page).TryInvert(out SKMatrix back)) return default;
        SKPoint p = back.MapPoint((float)point.X, (float)point.Y);
        return new Gdi.PointF(p.X, p.Y);
    }

    // Drawing --------------------------------------------------------------------------------------------

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        long started = InkTiming.Now;
        SKColor background = Application.Current?.Resources.TryGetResource("CanvasColor", null, out object? value) == true && value is Color c
            ? new SKColor(c.R, c.G, c.B, c.A) : new SKColor(11, 11, 13);
        var placed = new List<PlacedPicture>();
        TopLevel? top = TopLevel.GetTopLevel(this);
        double scaling = top?.RenderScaling ?? 1;
        Point origin = top is null ? default : this.TranslatePoint(default, top) ?? default;
        (_scaling, _originX, _originY) = (scaling, origin.X, origin.Y);
        if (_document is not null)
            for (int i = 0; i < _pages.Count; i++)
            {
                Rect shown = Shown(i);
                if (shown.Bottom < -Gap || shown.Top > Bounds.Height + Gap) continue;
                PageEntry entry = _document.Pages[i];
                SKImage? image = _images?.Get(entry, (int)Math.Round(shown.Width * scaling));
                long version = _versions.GetValueOrDefault(entry);
                bool known = _pictures.TryGetValue(entry, out var kept);
                if (!known || kept.Version != version || kept.Image != image)
                {
                    // Seen for the first time, or only its PDF picture changed: made on a worker and shown when ready
                    // (the paper, or the last picture, until then). A page changed by an edit, or shown again after an
                    // undo, is made at once, so the change shows at once.
                    bool later = !_syncNext && (known ? kept.Version == version : version == 0);
                    if (!later)
                    {
                        _making.Remove(entry);
                        kept = Remake(entry, version, image, known ? kept : null);
                        _pictures[entry] = kept;
                    }
                    else if (MadeSoon(entry, version, image) is { } made) kept = made;
                    else if (!known) kept = new Kept(version, image, Paper(entry, image), []);
                }
                else if (_unkept.Count > 0 && _unkept.Contains(entry) && MadeSoon(entry, version, image) is { } made)
                {
                    kept = made;
                    _unkept.Remove(entry);
                }
                placed.Add(new PlacedPicture(kept.Picture, PageToCanvas(i), new SKRect((float)shown.Left, (float)shown.Top, (float)shown.Right, (float)shown.Bottom), kept.Before, entry, entry.Objects.Count > HeavyObjects));
            }
        PlacedPicture? live = null;
        // A stroke being written is drawn apart, over the pages (see ShowInk).
        bool apart = InkApart && Ink!.IsShowing;
        // What is being drawn, the path the Path Pen is placing, or what is being moved, drawn over the pages.
        PageObject? drawn = _live ?? _penPreview;
        // Objects gliding to new places (handwriting tidied), drawn over the page that leaves them out meanwhile.
        if (drawn is null && _moving.Count == 0 && _glidePicture is not null && _glidePage >= 0 && _glidePage < _pages.Count)
            live = new PlacedPicture(_glidePicture, PageToCanvas(_glidePage), SKRect.Empty);
        bool liveAsPixels = false;
        if (drawn is not null || _moving.Count > 0)
        {
            int page = _live is not null ? _livePage : _penPreview is not null ? _penPath.Page : _selectionPage;
            if (page >= 0 && page < _pages.Count)
            {
                PageEntry entry = _document!.Pages[page];
                // A move, or a resize of drawings, slides or stretches one picture of what moves, made when it began,
                // and drawn from its pixels (see PageRaster), so a big lasso keeps up; the resize itself happens on lift.
                if (drawn is null && MovesAsPicture)
                {
                    _movingPicture ??= PageDrawing.RecordLive(_moving, MovingReach());
                    live = new PlacedPicture(_movingPicture, PageToCanvas(page).PreConcat(_movedSince), SKRect.Empty);
                    liveAsPixels = true;
                }
                else
                {
                    IEnumerable<PageObject> items = drawn is not null ? [drawn] : _moving;
                    // A stroke being written: a chunked pen goes through its layer (see Wet), any other is drawn
                    // afresh; a shape, or anything changing shape as it moves, draws whole.
                    bool writing = _gesture == Gesture.Writing && !_snapped;
                    SKPicture? picture = writing && (apart || _wet is { Chunked: true }) ? null
                        : (writing ? WetPicture(entry) : null) ?? PageDrawing.RecordLive(items, new SKRect(-entry.Width, -entry.Height, entry.Width * 2, entry.Height * 2));
                    if (picture is not null) live = new PlacedPicture(picture, PageToCanvas(page), SKRect.Empty);
                }
            }
        }
        live ??= MarkingPicture();
        (int, long)? inkInput = null;
        if (_gesture == Gesture.Writing && !apart && InkTiming.Enabled)
        {
            inkInput = (_strokeNumber, _inputArrived);
            _inputArrived = 0;
            TraceInk();
            InkTiming.UiWork(InkTiming.Since(started) + _inputWork);
            _inputWork = 0;
        }
        if (_gesture != Gesture.Writing)
        {
            InkTiming.PageUi(InkTiming.Since(started) + _moveWork);
            _moveWork = 0;
        }
        context.Custom(new PagesDrawing(new Rect(Bounds.Size), background, placed, live, apart ? null : Wet(), inkInput, _raster, timed: true, liveAsPixels));
        DrawNextSheet(context);
        DrawFound(context);
        DrawFieldTints(context);
        if (Tool == EditTool.VertexSelect) DrawPoints(context);
        else DrawSelection(context);
        DrawPenPath(context);
        DrawLoop(context);
        DrawInstrument(context);
        _syncNext = false;
        Drawn?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>The canvas drew a frame (the pages, or a page's picture arriving): frosted glass over it may renew.</summary>
    public event EventHandler? Drawn;

    /// <summary>Whether a pen is writing: frosted glass waits, so nothing else is drawn while ink is written.</summary>
    public bool IsWriting => _gesture == Gesture.Writing;

    /// <summary>
    /// What frosted glass sees of the canvas: its background and the pictures of the pages in view (those already kept
    /// for drawing them, so nothing is painted afresh), each with where it goes on the canvas, including pages up to
    /// <paramref name="reach"/> DIPs outside the view. The pictures never change once made, so the glass can be painted
    /// from them on another thread.
    /// </summary>
    public (SKColor Background, List<(SKPicture Picture, SKMatrix Place)> Pages, int First, int Last) FrostScene(double reach)
    {
        SKColor background = Application.Current?.Resources.TryGetResource("CanvasColor", null, out object? value) == true && value is Color c
            ? new SKColor(c.R, c.G, c.B, c.A) : new SKColor(11, 11, 13);
        var pages = new List<(SKPicture, SKMatrix)>();
        int first = -1, last = -1;
        if (_document is not null)
            for (int i = 0; i < _pages.Count && i < _document.Pages.Count; i++)
            {
                Rect shown = Shown(i);
                if (shown.Bottom < -reach || shown.Top > Bounds.Height + reach) continue;
                // A page whose picture is still being made shows its paper behind the glass too: left out, the glass
                // showed the dark desk there, black boxes under the dock while scrolling onto new pages.
                PageEntry entry = _document.Pages[i];
                SKPicture picture = _pictures.TryGetValue(entry, out var kept) ? kept.Picture
                    : _paper.TryGetValue(entry, out var paper) ? paper.Picture : Paper(entry, null);
                pages.Add((picture, PageToCanvas(i)));
                if (first < 0) first = i;
                last = i;
            }
        return (background, pages, first, last);
    }

    /// <summary>The pages in view now (first and last), or -1 for none.</summary>
    public (int First, int Last) PagesInView()
    {
        int first = -1, last = -1;
        if (_document is not null)
            for (int i = 0; i < _pages.Count && i < _document.Pages.Count; i++)
            {
                Rect shown = Shown(i);
                if (shown.Bottom < 0 || shown.Top > Bounds.Height) continue;
                if (first < 0) first = i;
                last = i;
            }
        return (first, last);
    }

    /// <summary>Where a page is drawn on the canvas now (page points to canvas DIPs); null for no such page.</summary>
    public SKMatrix? PagePlace(int page) => _document is not null && page >= 0 && page < _pages.Count && page < _document.Pages.Count ? PageToCanvas(page) : null;

    // The selection, its handles and the lasso's loop in the theme's accent (brass), as the Atelier mock-ups draw them;
    // made again when the theme changes.
    static Gdi.Color _accentFor;
    static IBrush _accent = Brushes.Gray, _selectionFill = Brushes.Transparent;
    static IPen _selectionPen = new Pen(Brushes.Gray), _loopPen = new Pen(Brushes.Gray);

    static void FollowAccent()
    {
        Gdi.Color accent = Shared.Design.Theme.Current.Accent;
        if (accent == _accentFor) return;
        _accentFor = accent;
        var colour = Color.FromRgb(accent.R, accent.G, accent.B);
        _accent = new SolidColorBrush(colour);
        _selectionFill = new SolidColorBrush(Color.FromArgb(22, colour.R, colour.G, colour.B));
        _selectionPen = new Pen(_accent, 1.5);
        _loopPen = new Pen(_accent, 1.2, new DashStyle([4, 3], 0));
    }

    static IBrush Accent { get { FollowAccent(); return _accent; } }
    static IBrush SelectionFill { get { FollowAccent(); return _selectionFill; } }
    static IPen SelectionPen { get { FollowAccent(); return _selectionPen; } }
    static IPen LoopPen { get { FollowAccent(); return _loopPen; } }

    // Handles cast a small soft shadow, so they read over ink and paper alike.
    static readonly BoxShadows HandleShadow = new(new BoxShadow { OffsetY = 1, Blur = 3, Color = Color.FromArgb(70, 0, 0, 0) });

    void DrawSelection(DrawingContext context)
    {
        if (SelectionBox() is not { } rect || _gliding.Count > 0) return;
        // While the turn handle is held the frame turns with what it holds instead.
        if (_gesture == Gesture.Turning && _changeStarted)
        {
            DrawTurning(context);
            return;
        }
        context.DrawRectangle(SelectionFill, SelectionPen, rect, 4, 4);
        // Corner and side handles to resize with, and the turn handle; bigger for fingers. A line or curve has handles
        // on its points instead. Locked things and notes have none.
        if (HandleFree) return;
        if (LineHandles() is { } points)
        {
            DrawLineHandles(context, points);
            return;
        }
        DrawTurnHandle(context);
        DrawSideHandles(context, rect);
        foreach (Point corner in Corners(rect))
        {
            var handle = new Rect(corner.X - HandleRadius, corner.Y - HandleRadius, HandleRadius * 2, HandleRadius * 2);
            context.DrawRectangle(Brushes.White, SelectionPen, new RoundedRect(handle, HandleRadius), HandleShadow);
        }
    }

    // Finding ----------------------------------------------------------------------------------------------

    List<FoundPlace> _found = [];
    int _foundCurrent = -1;
    static readonly IBrush FoundFill = new SolidColorBrush(Color.FromArgb(90, 0xFA, 0xCC, 0x15));
    static readonly IBrush CurrentFill = new SolidColorBrush(Color.FromArgb(120, 0xF9, 0x73, 0x16));
    static readonly IPen CurrentPen = new Pen(new SolidColorBrush(Color.FromRgb(0xEA, 0x58, 0x0C)), 1.5);

    /// <summary>Marks the places found, <paramref name="current"/> most; <paramref name="reveal"/> brings it into view.</summary>
    public void ShowFound(List<FoundPlace> found, int current, bool reveal)
    {
        _found = found;
        _foundCurrent = current;
        if (reveal && current >= 0 && current < found.Count && found[current].Page < _pages.Count)
        {
            Rect box = Mapped(found[current]);
            if (box.Top < Bounds.Height * 0.15 || box.Bottom > Bounds.Height * 0.85) ScrollBy(0, box.Center.Y - Bounds.Height / 2);
        }
        InvalidateVisual();
    }

    Rect Mapped(FoundPlace place)
    {
        SKRect mapped = PageToCanvas(place.Page).MapRect(new SKRect(place.Box.Left, place.Box.Top, place.Box.Right, place.Box.Bottom));
        return new Rect(mapped.Left - 1, mapped.Top - 1, mapped.Width + 2, mapped.Height + 2);
    }

    void DrawFound(DrawingContext context)
    {
        for (int i = 0; i < _found.Count; i++)
        {
            if (_found[i].Page >= _pages.Count) continue;
            Rect box = Mapped(_found[i]);
            if (box.Bottom < 0 || box.Top > Bounds.Height) continue;
            context.DrawRectangle(i == _foundCurrent ? CurrentFill : FoundFill, i == _foundCurrent ? CurrentPen : null, box, 2, 2);
        }
    }

    static readonly IBrush HandleFill = Brushes.White;

    double HandleRadius => Bounds.Width < 600 ? 9 : 6;

    /// <summary>The box round what is chosen, in the canvas's coordinates, a little outside it.</summary>
    Rect? SelectionBox()
    {
        if (_selection.Count == 0 || _selectionPage < 0 || _selectionPage >= _pages.Count) return null;
        SKMatrix place = PageToCanvas(_selectionPage);
        Gdi.RectangleF box = _selection.Select(ShapeGeometry.VisibleBounds).Aggregate(Gdi.RectangleF.Union);
        // Drawings being resized change on lift: meanwhile the box follows their picture as it stretches.
        if (_gesture == Gesture.Resizing && _resizeByPicture) place = place.PreConcat(_movedSince);
        SKRect mapped = place.MapRect(new SKRect(box.Left, box.Top, box.Right, box.Bottom));
        return new Rect(mapped.Left - 4, mapped.Top - 4, mapped.Width + 8, mapped.Height + 8);
    }

    /// <summary>The box round what is chosen, with its handles at the corners, in the canvas's coordinates (for the inspector).</summary>
    public Rect? ChosenBox() => SelectionBox();

    static Point[] Corners(Rect r) => [r.TopLeft, r.TopRight, r.BottomRight, r.BottomLeft];

    /// <summary>The object being typed into, left off the page picture while its text box shows over it.</summary>
    public PageObject? Editing { get; private set; }

    int _editingPage = -1;
    long _textEndedAt = long.MinValue / 2;

    /// <summary>A text box is to be typed into: the owner shows a text field over it (see <see cref="ScreenBox"/>).</summary>
    public event EventHandler<PageObject>? EditTextRequested;

    /// <summary>Where an object shows on the canvas, and how many canvas units one page point is.</summary>
    public (Rect Box, double Scale) ScreenBox(PageObject item)
    {
        if (_editingPage < 0 || _editingPage >= _pages.Count) return (default, _zoom);
        SKRect mapped = PageToCanvas(_editingPage).MapRect(new SKRect(item.Bounds.Left, item.Bounds.Top, item.Bounds.Right, item.Bounds.Bottom));
        return (new Rect(mapped.Left, mapped.Top, mapped.Width, mapped.Height), _zoom);
    }

    /// <summary>Starts typing into a text box on a page (one just placed, or one tapped).</summary>
    public void EditText(int page, PageObject item)
    {
        ClearSelection();
        Editing = item;
        _editingPage = page;
        PageChanged(page);
        EditTextRequested?.Invoke(this, item);
    }

    /// <summary>Starts typing into the one text box chosen (to put a symbol or an equation in it), as one undo step.</summary>
    public bool TypeIntoChosen()
    {
        if (_document is null || _selection is not [{ Kind: MarkKind.Text, Locked: false, Hidden: false } item] || _selectionPage < 0) return false;
        int page = _selectionPage;
        BeforeChange?.Invoke(this, page);
        EditText(page, item);
        return true;
    }

    /// <summary>The typing is finished: an empty new box goes again; the page draws the text.</summary>
    public void FinishEditingText(bool removeIfEmpty)
    {
        if (Editing is not { } item || _document is null) return;
        int page = _editingPage;
        Editing = null;
        _textEndedAt = Environment.TickCount64;
        _editingPage = -1;
        if (removeIfEmpty && string.IsNullOrWhiteSpace(item.Text) && page >= 0 && page < _document.Pages.Count)
        {
            // A box left empty was never really made: it goes, and so does its undo step.
            _document.Pages[page].Objects.Remove(item);
            PageChanged(page);
            NothingChanged?.Invoke(this, EventArgs.Empty);
            return;
        }
        Done(page);
    }

    /// <summary>A text box's text changed while typing: it keeps the height its text needs.</summary>
    public void TextChanged(PageObject item)
    {
        item.Height = Math.Max(item.FontSize * 1.6f, PageDrawing.TextHeight(item));
        InvalidateVisual();
    }

    // Input ------------------------------------------------------------------------------------------------

    enum Gesture
    {
        None, Writing, Erasing, Moving, Resizing, Creating, Choosing, Panning, PlacingText,
        // The vector tools: pulling the Path Pen's handles, Vertex Select's points, handles and box, a line's own handles.
        PenHandle, Points, PointHandle, PickingPoints, LineHandle,
        // Arranging: the turn handle held; the Zoom tool pressed or dragged.
        Turning, Zooming,
        // A stroke following the ruler, protractor or compass.
        Guided,
        // Comment and Fill & Sign: marking words, putting something down with a tap, a field tapped.
        Marking, Placing, FieldTap,
    }

    // Which pointer does what: the one that owns the tool, the fingers that pan and pinch, a resting hand.
    readonly PointerRouter _router = new();
    Gesture _gesture;
    (int Page, Gdi.PointF At, bool OnlyExisting) _textAt;
    Point _panFrom;
    int _pressClicks;
    KeyModifiers _keys;
    double _lastInputTime;

    /// <summary>
    /// When input reached the canvas, in ms on a fine clock. An event's own timestamp is the system tick (15.6 ms steps
    /// on Windows), so a 200 Hz pen's reports came three to a tick and then a jump: the smoothing and the width from
    /// speed then swung with every tick, which showed as jitter at the pen.
    /// </summary>
    internal static double InputTime => System.Diagnostics.Stopwatch.GetTimestamp() * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
    // For InkTiming: when the oldest pen report not yet drawn arrived, and the input work since the last frame.
    long _inputArrived;
    double _inputWork;

    PageObject? _live;
    int _livePage = -1;
    Gdi.PointF _last;
    bool _erased, _changeStarted;
    readonly Dictionary<PageObject, List<Gdi.PointF>> _rubbing = [];

    readonly List<PageObject> _selection = [];
    readonly List<PageObject> _moving = [];
    int _selectionPage = -1;
    Gdi.PointF _moveFrom;

    public IReadOnlyList<PageObject> Selection => _selection;

    public int SelectionPage => _selectionPage;

    /// <summary>Two fingers tapped together: undo.</summary>
    public event EventHandler? UndoRequested;

    /// <summary>Three fingers tapped together: redo.</summary>
    public event EventHandler? RedoRequested;

    static PointerSample Sample(IPointer pointer, PointerPoint point, double time) => new(pointer.Id,
        pointer.Type switch { PointerType.Pen => PointerKind.Pen, PointerType.Touch => PointerKind.Touch, _ => PointerKind.Mouse },
        point.Position.X, point.Position.Y, point.Properties.Pressure, time, point.Properties.IsEraser);

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        Focus();
        StopGlide();
        StopWheel();
        EndObjectGlide();
        PointerPoint point = e.GetCurrentPoint(this);
        // The ruler, protractor or compass takes a press on itself before the page does.
        if (DeskPressed(e, point)) return;
        if (e.Pointer.Type == PointerType.Mouse && (point.Properties.IsMiddleButtonPressed || Tool is EditTool.Hand))
        {
            _gesture = Gesture.Panning;
            _panFrom = point.Position;
            e.Pointer.Capture(this);
            return;
        }
        if (e.Pointer.Type == PointerType.Mouse && !point.Properties.IsLeftButtonPressed) return;
        _router.FingersDraw = !(PenOnly && PenSeen);
        _router.AllNavigate = Tool is EditTool.Hand;
        _pressClicks = e.ClickCount;
        _keys = e.KeyModifiers;
        e.Pointer.Capture(this);
        Route(_router.Down(Sample(e.Pointer, point, InputTime)));
        WatchLongPress(e, point.Position);
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        long began = InkTiming.Now;
        Moved(e);
        if (_gesture != Gesture.Writing) _moveWork += InkTiming.Since(began);
    }

    // Time spent on pointer moves since the last frame, outside writing (moving, resizing, erasing), for InkTiming.
    double _moveWork;

    void Moved(PointerEventArgs e)
    {
        PointerPoint point = e.GetCurrentPoint(this);
        if (DeskMoved(e, point.Position)) return;
        FollowLongPress(e, point.Position);
        _keys = e.KeyModifiers;
        if (e.Pointer.Type == PointerType.Mouse && _gesture == Gesture.None && !point.Properties.IsLeftButtonPressed)
        {
            HoverHandles(point.Position);
            HoverField(point.Position);
        }
        if (_gesture == Gesture.Panning && e.Pointer.Type == PointerType.Mouse)
        {
            ScrollBy(_panFrom.X - point.Position.X, _panFrom.Y - point.Position.Y);
            _panFrom = point.Position;
            return;
        }
        if (_router.ToolPointer == e.Pointer.Id && _gesture == Gesture.Writing && !_snapped)
        {
            // Every point the device reported since the last move, so fast writing stays smooth; they come without
            // times of their own, so they are spread over the time since the last move.
            long arrived = InkTiming.Now;
            if (_inputArrived == 0) _inputArrived = arrived;
            IReadOnlyList<PointerPoint> steps = e.GetIntermediatePoints(this);
            double to = InputTime, from = Math.Min(_lastInputTime, to);
            for (int i = 0; i < steps.Count; i++)
                Route(_router.Move(Sample(e.Pointer, steps[i], from + (to - from) * (i + 1) / steps.Count)));
            _lastInputTime = to;
            _inputWork += InkTiming.Since(arrived);
            return;
        }
        if (_router.ToolPointer is null && _router.NavigatingFingers == 0 && Tool == EditTool.PenPath && _penPath.IsActive)
        {
            // The next piece follows the pointer, dashed, until the next press puts it down.
            _penPointer = point.Position;
            InvalidateVisual();
            return;
        }
        Route(_router.Move(Sample(e.Pointer, point, InputTime)));
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        StopLongPress();
        if (RightClicked(e)) return;
        if (MenuFingerLifted(e))
        {
            e.Pointer.Capture(null);
            return;
        }
        if (DeskReleased(e.Pointer, e.GetPosition(this)))
        {
            e.Pointer.Capture(null);
            return;
        }
        if (_gesture == Gesture.Panning && e.Pointer.Type == PointerType.Mouse)
        {
            _gesture = Gesture.None;
            e.Pointer.Capture(null);
            return;
        }
        Route(_router.Up(Sample(e.Pointer, e.GetCurrentPoint(this), InputTime)));
        e.Pointer.Capture(null);
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        if (_held?.Pointer == e.Pointer.Id) StopLongPress();
        if (DeskReleased(e.Pointer, default, cancelled: true)) return;
        if (_gesture == Gesture.Panning && e.Pointer.Type == PointerType.Mouse)
        {
            _gesture = Gesture.None;
            return;
        }
        var sample = new PointerSample(e.Pointer.Id, PointerKind.Touch, 0, 0, 0, InputTime);
        // The tool's pointer taken away (a window opening over it) keeps what it did; anything else simply stops.
        Route(_router.ToolPointer == e.Pointer.Id ? _router.Up(sample) : _router.Cancel(sample));
    }

    /// <summary>Acts on what the router decided.</summary>
    void Route(IReadOnlyList<RouteEvent> events)
    {
        foreach (RouteEvent ev in events)
            switch (ev.Kind)
            {
                case RouteKind.ToolDown: ToolPressed(ev.Sample); break;
                case RouteKind.ToolMove: ToolMoved(ev.Sample); break;
                case RouteKind.ToolUp: ToolReleased(); break;
                case RouteKind.ToolCancel: CancelGesture(); break;
                case RouteKind.Navigate:
                    ScrollBy(-ev.PanX, -ev.PanY);
                    if (ev.Scale != 1) ZoomTo(_zoom * ev.Scale, new Point(ev.CentreX, ev.CentreY));
                    break;
                case RouteKind.NavigateEnd: StartGlide(ev.SpeedX, ev.SpeedY); break;
                case RouteKind.Tap when ev.Fingers == 2: UndoRequested?.Invoke(this, EventArgs.Empty); break;
                case RouteKind.Tap when ev.Fingers == 3: RedoRequested?.Invoke(this, EventArgs.Empty); break;
                case RouteKind.Tap when ev.Fingers == 1: FingerTapped(new Point(ev.CentreX, ev.CentreY)); break;
            }
    }

    void ToolPressed(PointerSample s)
    {
        var position = new Point(s.X, s.Y);
        _lastInputTime = s.Time;
        // The next page is made where the sheet was before the press is handled, so the stroke starts on it.
        if (Tool is not (EditTool.Hand or EditTool.Zoom) && OnNextSheet(position)) NextSheetAsked?.Invoke(this, EventArgs.Empty);
        if (!ToPage(position, out int page, out Gdi.PointF at)) return;
        if (s.Kind == PointerKind.Pen && !PenSeen)
        {
            PenSeen = true;
            PenUsed?.Invoke(this, EventArgs.Empty);
        }
        bool shift = _keys.HasFlag(KeyModifiers.Shift);
        if (!s.Eraser && StartFieldTap(page, at, finger: s.Kind == PointerKind.Touch)) return;
        if (s.Eraser || Tool is EditTool.EraseArea or EditTool.EraseStroke) StartErasing(page, at, whole: Tool == EditTool.EraseStroke && !s.Eraser);
        else if (Tool == EditTool.Zoom) StartZooming(position);
        else if (Tool is EditTool.Select or EditTool.Lasso)
        {
            if (!StartTurning(position) && !StartLineHandle(position, _pressClicks) && !StartResizing(position)) StartSelecting(page, at, _pressClicks);
        }
        else if (Tool == EditTool.PenPath) PenPress(page, at, position, _pressClicks, shift);
        else if (Tool == EditTool.VertexSelect) VertexPress(page, at, position, _pressClicks, shift, _keys.HasFlag(KeyModifiers.Alt));
        else if (Tool == EditTool.Text)
        {
            // Placed when the pen or finger lifts: Avalonia gives a tapped control focus then, which would take it
            // straight back from the new text box.
            _gesture = Gesture.PlacingText;
            // A tap away from a box being typed into only ends the typing, as in other apps: the next tap places a
            // new box. (The field may already have let go as the press took focus, so a moment after counts too.)
            _textAt = (page, at, Editing is not null || Environment.TickCount64 - _textEndedAt < 400);
        }
        else if (IsShapeTool(Tool))
        {
            if (!StartLineHandle(position, _pressClicks)) StartCreating(page, at);
        }
        else if (TextMarking.IsMarkTool(Tool)) StartMarking(page, at);
        else if (PlacesOnTap(Tool)) StartPlacing(page, at);
        else if (StartGuided(page, s)) return;
        // A highlighter begun on a PDF's words follows them, line by line, as the Highlight tool does.
        else if (Tool == EditTool.Draw && ToolStyles is { } styles && TextMarking.FollowsWords(styles.Ink) && WordsOf?.Invoke(page) is { Count: > 0 } words
            && _document is not null && TextMarking.IsOverText(_document.Pages[page], words, at))
            StartMarking(page, at, TextMarking.HighlightFrom(styles.Ink));
        else StartWriting(page, s);
    }

    void ToolMoved(PointerSample s)
    {
        var position = new Point(s.X, s.Y);
        bool shift = _keys.HasFlag(KeyModifiers.Shift);
        switch (_gesture)
        {
            case Gesture.Writing:
                if (_snapped && StillSnapped(position))
                {
                    // Snapped to a line or curve: its far end follows the pen until it lifts.
                    if (_live is not null) CurveEditing.FollowEnd(_live, ToPagePoint(_livePage, position));
                    InvalidateVisual();
                    break;
                }
                _builder?.Add(s.X, s.Y, s.Pressure, s.Time);
                SyncInk();
                HoldMoved(position);
                ShowInk();
                break;
            case Gesture.PenHandle:
                PullPenHandle(position, shift);
                break;
            case Gesture.Points:
                DragPoints(position, shift);
                break;
            case Gesture.PointHandle:
                DragPointHandle(position, shift, _keys.HasFlag(KeyModifiers.Alt));
                break;
            case Gesture.LineHandle:
                DragLineHandle(position, shift);
                break;
            case Gesture.PickingPoints:
                ExtendChoosing(ToPagePoint(_livePage, position));
                break;
            case Gesture.Erasing:
                Gdi.PointF to = ToPagePoint(_livePage, position);
                EraseAlong(_last, to);
                _last = to;
                break;
            case Gesture.Moving:
                MoveSelection(ToPagePoint(_selectionPage, position));
                break;
            case Gesture.Resizing:
                Resize(ToPagePoint(_selectionPage, position));
                break;
            case Gesture.Creating:
                UpdateCreating(ToPagePoint(_livePage, position), shift);
                break;
            case Gesture.Choosing:
                ExtendChoosing(ToPagePoint(_livePage, position));
                break;
            case Gesture.Turning:
                Turn(position);
                break;
            case Gesture.Zooming:
                Zooming(position);
                break;
            case Gesture.Guided:
                Guide(position);
                break;
            case Gesture.Marking:
                UpdateMarking(ToPagePoint(_livePage, position));
                break;
            case Gesture.Placing:
                _placeAt = ToPagePoint(_livePage, position);
                break;
        }
    }

    void ToolReleased()
    {
        switch (_gesture)
        {
            case Gesture.Writing: FinishWriting(); break;
            case Gesture.Erasing: FinishErasing(); break;
            case Gesture.Moving: FinishMoving(); break;
            case Gesture.Resizing: FinishResizing(); break;
            case Gesture.Creating: FinishCreating(); break;
            case Gesture.Choosing: FinishChoosing(); break;
            case Gesture.PlacingText: PlaceText(_textAt.Page, _textAt.At, _textAt.OnlyExisting); break;
            case Gesture.PenHandle: InvalidateVisual(); break;
            case Gesture.Points or Gesture.PointHandle: FinishPointDrag(); break;
            case Gesture.LineHandle: FinishLineHandle(); break;
            case Gesture.PickingPoints: FinishPickingPoints(); break;
            case Gesture.Turning: FinishTurning(); break;
            case Gesture.Zooming: FinishZooming(); break;
            case Gesture.Guided: FinishGuided(); break;
            case Gesture.Marking: FinishMarking(); break;
            case Gesture.Placing: FinishPlacing(); break;
            case Gesture.FieldTap: FinishFieldTap(); break;
        }
        _gesture = Gesture.None;
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        StopGlide();
        if (DeskWheeled(e))
        {
            e.Handled = true;
            return;
        }
        if (e.KeyModifiers.HasFlag(KeyModifiers.Control))
        {
            StopWheel();
            ZoomTo(_zoom * Math.Pow(1.15, e.Delta.Y), e.GetPosition(this));
        }
        else if (e.KeyModifiers.HasFlag(KeyModifiers.Shift)) WheelBy(-e.Delta.Y * 64, 0);
        else WheelBy(-e.Delta.X * 64, -e.Delta.Y * 64);
        e.Handled = true;
    }

    // A mouse wheel's notch glides its 64 DIPs over about a tenth of a second, as browsers scroll, and notches in quick
    // succession add up; a touchpad's small steps follow the fingers directly. (Each notch jumped at once, which at
    // 60 Hz looked like the page stuttering.)
    double _wheelX, _wheelY;
    FrameLoop? _wheel;

    void WheelBy(double dx, double dy)
    {
        if (Motion.Reduced || Math.Max(Math.Abs(dx), Math.Abs(dy)) < 64 * 0.99)
        {
            StopWheel();
            ScrollBy(dx, dy);
            return;
        }
        _wheelX += dx;
        _wheelY += dy;
        if (_wheel is { IsRunning: true }) return;
        _wheel = Motion.Run(this, seconds =>
        {
            // What is left closes in exponentially, settling in about a tenth of a second.
            double share = 1 - Math.Exp(-seconds / 0.03);
            double sx = Math.Abs(_wheelX) < 0.5 ? _wheelX : _wheelX * share, sy = Math.Abs(_wheelY) < 0.5 ? _wheelY : _wheelY * share;
            double x = _offsetX, y = _offsetY;
            ScrollBy(sx, sy);
            // Held at an end, what is left of the notch goes.
            _wheelX = Math.Abs(_offsetX - x) < Math.Abs(sx) - 0.01 ? 0 : _wheelX - sx;
            _wheelY = Math.Abs(_offsetY - y) < Math.Abs(sy) - 0.01 ? 0 : _wheelY - sy;
            return Math.Abs(_wheelX) > 0.01 || Math.Abs(_wheelY) > 0.01;
        });
    }

    void StopWheel()
    {
        _wheel?.Stop();
        _wheel = null;
        (_wheelX, _wheelY) = (0, 0);
    }

    /// <summary>
    /// What the tool's pointer began is dropped (a finger stroke a pen or a pinch took over): a stroke or shape
    /// leaves nothing; erasing, moving and the rest keep what they did so far.
    /// </summary>
    void CancelGesture()
    {
        switch (_gesture)
        {
            case Gesture.Writing or Gesture.Creating:
                _live = null;
                _snapped = false;
                _holdTimer.Stop();
                EndInk();
                InvalidateVisual();
                break;
            case Gesture.Choosing or Gesture.PickingPoints:
                _loop.Clear();
                InvalidateVisual();
                break;
            case Gesture.Guided:
                _live = null;
                _guided = null;
                _deskLabel = null;
                InvalidateVisual();
                break;
            case Gesture.Marking:
                _marks.Clear();
                InvalidateVisual();
                break;
            case Gesture.PlacingText or Gesture.PenHandle or Gesture.Zooming or Gesture.None or Gesture.Placing or Gesture.FieldTap:
                break;
            default:
                ToolReleased();
                break;
        }
        _gesture = Gesture.None;
    }

    // Gliding after a flick ---------------------------------------------------------------------------------

    FrameLoop? _glide;
    Glide _glideX, _glideY;

    /// <summary>A pan let go while moving carries on and slows down by itself, as a page does under a flick.</summary>
    void StartGlide(double speedX, double speedY)
    {
        StopGlide();
        if (Motion.Reduced || Math.Sqrt(speedX * speedX + speedY * speedY) < 150) return;
        _glideX = new Glide(0, -speedX);
        _glideY = new Glide(0, -speedY);
        _glide = Motion.Run(this, seconds =>
        {
            double x = _glideX.Position, y = _glideY.Position, wasX = _offsetX, wasY = _offsetY;
            _glideX.Step(seconds);
            _glideY.Step(seconds);
            ScrollBy(_glideX.Position - x, _glideY.Position - y);
            // It stops when it has slowed right down, or run into the end of the document.
            bool stuck = Math.Abs(_offsetX - wasX) < 0.01 && Math.Abs(_offsetY - wasY) < 0.01;
            return !(_glideX.Stopped && _glideY.Stopped) && !stuck;
        });
    }

    void StopGlide()
    {
        _turn?.Catch();
        _turn = null;
        _glide?.Stop();
        _glide = null;
    }

    // Writing ----------------------------------------------------------------------------------------------

    StrokeBuilder? _builder;

    /// <summary>How the pen in hand feels (its brush with the kept pen's own speed, taper and pressure); null for the drawing's brush's own.</summary>
    public InkFeel? PenFeel { get; set; }
    WetInk? _wet;
    SKMatrix _inkToPage;
    readonly List<Gdi.PointF> _tail = [];
    readonly List<float> _tailPressures = [];

    /// <summary>A new object for a tool, with its line widened in proportion on a page bigger than A4 (see <see cref="InkWidths"/>).</summary>
    PageObject Styled(EditTool tool, int page)
    {
        PageObject item = ToolStyles.Create(tool);
        if (_document is not null && page >= 0 && page < _document.Pages.Count) item.StrokeWidth *= InkWidths.Scale(_document.Pages[page]);
        return item;
    }

    void StartWriting(int page, PointerSample s)
    {
        if (_selection.Count > 0) ClearSelection();
        EndInk();
        _inputArrived = 0;
        _inputWork = 0;
        _live = Styled(EditTool.Draw, page);
        _livePage = page;
        PageToCanvas(page).TryInvert(out _inkToPage);
        // Tapers are measured in the line's own width as it shows on screen.
        _builder = new StrokeBuilder(PenFeel ?? BrushSet.FeelOf(_live), s.Kind == PointerKind.Pen, ShapeGeometry.PenWidth(_live) * PageToCanvas(page).ScaleX);
        _builder.Begin(s.X, s.Y, s.Pressure, s.Time);
        _live.Strokes = [[]];
        // Widths come from pressure, or from the hand's speed and the tapers; a pen with neither stores none and is its width all along.
        _live.Pressures = _builder.HasWidths ? [[]] : [];
        _wet = new WetInk(_live);
        InkTiming.Start(++_strokeNumber);
        SyncInk();
        _last = _live.Strokes[0][0];
        _gesture = Gesture.Writing;
        StartHold(new Point(s.X, s.Y));
        _inkBox = SKRect.Empty;
        _inkBoxed = 0;
        _inkBoxStarted = false;
        InvalidateVisual();
        ShowInk();
    }

    /// <summary>
    /// Where the stroke being written is drawn, over the pages (set by the editor). Each pen report then draws only
    /// the stroke's own box again; without it the canvas draws the stroke itself, and the whole view with it.
    /// </summary>
    public InkOverlay? Ink { get; set; }

    bool InkApart => Ink is not null && _gesture == Gesture.Writing && !_snapped && _live is { Strokes.Count: > 0 } && _builder is not null && _wet is not null
        && _document is not null && _livePage >= 0 && _livePage < _pages.Count;

    // The stroke's box so far in page points (it only grows), and how many of its points are in it.
    SKRect _inkBox;
    int _inkBoxed;
    bool _inkBoxStarted;

    void Grow(Gdi.PointF p)
    {
        if (!_inkBoxStarted) _inkBox = new SKRect(p.X, p.Y, p.X, p.Y);
        else _inkBox = new SKRect(Math.Min(_inkBox.Left, p.X), Math.Min(_inkBox.Top, p.Y), Math.Max(_inkBox.Right, p.X), Math.Max(_inkBox.Bottom, p.Y));
        _inkBoxStarted = true;
    }

    /// <summary>The stroke being written changed: the ink's own control draws it at the next frame; the canvas itself isn't drawn again.</summary>
    void ShowInk()
    {
        if (!InkApart)
        {
            InvalidateVisual();
            return;
        }
        // The canvas draws itself once more without the stroke, as the ink's own control takes it over.
        if (!Ink!.IsShowing) InvalidateVisual();
        Ink.Show(_inkFrame ??= InkFrame);
    }

    Func<InkDrawing?>? _inkFrame;

    /// <summary>A frame of the stroke being written, made as the ink's control is drawn (once a frame).</summary>
    InkDrawing? InkFrame()
    {
        if (!InkApart) return null;
        long started = InkTiming.Now;
        PageEntry entry = _document!.Pages[_livePage];
        WetStroke? wet = Wet();
        PlacedPicture? live = wet is null && WetPicture(entry) is { } picture ? new PlacedPicture(picture, PageToCanvas(_livePage), SKRect.Empty) : null;
        List<Gdi.PointF> stroke = _live!.Strokes[0];
        for (; _inkBoxed < stroke.Count; _inkBoxed++) Grow(stroke[_inkBoxed]);
        foreach (Gdi.PointF p in _tail) Grow(p);
        SKMatrix place = PageToCanvas(_livePage);
        // Room for the line's width, and more for a brush that scatters (a spray, bristles).
        float room = ShapeGeometry.PenWidth(_live) * place.ScaleX * (BrushPainter.Paints(_live) ? 4 : 1.5f) + 12;
        SKRect box = SKRect.Inflate(place.MapRect(_inkBox), room, room);
        Rect bounds = new Rect(box.Left, box.Top, box.Width, box.Height).Intersect(new Rect(Bounds.Size));
        (int, long)? inkInput = null;
        if (InkTiming.Enabled)
        {
            inkInput = (_strokeNumber, _inputArrived);
            _inputArrived = 0;
            TraceInk();
            InkTiming.UiWork(InkTiming.Since(started) + _inputWork);
            _inputWork = 0;
        }
        return new InkDrawing(bounds, new Rect(Bounds.Size), live, wet, inkInput);
    }

    Gdi.PointF InkToPage(InkPoint p)
    {
        SKPoint mapped = _inkToPage.MapPoint((float)p.X, (float)p.Y);
        return new Gdi.PointF(mapped.X, mapped.Y);
    }

    /// <summary>The stroke's finished curve onto the page object (it only grows), and the tail up to the pen for this frame.</summary>
    void SyncInk()
    {
        if (_builder is null || _live is null || _live.Strokes.Count == 0) return;
        IReadOnlyList<InkPoint> curve = _builder.Curve;
        List<Gdi.PointF> stroke = _live.Strokes[0];
        List<float>? pressures = _builder.HasWidths ? _live.Pressures[0] : null;
        for (int i = stroke.Count; i < curve.Count; i++)
        {
            stroke.Add(InkToPage(curve[i]));
            pressures?.Add(curve[i].Pressure);
        }
        _tail.Clear();
        _tailPressures.Clear();
        foreach (InkPoint p in _builder.Tail())
        {
            _tail.Add(InkToPage(p));
            _tailPressures.Add(p.Pressure);
        }
        if (stroke.Count > 0) _last = stroke[^1];
    }

    /// <summary>For the inspector: the last stretch of the line and its tail as this frame draws them, in DIPs.</summary>
    void TraceInk()
    {
        if (_live is not { Strokes: [List<Gdi.PointF> stroke, ..] } live || _livePage < 0 || _livePage >= _pages.Count) return;
        SKMatrix place = PageToCanvas(_livePage);
        float width = ShapeGeometry.PenWidth(live);
        List<float>? widths = live.Pressures.Count > 0 && live.Pressures[0].Count == stroke.Count ? live.Pressures[0] : null;
        var points = new List<(double, double, double)>();
        for (int i = Math.Max(0, stroke.Count - 80); i < stroke.Count; i++)
        {
            SKPoint p = place.MapPoint(stroke[i].X, stroke[i].Y);
            points.Add((p.X, p.Y, width * (widths?[i] ?? 1) * place.ScaleX));
        }
        bool tailWidths = widths is not null && _tailPressures.Count == _tail.Count;
        for (int i = 0; i < _tail.Count; i++)
        {
            SKPoint p = place.MapPoint(_tail[i].X, _tail[i].Y);
            points.Add((p.X, p.Y, width * (tailWidths ? _tailPressures[i] : 1) * place.ScaleX));
        }
        InkTiming.Trace(points);
    }

    void EndInk()
    {
        // The stroke goes onto the page (or is dropped): the ink drawn apart is taken back in the same frame.
        Ink?.Clear();
        _builder = null;
        _wet?.Dispose();
        _wet = null;
        _tail.Clear();
        _tailPressures.Clear();
    }

    readonly WetLayer _wetLayer = new();
    int _strokeNumber;

    /// <summary>A chunked stroke being written, for the render thread to draw through its layer; null otherwise.</summary>
    WetStroke? Wet()
    {
        if (_gesture != Gesture.Writing || _snapped || _wet is not { Chunked: true } wet || _live is null || _builder is null
            || _document is null || _livePage < 0 || _livePage >= _pages.Count) return null;
        PageEntry entry = _document.Pages[_livePage];
        SKPicture rest = wet.RecordRest(_live.Strokes[0], _builder.HasWidths ? _live.Pressures[0] : null, _tail,
            _builder.HasWidths ? _tailPressures : null, new SKRect(-entry.Width, -entry.Height, entry.Width * 2, entry.Height * 2));
        return new WetStroke(_wetLayer, _strokeNumber, [.. wet.Chunks], rest, PageToCanvas(_livePage), wet.Alpha);
    }

    /// <summary>The live picture of the stroke being written (a pen that isn't chunked): drawn whole each frame.</summary>
    SKPicture? WetPicture(PageEntry entry)
    {
        if (_wet is null || _live is null || _builder is null || _live.Strokes.Count == 0) return null;
        return _wet.Record(_live.Strokes[0], _builder.HasWidths ? _live.Pressures[0] : null, _tail, _builder.HasWidths ? _tailPressures : null,
            new SKRect(-entry.Width, -entry.Height, entry.Width * 2, entry.Height * 2));
    }

    void FinishWriting()
    {
        if (_builder is not null && !_snapped)
        {
            _builder.End();
            SyncInk();
            // The end tapered when the pen lifted: those widths change.
            if (_builder.HasWidths && _live is { Pressures: [List<float> widths, ..] })
                for (int i = _builder.TaperedFrom; i < widths.Count && i < _builder.Curve.Count; i++) widths[i] = _builder.Curve[i].Pressure;
        }
        if (InkTiming.Finish(_live?.Strokes.FirstOrDefault()?.Count ?? 0) is { } timing) ActivityLog.Write(timing);
        EndInk();
        PageObject? item = _live;
        bool snapped = _snapped;
        _live = null;
        _snapped = false;
        _holdTimer.Stop();
        _gesture = Gesture.None;
        if (item is null || _document is null || _livePage < 0 || _livePage >= _document.Pages.Count) return;
        if (snapped)
        {
            // The shape the stroke snapped to goes on the page instead of the stroke.
            BeforeChange?.Invoke(this, _livePage);
            _document.Pages[_livePage].Objects.Add(item);
            Done(_livePage);
            return;
        }
        if (item.Strokes.Count == 0 || item.Strokes[0].Count == 0)
        {
            InvalidateVisual();
            return;
        }
        // A tap leaves a dot: a stroke of one point is given a second one beside it.
        if (item.Strokes[0].Count == 1)
        {
            Gdi.PointF dot = item.Strokes[0][0];
            item.Strokes[0].Add(new Gdi.PointF(dot.X + 0.1f, dot.Y));
            if (item.Pressures.Count > 0) item.Pressures[0].Add(item.Pressures[0][0]);
        }
        item.FitToStrokes();
        BeforeChange?.Invoke(this, _livePage);
        _document.Pages[_livePage].Objects.Add(item);
        Done(_livePage);
    }

    void Done(int page)
    {
        PageChanged(page);
        Changed?.Invoke(this, page);
    }

    // Erasing ----------------------------------------------------------------------------------------------

    bool _eraseWhole;

    void StartErasing(int page, Gdi.PointF at, bool whole)
    {
        ClearSelection();
        _gesture = Gesture.Erasing;
        _eraseWhole = whole;
        BrushPainter.Rubbing = true;
        _livePage = page;
        _last = at;
        _erased = false;
        _changeStarted = false;
        _rubbing.Clear();
        EraseAlong(at, at);
    }

    /// <summary>
    /// The eraser moving from one point to another: the stroke eraser takes away whatever it touches; the eraser
    /// rubs out what lies under it, of anything but text.
    /// </summary>
    void EraseAlong(Gdi.PointF a, Gdi.PointF b)
    {
        if (_document is null || _livePage < 0 || _livePage >= _document.Pages.Count) return;
        List<PageObject> objects = _document.Pages[_livePage].Objects;
        float radius = _eraseWhole ? (float)(6 / _zoom) : EraserSize / 2 * InkWidths.Scale(_document.Pages[_livePage]);
        var reach = Gdi.RectangleF.FromLTRB(Math.Min(a.X, b.X) - radius, Math.Min(a.Y, b.Y) - radius, Math.Max(a.X, b.X) + radius, Math.Max(a.Y, b.Y) + radius);
        var touched = new HashSet<PageObject>();
        for (int i = objects.Count - 1; i >= 0; i--)
        {
            PageObject item = objects[i];
            if (!EditorGeometry.Erasable(item)) continue;
            Gdi.RectangleF box = ShapeGeometry.VisibleBounds(item);
            float pen = ShapeGeometry.PenWidth(item);
            box.Inflate(pen, pen);
            if (!box.IntersectsWith(reach) || !EditorGeometry.Touches(item, a, b, radius)) continue;
            touched.Add(item);
            if (!_changeStarted)
            {
                BeforeChange?.Invoke(this, _livePage);
                _changeStarted = true;
            }
            _erased = true;
            if (_eraseWhole) objects.RemoveAt(i);
            else if (item.Kind == MarkKind.Ink)
            {
                if (!EditorGeometry.RubInk(item, a, b, radius)) objects.RemoveAt(i);
            }
            else
            {
                Gdi.PointF from = ShapeGeometry.ToLocal(item, a), to = ShapeGeometry.ToLocal(item, b);
                if (!_rubbing.TryGetValue(item, out List<Gdi.PointF>? path))
                {
                    _rubbing[item] = path = [from];
                    item.Erased.Add(path);
                    item.ErasedWidths.Add(radius * 2);
                }
                path.Add(to);
            }
        }
        // A path the eraser left off stops there, so coming back elsewhere doesn't rub out the stretch between.
        foreach (PageObject left in _rubbing.Keys.Where(item => !touched.Contains(item)).ToList()) _rubbing.Remove(left);
        if (touched.Count > 0) PageChanged(_livePage);
    }

    void FinishErasing()
    {
        _gesture = Gesture.None;
        _rubbing.Clear();
        // Textured drawings the eraser cut are painted afresh, once, now it has lifted.
        BrushPainter.Rubbing = false;
        if (_erased && _livePage >= 0) PageChanged(_livePage);
        if (_erased) Changed?.Invoke(this, _livePage);
        else if (_changeStarted) NothingChanged?.Invoke(this, EventArgs.Empty);
    }

    // Selecting and moving --------------------------------------------------------------------------------

    void StartSelecting(int page, Gdi.PointF at, int clicks = 1)
    {
        if (_document is null) return;
        float tolerance = (float)(6 / _zoom);
        List<PageObject> objects = _document.Pages[page].Objects;
        PageObject? hit = null;
        // The lasso always draws a new loop, even starting on ink (on a full page it would else only ever pick the
        // stroke under the press); only what it chose already is taken hold of, to move. Select picks what it presses.
        for (int i = objects.Count - 1; i >= 0 && Tool != EditTool.Lasso; i--)
        {
            PageObject item = objects[i];
            if (item.Hidden || item.Locked) continue;
            if (EditorGeometry.Hits(item, at, tolerance)) { hit = item; break; }
        }
        bool onSelection = page == _selectionPage && _selection.Count > 0 && Gdi.RectangleF.Inflate(
            _selection.Select(ShapeGeometry.VisibleBounds).Aggregate(Gdi.RectangleF.Union), tolerance, tolerance).Contains(at);
        if (!onSelection)
        {
            _selection.Clear();
            if (hit is not null)
            {
                // A grouped object is chosen with the rest of its group.
                _selection.AddRange(hit.Group is { } group ? objects.Where(item => item.Group == group) : [hit]);
                _selectionPage = page;
            }
            else _selectionPage = -1;
            SelectionChanged?.Invoke(this, EventArgs.Empty);
        }
        InvalidateVisual();
        if (_selection.Count == 0)
        {
            // On empty paper: a box (Select) or a loop (Lasso) round what to choose.
            _chooseFrom = at;
            _loop.Clear();
            _loop.Add(at);
            _livePage = page;
            _gesture = Gesture.Choosing;
            return;
        }
        // A double tap on a note or a mark opens its comment.
        if (clicks >= 2 && Comments.HolderOf(_selection) is { } commented)
        {
            CommentAsked?.Invoke(this, (page, commented));
            return;
        }
        // A double tap on a text box types into it.
        if (clicks >= 2 && _selection is [{ Kind: MarkKind.Text, Locked: false } text])
        {
            EditText(page, text);
            return;
        }
        _gesture = Gesture.Moving;
        _moveFrom = at;
        _changeStarted = false;
        // A tap on a curve that was chosen already puts a point on it there (a drag moves it, as anything).
        _tapAddsCurvePoint = onSelection && _selection is [{ Kind: MarkKind.Spline or MarkKind.Curve, Locked: false } curve] && hit == curve;
    }

    // Choosing with a box or a loop --------------------------------------------------------------------------

    Gdi.PointF _chooseFrom;
    readonly List<Gdi.PointF> _loop = [];

    void ExtendChoosing(Gdi.PointF to)
    {
        if (Tool == EditTool.Lasso)
        {
            if (ShapeGeometry.Distance(_loop[^1], to) * _zoom < 3) return;
            _loop.Add(to);
        }
        else
        {
            _loop.Clear();
            _loop.AddRange([_chooseFrom, new Gdi.PointF(to.X, _chooseFrom.Y), to, new Gdi.PointF(_chooseFrom.X, to.Y)]);
        }
        InvalidateVisual();
    }

    void FinishChoosing()
    {
        _gesture = Gesture.None;
        if (_document is null || _loop.Count < 3 || _livePage < 0 || _livePage >= _document.Pages.Count)
        {
            _loop.Clear();
            InvalidateVisual();
            return;
        }
        List<PageObject> objects = _document.Pages[_livePage].Objects;
        var chosen = objects.Where(item => !item.Hidden && !item.Locked && EditorGeometry.MostlyInside(item, _loop)).ToList();
        // Groups come whole.
        var groups = chosen.Select(item => item.Group).OfType<Guid>().ToHashSet();
        chosen = [.. objects.Where(item => chosen.Contains(item) || item.Group is { } group && groups.Contains(group))];
        _loop.Clear();
        _selection.Clear();
        _selection.AddRange(chosen);
        _selectionPage = chosen.Count > 0 ? _livePage : -1;
        SelectionChanged?.Invoke(this, EventArgs.Empty);
        InvalidateVisual();
    }


    void DrawLoop(DrawingContext context)
    {
        if (_gesture is not (Gesture.Choosing or Gesture.PickingPoints) || _loop.Count < 2 || _livePage < 0 || _livePage >= _pages.Count) return;
        SKMatrix place = PageToCanvas(_livePage);
        var geometry = new StreamGeometry();
        using (StreamGeometryContext g = geometry.Open())
        {
            SKPoint first = place.MapPoint(_loop[0].X, _loop[0].Y);
            g.BeginFigure(new Point(first.X, first.Y), isFilled: true);
            foreach (Gdi.PointF p in _loop.Skip(1))
            {
                SKPoint mapped = place.MapPoint(p.X, p.Y);
                g.LineTo(new Point(mapped.X, mapped.Y));
            }
            g.EndFigure(isClosed: true);
        }
        context.DrawGeometry(SelectionFill, LoopPen, geometry);
    }

    void MoveSelection(Gdi.PointF to)
    {
        // Locked things stay where they are (locking from the menu leaves them chosen).
        if (_selection.All(item => item.Locked)) return;
        float dx = to.X - _moveFrom.X, dy = to.Y - _moveFrom.Y;
        if (!_changeStarted)
        {
            // A small slip of the finger isn't a move.
            if (Math.Abs(dx) * _zoom < 4 && Math.Abs(dy) * _zoom < 4) return;
            BeforeChange?.Invoke(this, _selectionPage);
            _changeStarted = true;
            StartMovingPicture();
            PageChanged(_selectionPage);
        }
        foreach (PageObject item in _selection.Where(item => !item.Locked)) item.Offset(dx, dy);
        _movedSince = _movedSince.PostConcat(SKMatrix.CreateTranslation(dx, dy));
        _moveFrom = to;
        InvalidateVisual();
    }

    void FinishMoving()
    {
        _gesture = Gesture.None;
        if (!_changeStarted)
        {
            if (_tapAddsCurvePoint && _selection is [var curve]) AddCurvePoint(curve, _moveFrom);
            _tapAddsCurvePoint = false;
            return;
        }
        _tapAddsCurvePoint = false;
        StopMovingPicture();
        Done(_selectionPage);
    }

    // What moves, as one picture made when the move began, and how it has moved since, in page points.
    SKPicture? _movingPicture;
    SKMatrix _movedSince = SKMatrix.Identity;

    /// <summary>A move, or a resize of drawings only, draws one picture of what moves (see Render).</summary>
    bool MovesAsPicture => _gesture is Gesture.Moving or Gesture.Turning || _gesture == Gesture.Resizing && _resizeByPicture;

    void StartMovingPicture()
    {
        _moving.Clear();
        _moving.AddRange(_selection.Where(item => !item.Locked));
        _movingPicture = null;
        _movedSince = SKMatrix.Identity;
    }

    void StopMovingPicture()
    {
        _moving.Clear();
        _movingPicture = null;
        _movedSince = SKMatrix.Identity;
    }

    /// <summary>The page area the picture of what moves covers: its ink, with room for the widest pen and a pencil's wander.</summary>
    SKRect MovingReach()
    {
        Gdi.RectangleF box = _moving.Select(ShapeGeometry.VisibleBounds).Aggregate(Gdi.RectangleF.Union);
        float pen = _moving.Max(ShapeGeometry.PenWidth);
        box.Inflate(2 * pen + 8, 2 * pen + 8);
        return new SKRect(box.Left, box.Top, box.Right, box.Bottom);
    }

    // Resizing ---------------------------------------------------------------------------------------------

    readonly List<(PageObject Item, PageObject Was)> _resizeFrom = [];
    Gdi.RectangleF _resizeBox;
    Gdi.PointF _resizeAnchor, _resizeCorner;
    bool _resizeByPicture;

    // The handle held: corners 0 to 3 (from the top left, clockwise), sides 4 to 7 (top, right, bottom, left).
    int _resizeHandle;

    /// <summary>Starts resizing when the press is on one of the selection's handles, at a corner or on a side.</summary>
    bool StartResizing(Point at)
    {
        int corner = HandleUnder(at);
        if (corner < 0) return false;
        _resizeHandle = corner;
        _resizeBox = _selection.Select(ShapeGeometry.VisibleBounds).Aggregate(Gdi.RectangleF.Union);
        // The corner opposite the one held stays where it is.
        Gdi.RectangleF b = _resizeBox;
        _resizeAnchor = (corner % 4) switch
        {
            0 => new Gdi.PointF(b.Right, b.Bottom),
            1 => new Gdi.PointF(b.Left, b.Bottom),
            2 => new Gdi.PointF(b.Left, b.Top),
            _ => new Gdi.PointF(b.Right, b.Top),
        };
        _resizeCorner = new Gdi.PointF(b.Left + b.Right - _resizeAnchor.X, b.Top + b.Bottom - _resizeAnchor.Y);
        _resizeFrom.Clear();
        _resizeFrom.AddRange(_selection.Where(item => !item.Locked).Select(item => (item, item.Clone())));
        // Drawings keep their proportions and grow or shrink whole, line widths too, as in notebook apps: while the
        // corner is held a picture of them stretches, and they change on lift.
        _resizeByPicture = _selection.All(item => item.Kind == MarkKind.Ink) && corner < 4;
        _changeStarted = false;
        _gesture = Gesture.Resizing;
        return true;
    }

    void Resize(Gdi.PointF to)
    {
        if (!_changeStarted)
        {
            BeforeChange?.Invoke(this, _selectionPage);
            _changeStarted = true;
            StartMovingPicture();
            PageChanged(_selectionPage);
        }
        if (_resizeByPicture)
        {
            _movedSince = DrawingResize(to);
            InvalidateVisual();
            return;
        }
        // The box goes where the handle is dragged (Shift keeps its shape at a corner), and everything in it is scaled
        // from where it sat: turned shapes keep their turn, and among several objects text grows with the box.
        Gdi.RectangleF box = Arranging.Dragged(_resizeBox, _resizeHandle, to, _keys.HasFlag(KeyModifiers.Shift), least: (float)(8 / _zoom));
        bool oneText = _resizeFrom is [{ Item.Kind: MarkKind.Text }];
        Arranging.ResizeInto(_resizeFrom, _resizeBox, box, scaleText: !oneText);
        foreach (var (item, _) in _resizeFrom)
            if (item.Kind == MarkKind.Text && oneText) TextChanged(item);
        InvalidateVisual();
    }

    /// <summary>
    /// How drawings being resized map, held by a corner at <paramref name="to"/>: in proportion, by how far the pointer
    /// has come along the box's diagonal from the corner that stays (Shift lets the sides go their own ways).
    /// </summary>
    SKMatrix DrawingResize(Gdi.PointF to)
    {
        Gdi.RectangleF b = _resizeBox;
        float dx = _resizeCorner.X - _resizeAnchor.X, dy = _resizeCorner.Y - _resizeAnchor.Y;
        // Never smaller than 2 points across.
        float least = 2 / Math.Max(0.01f, Math.Max(b.Width, b.Height));
        float sx, sy;
        if (_keys.HasFlag(KeyModifiers.Shift))
        {
            sx = Math.Max(least, Math.Abs(dx) < 0.01f ? 1 : (to.X - _resizeAnchor.X) / dx);
            sy = Math.Max(least, Math.Abs(dy) < 0.01f ? 1 : (to.Y - _resizeAnchor.Y) / dy);
        }
        else sx = sy = Math.Max(least, ((to.X - _resizeAnchor.X) * dx + (to.Y - _resizeAnchor.Y) * dy) / Math.Max(0.0001f, dx * dx + dy * dy));
        return SKMatrix.CreateScale(sx, sy, _resizeAnchor.X, _resizeAnchor.Y);
    }

    void FinishResizing()
    {
        _gesture = Gesture.None;
        if (_changeStarted && _resizeByPicture)
        {
            // The drawings take the size their picture showed, their lines as much wider or thinner.
            SKMatrix scale = _movedSince;
            float widths = MathF.Sqrt(Math.Abs(scale.ScaleX * scale.ScaleY));
            foreach (var (item, _) in _resizeFrom)
            {
                EditorGeometry.Transform(item, scale);
                item.StrokeWidth = Math.Max(0.1f, item.StrokeWidth * widths);
                for (int i = 0; i < item.ErasedWidths.Count; i++) item.ErasedWidths[i] *= widths;
            }
        }
        _resizeFrom.Clear();
        if (!_changeStarted) return;
        StopMovingPicture();
        Done(_selectionPage);
    }

    // Shapes, lines and text ---------------------------------------------------------------------------------

    public static bool IsShapeTool(EditTool tool) => tool is EditTool.Rectangle or EditTool.Ellipse or EditTool.Triangle or EditTool.SemiCircle
        or EditTool.Pie or EditTool.Heart or EditTool.Star or EditTool.Parallelogram or EditTool.Line or EditTool.Arrow or EditTool.Curve;

    Gdi.PointF _createFrom;

    void StartCreating(int page, Gdi.PointF at)
    {
        ClearSelection();
        _live = Styled(Tool, page);
        _live.Bounds = new Gdi.RectangleF(at, Gdi.SizeF.Empty);
        if (Tool is EditTool.Line or EditTool.Arrow) _live.Strokes = [[at, at]];
        if (Tool == EditTool.Curve) _live.Strokes = [CurveEditing.Straight(at, at)];
        _livePage = page;
        _createFrom = at;
        _gesture = Gesture.Creating;
    }

    void UpdateCreating(Gdi.PointF point, bool square)
    {
        if (_live is null) return;
        if (Tool is EditTool.Line or EditTool.Arrow)
        {
            _live.Strokes[0][1] = square ? EditorGeometry.Snap45(_createFrom, point) : point;
            _live.FitToStrokes();
        }
        else if (Tool == EditTool.Curve)
        {
            // Drawn straight; dragging its middle point bends it afterwards.
            _live.Strokes = [CurveEditing.Straight(_createFrom, square ? EditorGeometry.Snap45(_createFrom, point) : point)];
            ShapeGeometry.Fit(_live);
        }
        else
        {
            float width = point.X - _createFrom.X, height = point.Y - _createFrom.Y;
            if (square)
            {
                float side = Math.Max(Math.Abs(width), Math.Abs(height));
                width = Math.Sign(width) * side;
                height = Math.Sign(height) * side;
            }
            _live.Bounds = Gdi.RectangleF.FromLTRB(Math.Min(_createFrom.X, _createFrom.X + width), Math.Min(_createFrom.Y, _createFrom.Y + height),
                Math.Max(_createFrom.X, _createFrom.X + width), Math.Max(_createFrom.Y, _createFrom.Y + height));
            if (Tool == EditTool.Triangle) _live.Strokes = [EditorGeometry.TriangleIn(_live.Bounds)];
        }
        InvalidateVisual();
    }

    void FinishCreating()
    {
        PageObject? item = _live;
        _live = null;
        _gesture = Gesture.None;
        if (item is null || _document is null || _livePage < 0 || _livePage >= _document.Pages.Count) return;
        bool tooSmall = ShapeGeometry.IsLine(item.Kind) ? item.Width + item.Height < 4 : item.Width < 3 || item.Height < 3;
        if (tooSmall)
        {
            InvalidateVisual();
            return;
        }
        BeforeChange?.Invoke(this, _livePage);
        _document.Pages[_livePage].Objects.Add(item);
        Done(_livePage);
        // What was just drawn is chosen, to move or resize straight away.
        _selection.Clear();
        _selection.Add(item);
        _selectionPage = _livePage;
        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Places a new text box where the page was tapped and starts typing into it; or only types into one that is there.</summary>
    void PlaceText(int page, Gdi.PointF at, bool onlyExisting = false)
    {
        if (_document is null) return;
        // Tapping a text box that is there already types into that one.
        foreach (PageObject existing in Enumerable.Reverse(_document.Pages[page].Objects))
            if (existing is { Kind: MarkKind.Text, Hidden: false, Locked: false } && existing.Bounds.Contains(at))
            {
                BeforeChange?.Invoke(this, page);
                EditText(page, existing);
                return;
            }
        if (onlyExisting) return;
        PageObject item = ToolStyles.Create(EditTool.Text);
        PageEntry entry = _document.Pages[page];
        item.Offset(at.X - item.X, at.Y - item.Y - item.Height / 2);
        item.Offset(Math.Min(0, entry.Width - item.X - item.Width), Math.Max(0, -item.Y));
        BeforeChange?.Invoke(this, page);
        entry.Objects.Add(item);
        EditText(page, item);
    }

    public void ClearSelection()
    {
        _anchors.Clear();
        if (_selection.Count == 0) return;
        _selection.Clear();
        _selectionPage = -1;
        InvalidateVisual();
        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Copies what is chosen, to paste on any page of any document.</summary>
    public void CopySelection()
    {
        if (_selection.Count > 0) ObjectClipboard.Copy(_selection);
    }

    /// <summary>Pastes what was copied onto the page in view, a little down and right of where it was, and chooses it.</summary>
    public void Paste()
    {
        if (_document is null || !ObjectClipboard.HasObjects) return;
        int page = _selectionPage >= 0 ? _selectionPage : CurrentPage;
        List<PageObject> copies = ObjectClipboard.Paste();
        ObjectClipboard.Place(copies, null);
        ObjectClipboard.KeepOnPage(_document.Pages[page], copies);
        Add(page, copies);
    }

    /// <summary>A copy of what is chosen, beside it.</summary>
    public void DuplicateSelection()
    {
        if (_document is null || _selection.Count == 0) return;
        Add(_selectionPage, ObjectClipboard.FreshCopies(_selection, 10));
    }

    /// <summary>
    /// Puts pictures (file bytes) in the middle of what shows of the page in view, one slightly below the other, at
    /// their own size up to most of the page, and chooses them. Bytes that aren't a picture Sheaf can read are left out.
    /// </summary>
    public void AddPictures(IEnumerable<byte[]> pictures)
    {
        if (_document is null || _document.Pages.Count == 0) return;
        int page = CurrentPage;
        PageEntry entry = _document.Pages[page];
        Gdi.PointF middle = ToPagePoint(page, new Point(Bounds.Width / 2, Bounds.Height / 2));
        middle = new Gdi.PointF(Math.Clamp(middle.X, 0, entry.Width), Math.Clamp(middle.Y, 0, entry.Height));
        var added = new List<PageObject>();
        foreach (byte[] bytes in pictures)
        {
            PageObject item = ToolStyles.Create(EditTool.Image);
            item.ImageData = ImageLook.Fit(bytes);
            if (PageDrawing.ImageOf(item) is not { } image) continue;
            // A pixel to ¾ of a point, as on screen.
            float width = Math.Min(entry.Width * 0.6f, image.Width * 0.75f), height = width * image.Height / Math.Max(1, image.Width);
            if (height > entry.Height * 0.8f) (width, height) = (width * entry.Height * 0.8f / height, entry.Height * 0.8f);
            item.Bounds = new Gdi.RectangleF(middle.X - width / 2, middle.Y - height / 2 + added.Count * 16, width, height);
            added.Add(item);
        }
        if (added.Count == 0) return;
        ObjectClipboard.KeepOnPage(entry, added);
        Add(page, added);
    }

    void Add(int page, List<PageObject> items)
    {
        BeforeChange?.Invoke(this, page);
        _document!.Pages[page].Objects.AddRange(items);
        _selection.Clear();
        _selection.AddRange(items);
        _selectionPage = page;
        Done(page);
        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Turns what is chosen about its middle: shapes, text and pictures keep their form and turn; lines and drawings
    /// have their points moved round.
    /// </summary>
    public void RotateSelection(float degrees)
    {
        if (_document is null || _selectionPage < 0) return;
        var items = _selection.Where(item => EditorGeometry.Turnable(item) && !item.Locked).ToList();
        if (items.Count == 0) return;
        Gdi.RectangleF area = items.Select(ShapeGeometry.VisibleBounds).Aggregate(Gdi.RectangleF.Union);
        float cx = area.X + area.Width / 2, cy = area.Y + area.Height / 2;
        SKMatrix turn = SKMatrix.CreateRotationDegrees(degrees, cx, cy);
        BeforeChange?.Invoke(this, _selectionPage);
        foreach (PageObject item in items)
        {
            if (ShapeGeometry.TurnsAsBox(item.Kind))
            {
                float x = item.X + item.Width / 2, y = item.Y + item.Height / 2;
                SKPoint middle = turn.MapPoint(x, y);
                item.Offset(middle.X - x, middle.Y - y);
                item.Rotation = EditorGeometry.Normalize(item.Rotation + degrees);
            }
            else EditorGeometry.Transform(item, turn);
        }
        Done(_selectionPage);
    }

    /// <summary>Removes what is chosen, as one undo step.</summary>
    public void DeleteSelection()
    {
        if (_document is null || _selection.Count == 0 || _selectionPage < 0) return;
        // With Vertex Select, the points picked go rather than the whole object.
        if (Tool == EditTool.VertexSelect && _anchors.Count > 0)
        {
            DeletePoints();
            return;
        }
        // Locked things aren't deleted; they stay, chosen.
        if (_selection.All(item => item.Locked)) return;
        BeforeChange?.Invoke(this, _selectionPage);
        foreach (PageObject item in _selection.Where(item => !item.Locked)) _document.Pages[_selectionPage].Objects.Remove(item);
        int page = _selectionPage;
        _selection.Clear();
        _selectionPage = -1;
        SelectionChanged?.Invoke(this, EventArgs.Empty);
        Done(page);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled) return;
        if (e.Key is Key.Enter or Key.Escape && _penPath.IsActive)
        {
            // Enter or Escape ends the path the Path Pen is placing, open.
            FinishPenPath(closed: false);
            e.Handled = true;
        }
        else if (e.Key is Key.Delete or Key.Back && _selection.Count > 0)
        {
            DeleteSelection();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && _anchors.Count > 0)
        {
            _anchors.Clear();
            InvalidateVisual();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && _selection.Count > 0)
        {
            ClearSelection();
            e.Handled = true;
        }
        else if (e.Key is Key.PageDown or Key.PageUp or Key.Home or Key.End or Key.Up or Key.Down)
        {
            double page = Bounds.Height * 0.9;
            ScrollBy(0, e.Key switch
            {
                Key.PageDown => page,
                Key.PageUp => -page,
                Key.Down => 48,
                Key.Up => -48,
                Key.Home => -_contentHeight,
                _ => _contentHeight,
            });
            e.Handled = true;
        }
    }
}
