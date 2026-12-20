using System.Globalization;
using Avalonia;
using Avalonia.Input;
using Avalonia.Media;
using Sheaf.Core.Editing;
using Sheaf.Shared.Editing;
using SkiaSharp;

namespace Sheaf.UI.Editor;

/// <summary>
/// Arranging on the page: the turn handle above what is chosen (any angle; Shift keeps to 15° steps, and it settles
/// onto right angles), handles on the sides of the box as well as its corners, several objects resized as one, the
/// order in the page's stack, groups, locking and hiding, and the Zoom tool. The sums are in
/// <see cref="Arranging"/>; this is the pointer and the drawing over the page.
/// </summary>
public sealed partial class PageCanvas
{
    // The turn handle -----------------------------------------------------------------------------------------------

    /// <summary>How far above the selection's box the turn handle sits: further for fingers.</summary>
    double KnobReach => Bounds.Width < 600 ? 34 : 26;

    double KnobRadius => Bounds.Width < 600 ? 11 : 8;

    /// <summary>Whether what is chosen can be turned by the handle: something unlocked that turns, and not one line or curve (its own points turn it).</summary>
    bool HasTurnHandle => _selection.Count > 0 && Tool != EditTool.VertexSelect && LineHandles() is null && !HandleFree
        && _selection.Any(item => EditorGeometry.Turnable(item) && !item.Locked);

    /// <summary>
    /// What is chosen has no handles: locked things, and notes, which keep the size of a note's icon (as readers show a
    /// PDF comment) and on a phone were covered by their handles, so a second tap to open one resized it instead.
    /// </summary>
    bool HandleFree => _selection.All(item => item.Locked || item.Kind == MarkKind.Note);

    /// <summary>
    /// Where the turn handle's knob is, and where its stem meets the box: above the box's middle, or below it when the
    /// box is too near the top of the view for the knob to show there (under the top bar's pills it couldn't be
    /// pressed: the pill took the press).
    /// </summary>
    (Point Knob, Point Stem)? TurnKnob()
    {
        if (!HasTurnHandle || SelectionBox() is not { } rect) return null;
        bool below = rect.Top - KnobReach - KnobRadius < _insets.Top + 4 && rect.Bottom + KnobReach + KnobRadius < Bounds.Height - _insets.Bottom;
        double x = rect.Center.X;
        return below ? (new Point(x, rect.Bottom + KnobReach), new Point(x, rect.Bottom)) : (new Point(x, rect.Top - KnobReach), new Point(x, rect.Top));
    }

    // While the handle is held: what turns from how it was, about which point (page points), the angle it already
    // showed, where it was pressed, and how far it has turned now.
    readonly List<(PageObject Item, PageObject Was)> _turnFrom = [];
    Gdi.PointF _turnPivot, _turnPressed;
    float _turnStart, _turned;

    /// <summary>Starts turning when the press is on the turn handle's knob.</summary>
    bool StartTurning(Point at)
    {
        if (TurnKnob() is not { } knob) return false;
        double reach = KnobRadius + (Bounds.Width < 600 ? 10 : 6);
        if (Math.Abs(at.X - knob.Knob.X) > reach || Math.Abs(at.Y - knob.Knob.Y) > reach) return false;
        Gdi.RectangleF box = Arranging.Box(_selection);
        _turnPivot = new Gdi.PointF(box.X + box.Width / 2, box.Y + box.Height / 2);
        _turnPressed = ToPagePoint(_selectionPage, at);
        // One shape on its own turns from the angle it shows, so Shift's steps and the pull to right angles are of
        // its own angle; anything else counts from where it is.
        _turnStart = _selection is [var single] && ShapeGeometry.TurnsAsBox(single.Kind) ? single.Rotation : 0;
        _turned = 0;
        _turnFrom.Clear();
        _turnFrom.AddRange(_selection.Where(item => !item.Locked).Select(item => (item, item.Clone())));
        _changeStarted = false;
        _gesture = Gesture.Turning;
        return true;
    }

    /// <summary>
    /// The handle dragged: what is chosen turns about its middle, following the pointer exactly. It is drawn as one
    /// picture turned (as a move is), and the objects change when the handle is let go.
    /// </summary>
    void Turn(Point at)
    {
        if (!_changeStarted)
        {
            if (!PastThreshold(at)) return;
            BeforeChange?.Invoke(this, _selectionPage);
            _changeStarted = true;
            StartMovingPicture();
            PageChanged(_selectionPage);
        }
        _turned = Arranging.HandleTurn(_turnPivot, _turnPressed, ToPagePoint(_selectionPage, at), _turnStart, _keys.HasFlag(KeyModifiers.Shift));
        _movedSince = SKMatrix.CreateRotationDegrees(_turned, _turnPivot.X, _turnPivot.Y);
        InvalidateVisual();
    }

    void FinishTurning()
    {
        _gesture = Gesture.None;
        if (!_changeStarted)
        {
            _turnFrom.Clear();
            return;
        }
        Arranging.Turn(_turnFrom, _turned, _turnPivot);
        _turnFrom.Clear();
        StopMovingPicture();
        Done(_selectionPage);
        InvalidateVisual();
    }

    static readonly IBrush KnobFill = Brushes.White;

    /// <summary>The turn handle: a stem up from the box's middle to a round knob, in the accent, as the handles are.</summary>
    void DrawTurnHandle(DrawingContext context)
    {
        if (_gesture is Gesture.Resizing || TurnKnob() is not { } knob) return;
        context.DrawLine(SelectionPen, knob.Stem, knob.Knob + (knob.Stem.Y > knob.Knob.Y ? new Point(0, KnobRadius) : new Point(0, -KnobRadius)));
        context.DrawEllipse(KnobFill, SelectionPen, knob.Knob, KnobRadius, KnobRadius);
        // A small turning arc inside, so it reads as "turn" rather than another handle.
        double r = KnobRadius * 0.45;
        var arc = new StreamGeometry();
        using (StreamGeometryContext g = arc.Open())
        {
            g.BeginFigure(new Point(knob.Knob.X + r, knob.Knob.Y), false);
            g.ArcTo(new Point(knob.Knob.X, knob.Knob.Y - r), new Size(r, r), 0, true, SweepDirection.Clockwise);
            g.EndFigure(false);
        }
        context.DrawGeometry(null, new Pen(Accent, 1.4, lineCap: PenLineCap.Round), arc);
    }

    /// <summary>
    /// While turning: the selection's frame turned with what it holds, about the same middle, and the angle in a small
    /// label beside the knob.
    /// </summary>
    void DrawTurning(DrawingContext context)
    {
        if (_gesture != Gesture.Turning || !_changeStarted || SelectionBox() is not { } rect) return;
        SKPoint middle = PageToCanvas(_selectionPage).MapPoint(_turnPivot.X, _turnPivot.Y);
        Matrix turn = Matrix.CreateTranslation(-middle.X, -middle.Y) * Matrix.CreateRotation(_turned * Math.PI / 180) * Matrix.CreateTranslation(middle.X, middle.Y);
        using (context.PushTransform(turn))
        {
            context.DrawRectangle(SelectionFill, SelectionPen, rect, 4, 4);
            var top = new Point(rect.Center.X, rect.Top);
            var knob = new Point(rect.Center.X, rect.Top - KnobReach);
            context.DrawLine(SelectionPen, top, knob + new Point(0, KnobRadius));
            context.DrawEllipse(Accent, SelectionPen, knob, KnobRadius, KnobRadius);
        }
        float shown = EditorGeometry.Normalize(_turnStart + _turned);
        DrawLabel(context, $"{shown.ToString("0", CultureInfo.CurrentCulture)}°", turn.Transform(new Point(rect.Center.X, rect.Top - KnobReach)) + new Point(KnobRadius + 10, -12));
    }

    /// <summary>A small rounded label in the theme's raised colour (the turn's angle), placed clear of the edges.</summary>
    void DrawLabel(DrawingContext context, string text, Point at)
    {
        IBrush back = Application.Current?.Resources.TryGetResource("GlassDense", null, out object? glass) == true && glass is IBrush b ? b : Brushes.Black;
        IBrush ink = Application.Current?.Resources.TryGetResource("Text", null, out object? t) == true && t is IBrush i ? i : Brushes.White;
        var formatted = new FormattedText(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, Typeface.Default, 12, ink);
        double width = formatted.Width + 16, height = 24;
        double x = Math.Clamp(at.X, 4, Math.Max(4, Bounds.Width - width - 4)), y = Math.Clamp(at.Y, 4, Math.Max(4, Bounds.Height - height - 4));
        var box = new Rect(x, y, width, height);
        context.DrawRectangle(back, null, box, 12, 12, HandleShadow);
        context.DrawText(formatted, new Point(x + 8, y + (height - formatted.Height) / 2));
    }

    // Handles on the sides --------------------------------------------------------------------------------------------

    /// <summary>
    /// The handles on the box's sides (top, right, bottom, left), which stretch one way. Drawings alone keep their
    /// proportions as they grow (as notebook apps do), so they get only the corners.
    /// </summary>
    bool HasSideHandles => !_selection.All(item => item.Kind == MarkKind.Ink);

    static Point[] Sides(Rect r) => [new(r.Center.X, r.Top), new(r.Right, r.Center.Y), new(r.Center.X, r.Bottom), new(r.Left, r.Center.Y)];

    void DrawSideHandles(DrawingContext context, Rect rect)
    {
        if (!HasSideHandles) return;
        Point[] sides = Sides(rect);
        // Short capsules along their side, so they read as "stretch this way" and not as another corner.
        double along = HandleRadius * 2.4, across = HandleRadius * 1.1;
        for (int i = 0; i < 4; i++)
        {
            bool level = i is 0 or 2;
            // The top's handle gives way to the turn handle's stem.
            if (i == 0 && TurnKnob() is { } knob && knob.Stem.Y <= rect.Top + 1) continue;
            var handle = level
                ? new Rect(sides[i].X - along / 2, sides[i].Y - across / 2, along, across)
                : new Rect(sides[i].X - across / 2, sides[i].Y - along / 2, across, along);
            context.DrawRectangle(Brushes.White, SelectionPen, new RoundedRect(handle, across / 2), HandleShadow);
        }
    }

    /// <summary>Which handle of the selection's box is at a point: corners 0 to 3, sides 4 to 7; -1 for none.</summary>
    int HandleUnder(Point at)
    {
        if (SelectionBox() is not { } rect || HandleFree) return -1;
        double reach = HandleRadius + 4;
        Point[] corners = Corners(rect);
        for (int i = 0; i < 4; i++)
            if (Math.Abs(corners[i].X - at.X) <= reach && Math.Abs(corners[i].Y - at.Y) <= reach) return i;
        if (!HasSideHandles) return -1;
        Point[] sides = Sides(rect);
        for (int i = 0; i < 4; i++)
        {
            if (i == 0 && TurnKnob() is { } knob && knob.Stem.Y <= rect.Top + 1) continue;
            double alongReach = i is 0 or 2 ? reach + HandleRadius : reach, acrossReach = i is 0 or 2 ? reach : reach + HandleRadius;
            if (Math.Abs(sides[i].X - at.X) <= alongReach && Math.Abs(sides[i].Y - at.Y) <= acrossReach) return 4 + i;
        }
        return -1;
    }

    // The pointer over handles (Windows) -----------------------------------------------------------------------------------

    static Cursor? _turnCursor;
    bool _handleCursor;

    /// <summary>Over a handle the mouse pointer shows what dragging it does: resize along its way, or turn.</summary>
    void HoverHandles(Point at)
    {
        if (HoverInstrument(at)) return;
        if (OperatingSystem.IsAndroid() || Tool is not (EditTool.Select or EditTool.Lasso) || _gesture != Gesture.None) return;
        string? name = null;
        if (TurnKnob() is { } knob && Math.Abs(at.X - knob.Knob.X) <= KnobRadius + 6 && Math.Abs(at.Y - knob.Knob.Y) <= KnobRadius + 6) name = "turn";
        else if (LineHandles() is null)
            name = HandleUnder(at) switch
            {
                0 or 2 => "resize-nwse",
                1 or 3 => "resize-nesw",
                4 or 6 => "resize-ns",
                5 or 7 => "resize-we",
                _ => null,
            };
        if (name is not null)
        {
            Cursor = name switch
            {
                "turn" => _turnCursor ??= Painted(DrawTurnCursor),
                "resize-nwse" => new Cursor(StandardCursorType.TopLeftCorner),
                "resize-nesw" => new Cursor(StandardCursorType.TopRightCorner),
                "resize-ns" => new Cursor(StandardCursorType.SizeNorthSouth),
                _ => new Cursor(StandardCursorType.SizeWestEast),
            };
            CursorName = name;
            _handleCursor = true;
        }
        else if (_handleCursor)
        {
            _handleCursor = false;
            ShowToolCursor();
        }
    }

    /// <summary>The turning pointer: a round arrow, dark in a white halo.</summary>
    static void DrawTurnCursor(SKCanvas canvas, float size)
    {
        float c = size / 2, r = size * 0.28f;
        using var path = new SKPath();
        path.AddArc(new SKRect(c - r, c - r, c + r, c + r), -60, 270);
        using var halo = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = size * 0.16f, Color = SKColors.White.WithAlpha(230), StrokeCap = SKStrokeCap.Round };
        using var ink = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = size * 0.07f, Color = new SKColor(0x20, 0x20, 0x22), StrokeCap = SKStrokeCap.Round };
        canvas.DrawPath(path, halo);
        canvas.DrawPath(path, ink);
        // The arrow's head at the arc's end.
        float angle = (float)((-60 + 270) * Math.PI / 180);
        var tip = new SKPoint(c + r * MathF.Cos(angle), c + r * MathF.Sin(angle));
        using var head = new SKPath();
        head.MoveTo(tip.X + size * 0.12f, tip.Y - size * 0.02f);
        head.LineTo(tip.X, tip.Y);
        head.LineTo(tip.X + size * 0.02f, tip.Y + size * 0.12f);
        canvas.DrawPath(head, halo);
        canvas.DrawPath(head, ink);
    }

    // Arranging what is chosen -----------------------------------------------------------------------------------------------

    /// <summary>One undo step that arranges the chosen page's objects; nothing is kept when nothing changed.</summary>
    bool Arrange(Func<List<PageObject>, bool> change, bool keepSelection = true)
    {
        if (_document is null || _selectionPage < 0 || _selectionPage >= _document.Pages.Count || _selection.Count == 0) return false;
        int page = _selectionPage;
        BeforeChange?.Invoke(this, page);
        if (!change(_document.Pages[page].Objects))
        {
            NothingChanged?.Invoke(this, EventArgs.Empty);
            return false;
        }
        Done(page);
        if (!keepSelection) ClearSelection();
        SelectionChanged?.Invoke(this, EventArgs.Empty);
        InvalidateVisual();
        return true;
    }

    public bool CanAlign => _selection.Any(item => !item.Locked);

    public void Align(AlignEdge edge) => Arrange(_ =>
    {
        var before = _selection.Select(item => item.Bounds).ToList();
        Arranging.Align(_selection, edge, _document!.Pages[_selectionPage]);
        return !before.SequenceEqual(_selection.Select(item => item.Bounds));
    });

    public bool CanDistribute => Arranging.CanDistribute(_selection);

    public void Distribute(bool across) => Arrange(_ =>
    {
        var before = _selection.Select(item => item.Bounds).ToList();
        Arranging.Distribute(_selection, across);
        return !before.SequenceEqual(_selection.Select(item => item.Bounds));
    });

    /// <summary>Whether what is chosen can go further up the stack (or down).</summary>
    public bool CanOrder(bool forward) => _document is not null && _selectionPage >= 0 && _selectionPage < _document.Pages.Count
        && Arranging.CanStep(_document.Pages[_selectionPage].Objects, _selection, forward);

    public void BringToEnd(bool front) => Arrange(objects => Arranging.ToEnd(objects, _selection, front));

    public void BringStep(bool forward) => Arrange(objects => Arranging.Step(objects, _selection, forward));

    public bool CanGroup => Arranging.CanGroup(_selection);

    public bool CanUngroup => Arranging.CanUngroup(_selection);

    public void GroupSelection() => Arrange(objects =>
    {
        Arranging.Group(objects, _selection);
        return true;
    });

    public void UngroupSelection() => Arrange(_ =>
    {
        Arranging.Ungroup(_selection);
        return true;
    });

    /// <summary>Whether everything chosen is locked.</summary>
    public bool SelectionLocked => _selection.Count > 0 && _selection.All(item => item.Locked);

    /// <summary>Locks or unlocks what is chosen; it stays chosen, so it can be unlocked again from the same menu.</summary>
    public void LockSelection(bool locked) => Arrange(_ => Arranging.SetLocked(_selection, locked));

    /// <summary>Hides what is chosen; hidden things can't stay chosen, so the choice is let go (the Layers list shows them again).</summary>
    public void HideSelection() => Arrange(_ => Arranging.SetHidden(_selection, true), keepSelection: false);

    // From the Layers list --------------------------------------------------------------------------------------------

    /// <summary>Changes some objects of a page, chosen or not, as one undo step (the Layers list's eye and lock).</summary>
    public void ChangeObjects(int page, Func<bool> change)
    {
        if (_document is null || page < 0 || page >= _document.Pages.Count) return;
        BeforeChange?.Invoke(this, page);
        if (!change())
        {
            NothingChanged?.Invoke(this, EventArgs.Empty);
            return;
        }
        // Hidden or locked things can't stay chosen on the page.
        if (_selectionPage == page && _selection.RemoveAll(item => item.Hidden) > 0)
        {
            if (_selection.Count == 0) _selectionPage = -1;
            SelectionChanged?.Invoke(this, EventArgs.Empty);
        }
        Done(page);
        InvalidateVisual();
    }

    /// <summary>Puts a page's objects in the order and groups the Layers list was dragged to, as one undo step.</summary>
    public void Restack(int page, IReadOnlyList<(PageObject Item, Guid? Group)> topFirst) =>
        ChangeObjects(page, () => Arranging.Restack(_document!.Pages[page].Objects, topFirst));

    /// <summary>Chooses objects of a page from outside the page (a row of the Layers list): hidden and locked ones can't be.</summary>
    public void ChooseObjects(int page, IEnumerable<PageObject> items)
    {
        if (_document is null || page < 0 || page >= _document.Pages.Count) return;
        TurnToPageIfAway(page);
        _anchors.Clear();
        _selection.Clear();
        _selection.AddRange(items.Where(item => !item.Hidden && !item.Locked));
        _selectionPage = _selection.Count > 0 ? page : -1;
        SelectionChanged?.Invoke(this, EventArgs.Empty);
        InvalidateVisual();
    }

    /// <summary>Brings a page into view when none of it shows.</summary>
    void TurnToPageIfAway(int page)
    {
        if (page >= _pages.Count) return;
        Rect shown = Shown(page);
        if (shown.Bottom < 0 || shown.Top > Bounds.Height) TurnToPage(page);
    }

    // The Zoom tool ---------------------------------------------------------------------------------------------------------

    double _zoomFrom;
    Point _zoomAt;
    bool _zoomScrubbed;

    /// <summary>
    /// The Zoom tool pressed, as in drawing apps: dragging right zooms in and left zooms out, about the point pressed;
    /// a click zooms in a step there (on lift); Alt zooms out instead.
    /// </summary>
    void StartZooming(Point at)
    {
        _zoomFrom = _zoom;
        _zoomAt = at;
        _pressScreen = at;
        _zoomScrubbed = false;
        _gesture = Gesture.Zooming;
    }

    void Zooming(Point at)
    {
        if (!_zoomScrubbed && !PastThreshold(at)) return;
        _zoomScrubbed = true;
        // Doubling for every 150 DIPs dragged.
        ZoomTo(_zoomFrom * Math.Pow(2, (at.X - _zoomAt.X) / 150), _zoomAt);
    }

    void FinishZooming()
    {
        _gesture = Gesture.None;
        if (!_zoomScrubbed) ZoomStep(_zoomAt, closer: !_keys.HasFlag(KeyModifiers.Alt));
    }

    /// <summary>One step closer (or further) about a point.</summary>
    public void ZoomStep(Point about, bool closer) => ZoomTo(closer ? _zoom * 1.25 : _zoom / 1.25, about);
}
