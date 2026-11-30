using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using Sheaf.Core;
using Sheaf.Core.Editing;
using Sheaf.Ui;
using Sheaf.Ui.Controls;
using FormField = Sheaf.Core.Editing.FormField;

namespace Sheaf.Pages.Document;

internal enum AlignEdge { Left, Centre, Right, Top, Middle, Bottom }

internal enum EditTool
{
    Select, Hand,
    Text, Rectangle, Ellipse, Line, Arrow, Draw, Image,
    Highlight, Underline, Strikeout, Note,
    Signature, Date, Check, Cross,
    RedactRectangle, RedactEllipse, RedactFreeform, RedactText,
    Triangle, SemiCircle, Pie, Curve, SelectText, LiftRectangle, LiftFreeform,
    Heart, Star, Parallelogram,
    EraseArea, EraseStroke, LiftPen, VertexSelect, PenPath, Zoom, Lasso,
}

/// <summary>
/// The document as one column of pages: renders them at the current zoom off the UI thread, draws the objects
/// on top, and lets people select, move, resize and create objects with the current tool. Every change goes
/// through <see cref="BeginChange"/> so the owner can keep an undo step.
/// </summary>
internal sealed class DocumentCanvas : Panel
{
    const int PageGap = 20, PageMargin = 28, HandleSize = 8, HitTolerance = 5, WheelStep = 72, LineStep = 48;
    static readonly float[] ZoomSteps = [0.25f, 0.33f, 0.5f, 0.67f, 0.75f, 0.9f, 1f, 1.1f, 1.25f, 1.5f, 1.75f, 2f, 2.5f, 3f, 4f];
    static List<PageObject> _clipboard = [];
    // Copied objects stay in the app; the clipboard gets a mark saying so (with a stamp to tell copies apart), so
    // pasting knows whether what is there now is Sheaf's or something copied in another app since.
    const string ClipboardMark = "Sheaf.PageObjects";
    static string _clipboardStamp = "";

    readonly List<RectangleF> _pages = [];
    readonly List<PageObject> _selection = [];
    /// <summary>Renders that failed, so the loop doesn't ask for them again and again.</summary>
    readonly HashSet<(int Source, int Page, int Width)> _failedRenders = [];
    CancellationTokenSource _renderCancel = new();
    bool _rendering, _renderAgain, _fitWidth = true, _spaceDown, _changeStarted, _relayoutQueued;
    float _zoom = 1f;
    int _currentPage, _selectionPage = -1;

    // Interaction state
    enum Drag { None, Pan, Move, Resize, Create, Marquee, Text, Rotate, Erase, PenHandle, Points, PointHandle, ResizeMany, ZoomScrub, Lasso, MathMove, MathTurn, MathPencil }

    // Scrubby zoom: the zoom when the press began, and whether the pointer has moved far enough to be dragging.
    float _scrubFrom;
    bool _scrubbed;

    // Resizing several objects at once: each as it was when the drag began, and the box round them all then.
    List<(PageObject Item, PageObject Was)>? _manyFrom;
    RectangleF _manyBox;
    Drag _drag;

    // Turning with the round handle: about the object's middle, from the angle the drag started at.
    PointF _turnCentre;
    double _turnFrom;
    float _turnStart;
    // The object as it was when a resize began, for resizing it in its own (turned) frame.
    PageObject? _resizeOriginal;
    // A curve's point picked by clicking its handle: Delete takes it out. A click on a curve already chosen adds one.
    int _activePoint = -1;
    bool _pressOnChosen;

    /// <summary>A stretch of a highlighter stroke: across text (from one point to another) or free (a path).</summary>
    sealed class HighlightRun(bool text, PointF from)
    {
        public bool Text { get; } = text;
        public PointF From { get; } = from;
        public PointF To { get; set; } = from;
        public List<PointF> Path { get; } = [from];
    }

    List<HighlightRun>? _marking;

    // Text picked with the Select Text tool: its page, the ends of the drag, and a box per line.
    (int Page, PointF From, PointF To, IReadOnlyList<RectangleF> Lines)? _textPick;

    /// <summary>A point placed with a pen tool, and the handles dragged out of it (on the point when it was only clicked).</summary>
    sealed class PenPoint(PointF at)
    {
        public PointF At { get; } = at;
        public PointF In { get; set; } = at;
        public PointF Out { get; set; } = at;
    }

    // Drawing a path, or the outline of an area to lift, with a pen tool: the points placed so far (all on one
    // page), whether it lifts, where the pointer is, and an id so a grainy pen looks the same while it is drawn.
    List<PenPoint>? _penPath;
    int _penPage;
    bool _penLifts;
    Point? _penPointer;
    Guid _penId;

    // Vertex Select: the points picked on the object being edited (by stroke and place), the handle a drag holds,
    // whether Alt pulls new handles out of a point, the object as the drag found it, and the object under the pointer.
    readonly HashSet<(int Stroke, int Index)> _anchors = [];
    (int Index, bool Out)? _heldHandle;
    bool _pullingHandles, _handleSmooth, _marqueePoints;
    PageObject? _pointsFrom;
    (PageObject Item, int Page)? _vertexHover;
    ((int Stroke, int Index) From, (int Stroke, int Index) To, float T, PointF At)? _menuPiece;

    // Where the last pen stroke and the last pass of the eraser ended, for Shift and a click to go on in a straight line.
    (int Page, PointF Point)? _lastInk, _lastErase;

    // Erasing: the eraser's size across, in points, where the pointer is (to draw the eraser there), and the path
    // being rubbed on each object during one drag.
    public float EraserSize { get; set; } = 16;
    Point? _eraserAt;
    readonly Dictionary<PageObject, List<PointF>> _rubbing = [];
    bool _erased;

    // A pen stroke held still turns into the shape it looks like.
    const int HoldToSnapMs = 500;
    readonly System.Windows.Forms.Timer _holdTimer = new() { Interval = HoldToSnapMs };
    Point _holdAnchor;
    bool _snapped;

    // The pressure of a stylus, read from the pointer messages that come before the mouse ones.
    float _penPressure = 1;
    long _penAt = long.MinValue / 2;
    Rectangle? _marquee;
    bool _marqueeAdds;

    // Picking a colour from the page: what gets it, a picture of the view to read colours from, and where the pointer is.
    Action<Color>? _picking;
    Bitmap? _pickView;
    (Point Scroll, float Zoom, Size Size) _pickViewOf;
    Point? _pickAt;
    bool _hideSelection;

    // Style changes made while one slider is open share an undo step.
    object? _session;
    Point _pressScreen, _panOrigin;
    PointF _pressPage, _lastPage;
    int _dragPage = -1, _handle = -1;
    RectangleF _resizeStart;
    PageObject? _creating;
    RichTextBox? _editor;
    PageObject? _editing;
    bool _editingIsNew;
    Font? _editorFont;
    EditTool _tool;

    public DocumentCanvas()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
        AutoScroll = true;
        TabStop = true;
        AccessibleRole = AccessibleRole.Document;
        AccessibleName = "Page area";
        Theme.Changed += (_, _) => { NativeTheme(); Invalidate(); };
        _holdTimer.Tick += (_, _) => SnapHeldStroke();
    }

    public EditDocument? Document { get; private set; }
    public PageRenderer? Renderer { get; private set; }

    /// <summary>Creates the object a tool draws, in the current style.</summary>
    public Func<EditTool, PageObject>? NewObject { get; set; }

    /// <summary>Asks for the bytes of an image to place, or null when cancelled.</summary>
    public Func<byte[]?>? PickImage { get; set; }

    /// <summary>Supplies the signature to place, or null when none is set up yet.</summary>
    public Func<PageObject?>? CurrentSignature { get; set; }

    public event EventHandler? BeforeChange;
    public event EventHandler? Changed;
    public event EventHandler? SelectionChanged;
    public event EventHandler? ViewChanged;

    /// <summary>The "Add Page" sheet after the last page was clicked or written on: a page should be added there now.</summary>
    public event EventHandler? AddPageRequested;

    // Where the "Add Page" sheet sits in the scrolled content, when there is one.
    RectangleF? _ghost;
    bool _showAddPage;

    /// <summary>
    /// Shows a blank sheet after the last page, as the next page of a notebook: clicking it or starting to write on it
    /// adds the page, and the writing carries on there.
    /// </summary>
    public bool ShowAddPage
    {
        get => _showAddPage;
        set
        {
            if (_showAddPage == value) return;
            _showAddPage = value;
            Relayout();
            Invalidate();
        }
    }

    /// <summary>Whether a drag is under way (a stroke, a move, a pan), so the document shouldn't be saved mid-gesture.</summary>
    public bool IsInteracting => _drag != Drag.None || _editor is not null;
    public event EventHandler? ToolFinished;

    /// <summary>Something was placed with a one-click tool (a note, a signature, a tick).</summary>
    public event EventHandler<PageObject>? Placed;

    /// <summary>A form field was clicked while fields are shown.</summary>
    public event EventHandler<FormField>? FieldClicked;

    /// <summary>
    /// The boxes of the text between two points of a page, line by line, for marking text; null when the page
    /// has no text there (or its text isn't read yet).
    /// </summary>
    public Func<int, PointF, PointF, IReadOnlyList<RectangleF>?>? SelectText { get; set; }

    /// <summary>The text between two points of a page, line by line, for copying; null when there is none.</summary>
    public Func<int, PointF, PointF, string?>? TextBetween { get; set; }

    /// <summary>Whether a point of a page is on its text, for the highlighter to follow the lines.</summary>
    public Func<int, PointF, bool>? IsOverText { get; set; }

    /// <summary>A sharp render of a page for lifting part of it, or null for a blank page.</summary>
    public Func<PageEntry, int, Task<Bitmap?>>? RenderForLift { get; set; }

    /// <summary>Draws redaction marks as they will look once applied, instead of hatched.</summary>
    public bool PreviewRedactions
    {
        get => field;
        set { field = value; Invalidate(); }
    }

    /// <summary>Tints the PDF's form fields and lets clicks reach them (Fill &amp; Sign).</summary>
    public bool ShowFields
    {
        get => field;
        set { field = value; Invalidate(); }
    }

    public EditTool Tool
    {
        get => _tool;
        set
        {
            CommitTextEdit();
            // A path being drawn is kept when another tool is picked; an outline for lifting is dropped.
            if (_penPath is not null)
            {
                if (_penLifts) _penPath = null;
                else FinishPenPath(closed: false);
            }
            _tool = value;
            _anchors.Clear();
            _vertexHover = null;
            if (value is not (EditTool.Select or EditTool.VertexSelect or EditTool.Lasso)) ClearSelection();
            if (_textPick is not null) { _textPick = null; InvalidateOverlay(); }
            UpdateCursor(null);
        }
    }

    public IReadOnlyList<PageObject> Selection => _selection;

    public int SelectionPage => _selectionPage;

    public int CurrentPage => _currentPage;

    public float Zoom => _zoom;

    public bool IsEditingText => _editor is not null;

    /// <summary>The text box being typed in, new or not.</summary>
    public PageObject? EditingObject => _editor is null ? null : _editing;

    /// <summary>
    /// Controls that style the text being typed (the style bar): using them keeps the text box open, so a word
    /// can be picked and made bold.
    /// </summary>
    public Control? EditingTools { get; set; }

    public void Load(EditDocument document, PageRenderer renderer)
    {
        Document = document;
        Renderer = renderer;
        _selection.Clear();
        Relayout();
        Invalidate();
        RequestRender();
    }

    /// <summary>The model was replaced or reordered (undo, page edits): keep the scroll position, drop the selection.</summary>
    public void Reload(EditDocument document, bool keepOffset = false)
    {
        CommitTextEdit();
        Document = document;
        _selection.Clear();
        _anchors.Clear();
        _selectionPage = -1;
        float anchor = DocumentFraction();
        int offset = -AutoScrollPosition.Y;
        Relayout();
        AutoScrollPosition = new Point(-AutoScrollPosition.X, keepOffset ? offset : (int)(anchor * AutoScrollMinSize.Height));
        AfterScroll();
        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    // Zoom and navigation -----------------------------------------------------------------------

    public bool CanZoomIn => _zoom < ZoomSteps[^1] - 0.001f;
    public bool CanZoomOut => _zoom > ZoomSteps[0] + 0.001f;

    public void ZoomIn() => SetZoom(ZoomSteps.FirstOrDefault(step => step > _zoom + 0.001f, ZoomSteps[^1]), false);
    public void ZoomOut() => SetZoom(ZoomSteps.LastOrDefault(step => step < _zoom - 0.001f, ZoomSteps[0]), false);
    public void FitWidth() => SetZoom(_zoom, true);

    /// <summary>Zooms to a typed percentage, within what the view can show (25 to 400 %).</summary>
    public void ZoomTo(float percent) => SetZoom(Math.Clamp(percent / 100f, ZoomSteps[0], ZoomSteps[^1]), false);

    public static int MinimumZoom => (int)Math.Round(ZoomSteps[0] * 100);

    public static int MaximumZoom => (int)Math.Round(ZoomSteps[^1] * 100);

    /// <summary>
    /// Zooms to <paramref name="zoom"/> keeping the point of the page under <paramref name="at"/> where it is on
    /// screen, as a magnifier does.
    /// </summary>
    void ZoomAt(float zoom, Point at)
    {
        if (Document is null || _pages.Count == 0) return;
        CommitTextEdit();
        int page = ToPage(at, out int over, out _) ? over : _currentPage;
        PointF point = ToPagePointFree(page, at);
        _zoom = Math.Clamp(zoom, ZoomSteps[0], ZoomSteps[^1]);
        _fitWidth = false;
        Relayout();
        PointF now = ToScreen(page, point);
        AutoScrollPosition = new Point((int)(-AutoScrollPosition.X + now.X - at.X), (int)(-AutoScrollPosition.Y + now.Y - at.Y));
        AfterScroll();
    }

    float NextZoom(bool closer) => closer ? ZoomSteps.FirstOrDefault(step => step > _zoom + 0.001f, ZoomSteps[^1]) : ZoomSteps.LastOrDefault(step => step < _zoom - 0.001f, ZoomSteps[0]);

    void SetZoom(float zoom, bool fitWidth)
    {
        CommitTextEdit();
        float anchor = DocumentFraction();
        _zoom = zoom;
        _fitWidth = fitWidth;
        Relayout();
        AutoScrollPosition = new Point(Math.Max(0, (AutoScrollMinSize.Width - ClientSize.Width) / 2), Math.Max(0, (int)(anchor * AutoScrollMinSize.Height)));
        AfterScroll();
    }

    float DocumentFraction() => AutoScrollMinSize.Height == 0 ? 0 : (float)-AutoScrollPosition.Y / AutoScrollMinSize.Height;

    public void GoToPage(int index)
    {
        if (index < 0 || index >= _pages.Count) return;
        AutoScrollPosition = new Point(-AutoScrollPosition.X, Math.Max(0, (int)_pages[index].Top - Px(PageGap)));
        AfterScroll();
    }

    void ScrollBy(int dy)
    {
        AutoScrollPosition = new Point(-AutoScrollPosition.X, Math.Max(0, -AutoScrollPosition.Y + dy));
        AfterScroll();
    }

    void AfterScroll()
    {
        DropBackdrop();
        PositionEditor();
        // Windows has already moved what was on screen and asks for only the strip that came into view. The rest is
        // drawn again only when something stays put on screen while the pages move: a ruler, the eraser, the loupe.
        if (PinnedToScreen) InvalidateOverlay();
        UpdateCurrentPage();
        RequestRender();
    }

    bool PinnedToScreen => _math.Shown != MathTool.None || _eraserAt is not null || _picking is not null || _readout is not null
        || _penPath is not null || _marquee is not null || _lasso is not null || _drag != Drag.None;

    // Layout ------------------------------------------------------------------------------------

    int Px(int logical) => LogicalToDeviceUnits(logical);

    float PixelsPerPoint => _zoom * DeviceDpi / 72f;

    void Relayout()
    {
        DropBackdrop();
        // The pages move or change (another zoom, an undo, a new paper), so all of the view is drawn again: a scroll
        // alone no longer draws it all, and its position may not even change.
        Invalidate();
        _pages.Clear();
        if (Document is null || Document.Pages.Count == 0)
        {
            AutoScrollMinSize = Size.Empty;
            return;
        }
        var sizes = Document.Pages.Select(PagePainter.DisplaySize).ToList();
        // The width left once the vertical scroll bar shows, which it does whenever the pages are taller than the view.
        int available = ClientSize.Width - (VerticalScroll.Visible ? 0 : SystemInformation.VerticalScrollBarWidth);
        if (_fitWidth)
        {
            float widest = sizes.Max(size => size.Width) * DeviceDpi / 72f;
            _zoom = Math.Clamp((available - 2 * Px(PageMargin)) / widest, ZoomSteps[0], ZoomSteps[^1]);
        }
        float ppp = PixelsPerPoint;
        float totalHeight = sizes.Sum(size => size.Height * ppp) + (sizes.Count - 1) * Px(PageGap) + 2 * Px(PageMargin);
        if (totalHeight <= ClientSize.Height && !VerticalScroll.Visible) available = ClientSize.Width;
        int contentWidth = (int)(sizes.Max(size => size.Width) * ppp) + 2 * Px(PageMargin);
        if (_fitWidth) contentWidth = Math.Min(contentWidth, available);
        int column = Math.Max(contentWidth, available);
        float y = Px(PageMargin);
        foreach (SizeF size in sizes)
        {
            float width = size.Width * ppp, height = size.Height * ppp;
            // Whole pixels, so a page drawn at its rendered size lands on the pixel grid and stays sharp.
            _pages.Add(new RectangleF(MathF.Round((column - width) / 2), MathF.Round(y), width, height));
            y += height + Px(PageGap);
        }
        // The next sheet, the size of the last page, where the new page will appear.
        _ghost = null;
        if (_showAddPage)
        {
            RectangleF last = _pages[^1];
            _ghost = new RectangleF(last.X, MathF.Round(y), last.Width, last.Height);
            y += last.Height + Px(PageGap);
        }
        AutoScrollMinSize = new Size(contentWidth, (int)(y - Px(PageGap) + Px(PageMargin)));
        ViewChanged?.Invoke(this, EventArgs.Empty);
    }

    RectangleF ScreenRect(int page)
    {
        RectangleF rect = _pages[page];
        rect.Offset(AutoScrollPosition.X, AutoScrollPosition.Y);
        return rect;
    }

    protected override void OnClientSizeChanged(EventArgs e)
    {
        base.OnClientSizeChanged(e);
        // Scroll bars appearing change the client size while the layout sets them; lay out again afterwards.
        if (Document is null || _relayoutQueued || !IsHandleCreated) return;
        _relayoutQueued = true;
        BeginInvoke(() => { if (_relayoutQueued) RelayoutAfterResize(); });
    }

    /// <summary>Lays the pages out now for a size change still waiting to be handled.</summary>
    public void SettleLayout()
    {
        if (_relayoutQueued && Visible) RelayoutAfterResize();
    }

    void RelayoutAfterResize()
    {
        _relayoutQueued = false;
        if (Document is null) return;
        float anchor = DocumentFraction();
        Relayout();
        AutoScrollPosition = new Point(-AutoScrollPosition.X, (int)(anchor * AutoScrollMinSize.Height));
        AfterScroll();
    }

    protected override void OnScroll(ScrollEventArgs se)
    {
        base.OnScroll(se);
        AfterScroll();
    }

    (int First, int Last) VisibleRange(int extra = 0)
    {
        float top = -AutoScrollPosition.Y, bottom = top + ClientSize.Height;
        int first = _pages.FindIndex(page => page.Bottom >= top);
        if (first < 0) return (0, -1);
        int last = _pages.FindLastIndex(page => page.Top <= bottom);
        return (Math.Max(0, first - extra), Math.Min(_pages.Count - 1, Math.Max(first, last) + extra));
    }

    void UpdateCurrentPage()
    {
        float probe = -AutoScrollPosition.Y + ClientSize.Height / 3f;
        int page = _pages.FindIndex(rect => rect.Bottom + Px(PageGap) >= probe);
        page = page < 0 ? Math.Max(0, _pages.Count - 1) : page;
        if (page == _currentPage) return;
        _currentPage = page;
        ViewChanged?.Invoke(this, EventArgs.Empty);
        Announce($"Page {page + 1} of {_pages.Count}");
    }

    Matrix PageMatrix(int page) => PagePainter.Transform(Document!.Pages[page], ScreenRect(page));

    /// <summary>The page under a screen point and the point in that page's coordinates.</summary>
    bool ToPage(Point screen, out int page, out PointF point)
    {
        page = -1;
        point = default;
        if (Document is null) return false;
        for (int i = 0; i < _pages.Count; i++)
        {
            if (!ScreenRect(i).Contains(screen)) continue;
            page = i;
            point = ToPagePoint(i, screen);
            return true;
        }
        return false;
    }

    /// <summary>A screen point in a page's coordinates, even when it is off the page.</summary>
    PointF ToPagePointFree(int page, PointF screen)
    {
        using Matrix matrix = PageMatrix(page);
        matrix.Invert();
        PointF[] points = [screen];
        matrix.TransformPoints(points);
        return points[0];
    }

    PointF ToPagePoint(int page, Point screen)
    {
        using Matrix matrix = PageMatrix(page);
        matrix.Invert();
        PointF[] points = [screen];
        matrix.TransformPoints(points);
        PageEntry entry = Document!.Pages[page];
        return new PointF(Math.Clamp(points[0].X, 0, entry.Width), Math.Clamp(points[0].Y, 0, entry.Height));
    }

    RectangleF ToScreen(int page, RectangleF rect)
    {
        using Matrix matrix = PageMatrix(page);
        PointF[] corners = [new(rect.Left, rect.Top), new(rect.Right, rect.Bottom)];
        matrix.TransformPoints(corners);
        return RectangleF.FromLTRB(Math.Min(corners[0].X, corners[1].X), Math.Min(corners[0].Y, corners[1].Y),
            Math.Max(corners[0].X, corners[1].X), Math.Max(corners[0].Y, corners[1].Y));
    }

    PointF ToScreen(int page, PointF point)
    {
        using Matrix matrix = PageMatrix(page);
        PointF[] points = [point];
        matrix.TransformPoints(points);
        return points[0];
    }

    // Rendering ---------------------------------------------------------------------------------

    int RenderWidth(int page) => Math.Max(1, (int)(Document!.Pages[page].Width * PixelsPerPoint));

    void RequestRender()
    {
        if (_rendering) { _renderAgain = true; return; }
        _ = RenderLoopAsync();
    }

    async Task RenderLoopAsync()
    {
        _rendering = true;
        try
        {
            do
            {
                _renderAgain = false;
                while (NextPageToRender() is int page && Renderer is { } renderer && Document is { } document)
                {
                    CancellationToken cancel = _renderCancel.Token;
                    PageEntry entry = document.Pages[page];
                    int width = RenderWidth(page);
                    try { await renderer.RenderAsync(entry, width, cancel); }
                    catch (ToolException) { _failedRenders.Add((entry.Source, entry.SourcePage, width)); }
                    if (cancel.IsCancellationRequested) break;
                    DropBackdrop();
                    Invalidate();
                }
            } while (_renderAgain);
        }
        catch (OperationCanceledException) { }
        finally { _rendering = false; }
    }

    int? NextPageToRender()
    {
        if (Document is null || Renderer is null) return null;
        var (first, last) = VisibleRange(extra: 1);
        foreach (int page in Enumerable.Range(first, Math.Max(0, last - first + 1)).OrderBy(p => Math.Abs(p - _currentPage)))
        {
            PageEntry entry = Document.Pages[page];
            int width = RenderWidth(page);
            if (!Renderer.HasRender(entry, width) && !_failedRenders.Contains((entry.Source, entry.SourcePage, width))) return page;
        }
        return null;
    }

    // While something is being drawn, the view behind it as it was when the drawing began.
    Bitmap? _backdrop;

    void DropBackdrop()
    {
        _backdrop?.Dispose();
        _backdrop = null;
    }

    // The pages in view as last drawn, objects and all, so scrolling, pointing and dragging move pictures of them
    // instead of drawing every stroke again (a page of handwriting is thousands of lines, tens of milliseconds to draw).
    // Anything that changes what is on the pages lets them go; what only changes what goes over them keeps them.
    sealed record PagePicture(Bitmap Bitmap, PageEntry Entry, Bitmap? Render, SizeF Size, PointF Offset, PageObject? Editing, bool Redactions, bool Lifted);
    readonly Dictionary<int, PagePicture> _pictures = [];
    bool _keepPictures;
    const long MaxPicturePixels = 16_000_000;

    protected override void OnInvalidated(InvalidateEventArgs e)
    {
        // While objects are carried, turned or resized, they are drawn over pictures taken without them, so moving
        // them leaves the pictures as they are.
        if (!_keepPictures && !Lifting) DropPictures();
        base.OnInvalidated(e);
    }

    /// <summary>Draws again what goes over the pages (a pointer ring, a loop, a box, the selection), keeping their pictures.</summary>
    void InvalidateOverlay(Rectangle? area = null)
    {
        _keepPictures = true;
        try
        {
            if (area is { } part) Invalidate(part);
            else Invalidate();
        }
        finally { _keepPictures = false; }
    }

    /// <summary>The chosen objects are being dragged, turned or resized: drawn over the pages rather than in them.</summary>
    bool Lifting => _changeStarted && _selection.Count > 0 && _selectionPage >= 0 && _selectionPage < _pages.Count
        && _drag is Drag.Move or Drag.Resize or Drag.ResizeMany or Drag.Rotate or Drag.Points or Drag.PointHandle;

    void DropPictures()
    {
        foreach (PagePicture picture in _pictures.Values) picture.Bitmap.Dispose();
        _pictures.Clear();
    }

    /// <summary>A page and its objects, from its picture when nothing has changed since it was taken.</summary>
    void DrawPageFast(Graphics g, int index, PageEntry entry, Bitmap? render, RectangleF rect)
    {
        var whole = new PointF(MathF.Floor(rect.X), MathF.Floor(rect.Y));
        var offset = new PointF(rect.X - whole.X, rect.Y - whole.Y);
        int width = (int)Math.Ceiling(rect.Width + offset.X), height = (int)Math.Ceiling(rect.Height + offset.Y);
        bool lifted = Lifting && index == _selectionPage;
        bool Include(PageObject item) => item != _editing && !(lifted && _selection.Contains(item));
        bool hasPicture = _pictures.TryGetValue(index, out PagePicture? kept) && kept.Entry == entry && kept.Render == render && kept.Size == rect.Size
            && kept.Offset == offset && kept.Editing == _editing && kept.Redactions == PreviewRedactions && kept.Lifted == lifted;
        // A sliver of a page scrolling into view is drawn as it is, only what lies in it; the picture of the whole
        // page waits until most of it is asked for.
        RectangleF asked = RectangleF.Intersect(g.ClipBounds, rect);
        bool sliver = !hasPicture && asked.Width * asked.Height < 0.3f * rect.Width * rect.Height;
        if (entry.Objects.Count == 0 || width <= 0 || height <= 0 || (long)width * height > MaxPicturePixels || sliver)
        {
            PagePainter.DrawPage(g, entry, render, rect, Include, PreviewRedactions);
            return;
        }
        if (!_pictures.TryGetValue(index, out PagePicture? picture) || picture.Entry != entry || picture.Render != render || picture.Size != rect.Size
            || picture.Offset != offset || picture.Editing != _editing || picture.Redactions != PreviewRedactions || picture.Lifted != lifted)
        {
            picture?.Bitmap.Dispose();
            var bitmap = new Bitmap(width, height, PixelFormat.Format32bppPArgb);
            using (Graphics page = Graphics.FromImage(bitmap))
                PagePainter.DrawPage(page, entry, render, new RectangleF(offset, rect.Size), Include, PreviewRedactions);
            picture = new PagePicture(bitmap, entry, render, rect.Size, offset, _editing, PreviewRedactions, lifted);
            _pictures[index] = picture;
        }
        // Only the part asked for is copied: a ring moving over the page needs a few hundred pixels, not the page.
        var place = new Rectangle((int)whole.X, (int)whole.Y, width, height);
        Rectangle part = Rectangle.Intersect(place, Rectangle.Ceiling(g.ClipBounds));
        if (part.IsEmpty) return;
        GraphicsState state = g.Save();
        g.InterpolationMode = InterpolationMode.NearestNeighbor;
        g.PixelOffsetMode = PixelOffsetMode.Half;
        g.DrawImage(picture.Bitmap, part, part.X - place.X, part.Y - place.Y, part.Width, part.Height, GraphicsUnit.Pixel);
        g.Restore(state);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        if (Document is null || Renderer is null)
        {
            g.Clear(Theme.Current.Canvas);
            return;
        }
        // Nothing else changes while a stroke or shape is drawn, so the pages and everything on them are drawn once,
        // when it begins, and copied for each frame after: a page full of handwriting doesn't slow the pen down.
        if (_drag == Drag.Create && _creating is not null && ClientSize is { Width: > 0, Height: > 0 } size)
        {
            if (_backdrop?.Size != size)
            {
                DropBackdrop();
                _backdrop = new Bitmap(size.Width, size.Height, PixelFormat.Format32bppPArgb);
                using Graphics scene = Graphics.FromImage(_backdrop);
                PaintScene(scene);
            }
            g.DrawImageUnscaled(_backdrop, 0, 0);
        }
        else
        {
            DropBackdrop();
            PaintScene(g);
        }
        PaintOverlays(g);
    }

    /// <summary>The pages and what is on them: everything but what is being drawn, chosen or pointed at.</summary>
    void PaintScene(Graphics g)
    {
        g.Clear(Theme.Current.Canvas);
        if (Document is null || Renderer is null) return;
        var (first, last) = VisibleRange();
        for (int i = first; i <= last; i++)
        {
            RectangleF rect = ScreenRect(i);
            PageEntry entry = Document.Pages[i];
            // The page's shadow: only the edge below it shows (the page covers the rest), and filling just that is
            // far quicker than a see-through fill the size of the page.
            using (var shadow = new SolidBrush(Color.FromArgb(Theme.IsDark ? 120 : 40, 0, 0, 0)))
                g.FillRectangle(shadow, rect.X, rect.Bottom, rect.Width, 2 * Px(1));
            DrawPageFast(g, i, entry, Renderer.BestCached(entry, RenderWidth(i)), rect);
            DrawFields(g, i);
        }
        // Pictures of pages scrolled out of view are let go.
        foreach (int gone in _pictures.Keys.Where(page => page < first || page > last).ToList())
        {
            _pictures[gone].Bitmap.Dispose();
            _pictures.Remove(gone);
        }
        if (_ghost is { } ghost) DrawAddPage(g, ghost);
        // A page still shown from a smaller render gets its sharp one, however the view got here.
        if (!_rendering && NextPageToRender() is not null) RequestRender();
        if (_textPick is { } pick && pick.Page < _pages.Count) DrawTextPick(g, pick.Page, pick.Lines);
        // Objects being dragged, turned or resized are drawn on top, so they stay in sight when carried over another page.
        if (Lifting)
        {
            GraphicsState lifted = g.Save();
            using Matrix matrix = PageMatrix(_selectionPage);
            g.MultiplyTransform(matrix);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            foreach (PageObject item in _selection.Where(item => !item.Hidden)) PagePainter.DrawLive(g, item);
            g.Restore(lifted);
        }
    }

    // Find --------------------------------------------------------------------------------------

    IReadOnlyList<(int Page, RectangleF Box)> _found = [];
    int _foundCurrent = -1;

    /// <summary>Marks what a search found (boxes in page points), the current one stronger, and scrolls it into view.</summary>
    public void ShowFound(IReadOnlyList<(int Page, RectangleF Box)> found, int current, bool reveal = true)
    {
        _found = found;
        _foundCurrent = current;
        if (reveal && current >= 0 && current < found.Count) RevealArea(found[current].Page, found[current].Box);
        InvalidateOverlay();
    }

    /// <summary>Scrolls so an area of a page is in view, a third of the way down, when it isn't already.</summary>
    void RevealArea(int page, RectangleF box)
    {
        if (page < 0 || page >= _pages.Count) return;
        RectangleF rect = ToScreen(page, box);
        int x = -AutoScrollPosition.X, y = -AutoScrollPosition.Y;
        if (rect.Top < 0 || rect.Bottom > ClientSize.Height) y = Math.Max(0, (int)(rect.Top + y - ClientSize.Height / 3f));
        if (rect.Left < 0 || rect.Right > ClientSize.Width) x = Math.Max(0, (int)(rect.Left + x - ClientSize.Width / 3f));
        if (x == -AutoScrollPosition.X && y == -AutoScrollPosition.Y) return;
        AutoScrollPosition = new Point(x, y);
        AfterScroll();
    }

    void DrawFound(Graphics g)
    {
        var (first, last) = VisibleRange();
        for (int i = 0; i < _found.Count; i++)
        {
            var (page, box) = _found[i];
            if (page < first || page > last || page >= _pages.Count) continue;
            RectangleF rect = RectangleF.Inflate(ToScreen(page, box), Px(2), Px(1));
            bool current = i == _foundCurrent;
            using var fill = new SolidBrush(current ? Color.FromArgb(110, 249, 115, 22) : Color.FromArgb(80, 250, 204, 21));
            g.FillRectangle(fill, rect);
            if (current)
            {
                using var edge = new Pen(Color.FromArgb(234, 88, 12), Px(2));
                g.DrawRectangle(edge, rect.X, rect.Y, rect.Width, rect.Height);
            }
        }
    }

    /// <summary>What goes over the pages: the stroke being drawn, the selection, boxes, loops and cursors.</summary>
    void PaintOverlays(Graphics g)
    {
        if (_found.Count > 0) DrawFound(g);
        if (_creating is not null && _dragPage >= 0) DrawCreating(g);
        if (Tool == EditTool.VertexSelect && !_hideSelection) DrawPoints(g);
        else if (_selectionPage >= 0 && _selectionPage < _pages.Count && !_hideSelection) DrawSelection(g);
        if (_marquee is { } marquee) DrawMarquee(g, marquee);
        if (_lasso is { Count: > 1 } && _dragPage >= 0 && _dragPage < _pages.Count) DrawLasso(g);
        if (_eraserAt is { } eraser && Tool is EditTool.EraseArea or EditTool.EraseStroke) DrawEraser(g, eraser);
        if (_penPath is { Count: > 0 } && _penPage < _pages.Count) DrawPenPath(g);
        if (_picking is not null && !_hideSelection) DrawLoupe(g);
        if (_math.Shown != MathTool.None)
        {
            _math.Scale(Px, PixelsPerPoint);
            _math.Paint(g, ClientSize, AppFonts.Small);
        }
        if (_readout is { } readout) _math.PaintReadout(g, readout, _readoutAt, AppFonts.Small);
    }

    float EraserDiameter => Tool == EditTool.EraseArea ? Math.Max(Px(6), EraserSize * PixelsPerPoint) : Px(12);

    /// <summary>Moves the eraser's ring, drawing again only where it was and where it is now.</summary>
    void MoveEraser(Point at)
    {
        Rectangle before = EraserArea(_eraserAt);
        _eraserAt = at;
        Rectangle after = EraserArea(at);
        InvalidateOverlay(before.IsEmpty ? after : Rectangle.Union(before, after));
    }

    Rectangle EraserArea(Point? at)
    {
        if (at is not { } p) return Rectangle.Empty;
        int radius = (int)Math.Ceiling(EraserDiameter / 2) + Px(3);
        return new Rectangle(p.X - radius, p.Y - radius, 2 * radius, 2 * radius);
    }

    /// <summary>The eraser under the pointer: a ring its size (the stroke eraser's is small: it only has to touch).</summary>
    void DrawEraser(Graphics g, Point at)
    {
        float diameter = EraserDiameter;
        var ring = new RectangleF(at.X - diameter / 2, at.Y - diameter / 2, diameter, diameter);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var outer = new Pen(Color.FromArgb(160, 255, 255, 255), 3)) g.DrawEllipse(outer, ring);
        using (var inner = new Pen(Color.FromArgb(200, 24, 24, 27), 1)) g.DrawEllipse(inner, ring);
        g.SmoothingMode = SmoothingMode.None;
    }

    /// <summary>
    /// The path being placed with a pen tool: the path pen's in the style it will have, then for either pen its
    /// points, the handles of the last one, and the piece on to the pointer, dashed.
    /// </summary>
    void DrawPenPath(Graphics g)
    {
        List<PenPoint> path = _penPath!;
        if (PenPathPreview() is { } preview)
        {
            GraphicsState state = g.Save();
            using Matrix matrix = PageMatrix(_penPage);
            g.MultiplyTransform(matrix);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            PagePainter.DrawObject(g, preview);
            g.Restore(state);
        }
        PointF S(PointF p) => ToScreen(_penPage, p);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using var line = new Pen(Theme.Current.Accent, _penLifts ? 1.5f : 1);
        using (var guide = new GraphicsPath())
        {
            for (int i = 0; i + 1 < path.Count; i++) guide.AddBezier(S(path[i].At), S(path[i].Out), S(path[i + 1].In), S(path[i + 1].At));
            if (guide.PointCount > 0) g.DrawPath(line, guide);
        }
        if (_penPointer is { } at && _drag != Drag.PenHandle)
        {
            using var next = new Pen(Theme.Current.Accent, 1) { DashStyle = DashStyle.Dash };
            g.DrawBezier(next, S(path[^1].At), S(path[^1].Out), at, at);
        }
        PenPoint last = path[^1];
        DrawHandleLine(g, S(last.At), S(last.In));
        DrawHandleLine(g, S(last.At), S(last.Out));
        float size = Px(7);
        foreach (PenPoint point in path.Skip(1))
        {
            PointF corner = S(point.At);
            var dot = new RectangleF(corner.X - size / 2, corner.Y - size / 2, size, size);
            g.FillRectangle(Brushes.White, dot);
            g.DrawRectangle(line, dot.X, dot.Y, dot.Width, dot.Height);
        }
        // The first point is round and grows when the pointer is on it: clicking it closes the outline.
        PointF start = S(path[0].At);
        float first = ClosesPenPath(_penPointer) ? Px(13) : Px(9);
        var ring = new RectangleF(start.X - first / 2, start.Y - first / 2, first, first);
        using (var fill = new SolidBrush(ClosesPenPath(_penPointer) ? Theme.Current.Accent : Color.White)) g.FillEllipse(fill, ring);
        g.DrawEllipse(line, ring);
        g.SmoothingMode = SmoothingMode.None;
    }

    /// <summary>A handle: a thin line out of its point to a small round knob; nothing when it sits on the point.</summary>
    void DrawHandleLine(Graphics g, PointF anchor, PointF handle)
    {
        if (Math.Abs(handle.X - anchor.X) + Math.Abs(handle.Y - anchor.Y) < 1) return;
        using var pen = new Pen(Theme.Current.Accent, 1);
        g.DrawLine(pen, anchor, handle);
        float r = Px(3);
        g.FillEllipse(Brushes.White, handle.X - r, handle.Y - r, 2 * r, 2 * r);
        g.DrawEllipse(pen, handle.X - r, handle.Y - r, 2 * r, 2 * r);
    }

    /// <summary>The path the path pen is drawing, as the object it will become; null while lifting.</summary>
    PageObject? PenPathPreview()
    {
        if (_penLifts || _penPath is not { Count: >= 2 } path || NewObject?.Invoke(EditTool.PenPath) is not { } item) return null;
        item.Id = _penId;
        PathEditing.SetPoints(item, path.Select(p => (p.At, p.In, p.Out)), closed: false);
        ShapeGeometry.Fit(item);
        return item;
    }

    int PenPathLeast => _penLifts ? 3 : 2;

    bool ClosesPenPath(Point? at)
    {
        if (_penPath is not { } path || path.Count < PenPathLeast || at is not { } point || _penPage >= _pages.Count) return false;
        PointF first = ToScreen(_penPage, path[0].At);
        return Math.Abs(first.X - point.X) <= Px(8) && Math.Abs(first.Y - point.Y) <= Px(8);
    }

    /// <summary>
    /// A press with a pen tool: starts the path, adds a point (dragging pulls handles out of it, which curves the
    /// path; Shift keeps the point or the handle to steps of 45 degrees), closes the path on the first point, or ends
    /// it with a double-click. The pen lift then lifts what the outline goes round.
    /// </summary>
    void PenClick(Point location, int clicks)
    {
        if (!ToPage(location, out int page, out PointF point)) return;
        if (_penPath is not null && page != _penPage) FinishPenPath(closed: _penLifts);
        if (_penPath is null)
        {
            _penPath = [new PenPoint(point)];
            _penPage = page;
            _penLifts = Tool == EditTool.LiftPen;
            _penId = Guid.NewGuid();
            Announce(_penLifts ? "Click the next corner, or drag to curve. Click the first one, or press Enter, to lift."
                : "Click the next point, or drag to curve. Click the first point to close the path; Enter or a double-click ends it.");
        }
        else if (ClosesPenPath(location))
        {
            FinishPenPath(closed: true);
            return;
        }
        else if (clicks == 2)
        {
            // The double-click's first click put its point down already.
            if (_penPath.Count >= PenPathLeast) FinishPenPath(closed: _penLifts);
            return;
        }
        else
        {
            if (ModifierKeys.HasFlag(Keys.Shift)) point = Snap45(_penPath[^1].At, point);
            _penPath.Add(new PenPoint(point));
        }
        _drag = Drag.PenHandle;
        Invalidate();
    }

    /// <summary>Dragging after placing a point: pulls its handles out, one each way, so the path curves through it.</summary>
    void PullPenHandle(Point location)
    {
        if (_penPath is not { Count: > 0 } path) return;
        PenPoint last = path[^1];
        if (last.Out == last.At && !PastDragThreshold(location)) return;
        PointF pull = ToPagePointFree(_penPage, location);
        if (ModifierKeys.HasFlag(Keys.Shift)) pull = Snap45(last.At, pull);
        last.Out = pull;
        last.In = new PointF(2 * last.At.X - pull.X, 2 * last.At.Y - pull.Y);
        _penPointer = location;
        InvalidateOverlay();
    }

    /// <summary>Ends the path being placed: the path pen adds it to the page; the pen lift lifts what it goes round.</summary>
    void FinishPenPath(bool closed)
    {
        List<PenPoint>? path = _penPath;
        int page = _penPage;
        _penPath = null;
        _penPointer = null;
        Invalidate();
        if (path is null || Document is null || page >= Document.Pages.Count || path.Count < PenPathLeast) return;
        var points = path.Select(p => (p.At, p.In, p.Out)).ToList();
        if (_penLifts)
        {
            var outline = new PageObject();
            PathEditing.SetPoints(outline, points, closed: true);
            using GraphicsPath around = ShapeGeometry.Outline(outline);
            var area = new PageObject { Kind = MarkKind.Polygon, Strokes = [[.. ShapeGeometry.Flatten(around)]] };
            area.FitToStrokes();
            _ = LiftAsync(page, area, freeform: true);
            return;
        }
        PageObject item = NewObject?.Invoke(EditTool.PenPath) ?? new PageObject();
        item.Id = _penId;
        PathEditing.SetPoints(item, points, closed);
        ShapeGeometry.Fit(item);
        StartChange();
        Document.Pages[page].Objects.Add(item);
        FinishChange();
        Announce(closed ? "Closed the path." : "Added the path.");
    }

    void DrawMarquee(Graphics g, Rectangle marquee)
    {
        using var fill = new SolidBrush(Color.FromArgb(28, Theme.Current.Accent));
        using var edge = new Pen(Theme.Current.Accent, 1);
        g.FillRectangle(fill, marquee);
        g.DrawRectangle(edge, marquee);
    }

    IEnumerable<FormField> FieldsOn(int page)
    {
        PageEntry entry = Document!.Pages[page];
        return entry.Source != 0 || entry.IsBlank ? [] : Document.Fields.Where(field => field.SourcePage == entry.SourcePage);
    }

    void DrawFields(Graphics g, int page)
    {
        var fields = FieldsOn(page).ToList();
        if (fields.Count == 0) return;
        GraphicsState state = g.Save();
        using Matrix matrix = PageMatrix(page);
        g.MultiplyTransform(matrix);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        foreach (FormField field in fields)
        {
            string value = Document!.FieldValues.GetValueOrDefault(field.Name, field.Value);
            PagePainter.DrawField(g, field, value, value != field.Value, ShowFields);
        }
        g.Restore(state);
    }

    FormField? FieldAt(int page, PointF point) =>
        ShowFields ? FieldsOn(page).FirstOrDefault(field => !field.ReadOnly && field.Bounds.Contains(point)) : null;

    void DrawTextPick(Graphics g, int page, IReadOnlyList<RectangleF> lines)
    {
        using var fill = new SolidBrush(Color.FromArgb(Theme.IsDark ? 90 : 70, Theme.Current.Accent));
        foreach (RectangleF line in lines) g.FillRectangle(fill, ToScreen(page, line));
    }

    void DrawCreating(Graphics g)
    {
        GraphicsState state = g.Save();
        using Matrix matrix = PageMatrix(_dragPage);
        g.MultiplyTransform(matrix);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        if (_marking is { } runs) DrawMarking(g, _creating!, runs);
        else PagePainter.DrawLive(g, _creating!);
        g.Restore(state);
    }

    void DrawSelection(Graphics g)
    {
        g.SmoothingMode = SmoothingMode.None;
        using var pen = new Pen(Theme.Current.Accent, 1);
        foreach (PageObject item in _selection)
        {
            // The box as the object shows, turned with it.
            PointF[] outline = [.. Frame(item, Px(3)).Select(p => ToScreen(_selectionPage, p))];
            if (item.Rotation == 0) g.DrawPolygon(pen, outline);
            else
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.DrawPolygon(pen, outline);
                g.SmoothingMode = SmoothingMode.None;
            }
        }
        // A group also gets a dashed box around all of it.
        using var dashed = new Pen(Theme.Current.Accent, 1) { DashStyle = DashStyle.Dash };
        foreach (var group in _selection.Where(item => item.Group is not null).GroupBy(item => item.Group))
        {
            RectangleF box = ToScreen(_selectionPage, group.Select(ShapeGeometry.VisibleBounds).Aggregate(RectangleF.Union));
            box.Inflate(Px(7), Px(7));
            g.DrawRectangle(dashed, box.X, box.Y, box.Width, box.Height);
        }
        if (_selection.Count > 1 && _editing is null && ManyBox() is { } many)
        {
            // Several objects: one box round them all, with handles that resize them together.
            PointF[] corners = [.. BoxPoints(many).Take(8).Select(p => ToScreen(_selectionPage, p))];
            var frame = RectangleF.FromLTRB(corners.Min(p => p.X), corners.Min(p => p.Y), corners.Max(p => p.X), corners.Max(p => p.Y));
            frame.Inflate(Px(3), Px(3));
            g.DrawRectangle(pen, frame.X, frame.Y, frame.Width, frame.Height);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            foreach (RectangleF handle in ManyHandles(many))
            {
                g.FillRectangle(Brushes.White, handle);
                g.DrawRectangle(pen, handle.X, handle.Y, handle.Width, handle.Height);
            }
            g.SmoothingMode = SmoothingMode.None;
            return;
        }
        if (_selection.Count != 1 || _editing is not null) return;
        PageObject single = _selection[0];
        List<RectangleF> handles = Handles(single, _selectionPage);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        if (TurnKnob(single, _selectionPage) is var (knob, stem))
        {
            // The turn handle: a round knob on a short stem above the top edge.
            g.DrawLine(pen, stem, new PointF(knob.X + knob.Width / 2, knob.Y + knob.Height / 2));
            g.FillEllipse(Brushes.White, knob);
            g.DrawEllipse(pen, knob);
        }
        for (int i = 0; i < handles.Count; i++)
        {
            RectangleF handle = handles[i];
            bool active = single.Kind == MarkKind.Spline && i == _activePoint;
            using (var fill = new SolidBrush(active ? Theme.Current.Accent : Color.White)) g.FillRectangle(fill, handle);
            g.DrawRectangle(pen, handle.X, handle.Y, handle.Width, handle.Height);
        }
        g.SmoothingMode = SmoothingMode.None;
    }

    /// <summary>What <see cref="HandleAt"/> gives for the round turn handle.</summary>
    const int TurnHandle = 1000;

    /// <summary>
    /// The round turn handle of an object that can turn, and where its stem meets the object: above the top edge
    /// in the object's own frame, so it stays above as the object turns. Lines, curves and drawings get one too.
    /// </summary>
    (RectangleF Knob, PointF Stem)? TurnKnob(PageObject item, int page)
    {
        if (!Turnable(item) || item.Locked) return null;
        float ppp = Math.Max(0.01f, PixelsPerPoint), size = Px(HandleSize) + 2;
        float pad = Px(3) / ppp;
        RectangleF b = RectangleF.Inflate(item.Bounds, pad, pad);
        float cx = b.Left + b.Width / 2;
        PointF[] ends = ShapeGeometry.ToPage(item, new PointF(cx, b.Top), new PointF(cx, b.Top - Px(22) / ppp));
        PointF stem = ToScreen(page, ends[0]), knob = ToScreen(page, ends[1]);
        return (new RectangleF(knob.X - size / 2, knob.Y - size / 2, size, size), stem);
    }

    /// <summary>The four corners of an object's box as it shows on the page, padded by some screen pixels.</summary>
    PointF[] Frame(PageObject item, int padPixels)
    {
        float pad = padPixels / Math.Max(0.01f, PixelsPerPoint);
        RectangleF b = RectangleF.Inflate(item.Bounds, pad, pad);
        return ShapeGeometry.ToPage(item, new(b.Left, b.Top), new(b.Right, b.Top), new(b.Right, b.Bottom), new(b.Left, b.Bottom));
    }

    /// <summary>
    /// Handles in screen space. Lines get one at each end, curves one on every point, notes none; anything else gets
    /// corners and edges of its box (turned with it, in its own order: top-left, top, top-right, left, right,
    /// bottom-left, bottom, bottom-right) and, when it can turn, a round turn handle above.
    /// </summary>
    List<RectangleF> Handles(PageObject item, int page)
    {
        float size = Px(HandleSize);
        RectangleF Box(PointF p) => new(p.X - size / 2, p.Y - size / 2, size, size);
        if (item.Kind == MarkKind.Note) return [];
        if (ShapeGeometry.IsLine(item.Kind) && item.Strokes.FirstOrDefault() is { Count: >= 2 } points)
        {
            // A curve's middle handle sits on the curve; dragging it bends the curve through the pointer.
            if (item.Kind == MarkKind.Curve && points.Count >= 3)
                return [Box(ToScreen(page, points[0])), Box(ToScreen(page, CurveMiddle(points))), Box(ToScreen(page, points[^1]))];
            if (item.Kind == MarkKind.Spline) return [.. points.Select(p => Box(ToScreen(page, p)))];
            return [Box(ToScreen(page, points[0])), Box(ToScreen(page, points[^1]))];
        }
        float pad = Px(3) / Math.Max(0.01f, PixelsPerPoint);
        RectangleF b = RectangleF.Inflate(item.Bounds, pad, pad);
        float cx = b.Left + b.Width / 2, cy = b.Top + b.Height / 2;
        PointF[] local = [new(b.Left, b.Top), new(cx, b.Top), new(b.Right, b.Top), new(b.Left, cy), new(b.Right, cy),
            new(b.Left, b.Bottom), new(cx, b.Bottom), new(b.Right, b.Bottom)];
        return [.. ShapeGeometry.ToPage(item, local).Select(p => Box(ToScreen(page, p)))];
    }

    // Selection ---------------------------------------------------------------------------------

    /// <summary>Selects objects of a page; with <paramref name="withGroups"/>, the rest of their groups come too.</summary>
    public void Select(int page, IEnumerable<PageObject> objects, bool withGroups = true)
    {
        CommitTextEdit();
        _session = null;
        _activePoint = -1;
        _anchors.Clear();
        _selection.Clear();
        _selection.AddRange(page >= 0 && withGroups ? WithGroups(page, objects) : objects);
        _selectionPage = _selection.Count == 0 ? -1 : page;
        InvalidateOverlay();
        SelectionChanged?.Invoke(this, EventArgs.Empty);
        if (_selection.Count > 0) Announce(SelectionText());
    }

    /// <summary>The objects with the rest of any group they belong to, in page order.</summary>
    IEnumerable<PageObject> WithGroups(int page, IEnumerable<PageObject> objects)
    {
        var chosen = objects.ToList();
        var groups = chosen.Where(item => item.Group is not null).Select(item => item.Group!.Value).ToHashSet();
        if (groups.Count == 0 || Document is null || page >= Document.Pages.Count) return chosen;
        return Document.Pages[page].Objects.Where(item => chosen.Contains(item) || (item.Group is { } group && groups.Contains(group) && !item.Hidden)).ToList();
    }

    /// <summary>An object and the others in its group, or just the object.</summary>
    List<PageObject> GroupOf(int page, PageObject item) =>
        item.Group is { } group ? [.. Document!.Pages[page].Objects.Where(other => other.Group == group)] : [item];

    public bool CanGroup => _selection.Count > 1 && !(_selection.All(item => item.Group is not null) && _selection.Select(item => item.Group).Distinct().Count() == 1);

    public bool CanUngroup => _selection.Any(item => item.Group is not null);

    /// <summary>Joins the selected objects into one group that selects and moves as one.</summary>
    public void GroupSelection()
    {
        if (!CanGroup) return;
        StartChange();
        var group = Guid.NewGuid();
        foreach (PageObject item in _selection) (item.Group, item.GroupName) = (group, "");
        FinishChange();
        SelectionChanged?.Invoke(this, EventArgs.Empty);
        Announce($"Grouped {_selection.Count} objects");
    }

    public void UngroupSelection()
    {
        if (!CanUngroup) return;
        StartChange();
        foreach (PageObject item in _selection) (item.Group, item.GroupName) = (null, "");
        FinishChange();
        SelectionChanged?.Invoke(this, EventArgs.Empty);
        Announce("Ungrouped");
    }

    string SelectionText() => _selection.Count switch
    {
        0 => "Nothing selected",
        1 => $"{ToolStyles.Describe(_selection[0])} selected",
        _ => $"{_selection.Count} objects selected",
    };

    // Screen readers ----------------------------------------------------------------------------

    protected override AccessibleObject CreateAccessibilityInstance() => new DescribedAccessible(this, () =>
        Document is null || _pages.Count == 0 ? "Opening the document."
        : $"Page {_currentPage + 1} of {_pages.Count}, {Math.Round(_zoom * 100)} %. {SelectionText()}. " +
          "Arrow keys move the selection. With a tool chosen, Enter places what it makes in the middle of the view.");

    /// <summary>Speaks a change for screen reader users working in the page area.</summary>
    void Announce(string text)
    {
        AccessibilityNotifyClients(AccessibleEvents.DescriptionChange, -1);
        if (Focused) ScreenReader.Say(this, text);
    }

    /// <summary>
    /// Enter with a tool chosen: puts what the tool makes in the middle of the page in view, so every tool works
    /// without dragging. Arrow keys then move it and the inspector sets its size.
    /// </summary>
    void PlaceWithKeyboard()
    {
        if (Document is null || _pages.Count == 0) return;
        int page = _currentPage;
        RectangleF onScreen = ScreenRect(page);
        RectangleF visible = RectangleF.Intersect(onScreen, new RectangleF(0, 0, ClientSize.Width, ClientSize.Height));
        RectangleF area = visible.IsEmpty ? onScreen : visible;
        PointF point = ToPagePoint(page, Point.Round(new PointF(area.X + area.Width / 2, area.Y + area.Height / 2)));
        if (PlacesOnClick(Tool))
        {
            PlaceOnClick(page, point);
            return;
        }
        if (Tool == EditTool.Draw)
        {
            Announce("The pen needs a mouse, pen or finger. Use a shape or text instead.");
            return;
        }
        if (NewObject?.Invoke(Tool) is not { } item) return;
        SizeF size = Tool switch
        {
            EditTool.Highlight or EditTool.Underline or EditTool.Strikeout => new SizeF(160, 14),
            EditTool.RedactText => new SizeF(160, 18),
            _ => new SizeF(120, 80),
        };
        var box = new RectangleF(point.X - size.Width / 2, point.Y - size.Height / 2, size.Width, size.Height);
        if (Tool is EditTool.Line or EditTool.Arrow) item.Strokes = [[new(box.Left, point.Y), new(box.Right, point.Y)]];
        else if (Tool == EditTool.Curve) item.Strokes = [[new(box.Left, point.Y), new(point.X, box.Top - box.Height / 2), new(box.Right, point.Y)]];
        else if (Tool == EditTool.Triangle) item.Strokes = [TriangleIn(box)];
        else if (Tool is EditTool.SelectText or EditTool.LiftRectangle or EditTool.LiftFreeform or EditTool.LiftPen or EditTool.EraseArea or EditTool.EraseStroke
            or EditTool.PenPath or EditTool.VertexSelect or EditTool.Zoom)
        {
            Announce("This tool needs a mouse, pen or finger.");
            return;
        }
        else if (Tool == EditTool.RedactFreeform) item.Strokes = [[new(box.Left, box.Top), new(box.Right, box.Top), new(box.Right, box.Bottom), new(box.Left, box.Bottom)]];
        if (item.Strokes.Count > 0) ShapeGeometry.Fit(item);
        else item.Bounds = box;
        StartChange();
        Document.Pages[page].Objects.Add(item);
        FinishChange();
        FinishTool();
        Select(page, [item]);
    }

    public void ClearSelection()
    {
        if (_selection.Count == 0) return;
        Select(-1, []);
    }

    PageObject? HitObject(int page, PointF point)
    {
        if (Document is null) return null;
        float tolerance = Px(HitTolerance) / PixelsPerPoint;
        var objects = Document.Pages[page].Objects;
        for (int i = objects.Count - 1; i >= 0; i--)
        {
            PageObject item = objects[i];
            if (item.Hidden || item.Locked) continue;
            if (Hits(item, point, tolerance)) return item;
        }
        return null;
    }

    static bool Hits(PageObject item, PointF p, float tolerance)
    {
        // A turned or flipped object is tested in its own frame.
        p = ShapeGeometry.ToLocal(item, p);
        float reach = tolerance + ShapeGeometry.PenWidth(item) / 2;
        // Nearly everything on a page is nowhere near the pointer, and its box says so without a look at its points.
        // (Generous, for line ends and curves that bow a little past their box.)
        RectangleF near = item.Bounds;
        near.Inflate(2 * reach + 4, 2 * reach + 4);
        if (!near.Contains(p) && item.Kind is MarkKind.Ink or MarkKind.Line or MarkKind.Arrow) return false;
        switch (item.Kind)
        {
            case MarkKind.Curve or MarkKind.Spline when item.Strokes.FirstOrDefault() is { Count: >= 2 }:
                return Near(ShapeGeometry.PathPoints(item), p, reach);
            case MarkKind.Line or MarkKind.Arrow or MarkKind.Ink:
                foreach (List<PointF> stroke in item.Strokes)
                    if (Near(stroke, p, reach)) return true;
                return false;
            case MarkKind.Redaction:
                using (GraphicsPath path = PagePainter.RedactionPath(item)) return path.IsVisible(p);
            case var _ when ShapeGeometry.IsClosedShape(item.Kind):
                using (GraphicsPath outline = ShapeGeometry.Outline(item))
                {
                    // A shape with no fill is picked by its outline: a click inside it goes through to what is under it.
                    if (item.FillColor >> 24 != 0 && outline.IsVisible(p)) return true;
                    using var edge = new Pen(Color.Black, ShapeGeometry.PenWidth(item) + 2 * tolerance);
                    return outline.PointCount > 0 && outline.IsOutlineVisible(p, edge);
                }
            default:
                RectangleF bounds = item.Bounds;
                bounds.Inflate(tolerance, tolerance);
                return bounds.Contains(p);
        }
    }

    /// <summary>Whether a point is within <paramref name="reach"/> of a line through <paramref name="points"/>.</summary>
    static bool Near(IReadOnlyList<PointF> points, PointF p, float reach)
    {
        for (int i = 1; i < points.Count; i++)
            if (Distance(p, points[i - 1], points[i]) <= reach) return true;
        return false;
    }

    static float Distance(PointF p, PointF a, PointF b)
    {
        float dx = b.X - a.X, dy = b.Y - a.Y, lengthSquared = dx * dx + dy * dy;
        float t = lengthSquared == 0 ? 0 : Math.Clamp(((p.X - a.X) * dx + (p.Y - a.Y) * dy) / lengthSquared, 0, 1);
        float x = a.X + t * dx - p.X, y = a.Y + t * dy - p.Y;
        return MathF.Sqrt(x * x + y * y);
    }

    // Changes -----------------------------------------------------------------------------------

    void StartChange()
    {
        _session = null;
        if (_changeStarted) return;
        _changeStarted = true;
        _changedPart = null;
        BeforeChange?.Invoke(this, EventArgs.Empty);
    }

    // Where the change being made is, when it is known to touch one part of one page only (a stroke added, a spot
    // rubbed out): that part alone is drawn again, and that page's thumbnail.
    (int Page, RectangleF Area)? _changedPart;

    /// <summary>The page the last change was made on, or -1 when it may have touched more than one.</summary>
    public int ChangedPage { get; private set; } = -1;

    void ChangedIn(int page, RectangleF area) =>
        _changedPart = _changedPart is { } part && part.Page == page ? (page, RectangleF.Union(part.Area, area)) : (page, area);

    /// <summary>Where an object can show on its page, its pen, line ends and any curve bowing past its points included.</summary>
    static RectangleF Reach(PageObject item)
    {
        RectangleF box = ShapeGeometry.VisibleBounds(item);
        float room = ShapeGeometry.PenWidth(item) * 2 + Math.Max(box.Width, box.Height) * 0.25f + 6;
        box.Inflate(room, room);
        return box;
    }

    void FinishChange(int page = -1)
    {
        if (!_changeStarted) return;
        _changeStarted = false;
        if (_changedPart is { } part && (page < 0 || page == part.Page))
        {
            ChangedPage = part.Page;
            RepaintPagePart(part.Page, part.Area);
        }
        else
        {
            ChangedPage = page;
            Invalidate();
        }
        _changedPart = null;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void DeleteSelection()
    {
        if (_selection.Count == 0 || Document is null) return;
        // Locked objects stay; the layer list unlocks them.
        var removing = _selection.Where(item => !item.Locked).ToList();
        int count = removing.Count;
        if (count == 0)
        {
            Announce("Locked. Unlock it in the layers to delete it.");
            return;
        }
        StartChange();
        foreach (PageObject item in removing) Document.Pages[_selectionPage].Objects.Remove(item);
        FinishChange();
        ClearSelection();
        Announce($"Deleted {Core.Words.Count(count, "object", "objects")}");
    }

    public void DuplicateSelection()
    {
        if (_selection.Count == 0 || Document is null) return;
        StartChange();
        List<PageObject> copies = FreshCopies(_selection, 10);
        Document.Pages[_selectionPage].Objects.AddRange(copies);
        FinishChange();
        Select(_selectionPage, copies);
    }

    public bool CanPaste
    {
        get
        {
            if (_clipboard.Count > 0) return true;
            try { return Clipboard.ContainsImage() || Clipboard.ContainsText() || Clipboard.ContainsFileDropList() || Clipboard.ContainsData("PNG"); }
            catch (System.Runtime.InteropServices.ExternalException) { return false; }
        }
    }

    /// <summary>Copies the selection; a single picture also goes on the clipboard as a picture, for other apps.</summary>
    public void Copy()
    {
        if (_selection.Count == 0) return;
        _clipboard = [.. _selection.Select(item => item.Clone())];
        _clipboardStamp = Guid.NewGuid().ToString("N");
        try
        {
            var data = new DataObject();
            data.SetData(ClipboardMark, _clipboardStamp);
            if (_selection is [{ Kind: MarkKind.Image } picture] && ImageCache.Get(picture) is { } image)
            {
                data.SetImage(ImageLook.IsStyled(picture) ? ImageCache.Styled(picture, image) : image);
                using var png = new MemoryStream();
                image.Save(png, ImageFormat.Png);
                data.SetData("PNG", false, new MemoryStream(png.ToArray()));
            }
            Clipboard.SetDataObject(data, copy: true);
        }
        catch (System.Runtime.InteropServices.ExternalException) { }
        Announce(_selection.Count == 1 ? "Copied." : $"Copied {_selection.Count} objects.");
    }

    public void Cut()
    {
        if (_selection.Count == 0 || _selection.All(item => item.Locked)) return;
        Copy();
        DeleteSelection();
    }

    /// <summary>
    /// Pastes: objects copied in Sheaf (onto any page, in any open document), or else a picture, picture files or
    /// text copied in another app. It lands under the pointer when that is on a page, or where it was copied from.
    /// </summary>
    public void Paste()
    {
        if (Document is null || Document.Pages.Count == 0) return;
        CommitTextEdit();
        IDataObject? data = null;
        try { data = Clipboard.GetDataObject(); }
        catch (System.Runtime.InteropServices.ExternalException) { }
        bool ours = data?.GetData(ClipboardMark) is string stamp && stamp == _clipboardStamp;
        if (!ours && data is not null)
        {
            if (PictureOn(data) is { } picture) { PastePictures([picture]); return; }
            if (data.GetData(DataFormats.FileDrop) is string[] files)
            {
                var pictures = new List<byte[]>();
                foreach (string file in files.Where(f => Path.GetExtension(f).ToLowerInvariant() is ".png" or ".jpg" or ".jpeg" or ".bmp" or ".gif" or ".webp" or ".tif" or ".tiff"))
                    try { pictures.Add(File.ReadAllBytes(file)); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                if (pictures.Count > 0) { PastePictures(pictures); return; }
            }
            if ((data.GetData(DataFormats.UnicodeText) ?? data.GetData(DataFormats.Text)) is string text && text.Trim().Length > 0)
            {
                PasteText(text);
                return;
            }
        }
        if (_clipboard.Count == 0) return;
        (int page, PointF? at) = PasteTarget();
        List<PageObject> copies = FreshCopies(_clipboard, 0);
        RectangleF box = copies.Select(ShapeGeometry.VisibleBounds).Aggregate(RectangleF.Union);
        // Under the pointer, or a little down and right of where it was copied from.
        PointF shift = at is { } point ? new PointF(point.X - (box.X + box.Width / 2), point.Y - (box.Y + box.Height / 2)) : new PointF(12, 12);
        foreach (PageObject copy in copies) copy.Offset(shift.X, shift.Y);
        KeepOnPage(page, copies);
        StartChange();
        Document.Pages[page].Objects.AddRange(copies);
        FinishChange();
        Select(page, copies);
    }

    /// <summary>The page to paste on, and the point under the pointer when it is on that page.</summary>
    (int Page, PointF? At) PasteTarget()
    {
        Point pointer = PointToClient(MousePosition);
        if (ClientRectangle.Contains(pointer) && ToPage(pointer, out int page, out PointF point)) return (page, point);
        return (_selectionPage >= 0 ? _selectionPage : _currentPage, null);
    }

    /// <summary>Moves objects back onto a page when some of them would hang off it.</summary>
    void KeepOnPage(int page, List<PageObject> items)
    {
        PageEntry entry = Document!.Pages[page];
        RectangleF box = items.Select(ShapeGeometry.VisibleBounds).Aggregate(RectangleF.Union);
        float dx = box.Width > entry.Width ? -box.X : Math.Clamp(0, -box.X, entry.Width - box.Right);
        float dy = box.Height > entry.Height ? -box.Y : Math.Clamp(0, -box.Y, entry.Height - box.Bottom);
        if (dx != 0 || dy != 0) foreach (PageObject item in items) item.Offset(dx, dy);
    }

    /// <summary>A picture copied in another app (a PNG keeps its see-through parts), as file bytes.</summary>
    static byte[]? PictureOn(IDataObject data)
    {
        try
        {
            if (data.GetData("PNG") is MemoryStream png) return png.ToArray();
            if (data.GetData(DataFormats.Bitmap) is Image image)
            {
                using var stream = new MemoryStream();
                image.Save(stream, ImageFormat.Png);
                return stream.ToArray();
            }
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.ExternalException or ArgumentException) { }
        return null;
    }

    void PastePictures(List<byte[]> pictures)
    {
        (int page, PointF? at) = PasteTarget();
        PageEntry entry = Document!.Pages[page];
        var added = new List<PageObject>();
        foreach (byte[] bytes in pictures)
        {
            PageObject item = NewObject?.Invoke(EditTool.Image) ?? new PageObject { Kind = MarkKind.Image };
            try { item.ImageData = ImageLook.Fit(bytes); }
            catch (Exception ex) when (ex is ArgumentException or System.Runtime.InteropServices.COMException or IOException) { continue; }
            if (ImageCache.Get(item) is not { } image) continue;
            // At its own size up to most of the page, a pixel to ¾ of a point as on screen.
            float width = Math.Min(entry.Width * 0.8f, image.Width * 0.75f), height = width * image.Height / Math.Max(1, image.Width);
            if (height > entry.Height * 0.8f) (width, height) = (width * entry.Height * 0.8f / height, entry.Height * 0.8f);
            PointF centre = at ?? new PointF(entry.Width / 2, entry.Height / 2);
            item.Bounds = new RectangleF(centre.X - width / 2 + added.Count * 12, centre.Y - height / 2 + added.Count * 12, width, height);
            added.Add(item);
        }
        if (added.Count == 0) return;
        KeepOnPage(page, added);
        StartChange();
        entry.Objects.AddRange(added);
        FinishChange();
        Select(page, added);
        Announce("Pasted the picture.");
    }

    void PasteText(string text)
    {
        (int page, PointF? at) = PasteTarget();
        PageEntry entry = Document!.Pages[page];
        if (NewObject?.Invoke(EditTool.Text) is not { } item) return;
        item.Text = text.Replace("\r\n", "\n").TrimEnd('\n');
        item.Width = Math.Min(entry.Width * 0.8f, PagePainter.TextWidth(item) + 8);
        using (Graphics g = CreateGraphics()) item.Height = PagePainter.TextHeight(g, item);
        PointF centre = at ?? new PointF(entry.Width / 2, entry.Height / 2);
        item.X = centre.X - item.Width / 2;
        item.Y = centre.Y - item.Height / 2;
        KeepOnPage(page, [item]);
        StartChange();
        entry.Objects.Add(item);
        FinishChange();
        Select(page, [item]);
        Announce("Pasted the text.");
    }

    // Right-click menus ---------------------------------------------------------------------------

    /// <summary>
    /// Cut, copy, paste and arranging for what was right-clicked; Paste alone on an empty part of the page. With
    /// Vertex Select, what can be done to the points of a path comes first.
    /// </summary>
    void ShowObjectMenu(Point location)
    {
        ContextMenuStrip menu = Menus.Create();
        bool any = _selection.Count > 0, movable = _selection.Any(item => !item.Locked);
        void Add(string text, Action action, string? keys = null, bool enabled = true)
        {
            ToolStripMenuItem item = Menus.Item(text, () => { action(); Focus(); }, keys);
            item.Enabled = enabled;
            menu.Items.Add(item);
        }
        if (Tool == EditTool.VertexSelect && _selection is [var target] && !target.Locked && HasPoints(target))
        {
            List<int> picked = [.. _anchors.Select(anchor => anchor.Index).Distinct()];
            if (picked.Count > 0) Add(picked.Count == 1 ? "Delete Point" : "Delete Points", DeletePoints, "Del");
            if (_menuPiece is { } piece) Add("Add Point Here", () => AddPointAt(target, piece));
            bool handles = target.Kind == MarkKind.Path || PathEditing.CanBecomePath(target);
            if (picked.Count > 0 && handles)
            {
                Add("Make Smooth", () => SetSmooth(target, picked, smooth: true), "Alt+Click");
                Add("Make Corner", () => SetSmooth(target, picked, smooth: false));
            }
            if (handles)
            {
                bool closed = target.Kind == MarkKind.Path ? target.Closed : ShapeGeometry.IsClosedShape(target.Kind);
                Add(!closed ? "Close Path" : picked.Count == 1 ? "Open Path at This Point" : "Open Path", () => SetClosed(target, !closed));
            }
            if (menu.Items.Count > 0) menu.Items.Add(new ToolStripSeparator());
        }
        if (any && _selection.All(IsWriting))
        {
            Add("Tidy Handwriting", () => TidyRequested?.Invoke(this, EventArgs.Empty));
            Add("Convert to Text", () => ConvertToTextRequested?.Invoke(this, EventArgs.Empty));
            menu.Items.Add(new ToolStripSeparator());
        }
        if (any)
        {
            Add("Cut", Cut, "Ctrl+X", movable);
            Add("Copy", Copy, "Ctrl+C");
        }
        Add("Paste", Paste, "Ctrl+V", CanPaste);
        if (any)
        {
            Add("Duplicate", DuplicateSelection, "Ctrl+D", movable);
            Add("Delete", DeleteSelection, "Del", movable);
            menu.Items.Add(new ToolStripSeparator());
            if (CanUngroup) Add("Ungroup", UngroupSelection, "Ctrl+Shift+G");
            else Add("Group", GroupSelection, "Ctrl+G", CanGroup);
            bool locked = _selection.All(item => item.Locked);
            Add(locked ? "Unlock" : "Lock", () => SetLocked(_selection, !locked));
            menu.Items.Add(new ToolStripSeparator());
            Add("Bring to Front", () => Arrange(toFront: true));
            Add("Send to Back", () => Arrange(toFront: false));
        }
        else if (Document is not null && Document.Pages.Count > 0)
        {
            Add("Select All on This Page", () => Select(_currentPage, Document.Pages[_currentPage].Objects.Where(o => !o.Hidden && !o.Locked)), "Ctrl+A");
        }
        menu.Closed += (_, _) => BeginInvoke(menu.Dispose);
        Menus.Show(menu, this, location);
    }

    /// <summary>Locks or unlocks objects: a locked one can't be chosen on the page, moved, erased or deleted.</summary>
    public void SetLocked(IEnumerable<PageObject> items, bool locked)
    {
        var changing = items.Where(item => item.Locked != locked).ToList();
        if (changing.Count == 0) return;
        ChangeObjects(changing, item => item.Locked = locked);
        SelectionChanged?.Invoke(this, EventArgs.Empty);
        Announce(locked ? "Locked." : "Unlocked.");
    }

    /// <summary>
    /// The selection dragged onto another page goes onto it, staying where it was let go; objects grouped with
    /// ones left behind leave their group.
    /// </summary>
    void MoveSelectionToPage(int page, PointF dropped)
    {
        if (Document is null || _selectionPage < 0 || page == _selectionPage) return;
        PointF shift = new(dropped.X - _lastPage.X, dropped.Y - _lastPage.Y);
        List<PageObject> from = Document.Pages[_selectionPage].Objects, to = Document.Pages[page].Objects;
        var moving = from.Where(_selection.Contains).ToList();
        foreach (PageObject item in moving)
        {
            from.Remove(item);
            item.Offset(shift.X, shift.Y);
            if (item.Group is { } group && from.Any(other => other.Group == group)) item.Group = null;
            to.Add(item);
        }
        KeepOnPage(page, moving);
        _selectionPage = page;
        Announce($"Moved to page {page + 1}.");
    }

    /// <summary>Copies with new ids, nudged along; copies of a group form a new group of their own.</summary>
    static List<PageObject> FreshCopies(IEnumerable<PageObject> items, float offset)
    {
        var groups = new Dictionary<Guid, Guid>();
        return [.. items.Select(item =>
        {
            PageObject copy = item.Clone();
            copy.Id = Guid.NewGuid();
            if (copy.Group is { } group)
            {
                if (!groups.TryGetValue(group, out Guid fresh)) groups[group] = fresh = Guid.NewGuid();
                copy.Group = fresh;
            }
            copy.Offset(offset, offset);
            return copy;
        })];
    }

    /// <summary>
    /// Applies a style change to the selection as one undo step. Changes that pass the same
    /// <paramref name="session"/> (a slider being dragged) add to the step the first one started.
    /// </summary>
    public void ChangeSelection(Action<PageObject> change, object? session = null)
    {
        if (_selection.Count == 0) return;
        bool continuing = session is not null && session == _session;
        if (!continuing)
        {
            StartChange();
            _session = session;
        }
        foreach (PageObject item in _selection) change(item);
        if (_selection.Any(item => item.Kind == MarkKind.Text)) FitTextHeights();
        if (!continuing)
        {
            FinishChange(_selectionPage);
            return;
        }
        ChangedPage = _selectionPage;
        Invalidate();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Changes one object, selected or not, as one undo step.</summary>
    public void ChangeObject(PageObject item, Action<PageObject> change) => ChangeObjects([item], change);

    /// <summary>Changes some objects, selected or not, as one undo step.</summary>
    public void ChangeObjects(IEnumerable<PageObject> items, Action<PageObject> change)
    {
        StartChange();
        foreach (PageObject item in items) change(item);
        FinishChange();
    }

    /// <summary>Selects an object and scrolls it into view.</summary>
    public void Reveal(int page, PageObject item)
    {
        if (page < 0 || page >= _pages.Count) return;
        RectangleF rect = ToScreen(page, item.Bounds);
        if (rect.Top < 0 || rect.Bottom > ClientSize.Height)
        {
            AutoScrollPosition = new Point(-AutoScrollPosition.X, Math.Max(0, (int)(rect.Top - AutoScrollPosition.Y - ClientSize.Height / 3f)));
            AfterScroll();
        }
        Select(page, [item]);
    }

    /// <summary>Moves the selected objects to the front or back of their page.</summary>
    public void Arrange(bool toFront)
    {
        if (_selection.Count == 0 || Document is null) return;
        StartChange();
        var objects = Document.Pages[_selectionPage].Objects;
        foreach (PageObject item in _selection) objects.Remove(item);
        if (toFront) objects.AddRange(_selection); else objects.InsertRange(0, _selection);
        FinishChange();
    }

    /// <summary>Moves each selected object one place up (or down) the stack, past the object next to it.</summary>
    public void ArrangeStep(bool forward)
    {
        if (_selection.Count == 0 || Document is null) return;
        var objects = Document.Pages[_selectionPage].Objects;
        StartChange();
        // From the end they move towards, so each moves one place and none leapfrogs another.
        var indexes = forward ? Enumerable.Range(0, objects.Count).Reverse() : Enumerable.Range(0, objects.Count);
        foreach (int i in indexes.ToList())
        {
            int next = forward ? i + 1 : i - 1;
            if (next < 0 || next >= objects.Count) continue;
            if (_selection.Contains(objects[i]) && !_selection.Contains(objects[next])) (objects[i], objects[next]) = (objects[next], objects[i]);
        }
        FinishChange();
    }

    public bool CanDistribute => _selection.Count >= 3;

    /// <summary>Spaces three or more objects evenly between the outermost two: their middles, across or down.</summary>
    public void Distribute(bool across)
    {
        if (!CanDistribute) return;
        float Middle(PageObject item) => across ? item.X + item.Width / 2 : item.Y + item.Height / 2;
        var items = _selection.OrderBy(Middle).ToList();
        float first = Middle(items[0]), step = (Middle(items[^1]) - first) / (items.Count - 1);
        StartChange();
        for (int i = 1; i < items.Count - 1; i++)
        {
            float by = first + step * i - Middle(items[i]);
            items[i].Offset(across ? by : 0, across ? 0 : by);
        }
        FinishChange();
    }

    /// <summary>
    /// Puts a page's objects in a new order (top first), each in the group given or in none, as one undo step:
    /// what dragging layers in the layer list does. A group left with one object stops being a group.
    /// </summary>
    public void Restack(int page, IReadOnlyList<(PageObject Item, Guid? Group)> topFirst)
    {
        if (Document is null || page < 0 || page >= Document.Pages.Count) return;
        List<PageObject> objects = Document.Pages[page].Objects;
        if (topFirst.Count != objects.Count || topFirst.Any(entry => !objects.Contains(entry.Item))) return;
        StartChange();
        objects.Clear();
        foreach (var (item, group) in topFirst.Reverse())
        {
            item.Group = group;
            objects.Add(item);
        }
        foreach (PageObject single in objects.Where(item => item.Group is not null).GroupBy(item => item.Group).Where(g => g.Count() < 2).SelectMany(g => g).ToList())
            single.Group = null;
        FinishChange();
    }

    /// <summary>
    /// Lines up the selection: several objects against the edges or centres of the box around them, one object
    /// against its page.
    /// </summary>
    public void Align(AlignEdge edge)
    {
        if (_selection.Count == 0 || Document is null) return;
        PageEntry page = Document.Pages[_selectionPage];
        RectangleF area = _selection.Count == 1
            ? new RectangleF(0, 0, page.Width, page.Height)
            : _selection.Select(ShapeGeometry.VisibleBounds).Aggregate(RectangleF.Union);
        StartChange();
        foreach (PageObject item in _selection)
        {
            RectangleF b = ShapeGeometry.VisibleBounds(item);
            float dx = edge switch
            {
                AlignEdge.Left => area.Left - b.Left,
                AlignEdge.Centre => area.Left + (area.Width - b.Width) / 2 - b.Left,
                AlignEdge.Right => area.Right - b.Right,
                _ => 0,
            };
            float dy = edge switch
            {
                AlignEdge.Top => area.Top - b.Top,
                AlignEdge.Middle => area.Top + (area.Height - b.Height) / 2 - b.Top,
                AlignEdge.Bottom => area.Bottom - b.Bottom,
                _ => 0,
            };
            item.Offset(dx, dy);
        }
        FinishChange();
    }

    void FitTextHeights()
    {
        using Graphics g = CreateGraphics();
        foreach (PageObject item in _selection.Where(item => item.Kind == MarkKind.Text))
            item.Height = Math.Max(item.Height, PagePainter.TextHeight(g, item));
    }

    // Mouse -------------------------------------------------------------------------------------

    /// <summary>The "Add Page" sheet: a dashed outline the size of a page, with what it does written at the top.</summary>
    void DrawAddPage(Graphics g, RectangleF ghost)
    {
        ghost.Offset(AutoScrollPosition.X, AutoScrollPosition.Y);
        if (ghost.Bottom < 0 || ghost.Top > ClientSize.Height) return;
        Palette p = Theme.Current;
        SmoothingMode smoothing = g.SmoothingMode;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var dashed = new Pen(p.Line2, Px(1)) { DashStyle = DashStyle.Dash })
            g.DrawRectangle(dashed, ghost.X, ghost.Y, ghost.Width, ghost.Height);
        g.SmoothingMode = smoothing;
        int icon = Px(28), top = (int)ghost.Y + Px(48);
        Icons.Draw(g, "plus", new Rectangle((int)(ghost.X + (ghost.Width - icon) / 2), top, icon, icon), p.Text2);
        var line = new Rectangle((int)ghost.X, top + icon + Px(10), (int)ghost.Width, AppFonts.BodyMedium.Height + Px(4));
        TextRenderer.DrawText(g, "Add Page", AppFonts.BodyMedium, line, p.Text, TextFormatFlags.HorizontalCenter | TextFormatFlags.NoPrefix);
        line.Offset(0, line.Height + Px(2));
        TextRenderer.DrawText(g, "Click here or start writing", AppFonts.Small, line, p.Text3, TextFormatFlags.HorizontalCenter | TextFormatFlags.NoPrefix);
    }

    bool OnAddPage(Point location)
    {
        if (_ghost is not { } ghost) return false;
        ghost.Offset(AutoScrollPosition.X, AutoScrollPosition.Y);
        return ghost.Contains(location);
    }

    // Math tools -----------------------------------------------------------------------------------

    readonly MathTools _math = new();
    // What the pen follows in the stroke under way, and how far round an arc it has gone (radians, unwrapped).
    MathGuide? _guide;
    double _arcFrom, _arcTo;
    Point _mathPress;
    float _mathTurnFrom;
    // A measurement shown by the pointer while a tool is used: a length, an angle, a radius.
    string? _readout;
    PointF _readoutAt;

    public MathTool MathToolShown => _math.Shown;

    /// <summary>Pen strokes: what can be tidied or turned into text (not highlighter, not shapes).</summary>
    public static bool IsWriting(PageObject item) => item.Kind == MarkKind.Ink && item.Pen != PenKind.Highlighter && !item.Hidden;

    public event EventHandler? TidyRequested;

    public event EventHandler? ConvertToTextRequested;

    public event EventHandler? MathToolChanged;

    /// <summary>Shows a ruler, protractor or compass over the page; showing the one already there puts it away.</summary>
    public void ShowMath(MathTool tool)
    {
        _math.Scale(Px, PixelsPerPoint);
        _math.Show(_math.Shown == tool ? MathTool.None : tool, ClientSize);
        MathToolChanged?.Invoke(this, EventArgs.Empty);
        Announce(_math.Shown == MathTool.None ? "Put the tool away." : $"{_math.Shown} on the page. Drag it to move it, turn it by its knob, and draw along it with the pen.");
        Invalidate();
    }

    /// <summary>Lays the stroke under way along the tool's edge, ray or circle, up to the pointer.</summary>
    void GuideStroke(Point location, bool starting)
    {
        if (_creating is null || _guide is null || _dragPage < 0) return;
        List<PointF> screen;
        switch (_guide)
        {
            case EdgeGuide edge:
            {
                PointF a = edge.Project(_pressScreen), b = edge.Project(location);
                screen = [a, b];
                _readout = _math.Centimetres(MathF.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y)));
                break;
            }
            case RayGuide ray:
            {
                // Degrees up from the protractor's base line, whole ones only, out to where the pointer is.
                double pointer = Math.Atan2(location.Y - ray.Centre.Y, location.X - ray.Centre.X) * 180 / Math.PI;
                double up = Math.Round(Normalize(ray.BaseDegrees - pointer));
                double along = (ray.BaseDegrees - up) * Math.PI / 180;
                float length = MathF.Sqrt(MathF.Pow(location.X - ray.Centre.X, 2) + MathF.Pow(location.Y - ray.Centre.Y, 2));
                screen = [ray.Centre, new PointF(ray.Centre.X + length * (float)Math.Cos(along), ray.Centre.Y + length * (float)Math.Sin(along))];
                _readout = $"{Math.Abs(up):0}°";
                break;
            }
            case ArcGuide arc:
            {
                double now = Math.Atan2(location.Y - arc.Centre.Y, location.X - arc.Centre.X);
                if (starting) _arcFrom = _arcTo = now;
                else
                {
                    // Followed round continuously, so a whole circle is one stroke; never more than once round.
                    double step = Math.IEEERemainder(now - _arcTo, Math.PI * 2);
                    _arcTo = _arcFrom + Math.Clamp(_arcTo + step - _arcFrom, -Math.PI * 2, Math.PI * 2);
                }
                double sweep = _arcTo - _arcFrom;
                int count = Math.Max(2, (int)Math.Ceiling(Math.Abs(sweep) / (Math.PI / 90)) + 1);
                screen = [.. Enumerable.Range(0, count).Select(i =>
                {
                    double a = _arcFrom + sweep * i / (count - 1);
                    return new PointF(arc.Centre.X + arc.Radius * (float)Math.Cos(a), arc.Centre.Y + arc.Radius * (float)Math.Sin(a));
                })];
                if (_math.Shown == MathTool.Compass) _math.CompassAngle = (float)(_arcTo * 180 / Math.PI);
                string degrees = $"{Math.Abs(sweep) * 180 / Math.PI:0}°";
                _readout = _math.Shown == MathTool.Compass ? $"r {_math.Centimetres(arc.Radius)} · {degrees}" : degrees;
                break;
            }
            default: return;
        }
        _creating.Strokes = [[.. screen.Select(point => ToPagePointFree(_dragPage, point))]];
        if (_creating.Pressures.Count == 1)
        {
            float pressure = Pressure ?? (_creating.Pressures[0].Count > 0 ? _creating.Pressures[0][0] : 0.5f);
            _creating.Pressures = [[.. _creating.Strokes[0].Select(_ => pressure)]];
        }
        _creating.FitToStrokes();
        _readoutAt = new PointF(location.X + Px(16), location.Y - Px(34));
        Invalidate();
    }

    static double Normalize(double degrees) => ((degrees + 180) % 360 + 360) % 360 - 180;

    /// <summary>A right-click on a math tool: its angle typed in, levelled, or the tool put away.</summary>
    void ShowMathMenu(Point location)
    {
        ContextMenuStrip menu = Menus.Create();
        if (_math.Shown is MathTool.Ruler or MathTool.Protractor)
        {
            menu.Items.Add(Menus.Item("Set Angle…", () =>
            {
                if (Pages.NumberDialog.Ask(FindForm(), $"{_math.Shown} Angle", "Degrees from level: up is positive, down is negative.", "Angle", _math.Tilt, -360, 360, "Turn") is float angle)
                {
                    _math.TurnTo(-angle);
                    Invalidate();
                }
            }));
            menu.Items.Add(Menus.Item("Make Level (0°)", () => { _math.TurnTo(0); Invalidate(); }));
        }
        if (_math.Shown == MathTool.Compass)
            menu.Items.Add(Menus.Item("Set Radius…", () =>
            {
                float cm = _math.CompassRadius / PixelsPerPoint / (72 / 2.54f);
                if (Pages.NumberDialog.Ask(FindForm(), "Compass Radius", "In centimetres on the page.", "Radius", MathF.Round(cm, 1), 0.3f, 40, "Set") is float radius)
                {
                    _math.CompassRadius = radius * (72 / 2.54f) * PixelsPerPoint;
                    Invalidate();
                }
            }));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(Menus.Item($"Put the {_math.Shown} Away", () => ShowMath(MathTool.None)));
        menu.Closed += (_, _) => BeginInvoke(menu.Dispose);
        Menus.Show(menu, this, location);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (_editor is not null && !_editor.Bounds.Contains(e.Location)) CommitTextEdit();
        // A math tool on the page: its body moves it, its knob turns it, and a pen stroke started at its edge follows it.
        _guide = null;
        if (_math.Shown != MathTool.None && e.Button == MouseButtons.Right)
        {
            _math.Scale(Px, PixelsPerPoint);
            if (_math.HitTest(e.Location, ClientSize, out _) is not MathTools.Part.None and not MathTools.Part.Edge and not MathTools.Part.Arc)
            {
                ShowMathMenu(e.Location);
                return;
            }
        }
        if (_math.Shown != MathTool.None && e.Button == MouseButtons.Left && !_spaceDown && Tool is not (EditTool.Hand or EditTool.Zoom))
        {
            _math.Scale(Px, PixelsPerPoint);
            _pressScreen = e.Location;
            switch (_math.HitTest(e.Location, ClientSize, out MathGuide? guide))
            {
                case MathTools.Part.Close:
                    ShowMath(MathTool.None);
                    return;
                case MathTools.Part.Body or MathTools.Part.Pin:
                    _drag = Drag.MathMove;
                    _mathPress = e.Location;
                    return;
                case MathTools.Part.Turn:
                    _drag = Drag.MathTurn;
                    _mathPress = e.Location;
                    _mathTurnFrom = _math.Angle;
                    return;
                case MathTools.Part.Pencil:
                    _drag = Drag.MathPencil;
                    return;
                case MathTools.Part.Edge or MathTools.Part.Centre or MathTools.Part.Arc when Tool == EditTool.Draw:
                    _guide = guide;
                    break;
            }
        }
        // The next page is made where the sheet was, before the press is handled, so the stroke starts on it.
        if (e.Button == MouseButtons.Left && Tool is not (EditTool.Hand or EditTool.Zoom) && !_spaceDown && OnAddPage(e.Location)) AddPageRequested?.Invoke(this, EventArgs.Empty);
        Focus();
        _pressScreen = e.Location;
        // The hand picks text when dragged across it, as Select does; elsewhere it moves the view.
        if (e.Button == MouseButtons.Left && Tool == EditTool.Hand && !_spaceDown && TextUnder(e.Location) is var (handPage, handPoint))
        {
            StartTextPick(handPage, handPoint, e.Clicks);
            return;
        }
        if (e.Button == MouseButtons.Middle || (e.Button == MouseButtons.Left && (Tool == EditTool.Hand || _spaceDown)))
        {
            _drag = Drag.Pan;
            _panOrigin = new Point(-AutoScrollPosition.X, -AutoScrollPosition.Y);
            Cursor = Cursors.SizeAll;
            return;
        }
        if (_picking is not null)
        {
            if (e.Button == MouseButtons.Left) FinishPicking(e.Location);
            else CancelPicking();
            return;
        }
        // The zoom tool, as in Photoshop and Illustrator: dragging right zooms in and left zooms out, about the point
        // pressed; a click zooms in a step there, and Alt or the right button zooms out.
        if (Tool == EditTool.Zoom && !_spaceDown && e.Button is MouseButtons.Left or MouseButtons.Right)
        {
            if (e.Button == MouseButtons.Right || ModifierKeys.HasFlag(Keys.Alt)) ZoomAt(NextZoom(closer: false), e.Location);
            else
            {
                _drag = Drag.ZoomScrub;
                _scrubFrom = _zoom;
                _scrubbed = false;
            }
            return;
        }
        if (e.Button == MouseButtons.Right && _textPick is not null)
        {
            ShowTextMenu(e.Location);
            return;
        }
        if (e.Button == MouseButtons.Right && Document is not null && Tool is EditTool.Select or EditTool.Hand or EditTool.VertexSelect or EditTool.Lasso)
        {
            _menuPiece = null;
            // With Vertex Select, a right-click on a point picks it; on the outline between two, it can add one there.
            if (Tool == EditTool.VertexSelect && _selection is [var edited] && HasPoints(edited))
            {
                if (PointAt(edited, e.Location) is { } point)
                {
                    if (!_anchors.Contains(point)) { _anchors.Clear(); _anchors.Add(point); Invalidate(); }
                    ShowObjectMenu(e.Location);
                    return;
                }
                if (ToPage(e.Location, out int piecePage, out PointF piecePoint) && piecePage == _selectionPage && SegmentAt(edited, piecePoint) is { } piece)
                {
                    _menuPiece = piece;
                    ShowObjectMenu(e.Location);
                    return;
                }
            }
            // A right-click on something chooses it (unless it is already chosen) and offers what to do with it.
            if (ToPage(e.Location, out int menuPage, out PointF menuPoint) && HitObject(menuPage, menuPoint) is { } clicked)
            {
                if (!_selection.Contains(clicked)) Select(menuPage, [clicked]);
            }
            else ClearSelection();
            ShowObjectMenu(e.Location);
            return;
        }
        if (e.Button != MouseButtons.Left || Document is null) return;

        if (Tool == EditTool.SelectText)
        {
            if (!ToPage(e.Location, out int textPage, out PointF from)) { _textPick = null; Invalidate(); return; }
            StartTextPick(textPage, from, e.Clicks);
            return;
        }

        if (Tool is EditTool.EraseArea or EditTool.EraseStroke)
        {
            if (!ToPage(e.Location, out int erasePage, out PointF at)) return;
            ClearSelection();
            _drag = Drag.Erase;
            _dragPage = erasePage;
            _lastPage = at;
            _rubbing.Clear();
            _erased = false;
            // Shift and a click: a straight pass on from where the eraser last left off.
            EraseAlong(ModifierKeys.HasFlag(Keys.Shift) && _lastErase is { } last && last.Page == erasePage ? last.Point : at, at);
            return;
        }

        if (Tool == EditTool.VertexSelect)
        {
            VertexPress(e);
            return;
        }

        // The lasso draws a loop round what to choose. A press on what it chose moves or resizes that instead, as
        // Select would, so writing can be picked up and carried without changing tools.
        bool lassoHandle = Tool == EditTool.Lasso && (_selection.Count > 1 && ManyHandleAt(e.Location) is not null || HandleAt(e.Location) >= 0);
        if (Tool == EditTool.Lasso && !lassoHandle)
        {
            if (!ToPage(e.Location, out int loopPage, out PointF loopStart)) { ClearSelection(); return; }
            if (loopPage == _selectionPage && OnChosen(loopPage, loopStart))
            {
                _drag = Drag.Move;
                _dragPage = loopPage;
                _pressPage = _lastPage = loopStart;
                return;
            }
            ClearSelection();
            _drag = Drag.Lasso;
            _dragPage = loopPage;
            _lasso = [loopStart];
            return;
        }

        if (Tool == EditTool.Select || lassoHandle)
        {
            if (_selection.Count > 1 && ManyBox() is { } box && ManyHandleAt(e.Location) is int corner)
            {
                // Several objects resize together, each scaled from where it sits in the box round them all.
                _drag = Drag.ResizeMany;
                _handle = corner;
                _dragPage = _selectionPage;
                _pressPage = ToPagePointFree(_dragPage, e.Location);
                _manyBox = box;
                _manyFrom = [.. _selection.Where(item => !item.Locked).Select(item => (item, item.Clone()))];
                return;
            }
            if (_selection.Count == 1 && HandleAt(e.Location) is int handle and >= 0)
            {
                PageObject item = _selection[0];
                _dragPage = _selectionPage;
                _pressPage = ToPagePoint(_dragPage, e.Location);
                if (handle == TurnHandle)
                {
                    _drag = Drag.Rotate;
                    _turnCentre = new PointF(item.X + item.Width / 2, item.Y + item.Height / 2);
                    _turnFrom = AngleOf(_turnCentre, _pressPage);
                    _turnStart = ShapeGeometry.TurnsAsBox(item.Kind) ? item.Rotation : AngleShown(item);
                    // Lines and drawings turn by moving their points, from where they were when the drag began.
                    _resizeOriginal = item.Clone();
                    return;
                }
                if (item.Kind == MarkKind.Spline)
                {
                    _activePoint = handle;
                    Invalidate();
                    // A double-click on a point takes it out.
                    if (e.Clicks == 2) { RemoveCurvePoint(); return; }
                }
                _drag = Drag.Resize;
                _handle = handle;
                _resizeStart = item.Bounds;
                _resizeOriginal = item.Clone();
                return;
            }
            bool adding = (ModifierKeys & (Keys.Shift | Keys.Control)) != 0;
            if (!ToPage(e.Location, out int page, out PointF point))
            {
                StartMarquee(_pages.Count == 0 ? -1 : _currentPage, adding);
                return;
            }
            PageObject? hit = HitObject(page, point);
            _pressOnChosen = hit is not null && _selection.Count == 1 && _selection[0] == hit;
            if (hit is null && FieldAt(page, point) is { } clicked)
            {
                ClearSelection();
                FieldClicked?.Invoke(this, clicked);
                return;
            }
            if (hit is null)
            {
                // On the page's own text a drag picks the text, as it does in a PDF reader; elsewhere it draws a box.
                if (!adding && IsOverText?.Invoke(page, point) == true)
                {
                    ClearSelection();
                    StartTextPick(page, point, e.Clicks);
                    return;
                }
                StartMarquee(page, adding);
                return;
            }
            // Shift or Ctrl adds an object (and its group) to the selection, or takes it out.
            if (adding && page == _selectionPage)
                Select(page, _selection.Contains(hit) ? _selection.Except(GroupOf(page, hit)).ToList() : [.. _selection, hit]);
            else if (!_selection.Contains(hit))
                Select(page, [hit]);
            // A double-click inside a selected group picks out the one object under the pointer.
            if (e.Clicks == 2 && hit.Group is not null && _selection.Count > 1 && _selection.Contains(hit))
            {
                Select(page, [hit], withGroups: false);
                return;
            }
            if (e.Clicks == 2 && hit.Kind == MarkKind.Text) { BeginTextEdit(page, hit); return; }
            _drag = Drag.Move;
            _dragPage = page;
            _pressPage = _lastPage = point;
            return;
        }

        if (Tool is EditTool.LiftPen or EditTool.PenPath)
        {
            PenClick(e.Location, e.Clicks);
            return;
        }

        if (!ToPage(e.Location, out int target, out PointF start)) return;
        _dragPage = target;
        _pressPage = _lastPage = start;
        if (PlacesOnClick(Tool)) { PlaceOnClick(target, start); return; }
        _creating = NewObject?.Invoke(Tool);
        _creatingArea = null;
        if (_creating is null) return;
        _creating.Bounds = new RectangleF(start, SizeF.Empty);
        if (Tool is EditTool.Line or EditTool.Arrow) _creating.Strokes = [[start, start]];
        if (Tool == EditTool.Curve) _creating.Strokes = [[start, start, start]];
        if (Tool is EditTool.Draw or EditTool.RedactFreeform or EditTool.LiftFreeform) _creating.Strokes = [[start]];
        if (Tool == EditTool.Draw)
        {
            _creating.Pressures = Pressure is float pressure ? [[pressure]] : [];
            _snapped = false;
            _holdAnchor = e.Location;
            _holdTimer.Stop();
            if (_guide is not null)
            {
                GuideStroke(e.Location, starting: true);
                _drag = Drag.Create;
                return;
            }
            // A highlighter follows the lines of text it crosses, and the pointer's own path elsewhere.
            _marking = _creating.Pen == PenKind.Highlighter && IsOverText is not null ? [new HighlightRun(IsOverText(target, start), start)] : null;
            // Shift and a click: a straight line on from where the last stroke ended.
            if (_marking is null && ModifierKeys.HasFlag(Keys.Shift) && _lastInk is { } last && last.Page == target)
            {
                _creating.Strokes = [[last.Point, start]];
                if (_creating.Pressures.Count == 1) _creating.Pressures = [[_creating.Pressures[0][0], _creating.Pressures[0][0]]];
                _creating.FitToStrokes();
            }
        }
        _drag = Drag.Create;
    }

    // Picking and copying text --------------------------------------------------------------------

    void StartTextPick(int page, PointF from, int clicks)
    {
        _textPick = null;
        Invalidate();
        _drag = Drag.Text;
        _dragPage = page;
        _pressPage = _lastPage = from;
        if (clicks == 2) PickText(from, from);
    }

    /// <summary>The page's own text under a point, where nothing added sits on top of it.</summary>
    (int Page, PointF Point)? TextUnder(Point location) =>
        IsOverText is not null && ToPage(location, out int page, out PointF point) && HitObject(page, point) is null && IsOverText(page, point)
            ? (page, point) : null;

    void PickText(PointF from, PointF to)
    {
        IReadOnlyList<RectangleF>? lines = SelectText?.Invoke(_dragPage, from, to);
        _textPick = lines is { Count: > 0 } ? (_dragPage, from, to, lines) : null;
        Invalidate();
    }

    public bool HasTextPicked => _textPick is not null;

    public void CopyPickedText()
    {
        if (_textPick is not { } pick || TextBetween?.Invoke(pick.Page, pick.From, pick.To) is not { Length: > 0 } text) return;
        try
        {
            Clipboard.SetText(text);
            Announce("Copied the text.");
        }
        catch (System.Runtime.InteropServices.ExternalException) { Announce("Couldn't copy: another app is using the clipboard."); }
    }

    void ShowTextMenu(Point location)
    {
        ContextMenuStrip menu = Menus.Create();
        menu.Items.Add(Menus.Item("Copy", CopyPickedText, "Ctrl+C"));
        Menus.Show(menu, this, location);
    }

    /// <summary>A press on an empty part of the page: dragging from it draws a box that selects what it touches.</summary>
    void StartMarquee(int page, bool adding)
    {
        if (!adding) ClearSelection();
        if (page < 0) return;
        _drag = Drag.Marquee;
        _dragPage = page;
        _marqueeAdds = adding;
    }

    void UpdateMarquee(Point location)
    {
        if (_marquee is null && !PastDragThreshold(location)) return;
        _marquee = Rectangle.FromLTRB(Math.Min(_pressScreen.X, location.X), Math.Min(_pressScreen.Y, location.Y),
            Math.Max(_pressScreen.X, location.X), Math.Max(_pressScreen.Y, location.Y));
        InvalidateOverlay();
    }

    void FinishMarquee()
    {
        bool points = _marqueePoints;
        _marqueePoints = false;
        if (_marquee is not { } box || Document is null || _dragPage < 0) return;
        _marquee = null;
        PointF a = ToPagePoint(_dragPage, box.Location), b = ToPagePoint(_dragPage, new Point(box.Right, box.Bottom));
        var area = RectangleF.FromLTRB(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Max(a.X, b.X), Math.Max(a.Y, b.Y));
        if (points)
        {
            PickPointsIn(area);
            Invalidate();
            return;
        }
        var touched = Document.Pages[_dragPage].Objects.Where(item => !item.Hidden && !item.Locked && ShapeGeometry.VisibleBounds(item).IntersectsWith(area)).ToList();
        if (_marqueeAdds && _dragPage == _selectionPage) touched = [.. _selection.Union(touched)];
        Select(touched.Count == 0 ? -1 : _dragPage, touched);
        Invalidate();
    }

    static bool PlacesOnClick(EditTool tool) =>
        tool is EditTool.Text or EditTool.Date or EditTool.Note or EditTool.Check or EditTool.Cross or EditTool.Image or EditTool.Signature;

    /// <summary>
    /// Places what a one-click tool makes: text starts at the click, anything else is centred on it. Either way
    /// it stays on the page.
    /// </summary>
    void PlaceOnClick(int page, PointF point)
    {
        PageObject? placed = Tool switch
        {
            EditTool.Image => ImageObject(),
            EditTool.Signature => CurrentSignature?.Invoke(),
            _ => NewObject?.Invoke(Tool),
        };
        if (placed is null) return;

        PageEntry entry = Document!.Pages[page];
        bool centred = Tool is not (EditTool.Text or EditTool.Date);
        placed.Offset(point.X - placed.X - (centred ? placed.Width / 2 : 0), point.Y - placed.Y - (centred ? placed.Height / 2 : 0));
        placed.Offset(Math.Max(0, -placed.X), Math.Max(0, -placed.Y));
        placed.Offset(Math.Min(0, entry.Width - placed.X - placed.Width), Math.Min(0, entry.Height - placed.Y - placed.Height));
        if (placed.Kind == MarkKind.Text)
        {
            using Graphics g = CreateGraphics();
            placed.Height = Math.Max(placed.Height, PagePainter.TextHeight(g, placed));
        }
        bool typing = Tool == EditTool.Text;
        FinishTool();
        if (typing)
        {
            // The box joins the page once something is typed in it, so an empty click leaves no trace.
            _selection.Clear();
            BeginTextEdit(page, placed, isNew: true);
            return;
        }
        StartChange();
        entry.Objects.Add(placed);
        FinishChange();
        Select(page, [placed]);
        Placed?.Invoke(this, placed);
    }

    PageObject? ImageObject()
    {
        if (PickImage?.Invoke() is not { } data) return null;
        PageObject? item = NewObject?.Invoke(EditTool.Image);
        if (item is null) return null;
        item.ImageData = data;
        if (ImageCache.Get(item) is { } image)
        {
            float width = Math.Min(240, image.Width * 72f / Math.Max(1, image.HorizontalResolution));
            item.Width = width;
            item.Height = width * image.Height / image.Width;
        }
        return item;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        switch (_drag)
        {
            case Drag.Pan:
                AutoScrollPosition = new Point(_panOrigin.X - (e.X - _pressScreen.X), _panOrigin.Y - (e.Y - _pressScreen.Y));
                AfterScroll();
                return;
            case Drag.Move:
                MoveSelection(e);
                return;
            case Drag.Resize:
                ResizeSelection(e);
                return;
            case Drag.ResizeMany:
                ResizeMany(e);
                return;
            case Drag.ZoomScrub:
                if (!_scrubbed && !PastDragThreshold(e.Location)) return;
                _scrubbed = true;
                // Doubling for every 150 pixels or so dragged.
                ZoomAt(_scrubFrom * MathF.Pow(2, (e.X - _pressScreen.X) / (float)Px(150)), _pressScreen);
                return;
            case Drag.Rotate:
                TurnByHandle(e);
                return;
            case Drag.Create:
                UpdateCreating(e);
                return;
            case Drag.Marquee:
                UpdateMarquee(e.Location);
                return;
            case Drag.MathMove:
                _math.Move(new SizeF(e.X - _mathPress.X, e.Y - _mathPress.Y));
                _mathPress = e.Location;
                InvalidateOverlay();
                return;
            case Drag.MathTurn:
                _math.Turn(_mathPress, e.Location, _mathTurnFrom, ModifierKeys.HasFlag(Keys.Shift));
                _readout = $"{_math.Tilt:0}°";
                _readoutAt = new PointF(e.X + Px(16), e.Y - Px(34));
                InvalidateOverlay();
                return;
            case Drag.MathPencil:
                _math.SetPencil(e.Location);
                _readout = "r " + _math.Centimetres(_math.CompassRadius);
                _readoutAt = new PointF(e.X + Px(16), e.Y - Px(34));
                InvalidateOverlay();
                return;
            case Drag.Lasso:
                if (_lasso is null) return;
                PointF along = ToPagePointFree(_dragPage, e.Location);
                if (ToScreen(_dragPage, _lasso[^1]) is var previous && Math.Abs(previous.X - e.X) + Math.Abs(previous.Y - e.Y) < Px(3)) return;
                _lasso.Add(along);
                InvalidateOverlay();
                return;
            case Drag.Erase:
                PointF to = ToPagePoint(_dragPage, e.Location);
                EraseAlong(_lastPage, to);
                _lastPage = to;
                MoveEraser(e.Location);
                return;
            case Drag.Text:
                if (_textPick is null && !PastDragThreshold(e.Location)) return;
                _lastPage = ToPagePoint(_dragPage, e.Location);
                PickText(_pressPage, _lastPage);
                return;
            case Drag.PenHandle:
                PullPenHandle(e.Location);
                return;
            case Drag.Points:
                DragPoints(e.Location);
                return;
            case Drag.PointHandle:
                DragPointHandle(e.Location);
                return;
        }
        if (_picking is not null)
        {
            _pickAt = e.Location;
            InvalidateOverlay();
            return;
        }
        if (Tool is EditTool.EraseArea or EditTool.EraseStroke) MoveEraser(e.Location);
        if (_penPath is not null)
        {
            _penPointer = e.Location;
            InvalidateOverlay();
        }
        if (Tool == EditTool.VertexSelect) UpdateVertexHover(e.Location);
        UpdateCursor(e.Location);
    }

    bool PastDragThreshold(Point location) =>
        Math.Abs(location.X - _pressScreen.X) > SystemInformation.DragSize.Width || Math.Abs(location.Y - _pressScreen.Y) > SystemInformation.DragSize.Height;

    void MoveSelection(MouseEventArgs e)
    {
        if (!_changeStarted && !PastDragThreshold(e.Location)) return;
        if (_selection.All(item => item.Locked)) return;
        StartChange();
        // Not held to the page, so the selection can be carried over to another one.
        PointF point = ToPagePointFree(_dragPage, e.Location);
        float dx = point.X - _lastPage.X, dy = point.Y - _lastPage.Y;
        foreach (PageObject item in _selection.Where(item => !item.Locked)) item.Offset(dx, dy);
        _lastPage = point;
        Invalidate();
    }

    void ResizeSelection(MouseEventArgs e)
    {
        if (!_changeStarted && !PastDragThreshold(e.Location)) return;
        StartChange();
        PageObject item = _selection[0];
        PointF point = ToPagePoint(_dragPage, e.Location);
        if (ShapeGeometry.IsLine(item.Kind) && item.Strokes.FirstOrDefault() is { Count: >= 2 } points)
        {
            bool curve = item.Kind == MarkKind.Curve && points.Count >= 3;
            if (curve && _handle == 1) points[1] = BendThrough(points[0], point, points[^1]);
            else if (item.Kind == MarkKind.Spline && _handle < points.Count) points[_handle] = point;
            else points[_handle == 0 ? 0 : points.Count - 1] = point;
            ShapeGeometry.Fit(item);
            Invalidate();
            return;
        }
        if (_resizeOriginal is not { } original) return;
        // In the object's own frame, so a turned (or flipped, or on a turned page) object stretches along its sides.
        PointF from = ShapeGeometry.ToLocal(original, _pressPage), to = ShapeGeometry.ToLocal(original, point);
        float dx = to.X - from.X, dy = to.Y - from.Y;
        RectangleF start = _resizeStart;
        float left = start.Left, top = start.Top, right = start.Right, bottom = start.Bottom;
        if (_handle is 0 or 3 or 5) left += dx;
        if (_handle is 2 or 4 or 7) right += dx;
        if (_handle is 0 or 1 or 2) top += dy;
        if (_handle is 5 or 6 or 7) bottom += dy;
        if (ModifierKeys.HasFlag(Keys.Shift) && _handle is 0 or 2 or 5 or 7 && start.Width > 0)
        {
            float ratio = start.Height / start.Width, width = Math.Abs(right - left);
            if (_handle is 0 or 2) top = bottom - width * ratio; else bottom = top + width * ratio;
        }
        var local = RectangleF.FromLTRB(Math.Min(left, right), Math.Min(top, bottom), Math.Max(left, right), Math.Max(top, bottom));
        if (local.Width < 2 || local.Height < 2) return;
        // The new box's middle, put back where the old frame shows it, keeps the side not dragged in place.
        PointF middle = ShapeGeometry.ToPage(original, new PointF(local.X + local.Width / 2, local.Y + local.Height / 2))[0];
        item.Resize(new RectangleF(middle.X - local.Width / 2, middle.Y - local.Height / 2, local.Width, local.Height));
        Invalidate();
    }

    /// <summary>The box round several chosen objects as they show, or null when any of them is locked or there is one.</summary>
    RectangleF? ManyBox()
    {
        if (_selection.Count < 2 || _selectionPage < 0 || _selectionPage >= _pages.Count || _selection.All(item => item.Locked)) return null;
        return _selection.Select(ShapeGeometry.VisibleBounds).Aggregate(RectangleF.Union);
    }

    /// <summary>A box's handle points in page space, in the order single objects use (corners and sides), then its middle.</summary>
    static PointF[] BoxPoints(RectangleF b)
    {
        float cx = b.Left + b.Width / 2, cy = b.Top + b.Height / 2;
        return [new(b.Left, b.Top), new(cx, b.Top), new(b.Right, b.Top), new(b.Left, cy), new(b.Right, cy),
            new(b.Left, b.Bottom), new(cx, b.Bottom), new(b.Right, b.Bottom), new(cx, cy)];
    }

    List<RectangleF> ManyHandles(RectangleF box)
    {
        float size = Px(HandleSize), pad = Px(3) / Math.Max(0.01f, PixelsPerPoint);
        return [.. BoxPoints(RectangleF.Inflate(box, pad, pad)).Take(8).Select(p => ToScreen(_selectionPage, p))
            .Select(p => new RectangleF(p.X - size / 2, p.Y - size / 2, size, size))];
    }

    int? ManyHandleAt(Point location)
    {
        if (ManyBox() is not { } box) return null;
        List<RectangleF> handles = ManyHandles(box);
        for (int i = 0; i < handles.Count; i++)
            if (RectangleF.Inflate(handles[i], Px(3), Px(3)).Contains(location)) return i;
        return null;
    }

    /// <summary>
    /// Resizes several objects together, as a design app resizes a selection: the box round them stretches from the
    /// handle held (Shift keeps its shape at a corner), and each object is scaled from where it sat in it. Lines and
    /// drawings have their points moved; shapes, text and pictures get a new box (and text a matching size).
    /// </summary>
    void ResizeMany(MouseEventArgs e)
    {
        if (_manyFrom is null || (!_changeStarted && !PastDragThreshold(e.Location))) return;
        StartChange();
        PointF point = ToPagePointFree(_dragPage, e.Location);
        float dx = point.X - _pressPage.X, dy = point.Y - _pressPage.Y;
        RectangleF start = _manyBox;
        float left = start.Left, top = start.Top, right = start.Right, bottom = start.Bottom;
        if (_handle is 0 or 3 or 5) left += dx;
        if (_handle is 2 or 4 or 7) right += dx;
        if (_handle is 0 or 1 or 2) top += dy;
        if (_handle is 5 or 6 or 7) bottom += dy;
        if (ModifierKeys.HasFlag(Keys.Shift) && _handle is 0 or 2 or 5 or 7 && start.Width > 0)
        {
            float ratio = start.Height / start.Width, width = Math.Abs(right - left);
            if (_handle is 0 or 2) top = bottom - width * ratio; else bottom = top + width * ratio;
        }
        if (Math.Abs(right - left) < 4 || Math.Abs(bottom - top) < 4) return;
        var box = RectangleF.FromLTRB(Math.Min(left, right), Math.Min(top, bottom), Math.Max(left, right), Math.Max(top, bottom));
        float sx = start.Width < 0.01f ? 1 : box.Width / start.Width, sy = start.Height < 0.01f ? 1 : box.Height / start.Height;
        PointF Map(PointF p) => new(box.X + (p.X - start.X) * sx, box.Y + (p.Y - start.Y) * sy);
        foreach (var (item, was) in _manyFrom)
        {
            // Back to how it was, then scaled to the new box.
            item.Bounds = was.Bounds;
            item.Strokes = [.. was.Strokes.Select(stroke => stroke.ToList())];
            item.Erased = [.. was.Erased.Select(path => path.ToList())];
            item.ErasedWidths = [.. was.ErasedWidths];
            item.FontSize = was.FontSize;
            if (!ShapeGeometry.TurnsAsBox(item.Kind) && item.Strokes.Count > 0)
            {
                using var scale = new Matrix(sx, 0, 0, sy, box.X - start.X * sx, box.Y - start.Y * sy);
                Transform(item, scale);
                continue;
            }
            // A turned box keeps its turn: its middle moves with the box, and its sides scale along the page's
            // axes they lie closest to.
            PointF middle = Map(new PointF(was.X + was.Width / 2, was.Y + was.Height / 2));
            bool across = Math.Abs(Math.Abs(Normalize(was.Rotation)) - 90) < 45;
            float width = was.Width * (across ? sy : sx), height = was.Height * (across ? sx : sy);
            item.Resize(new RectangleF(middle.X - width / 2, middle.Y - height / 2, Math.Max(1, width), Math.Max(1, height)));
            if (item.Kind == MarkKind.Text) item.FontSize = Math.Max(1, was.FontSize * MathF.Sqrt(sx * sy));
        }
        Invalidate();
    }

    static double AngleOf(PointF centre, PointF point) => Math.Atan2(point.Y - centre.Y, point.X - centre.X) * 180 / Math.PI;

    /// <summary>Turning with the round handle; Shift keeps to steps of 15 degrees.</summary>
    void TurnByHandle(MouseEventArgs e)
    {
        if (!_changeStarted && !PastDragThreshold(e.Location)) return;
        StartChange();
        PageObject item = _selection[0];
        double angle = _turnStart + AngleOf(_turnCentre, ToPagePoint(_dragPage, e.Location)) - _turnFrom;
        if (ModifierKeys.HasFlag(Keys.Shift)) angle = Math.Round(angle / 15) * 15;
        if (ShapeGeometry.TurnsAsBox(item.Kind)) item.Rotation = Normalize((float)angle);
        else if (_resizeOriginal is { } original) TurnPoints(item, original, Normalize((float)angle) - _turnStart, _turnCentre);
        Invalidate();
    }

    /// <summary>An angle as -180 to 180 degrees.</summary>
    static float Normalize(float degrees)
    {
        degrees %= 360;
        if (degrees > 180) degrees -= 360;
        if (degrees <= -180) degrees += 360;
        return Math.Abs(degrees) < 0.01f ? 0 : degrees;
    }

    // How far each line, curve or drawing has been turned since it was chosen, for the angle box (their points
    // move as they turn, so they keep no angle of their own).
    readonly Dictionary<Guid, float> _pointTurns = [];

    /// <summary>The angle the angle box shows for an object: its own, or how far its points were turned.</summary>
    public float AngleShown(PageObject item) => ShapeGeometry.TurnsAsBox(item.Kind) ? item.Rotation : _pointTurns.GetValueOrDefault(item.Id);

    /// <summary>Puts an object's points (and what was rubbed out of it) where they are once turned from where they were.</summary>
    void TurnPoints(PageObject item, PageObject original, float degrees, PointF centre)
    {
        using var turn = new Matrix();
        turn.RotateAt(degrees, centre);
        item.Strokes = [.. original.Strokes.Select(stroke => stroke.ToList())];
        item.Erased = [.. original.Erased.Select(path => path.ToList())];
        Transform(item, turn);
        _pointTurns[item.Id] = Normalize(AngleShown(original) + degrees);
    }

    static bool Turnable(PageObject item) => item.Kind is not (MarkKind.Highlight or MarkKind.Underline or MarkKind.Strikeout or MarkKind.Note or MarkKind.Redaction);

    public bool CanTurn => _selection.Any(Turnable);

    /// <summary>
    /// Turns the selection about its middle: shapes, text and pictures keep their form and turn; lines and drawings
    /// have their points moved round.
    /// </summary>
    public void RotateSelection(float degrees)
    {
        var items = _selection.Where(Turnable).ToList();
        if (items.Count == 0) return;
        RectangleF area = items.Select(ShapeGeometry.VisibleBounds).Aggregate(RectangleF.Union);
        var pivot = new PointF(area.X + area.Width / 2, area.Y + area.Height / 2);
        using var turn = new Matrix();
        turn.RotateAt(degrees, pivot);
        StartChange();
        foreach (PageObject item in items)
        {
            if (ShapeGeometry.TurnsAsBox(item.Kind))
            {
                PointF[] middle = [new(item.X + item.Width / 2, item.Y + item.Height / 2)];
                float x = middle[0].X, y = middle[0].Y;
                turn.TransformPoints(middle);
                item.Offset(middle[0].X - x, middle[0].Y - y);
                item.Rotation = Normalize(item.Rotation + degrees);
            }
            else Transform(item, turn);
        }
        FinishChange();
    }

    /// <summary>Sets how far the chosen shapes, text and pictures are turned, each about its own middle.</summary>
    public void SetRotation(float degrees, object? session = null)
    {
        if (!_selection.Any(Turnable)) return;
        ChangeSelection(item =>
        {
            if (!Turnable(item)) return;
            if (ShapeGeometry.TurnsAsBox(item.Kind))
            {
                item.Rotation = Normalize(degrees);
                return;
            }
            // Lines and drawings turn by the difference from the angle shown, about their middle.
            float by = Normalize(degrees) - AngleShown(item);
            if (by == 0) return;
            PageObject before = item.Clone();
            TurnPoints(item, before, by, new PointF(item.X + item.Width / 2, item.Y + item.Height / 2));
        }, session);
    }

    /// <summary>Flips the selection across (left for right) or down (top for bottom), about its middle.</summary>
    public void FlipSelection(bool across)
    {
        var items = _selection.Where(Turnable).ToList();
        if (items.Count == 0) return;
        RectangleF area = items.Select(ShapeGeometry.VisibleBounds).Aggregate(RectangleF.Union);
        float pivotX = area.X + area.Width / 2, pivotY = area.Y + area.Height / 2;
        using var mirror = new Matrix(across ? -1 : 1, 0, 0, across ? 1 : -1, across ? 2 * pivotX : 0, across ? 0 : 2 * pivotY);
        StartChange();
        foreach (PageObject item in items)
        {
            if (ShapeGeometry.TurnsAsBox(item.Kind))
            {
                float x = item.X + item.Width / 2, y = item.Y + item.Height / 2;
                item.Offset(across ? 2 * (pivotX - x) : 0, across ? 0 : 2 * (pivotY - y));
                // A flip after a turn is the opposite turn after the flip.
                if (across) item.FlipX = !item.FlipX; else item.FlipY = !item.FlipY;
                item.Rotation = Normalize(-item.Rotation);
            }
            else Transform(item, mirror);
        }
        FinishChange();
    }

    /// <summary>Moves every point of a line, drawing or polygon through a transform, then fits its box.</summary>
    static void Transform(PageObject item, Matrix matrix)
    {
        foreach (List<PointF> stroke in item.Strokes.Concat(item.Erased))
        {
            PointF[] points = [.. stroke];
            matrix.TransformPoints(points);
            for (int i = 0; i < points.Length; i++) stroke[i] = points[i];
        }
        if (item.Strokes.Count > 0) ShapeGeometry.Fit(item);
    }

    // Erasing --------------------------------------------------------------------------------------------

    static bool Erasable(PageObject item) => !item.Hidden && !item.Locked && item.Kind is not (MarkKind.Text or MarkKind.Note or MarkKind.Redaction);

    /// <summary>
    /// The eraser moving from one point to another: the stroke eraser takes away whatever it touches; the eraser
    /// rubs out what lies under it, of anything but text (points of drawings, parts of shapes, lines and pictures).
    /// </summary>
    void EraseAlong(PointF a, PointF b)
    {
        if (Document is null || _dragPage < 0 || _dragPage >= Document.Pages.Count) return;
        List<PageObject> objects = Document.Pages[_dragPage].Objects;
        bool whole = Tool == EditTool.EraseStroke;
        float radius = whole ? Px(6) / PixelsPerPoint : EraserSize / 2;
        RectangleF reach = RectangleF.FromLTRB(Math.Min(a.X, b.X) - radius, Math.Min(a.Y, b.Y) - radius, Math.Max(a.X, b.X) + radius, Math.Max(a.Y, b.Y) + radius);
        var touched = new HashSet<PageObject>();
        RectangleF changed = RectangleF.Empty;
        for (int i = objects.Count - 1; i >= 0; i--)
        {
            PageObject item = objects[i];
            if (!Erasable(item)) continue;
            RectangleF box = ShapeGeometry.VisibleBounds(item);
            float pen = ShapeGeometry.PenWidth(item);
            box.Inflate(pen, pen);
            if (!box.IntersectsWith(reach) || !Touches(item, a, b, radius)) continue;
            touched.Add(item);
            changed = changed.IsEmpty ? box : RectangleF.Union(changed, box);
            StartChange();
            ChangedIn(_dragPage, box);
            _erased = true;
            if (whole) objects.RemoveAt(i);
            else if (item.Kind == MarkKind.Ink)
            {
                if (!RubInk(item, a, b, radius)) objects.RemoveAt(i);
            }
            else
            {
                PointF from = ShapeGeometry.ToLocal(item, a), to = ShapeGeometry.ToLocal(item, b);
                if (!_rubbing.TryGetValue(item, out List<PointF>? path))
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
        if (touched.Count > 0) RepaintPagePart(_dragPage, changed);
    }

    /// <summary>
    /// Something changed in one part of a page: its picture is drawn again there alone, and only that part of the
    /// screen, so rubbing out across a page full of writing doesn't draw all of the writing on every move.
    /// </summary>
    void RepaintPagePart(int page, RectangleF area)
    {
        if (Document is null || page < 0 || page >= _pages.Count) return;
        Rectangle part = Rectangle.Inflate(Rectangle.Round(ToScreen(page, area)), Px(2), Px(2));
        if (_pictures.TryGetValue(page, out PagePicture? picture))
        {
            RectangleF rect = ScreenRect(page);
            var origin = new Point((int)MathF.Floor(rect.X), (int)MathF.Floor(rect.Y));
            using Graphics g = Graphics.FromImage(picture.Bitmap);
            g.SetClip(part with { X = part.X - origin.X, Y = part.Y - origin.Y });
            g.Clear(Color.Transparent);
            PagePainter.DrawPage(g, Document.Pages[page], picture.Render, new RectangleF(picture.Offset, picture.Size), item => item != picture.Editing, picture.Redactions);
        }
        InvalidateOverlay(part);
    }

    /// <summary>Whether the eraser, moving from one point to another, touches an object's ink, outline, fill or picture.</summary>
    static bool Touches(PageObject item, PointF a, PointF b, float radius)
    {
        float length = ShapeGeometry.Distance(a, b);
        int steps = Math.Clamp((int)(length / Math.Max(0.5f, radius / 2)), 1, 200);
        GraphicsPath? outline = ShapeGeometry.IsClosedShape(item.Kind) ? ShapeGeometry.Outline(item) : null;
        using var edge = new Pen(Color.Black, Math.Max(0.1f, item.StrokeWidth) + 2 * radius);
        try
        {
            for (int i = 0; i <= steps; i++)
            {
                PointF p = new(a.X + (b.X - a.X) * i / steps, a.Y + (b.Y - a.Y) * i / steps);
                if (outline is not null)
                {
                    PointF local = ShapeGeometry.ToLocal(item, p);
                    if (item.FillColor >> 24 != 0 && outline.IsVisible(local)) return true;
                    if (outline.IsOutlineVisible(local, edge)) return true;
                }
                else if (Hits(item, p, radius)) return true;
            }
            return false;
        }
        finally { outline?.Dispose(); }
    }

    /// <summary>
    /// Takes the points of a drawing that lie under the eraser out, splitting strokes where it crosses them. False
    /// when nothing of the drawing is left.
    /// </summary>
    static bool RubInk(PageObject item, PointF a, PointF b, float radius)
    {
        a = ShapeGeometry.ToLocal(item, a);
        b = ShapeGeometry.ToLocal(item, b);
        float reach = radius + ShapeGeometry.PenWidth(item) / 2;
        bool pressured = item.Pressures.Count == item.Strokes.Count;
        var strokes = new List<List<PointF>>();
        var pressures = new List<List<float>>();
        for (int s = 0; s < item.Strokes.Count; s++)
        {
            List<PointF> stroke = item.Strokes[s];
            List<float>? weights = pressured && item.Pressures[s].Count == stroke.Count ? item.Pressures[s] : null;
            // Points closer together than the eraser, so it can't slip between two of them.
            var points = new List<PointF>();
            var pressure = new List<float>();
            for (int i = 0; i < stroke.Count; i++)
            {
                if (i > 0)
                {
                    float gap = ShapeGeometry.Distance(stroke[i - 1], stroke[i]);
                    int extra = Math.Min(200, (int)(gap / Math.Max(0.3f, radius / 2)));
                    for (int k = 1; k <= extra; k++)
                    {
                        float t = k / (float)(extra + 1);
                        points.Add(ShapeGeometry.Lerp(stroke[i - 1], stroke[i], t));
                        pressure.Add(weights is null ? 1 : weights[i - 1] + (weights[i] - weights[i - 1]) * t);
                    }
                }
                points.Add(stroke[i]);
                pressure.Add(weights?[i] ?? 1);
            }
            List<PointF>? run = null;
            List<float>? runPressure = null;
            for (int i = 0; i < points.Count; i++)
            {
                if (Distance(points[i], a, b) <= reach)
                {
                    run = null;
                    continue;
                }
                if (run is null)
                {
                    strokes.Add(run = []);
                    pressures.Add(runPressure = []);
                }
                run.Add(points[i]);
                runPressure!.Add(pressure[i]);
            }
        }
        // A crumb left between two passes goes too.
        for (int i = strokes.Count - 1; i >= 0; i--)
            if (strokes[i].Count < 2) { strokes.RemoveAt(i); pressures.RemoveAt(i); }
        if (strokes.Count == 0) return false;
        item.Strokes = strokes;
        item.Pressures = pressured ? pressures : [];
        item.FitToStrokes();
        return true;
    }

    void FinishErasing()
    {
        _rubbing.Clear();
        _lastErase = (_dragPage, _lastPage);
        if (!_erased) return;
        _erased = false;
        FinishChange();
        Announce("Erased.");
    }

    // Vertex Select --------------------------------------------------------------------------------------

    /// <summary>Kinds whose own points Vertex Select moves; the other shapes and lines become paths when first edited.</summary>
    static bool HasOwnPoints(PageObject item) => item.Kind is MarkKind.Path or MarkKind.Polygon or MarkKind.Line or MarkKind.Arrow
        or MarkKind.Spline or MarkKind.Ink || item is { Kind: MarkKind.Redaction, RedactShape: RedactShape.Freeform };

    static bool HasPoints(PageObject item) => (HasOwnPoints(item) && item.Strokes.Count > 0) || PathEditing.CanBecomePath(item);

    /// <summary>The object as Vertex Select edits it: itself, or for a shape not yet a path, the path it would become.</summary>
    static PageObject Editable(PageObject item)
    {
        if (HasOwnPoints(item) || !PathEditing.CanBecomePath(item)) return item;
        PageObject path = item.Clone();
        PathEditing.MakePath(path);
        return path;
    }

    /// <summary>Makes a shape the path it shows as, the first time one of its points is moved.</summary>
    static void MakeEditable(PageObject item)
    {
        if (!HasOwnPoints(item) && PathEditing.CanBecomePath(item)) PathEditing.MakePath(item);
    }

    /// <summary>The points Vertex Select shows: a path's or polygon's corners, a line's ends, every point of a drawing.</summary>
    static List<(int Stroke, int Index, PointF At)> PointsOf(PageObject item)
    {
        PageObject source = Editable(item);
        var points = new List<(int, int, PointF)>();
        if (!HasOwnPoints(source)) return points;
        int strokes = source.Kind == MarkKind.Ink ? source.Strokes.Count : Math.Min(1, source.Strokes.Count);
        for (int s = 0; s < strokes; s++)
            for (int i = 0; i < source.Strokes[s].Count; i++) points.Add((s, i, source.Strokes[s][i]));
        return points;
    }

    PointF[] ScreenPoints(int page, IEnumerable<PointF> points)
    {
        PointF[] result = [.. points];
        if (result.Length == 0) return result;
        using Matrix matrix = PageMatrix(page);
        matrix.TransformPoints(result);
        return result;
    }

    /// <summary>The point of the object being edited under the pointer, if any.</summary>
    (int Stroke, int Index)? PointAt(PageObject item, Point location)
    {
        if (_selectionPage < 0 || _selectionPage >= _pages.Count) return null;
        var points = PointsOf(item);
        PointF[] screen = ScreenPoints(_selectionPage, points.Select(p => p.At));
        float reach = Px(5), nearest = float.MaxValue;
        (int, int)? best = null;
        for (int k = 0; k < screen.Length; k++)
        {
            float gap = Math.Max(Math.Abs(screen[k].X - location.X), Math.Abs(screen[k].Y - location.Y));
            if (gap <= reach && gap < nearest) (nearest, best) = (gap, (points[k].Stroke, points[k].Index));
        }
        return best;
    }

    /// <summary>The handles shown on a path: those of the points picked, and those of the pieces either side of them.</summary>
    List<(int Index, bool Out)> HandlesShown(PageObject path)
    {
        var shown = new List<(int, bool)>();
        if (!PathEditing.IsWellFormed(path)) return shown;
        int count = path.Strokes[0].Count;
        var wanted = new HashSet<(int, bool)>();
        foreach (var (_, i) in _anchors)
        {
            if (i >= count) continue;
            wanted.Add((i, false));
            wanted.Add((i, true));
            if (path.Closed || i > 0) wanted.Add(((i - 1 + count) % count, true));
            if (path.Closed || i < count - 1) wanted.Add(((i + 1) % count, false));
        }
        foreach (var (i, isOut) in wanted)
            if (ShapeGeometry.Distance((isOut ? PathEditing.Outs(path) : PathEditing.Ins(path))[i], path.Strokes[0][i]) > 0.01f) shown.Add((i, isOut));
        return shown;
    }

    (int Index, bool Out)? HandleOfPointAt(PageObject item, Point location)
    {
        PageObject path = Editable(item);
        if (_selectionPage < 0 || _selectionPage >= _pages.Count) return null;
        foreach (var (i, isOut) in HandlesShown(path))
        {
            PointF handle = ToScreen(_selectionPage, (isOut ? PathEditing.Outs(path) : PathEditing.Ins(path))[i]);
            if (Math.Abs(handle.X - location.X) <= Px(5) && Math.Abs(handle.Y - location.Y) <= Px(5)) return (i, isOut);
        }
        return null;
    }

    /// <summary>
    /// The piece of an object's outline under a page point: the points at its two ends, how far along it the point is
    /// (0 to 1) and the point on the outline there.
    /// </summary>
    ((int Stroke, int Index) From, (int Stroke, int Index) To, float T, PointF At)? SegmentAt(PageObject item, PointF point)
    {
        PageObject source = Editable(item);
        float reach = Px(HitTolerance) / PixelsPerPoint + ShapeGeometry.PenWidth(source) / 2;
        if (source.Kind == MarkKind.Path)
        {
            if (PathEditing.Nearest(source, point) is not { } near || near.Distance > reach) return null;
            return ((0, near.Segment), (0, (near.Segment + 1) % source.Strokes[0].Count), near.T, PathEditing.At(PathEditing.Segment(source, near.Segment), near.T));
        }
        if (!HasOwnPoints(source) || source.Strokes.Count == 0) return null;
        if (source.Kind == MarkKind.Spline && source.Strokes[0] is { Count: >= 2 } through)
        {
            const int Steps = 16;
            PointF[] curve = ShapeGeometry.SplinePoints(through, Steps);
            for (int k = 1; k < curve.Length; k++)
            {
                if (Distance(point, curve[k - 1], curve[k]) > reach) continue;
                int piece = Math.Min((k - 1) / Steps, through.Count - 2);
                return ((0, piece), (0, piece + 1), ((k - 1) % Steps + 0.5f) / Steps, curve[k]);
            }
            return null;
        }
        bool closed = source.Kind is MarkKind.Polygon or MarkKind.Redaction;
        int strokes = source.Kind == MarkKind.Ink ? source.Strokes.Count : 1;
        for (int s = 0; s < strokes; s++)
        {
            List<PointF> points = source.Strokes[s];
            int pieces = closed ? points.Count : points.Count - 1;
            for (int i = 0; i < pieces; i++)
            {
                PointF a = points[i], b = points[(i + 1) % points.Count];
                if (Distance(point, a, b) > reach) continue;
                float dx = b.X - a.X, dy = b.Y - a.Y, lengthSquared = dx * dx + dy * dy;
                float t = lengthSquared == 0 ? 0 : Math.Clamp(((point.X - a.X) * dx + (point.Y - a.Y) * dy) / lengthSquared, 0, 1);
                return ((s, i), (s, (i + 1) % points.Count), t, ShapeGeometry.Lerp(a, b, t));
            }
        }
        return null;
    }

    /// <summary>
    /// A press with Vertex Select, as a vector app's direct selection takes it: on a handle it drags the handle; on a
    /// point it picks the point (Shift adds it or takes it out) and drags the points picked; on the outline between
    /// two points it drags that piece (a double-click puts a point there); on an object it picks it and drags it whole;
    /// elsewhere it draws a box that picks the points inside. Alt on a point pulls new handles out of it, or with a
    /// click turns a corner smooth and a smooth point into a corner.
    /// </summary>
    void VertexPress(MouseEventArgs e)
    {
        bool adding = ModifierKeys.HasFlag(Keys.Shift), alt = ModifierKeys.HasFlag(Keys.Alt);
        PageObject? target = _selection.Count == 1 && !_selection[0].Locked && HasPoints(_selection[0]) ? _selection[0] : null;
        _heldHandle = null;
        _pullingHandles = false;
        if (target is not null)
        {
            _dragPage = _selectionPage;
            _pressPage = ToPagePointFree(_selectionPage, e.Location);
            if (HandleOfPointAt(target, e.Location) is { } handle)
            {
                _heldHandle = handle;
                _drag = Drag.PointHandle;
                return;
            }
            if (PointAt(target, e.Location) is { } point)
            {
                if (alt)
                {
                    _anchors.Clear();
                    _anchors.Add(point);
                    _heldHandle = (point.Index, true);
                    _pullingHandles = true;
                    _drag = Drag.PointHandle;
                    Invalidate();
                    return;
                }
                if (adding && !_anchors.Remove(point)) _anchors.Add(point);
                else if (!adding && !_anchors.Contains(point))
                {
                    _anchors.Clear();
                    _anchors.Add(point);
                }
                _drag = Drag.Points;
                Invalidate();
                return;
            }
        }
        if (!ToPage(e.Location, out int page, out PointF at))
        {
            if (!adding) ClearSelection();
            return;
        }
        if (target is not null && page == _selectionPage && SegmentAt(target, at) is { } piece)
        {
            if (e.Clicks == 2)
            {
                AddPointAt(target, piece);
                return;
            }
            if (!adding) _anchors.Clear();
            _anchors.Add(piece.From);
            _anchors.Add(piece.To);
            _drag = Drag.Points;
            Invalidate();
            return;
        }
        if (HitObject(page, at) is { } hit)
        {
            if (!(_selection.Count == 1 && _selection[0] == hit)) Select(page, [hit], withGroups: false);
            _anchors.Clear();
            Invalidate();
            if (e.Clicks == 2 && hit.Kind == MarkKind.Text)
            {
                BeginTextEdit(page, hit);
                return;
            }
            _drag = Drag.Move;
            _dragPage = page;
            _pressPage = _lastPage = at;
            return;
        }
        if (!adding) ClearSelection();
        _drag = Drag.Marquee;
        _dragPage = page;
        _marqueeAdds = adding;
        _marqueePoints = true;
        Invalidate();
    }

    /// <summary>Dragging the points picked, with their handles; Shift keeps the move to steps of 45 degrees.</summary>
    void DragPoints(Point location)
    {
        if (_selection is not [var item] || item.Locked) return;
        if (!_changeStarted)
        {
            if (!PastDragThreshold(location)) return;
            StartChange();
            MakeEditable(item);
            _pointsFrom = item.Clone();
        }
        if (_pointsFrom is not { } from) return;
        PointF now = ToPagePointFree(_dragPage, location);
        float dx = now.X - _pressPage.X, dy = now.Y - _pressPage.Y;
        if (ModifierKeys.HasFlag(Keys.Shift)) (dx, dy) = (Snap45(PointF.Empty, new PointF(dx, dy)).X, Snap45(PointF.Empty, new PointF(dx, dy)).Y);
        item.Strokes = [.. from.Strokes.Select(stroke => stroke.ToList())];
        MovePoints(item, dx, dy);
        Invalidate();
    }

    void MovePoints(PageObject item, float dx, float dy)
    {
        foreach (var (s, i) in _anchors)
        {
            if (s >= item.Strokes.Count || i >= item.Strokes[s].Count) continue;
            if (item.Kind == MarkKind.Path) PathEditing.Move(item, i, dx, dy);
            else item.Strokes[s][i] = new PointF(item.Strokes[s][i].X + dx, item.Strokes[s][i].Y + dy);
        }
        ShapeGeometry.Fit(item);
    }

    /// <summary>
    /// Dragging a handle: the path bends after it. The other handle of a smooth point turns to stay in line (keeping
    /// its length) unless Alt is held, which makes the point a corner; handles pulled out of a point with Alt stay
    /// the same length both ways.
    /// </summary>
    void DragPointHandle(Point location)
    {
        if (_selection is not [var item] || item.Locked || _heldHandle is not { } held) return;
        if (!_changeStarted)
        {
            if (!PastDragThreshold(location) || (item.Kind != MarkKind.Path && !PathEditing.CanBecomePath(item))) return;
            StartChange();
            PathEditing.MakePath(item);
            if (!PathEditing.IsWellFormed(item) || held.Index >= item.Strokes[0].Count) return;
            _pointsFrom = item.Clone();
            _handleSmooth = PathEditing.IsSmooth(item, held.Index);
        }
        if (_pointsFrom is not { } from || !PathEditing.IsWellFormed(item)) return;
        int i = held.Index;
        PointF anchor = PathEditing.Anchors(from)[i], pull = ToPagePointFree(_dragPage, location);
        if (ModifierKeys.HasFlag(Keys.Shift)) pull = Snap45(anchor, pull);
        List<PointF> moved = held.Out ? PathEditing.Outs(item) : PathEditing.Ins(item), other = held.Out ? PathEditing.Ins(item) : PathEditing.Outs(item);
        moved[i] = pull;
        if (_pullingHandles) other[i] = new PointF(2 * anchor.X - pull.X, 2 * anchor.Y - pull.Y);
        else if (_handleSmooth && !ModifierKeys.HasFlag(Keys.Alt))
        {
            PointF was = (held.Out ? PathEditing.Ins(from) : PathEditing.Outs(from))[i];
            float length = ShapeGeometry.Distance(anchor, was), reach = ShapeGeometry.Distance(anchor, pull);
            if (reach > 0.01f) other[i] = new PointF(anchor.X - (pull.X - anchor.X) / reach * length, anchor.Y - (pull.Y - anchor.Y) / reach * length);
        }
        ShapeGeometry.Fit(item);
        Invalidate();
    }

    void FinishPointDrag()
    {
        bool pulled = _pullingHandles;
        (int Index, bool Out)? held = _heldHandle;
        _pointsFrom = null;
        _pullingHandles = false;
        _heldHandle = null;
        if (_changeStarted)
        {
            FinishChange();
            return;
        }
        // Alt and a click (no drag) on a point: a corner becomes smooth, a smooth point a corner.
        if (pulled && held is { } point && _selection is [var item])
        {
            PageObject view = Editable(item);
            SetSmooth(item, [point.Index], smooth: !PathEditing.IsWellFormed(view) || PathEditing.IsCorner(view, point.Index));
        }
    }

    /// <summary>Gives points handles along the way the path runs, or takes their handles off, making them corners.</summary>
    void SetSmooth(PageObject item, List<int> indexes, bool smooth)
    {
        if (item.Kind != MarkKind.Path && !PathEditing.CanBecomePath(item)) return;
        ChangeObject(item, changing =>
        {
            PathEditing.MakePath(changing);
            if (!PathEditing.IsWellFormed(changing)) return;
            foreach (int i in indexes.Where(i => i < changing.Strokes[0].Count))
                if (smooth) PathEditing.MakeSmooth(changing, i); else PathEditing.MakeCorner(changing, i);
            ShapeGeometry.Fit(changing);
        });
        Announce(smooth ? "Made smooth." : "Made a corner.");
    }

    /// <summary>Closes a path, or opens it: at the one point picked (which becomes both its ends), or else between its last point and first.</summary>
    void SetClosed(PageObject item, bool closed)
    {
        int? cut = _anchors.Select(anchor => anchor.Index).Distinct().ToList() is [int only] ? only : null;
        ChangeObject(item, changing =>
        {
            PathEditing.MakePath(changing);
            if (!PathEditing.IsWellFormed(changing)) return;
            if (!closed && changing.Closed && cut is int at && at < changing.Strokes[0].Count)
            {
                for (int list = 0; list < 3; list++)
                    changing.Strokes[list] = [.. changing.Strokes[list].Skip(at), .. changing.Strokes[list].Take(at)];
                List<PointF> anchors = PathEditing.Anchors(changing);
                anchors.Add(anchors[0]);
                PathEditing.Ins(changing).Add(PathEditing.Ins(changing)[0]);
                PathEditing.Outs(changing).Add(anchors[0]);
                PathEditing.Ins(changing)[0] = anchors[0];
            }
            changing.Closed = closed;
            ShapeGeometry.Fit(changing);
        });
        _anchors.Clear();
        Announce(closed ? "Closed the path." : "Opened the path.");
    }

    /// <summary>Puts a new point on the outline where it was clicked, keeping the shape of a path.</summary>
    void AddPointAt(PageObject item, ((int Stroke, int Index) From, (int Stroke, int Index) To, float T, PointF At) piece)
    {
        int added = -1, stroke = piece.From.Stroke;
        ChangeObject(item, changing =>
        {
            if (changing.Kind is MarkKind.Line or MarkKind.Arrow || !HasOwnPoints(changing)) PathEditing.MakePath(changing);
            if (changing.Kind == MarkKind.Path)
            {
                if (PathEditing.IsWellFormed(changing)) added = PathEditing.Insert(changing, piece.From.Index, piece.T);
                stroke = 0;
            }
            else if (stroke < changing.Strokes.Count)
            {
                added = piece.From.Index + 1;
                changing.Strokes[stroke].Insert(added, piece.At);
                if (changing.Pressures.Count == changing.Strokes.Count && changing.Pressures[stroke].Count == changing.Strokes[stroke].Count - 1)
                    changing.Pressures[stroke].Insert(added, changing.Pressures[stroke][piece.From.Index]);
            }
            ShapeGeometry.Fit(changing);
        });
        _anchors.Clear();
        if (added >= 0) _anchors.Add((stroke, added));
        Invalidate();
        Announce("Added a point.");
    }

    /// <summary>Takes the points picked out; an object left with too few points to show goes too.</summary>
    void DeletePoints()
    {
        if (_selection is not [var item] || item.Locked || _anchors.Count == 0 || Document is null || _selectionPage < 0) return;
        var picked = _anchors.ToList();
        bool gone = false;
        StartChange();
        MakeEditable(item);
        if (item.Kind == MarkKind.Path)
        {
            foreach (int i in picked.Select(p => p.Index).Distinct().OrderByDescending(i => i))
                if (i < item.Strokes[0].Count && !PathEditing.Remove(item, i)) { gone = true; break; }
        }
        else
        {
            foreach (var group in picked.GroupBy(p => p.Stroke).Where(group => group.Key < item.Strokes.Count))
            {
                List<PointF> points = item.Strokes[group.Key];
                List<float>? pressure = item.Pressures.Count == item.Strokes.Count && item.Pressures[group.Key].Count == points.Count ? item.Pressures[group.Key] : null;
                foreach (int i in group.Select(p => p.Index).Where(i => i < points.Count).OrderByDescending(i => i))
                {
                    points.RemoveAt(i);
                    pressure?.RemoveAt(i);
                }
            }
            if (item.Kind == MarkKind.Ink)
            {
                bool pressured = item.Pressures.Count == item.Strokes.Count;
                for (int s = item.Strokes.Count - 1; s >= 0; s--)
                    if (item.Strokes[s].Count < 2)
                    {
                        item.Strokes.RemoveAt(s);
                        if (pressured) item.Pressures.RemoveAt(s);
                    }
                gone = item.Strokes.Count == 0;
            }
            else gone = item.Strokes[0].Count < (item.Kind is MarkKind.Polygon or MarkKind.Redaction ? 3 : 2);
        }
        if (gone) Document.Pages[_selectionPage].Objects.Remove(item);
        else ShapeGeometry.Fit(item);
        FinishChange();
        _anchors.Clear();
        if (gone) ClearSelection();
        Invalidate();
        Announce(gone ? "Deleted." : picked.Count == 1 ? "Deleted the point." : "Deleted the points.");
    }

    void NudgePoints(float dx, float dy)
    {
        if (_selection is not [var item] || item.Locked) return;
        StartChange();
        MakeEditable(item);
        MovePoints(item, dx, dy);
        FinishChange();
    }

    /// <summary>The box drawn with Vertex Select picks the points inside it: of the object being edited, or else of the top one with any there.</summary>
    void PickPointsIn(RectangleF area)
    {
        if (Document is null || _dragPage < 0 || _dragPage >= Document.Pages.Count) return;
        PageObject? current = _selection.Count == 1 && _selectionPage == _dragPage ? _selection[0] : null;
        IEnumerable<PageObject> candidates = Enumerable.Reverse(Document.Pages[_dragPage].Objects);
        if (current is not null) candidates = candidates.Prepend(current);
        foreach (PageObject item in candidates)
        {
            if (item.Hidden || item.Locked || !HasPoints(item)) continue;
            var inside = PointsOf(item).Where(p => area.Contains(p.At)).Select(p => (p.Stroke, p.Index)).ToList();
            if (inside.Count == 0) continue;
            if (item != current) Select(_dragPage, [item], withGroups: false);
            foreach (var point in inside) _anchors.Add(point);
            Announce(inside.Count == 1 ? "Picked a point." : $"Picked {inside.Count} points.");
            return;
        }
    }

    void UpdateVertexHover(Point location)
    {
        (PageObject, int)? hover = _drag == Drag.None && ToPage(location, out int page, out PointF p) && HitObject(page, p) is { } item ? (item, page) : null;
        if (hover?.Item1 == _vertexHover?.Item) return;
        _vertexHover = hover;
        Invalidate();
    }

    /// <summary>An object's outline on screen, turned with it: its shape, its line, its strokes, or its box.</summary>
    GraphicsPath ScreenOutline(PageObject item, int page)
    {
        var path = new GraphicsPath();
        if (ShapeGeometry.IsClosedShape(item.Kind)) using (GraphicsPath outline = ShapeGeometry.Outline(item)) path.AddPath(outline, false);
        else if (ShapeGeometry.IsLine(item.Kind)) using (GraphicsPath line = ShapeGeometry.Stroke(item)) path.AddPath(line, false);
        else if (item.Kind == MarkKind.Ink)
            foreach (List<PointF> stroke in item.Strokes.Where(stroke => stroke.Count >= 2))
            {
                path.StartFigure();
                path.AddLines([.. stroke]);
            }
        else if (item.Kind == MarkKind.Redaction) using (GraphicsPath shape = PagePainter.RedactionPath(item)) path.AddPath(shape, false);
        else path.AddRectangle(item.Bounds);
        using (Matrix? turn = ShapeGeometry.Transform(item)) if (turn is not null) path.Transform(turn);
        using Matrix matrix = PageMatrix(page);
        path.Transform(matrix);
        return path;
    }

    /// <summary>
    /// What Vertex Select shows: the outline of the object under the pointer, and of the one being edited with its
    /// points (filled when picked) and the handles of the points picked.
    /// </summary>
    void DrawPoints(Graphics g)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        if (_vertexHover is { } hover && hover.Page < _pages.Count && !_selection.Contains(hover.Item))
        {
            using GraphicsPath outline = ScreenOutline(hover.Item, hover.Page);
            using var faint = new Pen(Color.FromArgb(150, Theme.Current.Accent), 1);
            g.DrawPath(faint, outline);
        }
        if (_selectionPage < 0 || _selectionPage >= _pages.Count)
        {
            g.SmoothingMode = SmoothingMode.None;
            return;
        }
        using var pen = new Pen(Theme.Current.Accent, 1);
        foreach (PageObject item in _selection)
            using (GraphicsPath outline = ScreenOutline(item, _selectionPage)) g.DrawPath(pen, outline);
        if (_selection is [var target] && HasPoints(target))
        {
            PageObject view = Editable(target);
            if (view.Kind == MarkKind.Path)
                foreach (var (i, isOut) in HandlesShown(view))
                    DrawHandleLine(g, ToScreen(_selectionPage, view.Strokes[0][i]), ToScreen(_selectionPage, (isOut ? PathEditing.Outs(view) : PathEditing.Ins(view))[i]));
            var points = PointsOf(target);
            PointF[] screen = ScreenPoints(_selectionPage, points.Select(p => p.At));
            float size = Px(target.Kind == MarkKind.Ink ? 5 : 7);
            using var picked = new SolidBrush(Theme.Current.Accent);
            for (int k = 0; k < screen.Length; k++)
            {
                var box = new RectangleF(screen[k].X - size / 2, screen[k].Y - size / 2, size, size);
                g.FillRectangle(_anchors.Contains((points[k].Stroke, points[k].Index)) ? picked : Brushes.White, box);
                g.DrawRectangle(pen, box.X, box.Y, box.Width, box.Height);
            }
        }
        g.SmoothingMode = SmoothingMode.None;
    }

    // Curve points ---------------------------------------------------------------------------------------

    /// <summary>Puts a new point on a curve where it was clicked, between the two points it falls between.</summary>
    void AddCurvePoint(PageObject item, PointF at)
    {
        if (item.Strokes.FirstOrDefault() is not { Count: >= 2 } points) return;
        StartChange();
        // The older one-bend curve becomes a curve through points first.
        if (item.Kind == MarkKind.Curve && points.Count >= 3)
        {
            item.Kind = MarkKind.Spline;
            points = item.Strokes[0] = [points[0], CurveMiddle(points), points[^1]];
        }
        const int Steps = 16;
        PointF[] path = ShapeGeometry.SplinePoints(points, Steps);
        float Gap(PointF p) => (p.X - at.X) * (p.X - at.X) + (p.Y - at.Y) * (p.Y - at.Y);
        int nearest = 0;
        for (int i = 1; i < path.Length; i++)
            if (Gap(path[i]) < Gap(path[nearest])) nearest = i;
        int piece = Math.Clamp((nearest - 1) / Steps, 0, points.Count - 2);
        points.Insert(piece + 1, path[nearest]);
        ShapeGeometry.Fit(item);
        FinishChange();
        _activePoint = piece + 1;
        Invalidate();
        Announce("Added a point. Drag it to bend the curve; Delete takes it out.");
    }

    /// <summary>Takes out the curve point picked last; a curve keeps at least its two ends.</summary>
    void RemoveCurvePoint()
    {
        if (_selection is not [{ Kind: MarkKind.Spline } item] || item.Strokes.FirstOrDefault() is not { } points
            || _activePoint < 0 || _activePoint >= points.Count || points.Count <= 2) return;
        StartChange();
        points.RemoveAt(_activePoint);
        ShapeGeometry.Fit(item);
        FinishChange();
        _activePoint = -1;
        Invalidate();
        Announce("Removed the point.");
    }

    void UpdateCreating(MouseEventArgs e)
    {
        if (_creating is null) return;
        PointF point = ToPagePoint(_dragPage, e.Location);
        if (_snapped)
        {
            // Once snapped, the far end of a line or curve still follows the pen until it lifts.
            if (ShapeGeometry.IsLine(_creating.Kind) && _creating.Strokes.FirstOrDefault() is { Count: >= 2 } ends)
            {
                PointF bend = ends.Count >= 3 ? CurveMiddle(ends) : default;
                ends[^1] = point;
                if (ends.Count >= 3) ends[1] = BendThrough(ends[0], bend, point);
                ShapeGeometry.Fit(_creating);
                Invalidate();
            }
            return;
        }
        switch (Tool)
        {
            case EditTool.Line or EditTool.Arrow:
                if (ModifierKeys.HasFlag(Keys.Shift)) point = Snap45(_pressPage, point);
                _creating.Strokes[0][1] = point;
                _creating.FitToStrokes();
                break;
            case EditTool.Curve:
                if (ModifierKeys.HasFlag(Keys.Shift)) point = Snap45(_pressPage, point);
                // Drawn straight; the middle handle bends it afterwards.
                _creating.Strokes[0] = [_pressPage, new PointF((_pressPage.X + point.X) / 2, (_pressPage.Y + point.Y) / 2), point];
                ShapeGeometry.Fit(_creating);
                break;
            case EditTool.Draw when _guide is not null:
                GuideStroke(e.Location, starting: false);
                break;
            case EditTool.Draw when _marking is not null:
                ExtendMarking(point);
                break;
            case EditTool.Draw or EditTool.RedactFreeform or EditTool.LiftFreeform:
                if (Tool == EditTool.Draw && (Math.Abs(e.X - _holdAnchor.X) > Px(3) || Math.Abs(e.Y - _holdAnchor.Y) > Px(3)))
                {
                    _holdAnchor = e.Location;
                    _holdTimer.Stop();
                    _holdTimer.Start();
                }
                if (Math.Abs(point.X - _lastPage.X) + Math.Abs(point.Y - _lastPage.Y) < 0.8f) return;
                _creating.Strokes[0].Add(point);
                if (_creating.Pressures.Count == 1) _creating.Pressures[0].Add(Pressure ?? _creating.Pressures[0][^1]);
                // Grown by the new point rather than measured again over the whole stroke at every move.
                RectangleF grown = _creating.Bounds;
                _creating.Bounds = RectangleF.FromLTRB(Math.Min(grown.Left, point.X), Math.Min(grown.Top, point.Y), Math.Max(grown.Right, point.X), Math.Max(grown.Bottom, point.Y));
                break;
            default:
                float width = point.X - _pressPage.X, height = point.Y - _pressPage.Y;
                if (ModifierKeys.HasFlag(Keys.Shift) && Tool is EditTool.Rectangle or EditTool.Ellipse or EditTool.RedactRectangle or EditTool.RedactEllipse
                    or EditTool.Triangle or EditTool.SemiCircle or EditTool.Pie or EditTool.Heart or EditTool.Star or EditTool.Parallelogram)
                {
                    float side = Math.Max(Math.Abs(width), Math.Abs(height));
                    width = Math.Sign(width) * side;
                    height = Math.Sign(height) * side;
                }
                _creating.Bounds = RectangleF.FromLTRB(Math.Min(_pressPage.X, _pressPage.X + width), Math.Min(_pressPage.Y, _pressPage.Y + height),
                    Math.Max(_pressPage.X, _pressPage.X + width), Math.Max(_pressPage.Y, _pressPage.Y + height));
                if (Tool is EditTool.Highlight or EditTool.Underline or EditTool.Strikeout && _creating.Height < 4)
                    _creating.Height = Math.Max(_creating.Height, 12);
                if (Tool == EditTool.Triangle) _creating.Strokes = [TriangleIn(_creating.Bounds)];
                break;
        }
        _lastPage = point;
        InvalidateCreating();
    }

    // The part of the view the object being drawn covered when last drawn: drawing it again there and where it is now
    // (not the whole view) keeps the pen quick on a big screen.
    Rectangle? _creatingArea;

    void InvalidateCreating()
    {
        // A highlighter following text, or a pen along a ruler, can reach past the object's own box while it goes.
        if (_creating is null || _dragPage < 0 || _dragPage >= _pages.Count || _marking is not null || _guide is not null)
        {
            InvalidateOverlay();
            return;
        }
        Rectangle now = Rectangle.Round(ToScreen(_dragPage, Reach(_creating)));
        Rectangle area = _creatingArea is { } before ? Rectangle.Union(before, now) : now;
        _creatingArea = now;
        InvalidateOverlay(area);
    }

    /// <summary>A highlighter stroke moving on: along the text while over it, along the pointer's path off it.</summary>

    void ExtendMarking(PointF point)
    {
        HighlightRun run = _marking![^1];
        bool over = IsOverText?.Invoke(_dragPage, point) ?? false;
        if (over != run.Text) _marking.Add(new HighlightRun(over, point));
        else if (over) run.To = point;
        else run.Path.Add(point);
    }

    /// <summary>The boxes of the text lines a highlighter run crossed.</summary>
    IReadOnlyList<RectangleF> MarkedLines(HighlightRun run) => SelectText?.Invoke(_dragPage, run.From, run.To) ?? [];

    void DrawMarking(Graphics g, PageObject pen, List<HighlightRun> runs)
    {
        using var fill = new SolidBrush(PagePainter.WithAlpha(pen.StrokeColor, pen.Opacity * 0.4f));
        foreach (HighlightRun run in runs)
        {
            if (run.Text) foreach (RectangleF line in MarkedLines(run)) g.FillRectangle(fill, line);
            else if (run.Path.Count >= 2) PagePainter.DrawPieces(g, pen, ShapeGeometry.InkPieces(pen, [run.Path], []));
        }
    }

    /// <summary>
    /// Adds what a highlighter stroke made: a highlight on each line of text it followed and the free parts as
    /// highlighter ink, grouped when there is more than one, so they move together.
    /// </summary>
    void CommitMarking(PageObject pen, List<HighlightRun> runs)
    {
        var made = new List<PageObject>();
        foreach (HighlightRun run in runs.Where(run => run.Text))
            foreach (RectangleF line in MarkedLines(run))
                made.Add(new PageObject { Kind = MarkKind.Highlight, Bounds = line, StrokeColor = pen.StrokeColor, Opacity = pen.Opacity });
        var free = runs.Where(run => !run.Text && run.Path.Count >= 2).Select(run => run.Path).ToList();
        if (free.Count > 0 && free.Sum(path => path.Count) >= 3)
        {
            PageObject ink = pen.Clone();
            ink.Id = Guid.NewGuid();
            ink.Strokes = free;
            ink.Pressures = [];
            ink.FitToStrokes();
            made.Add(ink);
        }
        if (made.Count == 0) { Invalidate(); return; }
        if (made.Count > 1)
        {
            var group = Guid.NewGuid();
            foreach (PageObject item in made) item.Group = group;
        }
        StartChange();
        Document!.Pages[_dragPage].Objects.AddRange(made);
        FinishChange();
    }

    static List<PointF> TriangleIn(RectangleF box) =>
        [new(box.X + box.Width / 2, box.Top), new(box.Right, box.Bottom), new(box.Left, box.Bottom)];

    /// <summary>Where a quadratic curve passes halfway along.</summary>
    static PointF CurveMiddle(List<PointF> points) =>
        new(0.25f * points[0].X + 0.5f * points[1].X + 0.25f * points[^1].X, 0.25f * points[0].Y + 0.5f * points[1].Y + 0.25f * points[^1].Y);

    /// <summary>The bend handle that makes a curve between two ends pass through <paramref name="middle"/>.</summary>
    static PointF BendThrough(PointF start, PointF middle, PointF end) =>
        new(2 * middle.X - (start.X + end.X) / 2, 2 * middle.Y - (start.Y + end.Y) / 2);

    /// <summary>A pen stroke held still: if it looks like a shape, it becomes that shape.</summary>
    void SnapHeldStroke()
    {
        _holdTimer.Stop();
        if (_drag != Drag.Create || _snapped || _marking is not null || _creating is not { Kind: MarkKind.Ink } ink) return;
        if (ShapeRecognizer.Recognize(ink) is not { } shape) return;
        _creating = shape;
        _snapped = true;
        Invalidate();
        Announce($"Snapped to {ToolStyles.Describe(shape).ToLowerInvariant()}.");
    }

    // From Windows Ink (a pen screen, or a tablet in Windows Ink mode), else from a tablet driver through Wintab.
    float? Pressure => Environment.TickCount64 - _penAt < 250 ? _penPressure : Platform.Wintab.Pressure;

    // The lasso ----------------------------------------------------------------------------------

    // The loop being drawn, in page points of _dragPage.
    List<PointF>? _lasso;

    /// <summary>Whether a point of the selection's page is on something chosen, or inside the box round several.</summary>
    bool OnChosen(int page, PointF point) =>
        _selection.Count > 0 && (HitObject(page, point) is { } hit && _selection.Contains(hit)
            || ManyBox() is { } box && box.Contains(point)
            || _selection.Count == 1 && ShapeGeometry.VisibleBounds(_selection[0]).Contains(point));

    void DrawLasso(Graphics g)
    {
        PointF[] loop = [.. _lasso!.Select(point => ToScreen(_dragPage, point))];
        SmoothingMode smoothing = g.SmoothingMode;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var fill = new SolidBrush(Color.FromArgb(24, Theme.Current.Accent))) g.FillPolygon(fill, loop);
        using (var edge = new Pen(Theme.Current.Accent, Px(1)) { DashStyle = DashStyle.Dash }) g.DrawPolygon(edge, loop);
        g.SmoothingMode = smoothing;
    }

    /// <summary>Chooses what lies mostly inside the loop: most of a drawing's points, or most of a box's corners and middle.</summary>
    void FinishLasso()
    {
        List<PointF>? loop = _lasso;
        _lasso = null;
        Invalidate();
        if (loop is not { Count: >= 3 } || Document is null || _dragPage < 0 || _dragPage >= Document.Pages.Count) return;
        var chosen = Document.Pages[_dragPage].Objects.Where(item => !item.Hidden && !item.Locked && MostlyInside(item, loop)).ToList();
        Select(chosen.Count == 0 ? -1 : _dragPage, chosen);
        Announce(chosen.Count == 0 ? "Nothing inside the loop." : $"Chose {Words.Count(chosen.Count, "object", "objects")}.");
    }

    static bool MostlyInside(PageObject item, List<PointF> loop)
    {
        List<PointF> samples = item.Strokes.Count > 0 && item.Kind is MarkKind.Ink or MarkKind.Path or MarkKind.Spline or MarkKind.Line or MarkKind.Arrow
            ? [.. item.Strokes.SelectMany(stroke => stroke)]
            : [];
        if (samples.Count == 0)
        {
            RectangleF b = item.Bounds;
            samples = [.. ShapeGeometry.ToPage(item, new(b.Left, b.Top), new(b.Right, b.Top), new(b.Right, b.Bottom), new(b.Left, b.Bottom), new(b.Left + b.Width / 2, b.Top + b.Height / 2))];
        }
        int step = Math.Max(1, samples.Count / 120), checkedCount = 0, inside = 0;
        for (int i = 0; i < samples.Count; i += step, checkedCount++)
            if (Inside(loop, samples[i])) inside++;
        return inside >= checkedCount * 0.6;
    }

    /// <summary>Whether a point is inside a closed loop (the even-odd rule: a ray from it crosses the edge an odd number of times).</summary>
    static bool Inside(List<PointF> loop, PointF point)
    {
        bool inside = false;
        for (int i = 0, j = loop.Count - 1; i < loop.Count; j = i++)
        {
            PointF a = loop[i], b = loop[j];
            if ((a.Y > point.Y) != (b.Y > point.Y) && point.X < (b.X - a.X) * (point.Y - a.Y) / (b.Y - a.Y) + a.X) inside = !inside;
        }
        return inside;
    }

    // Pens and fingers ---------------------------------------------------------------------------

    /// <summary>
    /// Fingers scroll and pinch-zoom the view instead of drawing, so a pen does the writing. Off, a finger draws as
    /// the mouse does. Either way, a hand resting on the screen while the pen is near does nothing.
    /// </summary>
    public bool PenOnly { get; set; }

    /// <summary>A pen touched or hovered over the page (raised each time; the first time turns pen-only drawing on).</summary>
    public event EventHandler? PenUsed;

    // How long after the pen was last near that touch still counts as the hand holding it.
    const int PalmMs = 600;
    long _penNearUntil;
    readonly Dictionary<uint, Point> _touches = [];
    float _pinchFrom, _pinchZoom;
    // The tool the pen's eraser end stood in for, to go back to when it lifts.
    EditTool? _beforeEraserEnd;

    protected override void WndProc(ref Message m)
    {
        const int WM_POINTERUPDATE = 0x0245, WM_POINTERLAST = 0x024C, WM_TABLET_QUERYSYSTEMGESTURESTATUS = 0x02CC;
        if (m.Msg == WM_TABLET_QUERYSYSTEMGESTURESTATUS)
        {
            m.Result = Platform.Native.NoPenGestures;
            return;
        }
        // Passed on unless a finger is being kept from drawing, so Windows still turns pen input into the mouse
        // messages the tools use.
        if (m.Msg is >= WM_POINTERUPDATE and <= WM_POINTERLAST && Pointer(ref m)) return;
        base.WndProc(ref m);
    }

    /// <summary>Reads a pointer message; returns true when it was a finger that was dealt with here.</summary>
    bool Pointer(ref Message m)
    {
        const int WM_POINTERUPDATE = 0x0245, WM_POINTERDOWN = 0x0246, WM_POINTERUP = 0x0247, WM_POINTERCAPTURECHANGED = 0x024C;
        uint id = (uint)(m.WParam.ToInt64() & 0xFFFF);
        Platform.Native.PointerState state = Platform.Native.Pointer(id);
        long now = Environment.TickCount64;
        if (state.Kind == Platform.Native.PointerKind.Pen)
        {
            _penNearUntil = now + PalmMs;
            if (state.Pressure is float pressure && m.Msg is WM_POINTERUPDATE or WM_POINTERDOWN)
            {
                _penPressure = pressure;
                _penAt = now;
            }
            if (m.Msg == WM_POINTERDOWN)
            {
                PenUsed?.Invoke(this, EventArgs.Empty);
                _touches.Clear();
                // Turned over, the pen erases whole strokes until it lifts; its barrel button picks the lasso.
                if (state.Eraser && Tool != EditTool.EraseStroke && _drag == Drag.None)
                {
                    _beforeEraserEnd = Tool;
                    Tool = EditTool.EraseStroke;
                    ToolFinished?.Invoke(this, EventArgs.Empty);
                }
                else if (state.Barrel && Tool != EditTool.Lasso && _drag == Drag.None)
                {
                    Tool = EditTool.Lasso;
                    ToolFinished?.Invoke(this, EventArgs.Empty);
                }
            }
            else if (m.Msg == WM_POINTERUP && _beforeEraserEnd is { } before)
            {
                _beforeEraserEnd = null;
                // After the mouse-up Windows makes from this, so the erasing finishes with the eraser.
                BeginInvoke(() =>
                {
                    Tool = before;
                    ToolFinished?.Invoke(this, EventArgs.Empty);
                });
            }
            return false;
        }
        if (state.Kind != Platform.Native.PointerKind.Touch) return false;
        // A palm resting while the pen is near: nothing happens.
        if (now < _penNearUntil)
        {
            _touches.Remove(id);
            m.Result = IntPtr.Zero;
            return true;
        }
        if (!PenOnly) return false;
        var screen = new Point((short)(m.LParam.ToInt64() & 0xFFFF), (short)((m.LParam.ToInt64() >> 16) & 0xFFFF));
        Point at = PointToClient(screen);
        switch (m.Msg)
        {
            case WM_POINTERDOWN:
                _touches[id] = at;
                if (_touches.Count == 2) StartPinch();
                break;
            case WM_POINTERUPDATE when _touches.TryGetValue(id, out Point was):
                if (_touches.Count == 1)
                {
                    _touches[id] = at;
                    ScrollTo(-AutoScrollPosition.X - (at.X - was.X), -AutoScrollPosition.Y - (at.Y - was.Y));
                }
                else
                {
                    var (fromMiddle, _) = Pinch();
                    _touches[id] = at;
                    var (middle, spread) = Pinch();
                    // Two fingers: the view follows their middle and zooms by how far apart they've moved.
                    ScrollTo(-AutoScrollPosition.X - (int)(middle.X - fromMiddle.X), -AutoScrollPosition.Y - (int)(middle.Y - fromMiddle.Y));
                    if (_pinchFrom > 0) ZoomAt(_pinchZoom * spread / _pinchFrom, Point.Round(middle));
                }
                break;
            case WM_POINTERUP or WM_POINTERCAPTURECHANGED:
                _touches.Remove(id);
                if (_touches.Count == 2) StartPinch();
                break;
        }
        m.Result = IntPtr.Zero;
        return true;
    }

    /// <summary>The middle of the first two fingers down and how far apart they are.</summary>
    (PointF Middle, float Spread) Pinch()
    {
        var two = _touches.Values.Take(2).ToArray();
        if (two.Length < 2) return (two.Length == 1 ? two[0] : PointF.Empty, 0);
        return (new PointF((two[0].X + two[1].X) / 2f, (two[0].Y + two[1].Y) / 2f), MathF.Sqrt(MathF.Pow(two[0].X - two[1].X, 2) + MathF.Pow(two[0].Y - two[1].Y, 2)));
    }

    void StartPinch()
    {
        _pinchFrom = Pinch().Spread;
        _pinchZoom = _zoom;
    }

    void ScrollTo(int x, int y)
    {
        AutoScrollPosition = new Point(Math.Max(0, x), Math.Max(0, y));
        AfterScroll();
    }

    static PointF Snap45(PointF from, PointF to)
    {
        double angle = Math.Atan2(to.Y - from.Y, to.X - from.X), length = Math.Sqrt(Math.Pow(to.X - from.X, 2) + Math.Pow(to.Y - from.Y, 2));
        double snapped = Math.Round(angle / (Math.PI / 4)) * (Math.PI / 4);
        return new PointF(from.X + (float)(Math.Cos(snapped) * length), from.Y + (float)(Math.Sin(snapped) * length));
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        Drag drag = _drag;
        _drag = Drag.None;
        _holdTimer.Stop();
        if (drag == Drag.Create) CommitCreating();
        if (_readout is not null || _guide is not null)
        {
            _readout = null;
            _guide = null;
            Invalidate();
        }
        else if (drag == Drag.Erase) FinishErasing();
        else if (drag is Drag.Points or Drag.PointHandle) FinishPointDrag();
        else if (drag == Drag.Text && _textPick is not null) Announce("Text picked. Press Ctrl+C to copy it.");
        // A click (no drag) on a curve that was already chosen puts a new point there.
        else if (drag == Drag.Move && !_changeStarted && _pressOnChosen && _selection is [{ Kind: MarkKind.Spline or MarkKind.Curve } curve]
            && ToPage(e.Location, out _, out PointF at)) AddCurvePoint(curve, at);
        else if (drag == Drag.ZoomScrub)
        {
            if (!_scrubbed) ZoomAt(NextZoom(closer: true), _pressScreen);
        }
        else if (drag == Drag.ResizeMany)
        {
            _manyFrom = null;
            FinishChange();
        }
        else if (drag is Drag.Move or Drag.Resize or Drag.Rotate)
        {
            // Let go over another page: the selection goes onto it.
            if (drag == Drag.Move && _changeStarted && ToPage(e.Location, out int over, out PointF dropped) && over != _dragPage)
            {
                MoveSelectionToPage(over, dropped);
                FinishChange();
                Select(over, [.. _selection]);
            }
            else FinishChange();
        }
        else if (drag == Drag.Marquee) FinishMarquee();
        else if (drag == Drag.Lasso) FinishLasso();
        UpdateCursor(e.Location);
    }

    void CommitCreating()
    {
        PageObject? item = _creating;
        _creating = null;
        if (item is null || Document is null || _dragPage < 0) return;
        if (_marking is { } runs)
        {
            _marking = null;
            CommitMarking(item, runs);
            return;
        }
        bool snapped = _snapped;
        _snapped = false;
        bool freeform = item.Kind is MarkKind.Ink || (item.Kind == MarkKind.Redaction && item.RedactShape == RedactShape.Freeform)
            || Tool == EditTool.LiftFreeform;
        // A click with the pen, without moving, leaves a dot.
        if (item.Kind == MarkKind.Ink && !snapped && item.Strokes[0].Count < 2)
        {
            PointF at = item.Strokes[0][0];
            item.Strokes[0] = [at, new PointF(at.X + 0.01f, at.Y)];
            if (item.Pressures.Count == 1) item.Pressures[0] = [item.Pressures[0][0], item.Pressures[0][0]];
        }
        // The box was only grown while drawing; measured once now.
        if (freeform && !snapped) item.FitToStrokes();
        bool tooSmall = freeform && !snapped
            ? item.Strokes[0].Count < (item.Kind == MarkKind.Ink ? 2 : 3)
            : ShapeGeometry.IsLine(item.Kind) ? item.Width + item.Height < 4 : item.Width < 3 || item.Height < 3;
        if (Tool is EditTool.LiftRectangle or EditTool.LiftFreeform)
        {
            if (tooSmall) Invalidate();
            else _ = LiftAsync(_dragPage, item, Tool == EditTool.LiftFreeform);
            return;
        }
        if (item.Pressures.Count > 0 && item.Pressures[0].Count != item.Strokes[0].Count) item.Pressures = [];
        List<PageObject> made = [item];
        if (Tool is EditTool.Highlight or EditTool.Underline or EditTool.Strikeout or EditTool.RedactText)
        {
            // Text tools follow the words between where the drag started and ended, line by line.
            IReadOnlyList<RectangleF>? lines = SelectText?.Invoke(_dragPage, _pressPage, _lastPage);
            if (lines is { Count: > 0 })
            {
                made = [.. lines.Select(line => { PageObject copy = item.Clone(); copy.Id = Guid.NewGuid(); copy.Bounds = line; return copy; })];
                tooSmall = false;
            }
            else if (Tool == EditTool.RedactText) tooSmall = true;
        }
        if (tooSmall) { Invalidate(); return; }
        StartChange();
        Document.Pages[_dragPage].Objects.AddRange(made);
        ChangedIn(_dragPage, made.Select(Reach).Aggregate(RectangleF.Union));
        // What was drawn while the pointer moved goes too, in case the finished object came out smaller.
        if (_creatingArea is { } drawn) InvalidateOverlay(drawn);
        _creatingArea = null;
        FinishChange();
        if (item.Kind == MarkKind.Ink && item.Strokes.LastOrDefault() is { Count: > 0 } stroke) _lastInk = (_dragPage, stroke[^1]);
        if (Tool is EditTool.Rectangle or EditTool.Ellipse or EditTool.Line or EditTool.Arrow or EditTool.Triangle or EditTool.SemiCircle
            or EditTool.Pie or EditTool.Curve or EditTool.Heart or EditTool.Star or EditTool.Parallelogram)
        {
            Select(_dragPage, [item]);
            FinishTool();
        }
    }

    /// <summary>
    /// Cuts an area out of the page as it shows, as a picture that can be moved: the page's own content and what was
    /// added on top of it there, a picture lifted before included. The page's own content under it is covered with
    /// its paper; what lay wholly inside the area goes into the picture, and what only reached into it has that part
    /// taken out. Locked and hidden objects stay as they are. The picture goes on top, selected, ready to drag.
    /// </summary>
    async Task LiftAsync(int page, PageObject area, bool freeform)
    {
        if (Document is null || page >= Document.Pages.Count) return;
        PageEntry entry = Document.Pages[page];
        RectangleF box = RectangleF.Intersect(area.Bounds, new RectangleF(0, 0, entry.Width, entry.Height));
        if (box.Width < 3 || box.Height < 3) { Invalidate(); return; }
        // About 216 dpi: sharp at the zooms people edit at, small enough to keep in the document.
        float scale = Math.Min(3, 5000f / Math.Max(entry.Width, entry.Height));
        Bitmap? render = RenderForLift is null ? null : await RenderForLift(entry, (int)(entry.Width * scale));
        if (Document is null || page >= Document.Pages.Count || Document.Pages[page] != entry) { render?.Dispose(); return; }
        List<PointF> outline = freeform ? [.. area.Strokes[0]] : [new(box.Left, box.Top), new(box.Right, box.Top), new(box.Right, box.Bottom), new(box.Left, box.Bottom)];
        using var shape = new GraphicsPath();
        shape.AddPolygon([.. outline]);
        using var inside = new Region(shape);
        RectangleF Reach(PageObject item)
        {
            float pen = ShapeGeometry.PenWidth(item) / 2;
            return RectangleF.Inflate(ShapeGeometry.VisibleBounds(item), pen, pen);
        }
        // Notes stay as the comments they are, and marks still to be applied stay marks.
        var taken = entry.Objects.Where(item => !item.Hidden && !item.Locked && item.Kind is not (MarkKind.Note or MarkKind.Redaction)
            && inside.IsVisible(Reach(item))).ToList();
        byte[] picture;
        using (render)
        {
            int width = Math.Max(1, (int)Math.Ceiling(box.Width * scale)), height = Math.Max(1, (int)Math.Ceiling(box.Height * scale));
            using var whole = new Bitmap(width, height, PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(whole))
            {
                g.ScaleTransform(scale, scale);
                g.TranslateTransform(-box.X, -box.Y);
                PagePainter.DrawPaper(g, entry, render);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAlias;
                foreach (PageObject item in taken) PagePainter.DrawObject(g, item);
            }
            using var piece = new Bitmap(width, height, PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(piece))
            {
                if (freeform)
                {
                    // The outline cut smooth, everything outside it see-through.
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    using var cut = new GraphicsPath();
                    cut.AddPolygon([.. outline.Select(p => new PointF((p.X - box.X) * scale, (p.Y - box.Y) * scale))]);
                    using var texture = new TextureBrush(whole);
                    g.FillPath(texture, cut);
                }
                else g.DrawImageUnscaled(whole, 0, 0);
            }
            using var stream = new MemoryStream();
            piece.Save(stream, ImageFormat.Png);
            picture = stream.ToArray();
        }
        // The page's own content is covered in its paper colour; a see-through page has none to cover.
        int paper = entry.IsBlank ? entry.Background : unchecked((int)0xFFFFFFFF);
        var cover = new PageObject { Kind = freeform ? MarkKind.Polygon : MarkKind.Rectangle, FillColor = paper, StrokeColor = paper, StrokeWidth = 0, Comment = "Lifted area" };
        if (freeform)
        {
            cover.Strokes = [[.. area.Strokes[0]]];
            cover.FitToStrokes();
        }
        else cover.Bounds = box;
        bool covers = !PagePainter.IsSeeThrough(entry);
        var lifted = new PageObject { Kind = MarkKind.Image, ImageData = picture, Bounds = box };
        // Kept together in the layers as one group; the picture alone is chosen, so dragging it leaves the cover.
        if (covers) cover.Group = lifted.Group = Guid.NewGuid();
        StartChange();
        foreach (PageObject item in taken)
        {
            RectangleF reach = Reach(item);
            bool whole = inside.IsVisible(reach.Left, reach.Top) && inside.IsVisible(reach.Right, reach.Top)
                && inside.IsVisible(reach.Right, reach.Bottom) && inside.IsVisible(reach.Left, reach.Bottom);
            if (whole) entry.Objects.Remove(item);
            else
            {
                // The part inside the area is taken out of it, in its own frame.
                item.Erased.Add([.. outline.Select(p => ShapeGeometry.ToLocal(item, p))]);
                item.ErasedWidths.Add(-1);
            }
        }
        if (covers) entry.Objects.Insert(0, cover);
        entry.Objects.Add(lifted);
        FinishChange();
        FinishTool();
        Select(page, [lifted], withGroups: false);
        Announce("Lifted. Drag it where it should go.");
    }

    /// <summary>Tools that place one object hand back to Select; drawing and marking tools stay on.</summary>
    void FinishTool()
    {
        if (_tool is EditTool.Select or EditTool.Draw or EditTool.Highlight or EditTool.Underline or EditTool.Strikeout or EditTool.SelectText or EditTool.Zoom
            or EditTool.RedactRectangle or EditTool.RedactEllipse or EditTool.RedactFreeform or EditTool.RedactText or EditTool.PenPath or EditTool.VertexSelect)
            return;
        _tool = EditTool.Select;
        UpdateCursor(null);
        ToolFinished?.Invoke(this, EventArgs.Empty);
    }

    int HandleAt(Point location)
    {
        if (_selection.Count != 1 || _selectionPage < 0 || _selection[0].Locked) return -1;
        if (TurnKnob(_selection[0], _selectionPage) is var (knob, _) && RectangleF.Inflate(knob, Px(3), Px(3)).Contains(location)) return TurnHandle;
        var handles = Handles(_selection[0], _selectionPage);
        for (int i = 0; i < handles.Count; i++)
        {
            RectangleF box = handles[i];
            box.Inflate(Px(3), Px(3));
            if (box.Contains(location)) return i;
        }
        return -1;
    }

    void UpdateCursor(Point? location)
    {
        if (_picking is not null)
        {
            Cursor = Cursors.Cross;
            return;
        }
        if (_math.Shown != MathTool.None && location is { } pointer && Tool is not (EditTool.Hand or EditTool.Zoom))
        {
            _math.Scale(Px, PixelsPerPoint);
            switch (_math.HitTest(pointer, ClientSize, out _))
            {
                case MathTools.Part.Body or MathTools.Part.Pin: Cursor = Cursors.SizeAll; return;
                case MathTools.Part.Turn or MathTools.Part.Close or MathTools.Part.Pencil: Cursor = Cursors.Hand; return;
            }
        }
        Cursor = Tool switch
        {
            EditTool.Hand => location is { } over && TextUnder(over) is not null ? Cursors.IBeam : Cursors.Hand,
            EditTool.Text or EditTool.Date or EditTool.RedactText or EditTool.SelectText => Cursors.IBeam,
            EditTool.Select => SelectCursor(location),
            EditTool.VertexSelect => VertexCursor(location),
            EditTool.Lasso => location is { } at && ToPage(at, out int page, out PointF point) && page == _selectionPage && OnChosen(page, point) ? Cursors.SizeAll : Cursors.Cross,
            EditTool.Zoom => CursorArt.Zoom(DeviceDpi, zoomIn: !ModifierKeys.HasFlag(Keys.Alt)),
            _ => Cursors.Cross,
        };
        if (_spaceDown) Cursor = Cursors.Hand;
    }

    /// <summary>Vertex Select shows a move pointer over anything a press would drag: a point, a handle, an outline, an object.</summary>
    Cursor VertexCursor(Point? location)
    {
        if (location is not { } point || Document is null) return Cursors.Default;
        if (_selection is [var target] && HasPoints(target) && (HandleOfPointAt(target, point) is not null || PointAt(target, point) is not null))
            return Cursors.SizeAll;
        if (!ToPage(point, out int page, out PointF p)) return Cursors.Default;
        return HitObject(page, p) is not null || (_selection is [var edited] && page == _selectionPage && HasPoints(edited) && SegmentAt(edited, p) is not null)
            ? Cursors.SizeAll : Cursors.Default;
    }

    Cursor SelectCursor(Point? location)
    {
        if (location is not { } point || Document is null) return Cursors.Default;
        if (_selection.Count > 1 && ManyBox() is { } many && ManyHandleAt(point) is int corner)
        {
            // Which way the handle pulls on screen, from the middle of the box.
            PointF at = ToScreen(_selectionPage, BoxPoints(many)[corner]), middle = ToScreen(_selectionPage, BoxPoints(many)[8]);
            double way = ((Math.Atan2(at.Y - middle.Y, at.X - middle.X) * 180 / Math.PI) % 180 + 180) % 180;
            bool side = corner is 1 or 3 or 4 or 6;
            if (side) return Math.Abs(at.Y - middle.Y) < Math.Abs(at.X - middle.X) ? Cursors.SizeWE : Cursors.SizeNS;
            return way < 90 ? Cursors.SizeNWSE : Cursors.SizeNESW;
        }
        int handle = HandleAt(point);
        if (handle >= 0)
        {
            PageObject item = _selection[0];
            if (ShapeGeometry.IsLine(item.Kind)) return Cursors.SizeAll;
            if (handle == TurnHandle) return CursorArt.Turn(DeviceDpi);
            // Which way the handle pulls in the object's own frame (a corner always pulls on the diagonal, however
            // wide the box), turned and flipped with the object and its page.
            (int dx, int dy) = handle switch { 0 => (-1, -1), 1 => (0, -1), 2 => (1, -1), 3 => (-1, 0), 4 => (1, 0), 5 => (-1, 1), 6 => (0, 1), _ => (1, 1) };
            if (item.FlipX) dx = -dx;
            if (item.FlipY) dy = -dy;
            double angle = ((Math.Atan2(dy, dx) * 180 / Math.PI + item.Rotation + Document.Pages[_selectionPage].Rotation) % 180 + 180) % 180;
            return angle switch { < 22.5 or >= 157.5 => Cursors.SizeWE, < 67.5 => Cursors.SizeNWSE, < 112.5 => Cursors.SizeNS, _ => Cursors.SizeNESW };
        }
        if (!ToPage(point, out int page, out PointF p)) return Cursors.Default;
        return HitObject(page, p) is not null ? Cursors.SizeAll : FieldAt(page, p) is not null ? Cursors.Hand
            : IsOverText?.Invoke(page, p) == true ? Cursors.IBeam : Cursors.Default;
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        if (e is HandledMouseEventArgs handled) handled.Handled = true;
        // Over a ruler or protractor the wheel turns it, a degree a notch (15 with Shift).
        if (_math.Shown is MathTool.Ruler or MathTool.Protractor && !ModifierKeys.HasFlag(Keys.Control) && _math.HitTest(e.Location, ClientSize, out _) == MathTools.Part.Body)
        {
            _math.TurnBy(Math.Sign(e.Delta) * (ModifierKeys.HasFlag(Keys.Shift) ? 15 : 1));
            Invalidate();
            return;
        }
        if (ModifierKeys.HasFlag(Keys.Control))
        {
            // Towards or away from the point under the pointer, as a magnifier does.
            ZoomAt(NextZoom(closer: e.Delta > 0), e.Location);
            return;
        }
        _wheel ??= new WheelGlide(this, AfterScroll);
        _wheel.Wheel(e.Delta, Px(WheelStep));
    }

    WheelGlide? _wheel;

    // Picking a colour --------------------------------------------------------------------------

    /// <summary>
    /// Lets the next click on the page choose a colour: a magnifier follows the pointer, a click picks what is
    /// under it, and Escape (or a right-click) gives up. The colour comes from the page as shown, objects and all.
    /// </summary>
    public void PickColor(Action<Color> picked)
    {
        CommitTextEdit();
        _picking = picked;
        _pickAt = null;
        Focus();
        UpdateCursor(null);
        Invalidate();
        Announce("Click the colour to use on the page. Escape cancels.");
    }

    Bitmap PickView()
    {
        // Taken again after a scroll or a zoom, so it always matches what is on screen.
        var of = (AutoScrollPosition, _zoom, ClientSize);
        if (_pickView is not null && _pickViewOf == of) return _pickView;
        _pickViewOf = of;
        _pickView?.Dispose();
        _pickView = new Bitmap(Math.Max(1, ClientSize.Width), Math.Max(1, ClientSize.Height));
        using Graphics g = Graphics.FromImage(_pickView);
        _hideSelection = true;
        try { OnPaint(new PaintEventArgs(g, ClientRectangle)); }
        finally { _hideSelection = false; }
        return _pickView;
    }

    Color PixelAt(Point point)
    {
        Bitmap view = PickView();
        return view.GetPixel(Math.Clamp(point.X, 0, view.Width - 1), Math.Clamp(point.Y, 0, view.Height - 1));
    }

    void FinishPicking(Point point)
    {
        Color color = Color.FromArgb(255, PixelAt(point));
        Action<Color>? picked = _picking;
        CancelPicking();
        picked?.Invoke(color);
        Announce($"Picked {color.R:X2}{color.G:X2}{color.B:X2}");
    }

    void CancelPicking()
    {
        if (_picking is null) return;
        _picking = null;
        _pickAt = null;
        _pickView?.Dispose();
        _pickView = null;
        UpdateCursor(null);
        Invalidate();
    }

    /// <summary>The magnifier: the pixels around the pointer enlarged in a circle ringed in the colour under it.</summary>
    void DrawLoupe(Graphics g)
    {
        if (_pickAt is not { } at || !ClientRectangle.Contains(at)) return;
        const int Span = 11;
        int cell = Px(9), size = Span * cell, gap = Px(20);
        var box = new Rectangle(at.X + gap, at.Y + gap, size, size);
        if (box.Right > ClientSize.Width) box.X = at.X - gap - size;
        if (box.Bottom + Px(28) > ClientSize.Height) box.Y = at.Y - gap - size - Px(28);
        Color color = PixelAt(at);

        GraphicsState state = g.Save();
        using (var circle = new GraphicsPath())
        {
            circle.AddEllipse(box);
            g.SetClip(circle);
            g.InterpolationMode = InterpolationMode.NearestNeighbor;
            g.PixelOffsetMode = PixelOffsetMode.Half;
            g.DrawImage(PickView(), box, new Rectangle(at.X - Span / 2, at.Y - Span / 2, Span, Span), GraphicsUnit.Pixel);
            var middle = new Rectangle(box.X + Span / 2 * cell, box.Y + Span / 2 * cell, cell, cell);
            g.DrawRectangle(Pens.Black, Rectangle.Inflate(middle, 1, 1));
            g.DrawRectangle(Pens.White, middle);
        }
        g.Restore(state);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var ring = new Pen(color, Px(5))) g.DrawEllipse(ring, box);
        using (var edge = new Pen(Theme.Current.Line2, 1)) g.DrawEllipse(edge, Rectangle.Inflate(box, Px(3), Px(3)));
        string hex = $"{color.R:X2}{color.G:X2}{color.B:X2}";
        Size text = TextRenderer.MeasureText(hex, AppFonts.MonoSmall);
        var label = new Rectangle(box.X + (box.Width - text.Width - Px(12)) / 2, box.Bottom + Px(6), text.Width + Px(12), Px(22));
        Draw.Box(g, label, Px(6), Theme.Current.Raised, Theme.Current.Line2);
        Draw.Text(g, hex, AppFonts.MonoSmall, label, Theme.Current.Text, Draw.Centered);
    }

    // Text editing ------------------------------------------------------------------------------

    public void BeginTextEdit(int page, PageObject item, bool isNew = false)
    {
        CommitTextEdit();
        _editing = item;
        _editingIsNew = isNew;
        _selectionPage = page;
        _editorFont = new Font(PagePainter.FontFor(item).FontFamily, Math.Max(1, item.FontSize * PixelsPerPoint), PagePainter.FontFor(item).Style, GraphicsUnit.Pixel);
        _editor = new RichTextBox
        {
            Multiline = true,
            AcceptsTab = false,
            AccessibleName = "Text on the page",
            AccessibleDescription = "Escape or Ctrl+Enter finishes. Ctrl+B, Ctrl+I and Ctrl+U style the words picked.",
            WordWrap = true,
            DetectUrls = false,
            ScrollBars = RichTextBoxScrollBars.None,
            BorderStyle = BorderStyle.None,
            Font = _editorFont,
            ForeColor = Color.FromArgb(255, Color.FromArgb(item.StrokeColor)),
            BackColor = item.FillColor >> 24 == 0 ? Color.White : Color.FromArgb(255, Color.FromArgb(item.FillColor)),
            Text = item.Text,
        };
        _editor.ContextMenuStrip = Menus.ForText(_editor);
        // Each stretch of its own style shows in it, so words can be restyled one by one.
        int at = 0;
        foreach (var (text, style) in TextLayout.Runs(item))
        {
            _editor.Select(at, text.Length);
            _editor.SelectionFont = EditorFont(style);
            _editor.SelectionCharOffset = EditorOffset(style.Script);
            _editor.SelectionColor = Color.FromArgb(255, Color.FromArgb(style.Color));
            at += text.Length;
        }
        _editor.SelectAll();
        _editor.SelectionAlignment = item.Align switch { TextAlign.Center => HorizontalAlignment.Center, TextAlign.Right => HorizontalAlignment.Right, _ => HorizontalAlignment.Left };
        _editor.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Escape || (e.KeyCode == Keys.Enter && e.Control)) { e.SuppressKeyPress = true; CommitTextEdit(); Focus(); }
            else if (e.Control && !e.Alt && e.KeyCode is Keys.B or Keys.I or Keys.U)
            {
                e.SuppressKeyPress = true;
                ToggleEditorStyle(e.KeyCode switch { Keys.B => FontStyle.Bold, Keys.I => FontStyle.Italic, _ => FontStyle.Underline });
            }
            // As in Word: Ctrl+= lowers, Ctrl+Shift+= raises.
            else if (e.Control && !e.Alt && e.KeyCode is Keys.Oemplus)
            {
                e.SuppressKeyPress = true;
                ToggleEditorScript(e.Shift ? TextScript.Super : TextScript.Sub);
            }
        };
        _editor.TextChanged += (_, _) => PositionEditor();
        _editor.SelectionChanged += (_, _) => EditorSelectionChanged?.Invoke(this, EventArgs.Empty);
        _editor.LostFocus += (_, _) => BeginInvoke(() =>
        {
            // Still open while its style is set from the style bar, or a colour is chosen in a dialog.
            if (_editor is not null && !_editor.Focused && EditingTools?.ContainsFocus != true && !KeepTyping && Form.ActiveForm == FindForm()) CommitTextEdit();
        });
        Controls.Add(_editor);
        PositionEditor();
        _editor.Focus();
        _editor.SelectAll();
        Invalidate();
        // The style bar shows the text controls while typing, for a new box too.
        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Makes sure a text box is being typed in, for the style bar's raise, lower and symbol buttons: the one already
    /// open, or the one chosen, opened with the cursor at the end of its text. False when there is none.
    /// </summary>
    public bool StartTyping()
    {
        if (_editor is not null) return true;
        if (_selection is not [{ Kind: MarkKind.Text } text] || text.Locked || _selectionPage < 0) return false;
        BeginTextEdit(_selectionPage, text);
        _editor?.Select(_editor.TextLength, 0);
        return _editor is not null;
    }

    /// <summary>Keeps the text box open while a pop-up of the style bar (the symbols) has the keyboard.</summary>
    public bool KeepTyping { get; set; }

    /// <summary>Puts the keyboard back in the text box after a dialog closes without changing it.</summary>
    public void ResumeTyping() => _editor?.Focus();

    /// <summary>The words picked in the text box changed: the style bar shows their style.</summary>
    public event EventHandler? EditorSelectionChanged;

    /// <summary>The font the text box shows a stretch in: its family, raised or lowered smaller, at the zoom in view.</summary>
    Font EditorFont(TextStyle style)
    {
        Font page = PagePainter.FontFor(_editing!, style with { Script = TextScript.Normal });
        FontStyle bits = page.Style | (style.Underline ? FontStyle.Underline : 0);
        float size = _editorFont!.Size * style.Script switch
        {
            TextScript.Normal => 1,
            TextScript.Over or TextScript.Under => TextLayout.FractionScale,
            _ => TextLayout.ScriptScale,
        };
        return new Font(page.FontFamily, Math.Max(1, size), bits, GraphicsUnit.Pixel);
    }

    /// <summary>How far a stretch is raised in the text box, in pixels (lowered below zero).</summary>
    int EditorOffset(TextScript script) => script switch
    {
        TextScript.Super => (int)Math.Round(_editorFont!.Size * 0.33f),
        TextScript.Sub => -(int)Math.Round(_editorFont!.Size * 0.15f),
        // A fraction can't stack in the text box: its top shows higher than a power, its bottom lower than a subscript.
        TextScript.Over => (int)Math.Round(_editorFont!.Size * 0.45f),
        TextScript.Under => -(int)Math.Round(_editorFont!.Size * 0.30f),
        _ => 0,
    };

    /// <summary>Which place a character's raise in the text box stands for, by how far it is raised (or lowered).</summary>
    static TextScript ScriptOf(int offset, float size) => offset switch
    {
        > 0 => offset >= size * 0.39f ? TextScript.Over : TextScript.Super,
        < 0 => offset <= -size * 0.225f ? TextScript.Under : TextScript.Sub,
        _ => TextScript.Normal,
    };

    /// <summary>The style of the text box's selection (its first character's, or what is typed next with none picked).</summary>
    TextStyle EditorCharStyle()
    {
        Font font = _editor!.SelectionFont ?? _editor.Font;
        string family = font.FontFamily.Name;
        string own = PagePainter.FontFor(_editing!).FontFamily.Name;
        int offset = _editor.SelectionCharOffset;
        return new TextStyle(font.Bold, font.Italic, font.Underline, Color.FromArgb(255, _editor.SelectionColor).ToArgb(),
            ScriptOf(offset, _editorFont!.Size), family == own ? null : family);
    }

    /// <summary>The style of the words picked in the text box (of the first of them when they differ).</summary>
    public (bool Bold, bool Italic, bool Underline, Color Color, TextScript Script)? EditorStyle =>
        _editor is { SelectionFont: { } font } editor
            ? (font.Bold, font.Italic, font.Underline, editor.SelectionColor, ScriptOf(editor.SelectionCharOffset, editor.Font.Size))
            : null;

    /// <summary>
    /// Makes the words picked in the text box bold, italic or underlined, or takes that off when they all have it;
    /// with nothing picked, it applies to what is typed next.
    /// </summary>
    public void ToggleEditorStyle(FontStyle toggle)
    {
        if (_editor is null) return;
        int start = _editor.SelectionStart, length = _editor.SelectionLength;
        if (length == 0)
        {
            // Nothing picked: the style goes on what is typed next. Moving the cursor, even to where it is, would drop it.
            TextStyle next = EditorCharStyle();
            _editor.SelectionFont = EditorFont(toggle switch
            {
                FontStyle.Bold => next with { Bold = !next.Bold },
                FontStyle.Italic => next with { Italic = !next.Italic },
                _ => next with { Underline = !next.Underline },
            });
            _editor.Focus();
            EditorSelectionChanged?.Invoke(this, EventArgs.Empty);
            return;
        }
        bool all = true;
        for (int i = 0; i < Math.Max(1, length) && all; i++)
        {
            _editor.Select(start + i, length == 0 ? 0 : 1);
            all = _editor.SelectionFont is { } font && font.Style.HasFlag(toggle);
        }
        for (int i = 0; i < Math.Max(1, length); i++)
        {
            _editor.Select(start + i, length == 0 ? 0 : 1);
            TextStyle current = EditorCharStyle();
            bool on = !all;
            _editor.SelectionFont = EditorFont(toggle switch
            {
                FontStyle.Bold => current with { Bold = on },
                FontStyle.Italic => current with { Italic = on },
                _ => current with { Underline = on },
            });
        }
        _editor.Select(start, length);
        _editor.Focus();
        EditorSelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Raises the words picked in the text box small (x²) or lowers them (H₂O), or puts them back on the line when they
    /// all are already; with nothing picked, it applies to what is typed next.
    /// </summary>
    public void ToggleEditorScript(TextScript script)
    {
        if (_editor is null) return;
        int start = _editor.SelectionStart, length = _editor.SelectionLength;
        if (length == 0)
        {
            // Nothing picked: what is typed next is raised or lowered (or put back). Moving the cursor would drop it.
            TextStyle next = EditorCharStyle();
            TextScript wanted = next.Script == script ? TextScript.Normal : script;
            _editor.SelectionFont = EditorFont(next with { Script = wanted });
            _editor.SelectionCharOffset = EditorOffset(wanted);
            _editor.Focus();
            EditorSelectionChanged?.Invoke(this, EventArgs.Empty);
            return;
        }
        bool all = true;
        for (int i = 0; i < Math.Max(1, length) && all; i++)
        {
            _editor.Select(start + i, 1);
            all = EditorCharStyle().Script == script;
        }
        TextScript to = all ? TextScript.Normal : script;
        for (int i = 0; i < Math.Max(1, length); i++)
        {
            _editor.Select(start + i, length == 0 ? 0 : 1);
            TextStyle current = EditorCharStyle() with { Script = to };
            _editor.SelectionFont = EditorFont(current);
            _editor.SelectionCharOffset = EditorOffset(to);
        }
        _editor.Select(start, length);
        _editor.Focus();
        EditorSelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Types text into the text box at the cursor (over the words picked), in stretches raised, lowered or on the line,
    /// in <paramref name="font"/> when given; typing after it goes on in the style it had before.
    /// </summary>
    public void InsertIntoEditor(IEnumerable<(string Text, TextScript Script)> runs, string? font)
    {
        if (_editor is null) return;
        TextStyle before = EditorCharStyle();
        foreach (var (text, script) in runs)
        {
            int at = _editor.SelectionStart;
            _editor.SelectedText = text;
            _editor.Select(at, text.Length);
            _editor.SelectionFont = EditorFont(before with { Script = script, Font = font ?? before.Font, Bold = before.Bold && font is null, Italic = before.Italic && font is null });
            _editor.SelectionCharOffset = EditorOffset(script);
            _editor.Select(at + text.Length, 0);
        }
        _editor.SelectionFont = EditorFont(before with { Script = TextScript.Normal });
        _editor.SelectionCharOffset = 0;
        _editor.Focus();
        EditorSelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Colours the words picked in the text box (or what is typed next).</summary>
    public void ColorEditorSelection(Color color)
    {
        if (_editor is null) return;
        _editor.SelectionColor = Color.FromArgb(255, color);
        _editor.Focus();
    }

    /// <summary>The stretches of one style in the text box, for keeping with the text.</summary>
    static List<TextSpan> SpansOf(RichTextBox editor, PageObject item)
    {
        var spans = new List<TextSpan>();
        int alpha = (item.StrokeColor >> 24) & 0xFF;
        string own = PagePainter.FontFor(item).FontFamily.Name;
        for (int i = 0; i < editor.TextLength; i++)
        {
            editor.Select(i, 1);
            Font? font = editor.SelectionFont;
            int offset = editor.SelectionCharOffset;
            var span = new TextSpan
            {
                Length = 1,
                Bold = font?.Bold ?? item.Bold,
                Italic = font?.Italic ?? item.Italic,
                Underline = font?.Underline ?? false,
                Color = Color.FromArgb(alpha, editor.SelectionColor).ToArgb(),
                Script = ScriptOf(offset, editor.Font.Size),
                Font = font is null || font.FontFamily.Name == own ? "" : font.FontFamily.Name,
            };
            if (spans.Count > 0 && spans[^1] with { Length = 1 } == span) spans[^1].Length++;
            else spans.Add(span);
        }
        return spans;
    }

    void PositionEditor()
    {
        if (_editor is null || _editing is null || _selectionPage < 0 || _selectionPage >= _pages.Count) return;
        RectangleF rect = ToScreen(_selectionPage, _editing.Bounds);
        int inset = (int)(2 * PixelsPerPoint);
        int lines = Math.Max(1, _editor.Lines.Length + 1);
        int height = Math.Max((int)rect.Height, lines * _editorFont!.Height + inset * 2);
        _editor.SetBounds((int)rect.X + inset, (int)rect.Y + inset, Math.Max(20, (int)rect.Width - 2 * inset), height);
    }

    public void CommitTextEdit()
    {
        if (_editor is null || _editing is null) return;
        RichTextBox editor = _editor;
        PageObject item = _editing;
        bool isNew = _editingIsNew;
        _editor = null;
        _editing = null;
        string text = editor.Text.Replace("\r\n", "\n");
        // One style end to end is kept as the box's own style; otherwise each stretch keeps its own.
        editor.Visible = false;
        List<TextSpan> spans = SpansOf(editor, item);
        bool plain = spans.Count <= 1 && !spans.Any(span => span.Underline || span.Script != TextScript.Normal || span.Font.Length > 0);
        Controls.Remove(editor);
        editor.Dispose();
        _editorFont?.Dispose();
        _editorFont = null;

        int page = _selectionPage;
        if (Document is null || page < 0) return;
        List<PageObject> objects = Document.Pages[page].Objects;
        bool empty = text.Trim().Length == 0;
        if (isNew && empty)
        {
            Select(-1, []);
            return;
        }
        bool restyled = plain
            ? item.Spans.Count > 0 || (spans.Count == 1 && (spans[0].Bold != item.Bold || spans[0].Italic != item.Italic || spans[0].Color != item.StrokeColor))
            : !item.Spans.SequenceEqual(spans);
        if (empty || text != item.Text || restyled)
        {
            StartChange();
            if (empty) objects.Remove(item);
            else
            {
                item.Text = text;
                if (plain)
                {
                    if (spans.Count == 1) (item.Bold, item.Italic, item.StrokeColor) = (spans[0].Bold, spans[0].Italic, spans[0].Color);
                    item.Spans = [];
                }
                else item.Spans = spans;
                using Graphics g = CreateGraphics();
                item.Height = Math.Max(item.Height, PagePainter.TextHeight(g, item));
                if (isNew) objects.Add(item);
            }
            FinishChange();
        }
        Select(empty ? -1 : page, empty ? [] : [item]);
    }

    // Keyboard ----------------------------------------------------------------------------------

    protected override bool IsInputKey(Keys keyData) =>
        (keyData & Keys.KeyCode) is Keys.Up or Keys.Down or Keys.Left or Keys.Right or Keys.PageUp or Keys.PageDown or Keys.Home or Keys.End or Keys.Space or Keys.Enter
        || base.IsInputKey(keyData);

    protected override void OnGotFocus(EventArgs e)
    {
        base.OnGotFocus(e);
        AccessibilityNotifyClients(AccessibleEvents.DescriptionChange, -1);
    }

    protected override void OnLostFocus(EventArgs e)
    {
        base.OnLostFocus(e);
        CancelPicking();
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        if (_eraserAt is not null || _vertexHover is not null)
        {
            _eraserAt = null;
            _vertexHover = null;
            InvalidateOverlay();
        }
        if (_picking is null) return;
        _pickAt = null;
        InvalidateOverlay();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.KeyCode == Keys.Space && !_spaceDown) { _spaceDown = true; UpdateCursor(null); e.Handled = true; return; }
        bool hasSelection = _selection.Count > 0;
        float nudge = e.Shift ? 10 : 1;
        e.Handled = true;
        if (_picking is not null && e.KeyCode == Keys.Escape) { CancelPicking(); return; }
        if (_penPath is not null && e.KeyCode is Keys.Escape or Keys.Enter or Keys.Back)
        {
            // Enter ends the path (the pen lift lifts); Escape ends a path too but gives up an outline for lifting.
            if (e.KeyCode == Keys.Enter || (e.KeyCode == Keys.Escape && !_penLifts)) FinishPenPath(closed: _penLifts);
            else if (e.KeyCode == Keys.Back && _penPath.Count > 1) _penPath.RemoveAt(_penPath.Count - 1);
            else _penPath = null;
            Invalidate();
            return;
        }
        bool points = Tool == EditTool.VertexSelect && _anchors.Count > 0 && _selection.Count == 1;
        if (e.KeyData == (Keys.Control | Keys.Shift | Keys.G)) { UngroupSelection(); return; }
        switch (e.KeyData & ~Keys.Shift)
        {
            case Keys.Delete or Keys.Back when points: DeletePoints(); break;
            case Keys.Escape when points: _anchors.Clear(); Invalidate(); break;
            case Keys.Left when points: NudgePoints(-nudge, 0); break;
            case Keys.Right when points: NudgePoints(nudge, 0); break;
            case Keys.Up when points: NudgePoints(0, -nudge); break;
            case Keys.Down when points: NudgePoints(0, nudge); break;
            case Keys.Delete or Keys.Back when _activePoint >= 0 && _selection is [{ Kind: MarkKind.Spline } curve] && curve.Strokes[0].Count > 2: RemoveCurvePoint(); break;
            case Keys.Delete or Keys.Back when hasSelection: DeleteSelection(); break;
            case Keys.Escape when _textPick is not null: _textPick = null; Invalidate(); break;
            case Keys.Escape: if (_drag == Drag.Create) { _creating = null; _marking = null; _drag = Drag.None; _holdTimer.Stop(); Invalidate(); } else ClearSelection(); break;
            case Keys.Control | Keys.C when _textPick is not null: CopyPickedText(); break;
            case Keys.Left when hasSelection: Nudge(-nudge, 0); break;
            case Keys.Right when hasSelection: Nudge(nudge, 0); break;
            case Keys.Up when hasSelection: Nudge(0, -nudge); break;
            case Keys.Down when hasSelection: Nudge(0, nudge); break;
            case Keys.Enter when Tool is not (EditTool.Select or EditTool.Hand or EditTool.VertexSelect): PlaceWithKeyboard(); break;
            case Keys.Enter when hasSelection && _selection.Count == 1 && _selection[0].Kind == MarkKind.Text: BeginTextEdit(_selectionPage, _selection[0]); break;
            case Keys.Down: ScrollBy(Px(LineStep)); break;
            case Keys.Up: ScrollBy(-Px(LineStep)); break;
            case Keys.PageDown: ScrollBy((int)(ClientSize.Height * 0.9)); break;
            case Keys.PageUp: ScrollBy(-(int)(ClientSize.Height * 0.9)); break;
            case Keys.Home: GoToPage(0); break;
            case Keys.End: GoToPage(_pages.Count - 1); break;
            case Keys.Control | Keys.D when hasSelection: DuplicateSelection(); break;
            case Keys.Control | Keys.C when hasSelection: Copy(); break;
            case Keys.Control | Keys.X when hasSelection: Cut(); break;
            case Keys.Control | Keys.V: Paste(); break;
            case Keys.Control | Keys.G when hasSelection: GroupSelection(); break;
            case Keys.Control | Keys.A when Document is not null && Document.Pages.Count > 0:
                Select(_currentPage, Document.Pages[_currentPage].Objects.Where(o => !o.Hidden && !o.Locked));
                break;
            case Keys.Control | Keys.Oemplus or Keys.Control | Keys.Add: ZoomIn(); break;
            case Keys.Control | Keys.OemMinus or Keys.Control | Keys.Subtract: ZoomOut(); break;
            case Keys.Control | Keys.D0 or Keys.Control | Keys.NumPad0: FitWidth(); break;
            default: e.Handled = false; break;
        }
    }

    protected override void OnKeyUp(KeyEventArgs e)
    {
        base.OnKeyUp(e);
        if (e.KeyCode == Keys.Space) { _spaceDown = false; UpdateCursor(PointToClient(MousePosition)); }
    }

    void Nudge(float dx, float dy)
    {
        if (_selection.All(item => item.Locked)) return;
        StartChange();
        foreach (PageObject item in _selection.Where(item => !item.Locked)) item.Offset(dx, dy);
        FinishChange();
    }

    void NativeTheme()
    {
        if (IsHandleCreated) Platform.Native.SetScrollbarTheme(Handle, Theme.IsDark);
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        NativeTheme();
        Platform.Native.QuietPen(Handle);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _renderCancel.Cancel();
            _renderCancel.Dispose();
            _editorFont?.Dispose();
            _pickView?.Dispose();
            _holdTimer.Dispose();
            DropBackdrop();
            DropPictures();
        }
        base.Dispose(disposing);
    }
}
