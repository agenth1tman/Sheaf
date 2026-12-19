using Avalonia;
using Avalonia.Media;
using Avalonia.Threading;
using Sheaf.Core.Editing;
using Sheaf.Shared.Editing;
using SkiaSharp;

namespace Sheaf.UI.Editor;

/// <summary>
/// The canvas's vector tools: the Path Pen, Vertex Select, the points of a chosen line or curve, and hold to snap.
/// The sums are in <see cref="PointEditing"/>, <see cref="CurveEditing"/> and <see cref="PenPathBuilder"/>; this is
/// the pointer and the drawing over the page.
/// </summary>
public sealed partial class PageCanvas
{
    static IPen AccentPen => new Pen(Accent, 1);
    static IPen GuidePen => new Pen(Accent, 1, new DashStyle([4, 3], 0));

    /// <summary>A drag only starts once the pointer has gone this far, so a tap stays a tap.</summary>
    const double DragThreshold = 4;

    /// <summary>How near a point or handle a press has to be, in screen units: more for fingers.</summary>
    double Reach => HandleRadius + 4;

    float PageReach => (float)(Reach / Math.Max(0.01, _zoom));

    Point _pressScreen;
    Gdi.PointF _pressAt;

    Point ToCanvas(int page, Gdi.PointF p)
    {
        SKPoint mapped = PageToCanvas(page).MapPoint(p.X, p.Y);
        return new Point(mapped.X, mapped.Y);
    }

    bool PastThreshold(Point at) => Math.Abs(at.X - _pressScreen.X) > DragThreshold || Math.Abs(at.Y - _pressScreen.Y) > DragThreshold;

    /// <summary>One undo step that changes an object of the chosen page.</summary>
    void ChangeChosen(Action change)
    {
        if (_selectionPage < 0) return;
        BeforeChange?.Invoke(this, _selectionPage);
        change();
        Done(_selectionPage);
        InvalidateVisual();
    }

    void Choose(int page, PageObject item)
    {
        _selection.Clear();
        _selection.Add(item);
        _selectionPage = page;
        _anchors.Clear();
        SelectionChanged?.Invoke(this, EventArgs.Empty);
        InvalidateVisual();
    }

    // Hold to snap -----------------------------------------------------------------------------------------

    readonly StrokeHold _hold = new();
    DispatcherTimer? _holdTimerField;
    bool _snapped;
    // The stroke as it was before it snapped, and where the pen was held: moving on from there takes the snap back.
    PageObject? _beforeSnap;
    Point _heldAt;

    DispatcherTimer _holdTimer
    {
        get
        {
            if (_holdTimerField is null)
            {
                _holdTimerField = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(StrokeHold.Milliseconds) };
                _holdTimerField.Tick += (_, _) => SnapHeldStroke();
            }
            return _holdTimerField;
        }
    }

    void StartHold(Point at)
    {
        _snapped = false;
        _beforeSnap = null;
        if (Tool != EditTool.Draw) return;
        _heldAt = at;
        _hold.Start(at.X, at.Y);
        _holdTimer.Stop();
        _holdTimer.Start();
    }

    /// <summary>The pen moved on: the wait to snap starts again, unless it only trembled.</summary>
    void HoldMoved(Point at)
    {
        if (Tool != EditTool.Draw || !_hold.Moved(at.X, at.Y)) return;
        _heldAt = at;
        _holdTimer.Stop();
        _holdTimer.Start();
    }

    /// <summary>A pen stroke held still: if it looks like a shape, it becomes that shape, in the same pen.</summary>
    void SnapHeldStroke()
    {
        _holdTimer.Stop();
        if (_gesture != Gesture.Writing || _snapped || _live is null || StrokeHold.Snap(_live) is not { } shape) return;
        _beforeSnap = _live;
        _live = shape;
        _snapped = true;
        InvalidateVisual();
    }

    /// <summary>
    /// After a snap the pen moved: a line or curve stays snapped, its far end following the pen. A closed shape stays
    /// while the pen only trembles; moved on, it was a pause in writing, so the stroke goes back to ink and carries on
    /// (false).
    /// </summary>
    bool StillSnapped(Point at)
    {
        if (_live is null || _beforeSnap is null || ShapeGeometry.IsLine(_live.Kind)) return true;
        double dx = at.X - _heldAt.X, dy = at.Y - _heldAt.Y;
        if (dx * dx + dy * dy < StrokeHold.MoveOn * StrokeHold.MoveOn) return true;
        _live = _beforeSnap;
        _beforeSnap = null;
        _snapped = false;
        return false;
    }

    // The Path Pen -----------------------------------------------------------------------------------------

    readonly PenPathBuilder _penPath = new();
    PageObject? _penPreview;
    Point? _penPointer;

    /// <summary>
    /// A press with the Path Pen: starts the path, adds a point (a drag then pulls its handles, curving the path;
    /// Shift keeps it to steps of 45 degrees), closes the path on its first point, or ends it on its last point
    /// again or with a double press.
    /// </summary>
    void PenPress(int page, Gdi.PointF at, Point screen, int clicks, bool shift)
    {
        if (_penPath.IsActive && page != _penPath.Page) FinishPenPath(closed: false);
        ClearSelection();
        if (!_penPath.IsActive) _penPath.Start(page, at);
        else if (_penPath.Closes(at, PageReach))
        {
            FinishPenPath(closed: true);
            return;
        }
        else if (clicks >= 2 || _penPath.OnLast(at, PageReach))
        {
            FinishPenPath(closed: false);
            return;
        }
        else _penPath.Add(at, shift);
        _pressScreen = screen;
        _penPointer = screen;
        _gesture = Gesture.PenHandle;
        _penPreview = _penPath.Preview(Styled(EditTool.PenPath, _penPath.Page));
        InvalidateVisual();
    }

    void PullPenHandle(Point at, bool shift)
    {
        if (!_penPath.IsActive) return;
        PenPoint last = _penPath.Points[^1];
        if (last.Out == last.At && !PastThreshold(at)) return;
        _penPath.Pull(ToPagePoint(_penPath.Page, at), shift);
        _penPointer = at;
        _penPreview = _penPath.Preview(Styled(EditTool.PenPath, _penPath.Page));
        InvalidateVisual();
    }

    /// <summary>Ends the path being placed and puts it on its page; one point alone is dropped.</summary>
    void FinishPenPath(bool closed)
    {
        int page = _penPath.Page;
        PageObject? item = _penPath.Finish(Styled(EditTool.PenPath, page), closed);
        _penPreview = null;
        _penPointer = null;
        InvalidateVisual();
        if (item is null || _document is null || page < 0 || page >= _document.Pages.Count) return;
        BeforeChange?.Invoke(this, page);
        _document.Pages[page].Objects.Add(item);
        Done(page);
    }

    /// <summary>
    /// The path being placed: its line, the piece on to the pointer (dashed), the last point's handles, its points,
    /// and the first point round, filled when a press there would close the path.
    /// </summary>
    void DrawPenPath(DrawingContext context)
    {
        if (!_penPath.IsActive || _penPath.Page >= _pages.Count) return;
        int page = _penPath.Page;
        List<PenPoint> path = _penPath.Points;
        var guide = new StreamGeometry();
        using (StreamGeometryContext g = guide.Open())
        {
            g.BeginFigure(ToCanvas(page, path[0].At), isFilled: false);
            for (int i = 0; i + 1 < path.Count; i++)
                g.CubicBezierTo(ToCanvas(page, path[i].Out), ToCanvas(page, path[i + 1].In), ToCanvas(page, path[i + 1].At));
            g.EndFigure(isClosed: false);
        }
        context.DrawGeometry(null, AccentPen, guide);
        PenPoint last = path[^1];
        if (_penPointer is { } pointer && _gesture != Gesture.PenHandle)
        {
            var next = new StreamGeometry();
            using (StreamGeometryContext g = next.Open())
            {
                g.BeginFigure(ToCanvas(page, last.At), isFilled: false);
                g.CubicBezierTo(ToCanvas(page, last.Out), pointer, pointer);
                g.EndFigure(isClosed: false);
            }
            context.DrawGeometry(null, GuidePen, next);
        }
        DrawHandleLine(context, ToCanvas(page, last.At), ToCanvas(page, last.In));
        DrawHandleLine(context, ToCanvas(page, last.At), ToCanvas(page, last.Out));
        double size = HandleRadius + 1;
        foreach (PenPoint point in path.Skip(1)) DrawSquare(context, ToCanvas(page, point.At), size, picked: false);
        bool closes = _penPointer is { } over && _penPath.Closes(ToPagePoint(page, over), PageReach);
        double ring = closes ? HandleRadius + 2 : HandleRadius;
        context.DrawEllipse(closes ? Accent : Brushes.White, AccentPen, ToCanvas(page, path[0].At), ring, ring);
    }

    /// <summary>A handle: a thin line from its point to a small round knob; nothing when it sits on the point.</summary>
    void DrawHandleLine(DrawingContext context, Point anchor, Point handle)
    {
        if (Math.Abs(handle.X - anchor.X) + Math.Abs(handle.Y - anchor.Y) < 1) return;
        context.DrawLine(AccentPen, anchor, handle);
        double r = HandleRadius / 2;
        context.DrawEllipse(Brushes.White, AccentPen, handle, r, r);
    }

    static void DrawSquare(DrawingContext context, Point at, double size, bool picked) =>
        context.DrawRectangle(picked ? Accent : Brushes.White, AccentPen, new Rect(at.X - size / 2, at.Y - size / 2, size, size));

    // Vertex Select -----------------------------------------------------------------------------------------

    readonly HashSet<(int Stroke, int Index)> _anchors = [];
    PageObject? _pointsFrom;
    (int Index, bool Out)? _heldHandle;
    bool _pullingHandles, _handleSmooth;

    /// <summary>The one object whose points Vertex Select shows, if it has any.</summary>
    PageObject? PointTarget =>
        _selection is [{ Locked: false } item] && _selectionPage >= 0 && _selectionPage < _pages.Count && EditorGeometry.HasPoints(item) ? item : null;

    /// <summary>
    /// A press with Vertex Select, as a vector app's direct selection takes it: on a handle it drags the handle; on a
    /// point it picks it (Shift adds or takes it out) and drags the points picked; Alt, or a double press, on a point
    /// pulls new handles out (a press without a drag turns a corner smooth or a smooth point into a corner); on the
    /// outline between two points it drags that piece (a double press puts a point there); on an object it chooses
    /// it and moves it whole; elsewhere it draws a box that picks the points inside.
    /// </summary>
    void VertexPress(int page, Gdi.PointF at, Point screen, int clicks, bool adding, bool alt)
    {
        _heldHandle = null;
        _pullingHandles = false;
        _changeStarted = false;
        _pressScreen = screen;
        _tapAddsCurvePoint = false;
        if (PointTarget is { } target)
        {
            _pressAt = ToPagePoint(_selectionPage, screen);
            if (HandleAt(target, screen) is { } handle)
            {
                _heldHandle = handle;
                _gesture = Gesture.PointHandle;
                return;
            }
            if (PointAt(target, screen) is { } point)
            {
                if (alt || clicks >= 2)
                {
                    _anchors.Clear();
                    _anchors.Add(point);
                    _heldHandle = (point.Index, true);
                    _pullingHandles = true;
                    _gesture = Gesture.PointHandle;
                    InvalidateVisual();
                    return;
                }
                if (adding && !_anchors.Remove(point)) _anchors.Add(point);
                else if (!adding && !_anchors.Contains(point))
                {
                    _anchors.Clear();
                    _anchors.Add(point);
                }
                _gesture = Gesture.Points;
                InvalidateVisual();
                return;
            }
            if (page == _selectionPage && PointEditing.PieceAt(target, at, (float)(6 / _zoom)) is { } piece)
            {
                if (clicks >= 2)
                {
                    (int Stroke, int Index)? added = null;
                    ChangeChosen(() => added = PointEditing.AddPoint(target, piece));
                    _anchors.Clear();
                    if (added is { } made) _anchors.Add(made);
                    return;
                }
                if (!adding) _anchors.Clear();
                _anchors.Add(piece.From);
                _anchors.Add(piece.To);
                _gesture = Gesture.Points;
                InvalidateVisual();
                return;
            }
        }
        if (TopObjectAt(page, at) is { } hit)
        {
            if (!(_selection.Count == 1 && _selection[0] == hit)) Choose(page, hit);
            _anchors.Clear();
            InvalidateVisual();
            if (clicks >= 2 && hit.Kind == MarkKind.Text)
            {
                EditText(page, hit);
                return;
            }
            _gesture = Gesture.Moving;
            _moveFrom = at;
            return;
        }
        if (!adding) ClearSelection();
        _chooseFrom = at;
        _loop.Clear();
        _loop.Add(at);
        _livePage = page;
        _gesture = Gesture.PickingPoints;
    }

    PageObject? TopObjectAt(int page, Gdi.PointF at)
    {
        if (_document is null) return null;
        List<PageObject> objects = _document.Pages[page].Objects;
        float tolerance = (float)(6 / _zoom);
        for (int i = objects.Count - 1; i >= 0; i--)
            if (objects[i] is { Hidden: false, Locked: false } item && EditorGeometry.Hits(item, at, tolerance)) return item;
        return null;
    }

    (int Stroke, int Index)? PointAt(PageObject item, Point at)
    {
        (int, int)? best = null;
        double nearest = double.MaxValue;
        foreach (var (stroke, index, point) in EditorGeometry.PointsOf(item))
        {
            Point shown = ToCanvas(_selectionPage, point);
            double gap = Math.Max(Math.Abs(shown.X - at.X), Math.Abs(shown.Y - at.Y));
            if (gap <= Reach && gap < nearest) (nearest, best) = (gap, (stroke, index));
        }
        return best;
    }

    (int Index, bool Out)? HandleAt(PageObject item, Point at)
    {
        PageObject view = EditorGeometry.Editable(item);
        foreach (var (i, isOut) in PointEditing.HandlesShown(view, _anchors))
        {
            Point shown = ToCanvas(_selectionPage, PointEditing.Handle(view, i, isOut));
            if (Math.Abs(shown.X - at.X) <= Reach && Math.Abs(shown.Y - at.Y) <= Reach) return (i, isOut);
        }
        return null;
    }

    /// <summary>The first move of a point drag: one undo step, the shape made a path if it has to be, and drawn live.</summary>
    bool StartPointChange(PageObject item, bool asPath)
    {
        BeforeChange?.Invoke(this, _selectionPage);
        _changeStarted = true;
        if (asPath) PathEditing.MakePath(item);
        else EditorGeometry.MakeEditable(item);
        _pointsFrom = item.Clone();
        _moving.Add(item);
        PageChanged(_selectionPage);
        return true;
    }

    /// <summary>Dragging the points picked, with their handles; Shift keeps the move to steps of 45 degrees.</summary>
    void DragPoints(Point at, bool shift)
    {
        if (PointTarget is not { } item) return;
        if (!_changeStarted)
        {
            if (!PastThreshold(at)) return;
            StartPointChange(item, asPath: false);
        }
        if (_pointsFrom is not { } from) return;
        Gdi.PointF now = ToPagePoint(_selectionPage, at);
        var move = new Gdi.PointF(now.X - _pressAt.X, now.Y - _pressAt.Y);
        if (shift) move = EditorGeometry.Snap45(Gdi.PointF.Empty, move);
        item.Strokes = [.. from.Strokes.Select(stroke => stroke.ToList())];
        PointEditing.MovePoints(item, _anchors, move.X, move.Y);
        InvalidateVisual();
    }

    /// <summary>
    /// Dragging a handle: the path bends after it. A smooth point's other handle turns to stay in line unless Alt
    /// is held; handles pulled out of a point go either way at the same length.
    /// </summary>
    void DragPointHandle(Point at, bool shift, bool alt)
    {
        if (PointTarget is not { } item || _heldHandle is not { } held) return;
        if (!_changeStarted)
        {
            if (!PastThreshold(at) || (item.Kind != MarkKind.Path && !PathEditing.CanBecomePath(item))) return;
            StartPointChange(item, asPath: true);
            if (!PathEditing.IsWellFormed(item) || held.Index >= item.Strokes[0].Count) return;
            _handleSmooth = PathEditing.IsSmooth(item, held.Index);
        }
        if (_pointsFrom is not { } from || !PathEditing.IsWellFormed(from)) return;
        Gdi.PointF pull = ToPagePoint(_selectionPage, at);
        if (shift) pull = EditorGeometry.Snap45(PathEditing.Anchors(from)[held.Index], pull);
        PointEditing.DragHandle(item, from, held.Index, held.Out, pull, _handleSmooth, breakSmooth: alt, mirror: _pullingHandles);
        InvalidateVisual();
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
            _changeStarted = false;
            _moving.Clear();
            Done(_selectionPage);
            InvalidateVisual();
            return;
        }
        // Alt or a double press on a point without a drag: a corner becomes smooth, a smooth point a corner.
        if (pulled && held is { } point && PointTarget is { } item && (item.Kind == MarkKind.Path || PathEditing.CanBecomePath(item)))
        {
            bool smooth = PointEditing.IsCorner(item, point.Index);
            ChangeChosen(() => PointEditing.SetSmooth(item, [point.Index], smooth));
        }
        InvalidateVisual();
    }

    /// <summary>The box drawn with Vertex Select picks the points inside it: of the object chosen, or else of the top one with any there.</summary>
    void FinishPickingPoints()
    {
        _gesture = Gesture.None;
        if (_document is null || _loop.Count < 4 || _livePage < 0 || _livePage >= _document.Pages.Count)
        {
            _loop.Clear();
            InvalidateVisual();
            return;
        }
        Gdi.RectangleF area = Gdi.RectangleF.FromLTRB(_loop.Min(p => p.X), _loop.Min(p => p.Y), _loop.Max(p => p.X), _loop.Max(p => p.Y));
        _loop.Clear();
        PageObject? current = _selection.Count == 1 && _selectionPage == _livePage ? _selection[0] : null;
        IEnumerable<PageObject> candidates = Enumerable.Reverse(_document.Pages[_livePage].Objects);
        if (current is not null) candidates = candidates.Prepend(current);
        foreach (PageObject item in candidates)
        {
            if (item.Hidden || item.Locked || !EditorGeometry.HasPoints(item)) continue;
            List<(int Stroke, int Index)> inside = PointEditing.PointsIn(item, area);
            if (inside.Count == 0) continue;
            if (item != current) Choose(_livePage, item);
            foreach (var point in inside) _anchors.Add(point);
            break;
        }
        InvalidateVisual();
    }

    /// <summary>Takes the points picked out; an object left with too few to show goes too.</summary>
    void DeletePoints()
    {
        if (PointTarget is not { } item || _anchors.Count == 0 || _document is null) return;
        var picked = _anchors.ToList();
        int page = _selectionPage;
        bool gone = false;
        ChangeChosen(() =>
        {
            gone = PointEditing.DeletePoints(item, picked);
            if (gone) _document.Pages[page].Objects.Remove(item);
        });
        _anchors.Clear();
        if (gone) ClearSelection();
        InvalidateVisual();
    }

    /// <summary>What Vertex Select shows: the outline of what is chosen, its points (filled when picked) and the handles of the points picked.</summary>
    void DrawPoints(DrawingContext context)
    {
        if (_selection.Count == 0 || _selectionPage < 0 || _selectionPage >= _pages.Count) return;
        foreach (PageObject item in _selection)
        {
            var outline = new StreamGeometry();
            using (StreamGeometryContext g = outline.Open())
                foreach (List<Gdi.PointF> contour in PointEditing.Outline(item).Where(contour => contour.Count >= 2))
                {
                    g.BeginFigure(ToCanvas(_selectionPage, contour[0]), isFilled: false);
                    foreach (Gdi.PointF p in contour.Skip(1)) g.LineTo(ToCanvas(_selectionPage, p));
                    g.EndFigure(isClosed: false);
                }
            context.DrawGeometry(null, AccentPen, outline);
        }
        if (PointTarget is not { } target) return;
        PageObject view = EditorGeometry.Editable(target);
        if (view.Kind == MarkKind.Path)
            foreach (var (i, isOut) in PointEditing.HandlesShown(view, _anchors))
                DrawHandleLine(context, ToCanvas(_selectionPage, view.Strokes[0][i]), ToCanvas(_selectionPage, PointEditing.Handle(view, i, isOut)));
        double size = target.Kind == MarkKind.Ink ? HandleRadius : HandleRadius + 2;
        foreach (var (stroke, index, point) in EditorGeometry.PointsOf(target))
            DrawSquare(context, ToCanvas(_selectionPage, point), size, _anchors.Contains((stroke, index)));
    }

    // The points of a chosen line or curve -------------------------------------------------------------------

    int _lineHandle = -1;
    bool _tapAddsCurvePoint;

    /// <summary>
    /// The handles of the one line or curve chosen, in page points; null when that isn't what is chosen. The line
    /// tools show them too, so a curve just drawn can be bent straight away without changing tools.
    /// </summary>
    List<Gdi.PointF>? LineHandles() =>
        Tool is EditTool.Select or EditTool.Lasso or EditTool.Line or EditTool.Arrow or EditTool.Curve
        && _selection is [{ Locked: false } item] && CurveEditing.Handles(item) is { Count: >= 2 } handles ? handles : null;

    void DrawLineHandles(DrawingContext context, List<Gdi.PointF> handles)
    {
        foreach (Gdi.PointF handle in handles) DrawSquare(context, ToCanvas(_selectionPage, handle), HandleRadius * 2, picked: false);
    }

    /// <summary>A press on a chosen line's or curve's point: drags it; a double press on a curve's point takes it out.</summary>
    bool StartLineHandle(Point at, int clicks)
    {
        if (LineHandles() is not { } handles || _selection is not [var item]) return false;
        int index = handles.FindIndex(handle =>
        {
            Point shown = ToCanvas(_selectionPage, handle);
            return Math.Abs(shown.X - at.X) <= Reach && Math.Abs(shown.Y - at.Y) <= Reach;
        });
        if (index < 0) return false;
        if (clicks >= 2 && item.Kind == MarkKind.Spline && item.Strokes[0].Count > 2)
        {
            ChangeChosen(() => CurveEditing.RemovePoint(item, index));
            return true;
        }
        _lineHandle = index;
        _pressScreen = at;
        _changeStarted = false;
        _gesture = Gesture.LineHandle;
        return true;
    }

    void DragLineHandle(Point at, bool shift)
    {
        if (_selection is not [var item] || _lineHandle < 0) return;
        if (!_changeStarted)
        {
            if (!PastThreshold(at)) return;
            BeforeChange?.Invoke(this, _selectionPage);
            _changeStarted = true;
            _moving.Add(item);
            PageChanged(_selectionPage);
        }
        Gdi.PointF to = ToPagePoint(_selectionPage, at);
        if (shift) to = EditorGeometry.Snap45(CurveEditing.Neighbour(item, _lineHandle), to);
        CurveEditing.MoveHandle(item, _lineHandle, to);
        InvalidateVisual();
    }

    void FinishLineHandle()
    {
        _lineHandle = -1;
        if (!_changeStarted) return;
        _changeStarted = false;
        _moving.Clear();
        Done(_selectionPage);
        InvalidateVisual();
    }

    /// <summary>Puts a point on a chosen curve where it was tapped, as one undo step.</summary>
    void AddCurvePoint(PageObject curve, Gdi.PointF at) => ChangeChosen(() => CurveEditing.AddPoint(curve, at));
}
