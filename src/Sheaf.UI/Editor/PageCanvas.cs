using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Sheaf.Core.Editing;
using Sheaf.Shared.Drawing;
using Sheaf.Shared.Editing;
using SkiaSharp;

namespace Sheaf.UI.Editor;

/// <summary>
/// The document as one column of pages, for writing on with a pen, a finger or a mouse. Pages are drawn as pictures
/// made once per change (<see cref="PageDrawing.Record"/>), so scrolling, zooming and writing only replay them.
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
    readonly Dictionary<PageEntry, (long Version, SKImage? Image, SKPicture Picture)> _pictures = new(ReferenceEqualityComparer.Instance);
    readonly Dictionary<PageEntry, long> _versions = new(ReferenceEqualityComparer.Instance);
    long _nextVersion;

    public PageCanvas()
    {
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
            InvalidateVisual();
        }
    }

    EditTool _tool = EditTool.Draw;

    /// <summary>The styles new objects are made in; the pen's colour, width and kind are in <see cref="Shared.Editing.ToolStyles.Ink"/>.</summary>
    public ToolStyles ToolStyles { get; set; } = new(PageDrawing.TextWidth);

    /// <summary>How wide the eraser is, in points.</summary>
    public float EraserSize { get; set; } = 16;

    /// <summary>Fingers scroll and zoom rather than write, once a pen has been used.</summary>
    public bool PenOnly { get; set; } = true;

    /// <summary>A pen has written on this device, so <see cref="PenOnly"/> applies.</summary>
    public bool PenSeen { get; set; }

    // Events ---------------------------------------------------------------------------------------------

    /// <summary>An edit is about to start: the owner keeps an undo step.</summary>
    public event EventHandler? BeforeChange;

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
        kept = (version, image, PageDrawing.Record(entry, image, item => !_moving.Contains(item) && item != Editing));
        _pictures[entry] = kept;
        return kept.Picture;
    }

    /// <summary>A pen wrote for the first time.</summary>
    public event EventHandler? PenUsed;

    // The document ---------------------------------------------------------------------------------------

    public void Load(EditDocument document, PageImages images)
    {
        if (_images is not null) _images.Ready -= OnImageReady;
        _document = document;
        _images = images;
        _images.Ready += OnImageReady;
        _pictures.Clear();
        _selection.Clear();
        _anchors.Clear();
        _penPath.Cancel();
        _penPreview = null;
        _fitWidth = true;
        Lay();
        InvalidateVisual();
    }

    /// <summary>Shows another version of the document (undo, redo), keeping the place in it.</summary>
    public void Reload(EditDocument document)
    {
        _document = document;
        _pictures.Clear();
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

    /// <summary>The pages were added, removed or turned: they are laid out again.</summary>
    public void PagesChanged()
    {
        _pictures.Clear();
        Lay();
        InvalidateVisual();
    }

    void OnImageReady(object? sender, EventArgs e) => InvalidateVisual();

    public int PageCount => _document?.Pages.Count ?? 0;

    /// <summary>A stroke, an erasing, a move or a resize is under way: work that would change the page waits for it.</summary>
    public bool IsInteracting => _gesture is not (Gesture.None or Gesture.Panning or Gesture.Pinching) || Editing is not null;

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
    }

    // Layout and zoom ------------------------------------------------------------------------------------

    /// <summary>Room around the pages: less on a phone, where every point of width counts.</summary>
    double Gutter => Bounds.Width < 600 ? 8 : 24;

    public double Zoom => _zoom;

    void Lay()
    {
        _pages.Clear();
        if (_document is null || _document.Pages.Count == 0)
        {
            _contentWidth = _contentHeight = 0;
            return;
        }
        double widest = _document.Pages.Max(page => PageOperations.DisplaySize(page).Width);
        if (_fitWidth && Bounds.Width > 0) _zoom = Math.Clamp((Bounds.Width - 2 * Gutter) / widest, MinimumZoom, MaximumZoom);
        _contentWidth = widest * _zoom + 2 * Gutter;
        double room = Math.Max(_contentWidth, Bounds.Width), y = Gutter;
        foreach (PageEntry entry in _document.Pages)
        {
            Gdi.SizeF size = PageOperations.DisplaySize(entry);
            double width = size.Width * _zoom, height = size.Height * _zoom;
            _pages.Add(new Rect((room - width) / 2, y, width, height));
            y += height + Gap;
        }
        _contentHeight = y - Gap + Gutter;
        Clamp();
        Laid?.Invoke(this, EventArgs.Empty);
    }

    void Clamp()
    {
        _offsetX = Math.Clamp(_offsetX, 0, Math.Max(0, _contentWidth - Bounds.Width));
        _offsetY = Math.Clamp(_offsetY, 0, Math.Max(0, _contentHeight - Bounds.Height));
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
        ZoomChanged?.Invoke(this, EventArgs.Empty);
    }

    public void FitWidth()
    {
        _fitWidth = true;
        Lay();
        InvalidateVisual();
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
        return PageDrawing.Transform(_document!.Pages[page], new SKRect((float)r.Left, (float)r.Top, (float)r.Right, (float)r.Bottom));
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
        SKColor background = Application.Current?.Resources.TryGetResource("CanvasColor", null, out object? value) == true && value is Color c
            ? new SKColor(c.R, c.G, c.B, c.A) : new SKColor(11, 11, 13);
        var placed = new List<PlacedPicture>();
        double scaling = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;
        if (_document is not null)
            for (int i = 0; i < _pages.Count; i++)
            {
                Rect shown = Shown(i);
                if (shown.Bottom < -Gap || shown.Top > Bounds.Height + Gap) continue;
                PageEntry entry = _document.Pages[i];
                SKImage? image = _images?.Get(entry, (int)Math.Round(shown.Width * scaling));
                long version = _versions.GetValueOrDefault(entry);
                if (!_pictures.TryGetValue(entry, out var kept) || kept.Version != version || kept.Image != image)
                {
                    kept = (version, image, PageDrawing.Record(entry, image, item => !_moving.Contains(item) && item != Editing));
                    _pictures[entry] = kept;
                }
                placed.Add(new PlacedPicture(kept.Picture, PageToCanvas(i), new SKRect((float)shown.Left, (float)shown.Top, (float)shown.Right, (float)shown.Bottom)));
            }
        PlacedPicture? live = null;
        // What is being drawn, the path the Path Pen is placing, or what is being moved, drawn over the pages.
        PageObject? drawn = _live ?? _penPreview;
        if (drawn is not null || _moving.Count > 0)
        {
            int page = _live is not null ? _livePage : _penPreview is not null ? _penPath.Page : _selectionPage;
            if (page >= 0 && page < _pages.Count)
            {
                PageEntry entry = _document!.Pages[page];
                IEnumerable<PageObject> items = drawn is not null ? [drawn] : _moving;
                live = new PlacedPicture(PageDrawing.RecordLive(items, new SKRect(-entry.Width, -entry.Height, entry.Width * 2, entry.Height * 2)), PageToCanvas(page), SKRect.Empty);
            }
        }
        context.Custom(new PagesDrawing(new Rect(Bounds.Size), background, placed, live));
        DrawFound(context);
        if (Tool == EditTool.VertexSelect) DrawPoints(context);
        else DrawSelection(context);
        DrawPenPath(context);
        DrawLoop(context);
    }

    static readonly IPen SelectionPen = new Pen(new SolidColorBrush(Color.FromRgb(0x25, 0x63, 0xEB)), 1.5);
    static readonly IBrush SelectionFill = new SolidColorBrush(Color.FromArgb(24, 0x25, 0x63, 0xEB));

    void DrawSelection(DrawingContext context)
    {
        if (SelectionBox() is not { } rect) return;
        context.DrawRectangle(SelectionFill, SelectionPen, rect, 4, 4);
        // Corner handles to resize with; bigger for fingers. A line or curve has handles on its points instead.
        if (_selection.All(item => item.Locked)) return;
        if (LineHandles() is { } points)
        {
            DrawLineHandles(context, points);
            return;
        }
        foreach (Point corner in Corners(rect))
            context.DrawEllipse(Brushes.White, SelectionPen, corner, HandleRadius, HandleRadius);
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
        SKRect mapped = place.MapRect(new SKRect(box.Left, box.Top, box.Right, box.Bottom));
        return new Rect(mapped.Left - 4, mapped.Top - 4, mapped.Width + 8, mapped.Height + 8);
    }

    static Point[] Corners(Rect r) => [r.TopLeft, r.TopRight, r.BottomRight, r.BottomLeft];

    /// <summary>The object being typed into, left off the page picture while its text box shows over it.</summary>
    public PageObject? Editing { get; private set; }

    int _editingPage = -1;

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

    /// <summary>The typing is finished: an empty new box goes again; the page draws the text.</summary>
    public void FinishEditingText(bool removeIfEmpty)
    {
        if (Editing is not { } item || _document is null) return;
        int page = _editingPage;
        Editing = null;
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
        None, Writing, Erasing, Moving, Resizing, Creating, Choosing, Panning, Pinching, PlacingText,
        // The vector tools: pulling the Path Pen's handles, Vertex Select's points, handles and box, a line's own handles.
        PenHandle, Points, PointHandle, PickingPoints, LineHandle,
    }

    Gesture _gesture;
    (int Page, Gdi.PointF At) _textAt;
    readonly Dictionary<long, Point> _touches = [];
    Point _panFrom;
    double _pinchDistance, _pinchZoom;
    Point _pinchMiddle;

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

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        Focus();
        PointerPoint point = e.GetCurrentPoint(this);
        if (e.Pointer.Type == PointerType.Touch)
        {
            _touches[e.Pointer.Id] = point.Position;
            if (_touches.Count == 2)
            {
                // A second finger: whatever the first began is let go, and the two pinch.
                CancelGesture();
                StartPinch();
                return;
            }
            if (PenOnly && PenSeen || Tool is EditTool.Hand)
            {
                StartPan(point.Position);
                e.Pointer.Capture(this);
                return;
            }
        }
        if (point.Properties.IsMiddleButtonPressed || (e.Pointer.Type == PointerType.Mouse && Tool is EditTool.Hand))
        {
            StartPan(point.Position);
            e.Pointer.Capture(this);
            return;
        }
        if (!point.Properties.IsLeftButtonPressed && e.Pointer.Type == PointerType.Mouse) return;
        if (!ToPage(point.Position, out int page, out Gdi.PointF at)) return;
        if (e.Pointer.Type == PointerType.Pen && !PenSeen)
        {
            PenSeen = true;
            PenUsed?.Invoke(this, EventArgs.Empty);
        }
        e.Pointer.Capture(this);
        bool eraserEnd = point.Properties.IsEraser;
        bool shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        if (eraserEnd || Tool is EditTool.EraseArea or EditTool.EraseStroke) StartErasing(page, at, whole: Tool == EditTool.EraseStroke && !eraserEnd);
        else if (Tool is EditTool.Select or EditTool.Lasso)
        {
            if (!StartLineHandle(point.Position, e.ClickCount) && !StartResizing(point.Position)) StartSelecting(page, at, e.ClickCount);
        }
        else if (Tool == EditTool.PenPath) PenPress(page, at, point.Position, e.ClickCount, shift);
        else if (Tool == EditTool.VertexSelect) VertexPress(page, at, point.Position, e.ClickCount, shift, e.KeyModifiers.HasFlag(KeyModifiers.Alt));
        else if (Tool == EditTool.Text)
        {
            // Placed when the pen or finger lifts: Avalonia gives a tapped control focus then, which would take it
            // straight back from the new text box.
            _gesture = Gesture.PlacingText;
            _textAt = (page, at);
        }
        else if (IsShapeTool(Tool))
        {
            if (!StartLineHandle(point.Position, e.ClickCount)) StartCreating(page, at);
        }
        else StartWriting(page, at, point.Properties.Pressure);
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        PointerPoint point = e.GetCurrentPoint(this);
        if (e.Pointer.Type == PointerType.Touch && _touches.ContainsKey(e.Pointer.Id))
        {
            _touches[e.Pointer.Id] = point.Position;
            if (_gesture == Gesture.Pinching)
            {
                PinchMove();
                return;
            }
        }
        switch (_gesture)
        {
            case Gesture.Panning:
                ScrollBy(_panFrom.X - point.Position.X, _panFrom.Y - point.Position.Y);
                _panFrom = point.Position;
                break;
            case Gesture.Writing:
                if (_snapped)
                {
                    // Snapped to a line or curve: its far end follows the pen until it lifts.
                    if (_live is not null) CurveEditing.FollowEnd(_live, ToPagePoint(_livePage, point.Position));
                    InvalidateVisual();
                    break;
                }
                // Every point the device reported since the last move, so fast writing stays smooth.
                foreach (PointerPoint step in e.GetIntermediatePoints(this)) AddPoint(step.Position, step.Properties.Pressure);
                HoldMoved(point.Position);
                InvalidateVisual();
                break;
            case Gesture.PenHandle:
                PullPenHandle(point.Position, e.KeyModifiers.HasFlag(KeyModifiers.Shift));
                break;
            case Gesture.Points:
                DragPoints(point.Position, e.KeyModifiers.HasFlag(KeyModifiers.Shift));
                break;
            case Gesture.PointHandle:
                DragPointHandle(point.Position, e.KeyModifiers.HasFlag(KeyModifiers.Shift), e.KeyModifiers.HasFlag(KeyModifiers.Alt));
                break;
            case Gesture.LineHandle:
                DragLineHandle(point.Position, e.KeyModifiers.HasFlag(KeyModifiers.Shift));
                break;
            case Gesture.PickingPoints:
                ExtendChoosing(ToPagePoint(_livePage, point.Position));
                break;
            case Gesture.None when Tool == EditTool.PenPath && _penPath.IsActive:
                // The next piece follows the pointer, dashed, until the next press puts it down.
                _penPointer = point.Position;
                InvalidateVisual();
                break;
            case Gesture.Erasing:
                Gdi.PointF to = ToPagePoint(_livePage, point.Position);
                EraseAlong(_last, to);
                _last = to;
                break;
            case Gesture.Moving:
                MoveSelection(ToPagePoint(_selectionPage, point.Position));
                break;
            case Gesture.Resizing:
                Resize(ToPagePoint(_selectionPage, point.Position));
                break;
            case Gesture.Creating:
                UpdateCreating(ToPagePoint(_livePage, point.Position), e.KeyModifiers.HasFlag(KeyModifiers.Shift));
                break;
            case Gesture.Choosing:
                ExtendChoosing(ToPagePoint(_livePage, point.Position));
                break;
        }
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        _touches.Remove(e.Pointer.Id);
        switch (_gesture)
        {
            case Gesture.Writing: FinishWriting(); break;
            case Gesture.Erasing: FinishErasing(); break;
            case Gesture.Moving: FinishMoving(); break;
            case Gesture.Resizing: FinishResizing(); break;
            case Gesture.Creating: FinishCreating(); break;
            case Gesture.Choosing: FinishChoosing(); break;
            case Gesture.PlacingText: PlaceText(_textAt.Page, _textAt.At); break;
            case Gesture.PenHandle: InvalidateVisual(); break;
            case Gesture.Points or Gesture.PointHandle: FinishPointDrag(); break;
            case Gesture.LineHandle: FinishLineHandle(); break;
            case Gesture.PickingPoints: FinishPickingPoints(); break;
        }
        if (_gesture == Gesture.Pinching && _touches.Count == 1)
        {
            // One finger left after a pinch: it carries on scrolling.
            StartPan(_touches.Values.First());
            return;
        }
        _gesture = Gesture.None;
        e.Pointer.Capture(null);
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        _touches.Remove(e.Pointer.Id);
        if (_gesture == Gesture.Writing) FinishWriting();
        else if (_gesture == Gesture.Erasing) FinishErasing();
        else if (_gesture == Gesture.Moving) FinishMoving();
        else if (_gesture == Gesture.Resizing) FinishResizing();
        else if (_gesture == Gesture.Creating) FinishCreating();
        else if (_gesture == Gesture.Choosing) FinishChoosing();
        else if (_gesture is Gesture.Points or Gesture.PointHandle) FinishPointDrag();
        else if (_gesture == Gesture.LineHandle) FinishLineHandle();
        else if (_gesture == Gesture.PickingPoints) FinishPickingPoints();
        _gesture = Gesture.None;
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        if (e.KeyModifiers.HasFlag(KeyModifiers.Control)) ZoomTo(_zoom * Math.Pow(1.15, e.Delta.Y), e.GetPosition(this));
        else if (e.KeyModifiers.HasFlag(KeyModifiers.Shift)) ScrollBy(-e.Delta.Y * 64, 0);
        else ScrollBy(-e.Delta.X * 64, -e.Delta.Y * 64);
        e.Handled = true;
    }

    void CancelGesture()
    {
        if (_gesture == Gesture.Writing)
        {
            _live = null;
            _snapped = false;
            _holdTimer.Stop();
            InvalidateVisual();
        }
        else if (_gesture == Gesture.Erasing) FinishErasing();
        else if (_gesture == Gesture.Moving) FinishMoving();
        _gesture = Gesture.None;
    }

    void StartPan(Point at)
    {
        _gesture = Gesture.Panning;
        _panFrom = at;
    }

    void StartPinch()
    {
        Point[] points = [.. _touches.Values.Take(2)];
        _pinchDistance = Math.Max(1, Distance(points[0], points[1]));
        _pinchZoom = _zoom;
        _pinchMiddle = (points[0] + points[1]) / 2;
        _gesture = Gesture.Pinching;
    }

    void PinchMove()
    {
        Point[] points = [.. _touches.Values.Take(2)];
        if (points.Length < 2) return;
        Point middle = (points[0] + points[1]) / 2;
        ScrollBy(_pinchMiddle.X - middle.X, _pinchMiddle.Y - middle.Y);
        _pinchMiddle = middle;
        ZoomTo(_pinchZoom * Distance(points[0], points[1]) / _pinchDistance, middle);
    }

    static double Distance(Point a, Point b) => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));

    // Writing ----------------------------------------------------------------------------------------------

    void StartWriting(int page, Gdi.PointF at, float pressure)
    {
        if (_selection.Count > 0) ClearSelection();
        _live = ToolStyles.Create(EditTool.Draw);
        _live.Strokes = [[at]];
        _live.Pressures = [[Pressure(pressure)]];
        _livePage = page;
        _last = at;
        _gesture = Gesture.Writing;
        StartHold();
        InvalidateVisual();
    }

    // A mouse reports no pressure (or a flat half); a pen's is kept, at least a little, so a light touch still shows.
    static float Pressure(float pressure) => pressure <= 0 ? 0.5f : Math.Clamp(pressure, 0.05f, 1);

    void AddPoint(Point position, float pressure)
    {
        if (_live is null) return;
        Gdi.PointF at = ToPagePoint(_livePage, position);
        // Points closer than a fraction of a point add nothing but weight to the file.
        if (ShapeGeometry.Distance(at, _last) < 0.25f / (float)Math.Max(0.5, _zoom)) return;
        _live.Strokes[0].Add(at);
        _live.Pressures[0].Add(Pressure(pressure));
        _last = at;
    }

    void FinishWriting()
    {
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
            BeforeChange?.Invoke(this, EventArgs.Empty);
            _document.Pages[_livePage].Objects.Add(item);
            Done(_livePage);
            return;
        }
        // A tap leaves a dot: a stroke of one point is given a second one beside it.
        if (item.Strokes[0].Count == 1)
        {
            Gdi.PointF dot = item.Strokes[0][0];
            item.Strokes[0].Add(new Gdi.PointF(dot.X + 0.1f, dot.Y));
            item.Pressures[0].Add(item.Pressures[0][0]);
        }
        item.FitToStrokes();
        BeforeChange?.Invoke(this, EventArgs.Empty);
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
        float radius = _eraseWhole ? (float)(6 / _zoom) : EraserSize / 2;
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
                BeforeChange?.Invoke(this, EventArgs.Empty);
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
        for (int i = objects.Count - 1; i >= 0; i--)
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

    static readonly IPen LoopPen = new Pen(new SolidColorBrush(Color.FromRgb(0x25, 0x63, 0xEB)), 1.2, new DashStyle([4, 3], 0));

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
        float dx = to.X - _moveFrom.X, dy = to.Y - _moveFrom.Y;
        if (!_changeStarted)
        {
            // A small slip of the finger isn't a move.
            if (Math.Abs(dx) * _zoom < 4 && Math.Abs(dy) * _zoom < 4) return;
            BeforeChange?.Invoke(this, EventArgs.Empty);
            _changeStarted = true;
            _moving.AddRange(_selection);
            PageChanged(_selectionPage);
        }
        foreach (PageObject item in _selection) item.Offset(dx, dy);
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
        _moving.Clear();
        Done(_selectionPage);
    }

    // Resizing ---------------------------------------------------------------------------------------------

    readonly List<(PageObject Item, PageObject Was)> _resizeFrom = [];
    Gdi.RectangleF _resizeBox;
    Gdi.PointF _resizeAnchor;

    /// <summary>Starts resizing when the press is on one of the selection's corner handles.</summary>
    bool StartResizing(Point at)
    {
        if (SelectionBox() is not { } rect || _selection.All(item => item.Locked)) return false;
        Point[] corners = Corners(rect);
        int corner = Array.FindIndex(corners, c => Math.Abs(c.X - at.X) <= HandleRadius + 4 && Math.Abs(c.Y - at.Y) <= HandleRadius + 4);
        if (corner < 0) return false;
        _resizeBox = _selection.Select(ShapeGeometry.VisibleBounds).Aggregate(Gdi.RectangleF.Union);
        // The corner opposite the one held stays where it is.
        Gdi.RectangleF b = _resizeBox;
        _resizeAnchor = corner switch
        {
            0 => new Gdi.PointF(b.Right, b.Bottom),
            1 => new Gdi.PointF(b.Left, b.Bottom),
            2 => new Gdi.PointF(b.Left, b.Top),
            _ => new Gdi.PointF(b.Right, b.Top),
        };
        _resizeFrom.Clear();
        _resizeFrom.AddRange(_selection.Select(item => (item, item.Clone())));
        _changeStarted = false;
        _gesture = Gesture.Resizing;
        return true;
    }

    void Resize(Gdi.PointF to)
    {
        if (!_changeStarted)
        {
            BeforeChange?.Invoke(this, EventArgs.Empty);
            _changeStarted = true;
            _moving.AddRange(_selection);
            PageChanged(_selectionPage);
        }
        Gdi.RectangleF b = _resizeBox;
        float width = Math.Max(2, Math.Abs(to.X - _resizeAnchor.X)), height = Math.Max(2, Math.Abs(to.Y - _resizeAnchor.Y));
        float sx = width / Math.Max(0.01f, b.Width), sy = height / Math.Max(0.01f, b.Height);
        float left = to.X < _resizeAnchor.X ? _resizeAnchor.X - width : _resizeAnchor.X, top = to.Y < _resizeAnchor.Y ? _resizeAnchor.Y - height : _resizeAnchor.Y;
        Gdi.PointF Map(Gdi.PointF p) => new(left + (p.X - b.X) * sx, top + (p.Y - b.Y) * sy);
        foreach (var (item, was) in _resizeFrom)
        {
            item.Bounds = was.Bounds;
            item.Strokes = [.. was.Strokes.Select(stroke => stroke.ToList())];
            item.Erased = [.. was.Erased.Select(stroke => stroke.ToList())];
            item.ErasedWidths = [.. was.ErasedWidths];
            if (!ShapeGeometry.TurnsAsBox(item.Kind) && item.Strokes.Count > 0)
            {
                EditorGeometry.Transform(item, new SKMatrix(sx, 0, left - b.X * sx, 0, sy, top - b.Y * sy, 0, 0, 1));
                continue;
            }
            Gdi.PointF topLeft = Map(was.Bounds.Location), bottomRight = Map(new Gdi.PointF(was.Bounds.Right, was.Bounds.Bottom));
            item.Bounds = Gdi.RectangleF.FromLTRB(topLeft.X, topLeft.Y, bottomRight.X, bottomRight.Y);
            if (item.Kind == MarkKind.Text) TextChanged(item);
        }
        InvalidateVisual();
    }

    void FinishResizing()
    {
        _gesture = Gesture.None;
        _resizeFrom.Clear();
        if (!_changeStarted) return;
        _moving.Clear();
        Done(_selectionPage);
    }

    // Shapes, lines and text ---------------------------------------------------------------------------------

    public static bool IsShapeTool(EditTool tool) => tool is EditTool.Rectangle or EditTool.Ellipse or EditTool.Triangle or EditTool.SemiCircle
        or EditTool.Pie or EditTool.Heart or EditTool.Star or EditTool.Parallelogram or EditTool.Line or EditTool.Arrow or EditTool.Curve;

    Gdi.PointF _createFrom;

    void StartCreating(int page, Gdi.PointF at)
    {
        ClearSelection();
        _live = ToolStyles.Create(Tool);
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
        BeforeChange?.Invoke(this, EventArgs.Empty);
        _document.Pages[_livePage].Objects.Add(item);
        Done(_livePage);
        // What was just drawn is chosen, to move or resize straight away.
        _selection.Clear();
        _selection.Add(item);
        _selectionPage = _livePage;
        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Places a new text box where the page was tapped and starts typing into it.</summary>
    void PlaceText(int page, Gdi.PointF at)
    {
        if (_document is null) return;
        // Tapping a text box that is there already types into that one.
        foreach (PageObject existing in Enumerable.Reverse(_document.Pages[page].Objects))
            if (existing is { Kind: MarkKind.Text, Hidden: false, Locked: false } && existing.Bounds.Contains(at))
            {
                BeforeChange?.Invoke(this, EventArgs.Empty);
                EditText(page, existing);
                return;
            }
        PageObject item = ToolStyles.Create(EditTool.Text);
        PageEntry entry = _document.Pages[page];
        item.Offset(at.X - item.X, at.Y - item.Y - item.Height / 2);
        item.Offset(Math.Min(0, entry.Width - item.X - item.Width), Math.Max(0, -item.Y));
        BeforeChange?.Invoke(this, EventArgs.Empty);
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
        BeforeChange?.Invoke(this, EventArgs.Empty);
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
        BeforeChange?.Invoke(this, EventArgs.Empty);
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
        BeforeChange?.Invoke(this, EventArgs.Empty);
        foreach (PageObject item in _selection) _document.Pages[_selectionPage].Objects.Remove(item);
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
