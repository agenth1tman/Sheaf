using Avalonia;
using Avalonia.Input;
using Avalonia.Threading;
using Sheaf.Shared.Editing;
using Sheaf.Shared.Ink;
using Sheaf.UI.Theme;

namespace Sheaf.UI.Editor;

/// <summary>
/// The page's context menu is asked for the way each platform asks: a right-click with the mouse (Windows), or a
/// finger held still on the page (Android, and touch screens on Windows) where a finger wouldn't be writing: once a pen
/// has been used, or with Select, Lasso or Hand. A pen held still is hold to snap, never a menu. Whatever is under the
/// pointer is chosen first, as in other apps, so the menu acts on it.
/// </summary>
public partial class PageCanvas
{
    /// <summary>How long a finger stays still, and within how far, before it asks for the menu.</summary>
    const int LongPressMs = 500;
    const double LongPressReach = 10;

    readonly DispatcherTimer _longPress = new() { Interval = TimeSpan.FromMilliseconds(LongPressMs) };
    (long Pointer, Point At)? _held;

    /// <summary>The context menu was asked for at a point in this control.</summary>
    public event EventHandler<Point>? ContextAsked;

    void InitContextMenu()
    {
        _longPress.Tick += (_, _) => LongPressed();
    }

    /// <summary>A press that might become a long press: a finger, where fingers don't write.</summary>
    void WatchLongPress(PointerPressedEventArgs e, Point at)
    {
        StopLongPress();
        bool fingersWrite = !(PenOnly && PenSeen) && Tool is not (EditTool.Select or EditTool.Lasso or EditTool.Hand or EditTool.Zoom or EditTool.VertexSelect);
        if (e.Pointer.Type != PointerType.Touch || fingersWrite || _router.ActiveCount > 1) return;
        _held = (e.Pointer.Id, at);
        _longPress.Start();
    }

    /// <summary>The held finger moved: past a little, it is a drag after all.</summary>
    void FollowLongPress(PointerEventArgs e, Point at)
    {
        if (_held is not { } held) return;
        if (e.Pointer.Id != held.Pointer || Math.Abs(at.X - held.At.X) > LongPressReach || Math.Abs(at.Y - held.At.Y) > LongPressReach)
            StopLongPress();
    }

    void StopLongPress()
    {
        _longPress.Stop();
        _held = null;
    }

    // The finger whose long press opened the menu, until it lifts.
    long? _menuFinger;

    /// <summary>
    /// The finger that held the menu open lifted. Touch gives focus where it lifts, which took it from the menu (opened
    /// while the finger was down) back to the page, so Android's Back reached the page and not the menu: it stayed open
    /// and the next tap only closed it. The owner gives the menu its focus back.
    /// </summary>
    public event EventHandler? ContextFingerLifted;

    /// <summary>Whether a lift is of the finger that opened the menu (it does nothing more on the page).</summary>
    bool MenuFingerLifted(PointerReleasedEventArgs e)
    {
        if (_menuFinger != e.Pointer.Id) return false;
        _menuFinger = null;
        e.Handled = true;
        ContextFingerLifted?.Invoke(this, EventArgs.Empty);
        return true;
    }

    void LongPressed()
    {
        if (_held is not { } held) return;
        _menuFinger = held.Pointer;
        StopLongPress();
        // Whatever the finger started (a pan, a box) is let go of; the lift that follows does nothing more.
        Route(_router.Cancel(new PointerSample(held.Pointer, PointerKind.Touch, held.At.X, held.At.Y, 0, InputTime)));
        _gesture = Gesture.None;
        Haptics.Tick();
        AskContext(held.At);
    }

    /// <summary>A right-click: the menu opens where it was.</summary>
    bool RightClicked(PointerReleasedEventArgs e)
    {
        if (e.Pointer.Type != PointerType.Mouse || e.InitialPressMouseButton != MouseButton.Right) return false;
        // With the Zoom tool the right button zooms out, as in drawing apps; on the ruler and its kin, their own menu.
        if (Tool == EditTool.Zoom) ZoomStep(e.GetPosition(this), closer: false);
        else if (DeskRightClicked(e.GetPosition(this))) { }
        else AskContext(e.GetPosition(this));
        return true;
    }

    void AskContext(Point at)
    {
        _menuPiece = null;
        if (Tool == EditTool.VertexSelect && PointTarget is { } target && ToPage(at, out int page, out Gdi.PointF onPage) && page == _selectionPage)
        {
            // With Vertex Select, the menu is for the path's points: one under the pointer is picked; on the outline
            // between two, a point can be added there.
            if (PointAt(target, at) is { } point)
            {
                if (!_anchors.Contains(point))
                {
                    _anchors.Clear();
                    _anchors.Add(point);
                    InvalidateVisual();
                }
            }
            else if (PointEditing.PieceAt(target, onPage, (float)(6 / _zoom)) is { } piece) _menuPiece = piece;
            else ChooseAt(at);
        }
        else ChooseAt(at);
        ContextAsked?.Invoke(this, at);
    }

    // Vertex Select's own menu items -------------------------------------------------------------------------------

    // The piece of outline the menu was asked for on, where Add Point Here puts a point.
    OutlinePiece? _menuPiece;

    /// <summary>What Vertex Select's part of the menu offers, or null when it has nothing to offer here.</summary>
    public sealed record PointChoices(int Picked, bool CanAddHere, bool HasHandles, bool Closed);

    public PointChoices? PointMenu()
    {
        if (Tool != EditTool.VertexSelect || PointTarget is not { } target) return null;
        bool handles = target.Kind == Core.Editing.MarkKind.Path || Core.Editing.PathEditing.CanBecomePath(target);
        bool closed = target.Kind == Core.Editing.MarkKind.Path ? target.Closed : Core.Editing.ShapeGeometry.IsClosedShape(target.Kind);
        return new PointChoices(_anchors.Select(anchor => anchor.Index).Distinct().Count(), _menuPiece is not null, handles, closed);
    }

    /// <summary>Puts a point where the menu was asked for on the outline, and picks it.</summary>
    public void AddPointHere()
    {
        if (PointTarget is not { } target || _menuPiece is not { } piece) return;
        (int Stroke, int Index)? added = null;
        ChangeChosen(() => added = PointEditing.AddPoint(target, piece));
        _menuPiece = null;
        _anchors.Clear();
        if (added is { } made) _anchors.Add(made);
        InvalidateVisual();
    }

    /// <summary>Makes the points picked smooth (handles along the way the path runs) or corners.</summary>
    public void SetPickedSmooth(bool smooth)
    {
        if (PointTarget is not { } target || _anchors.Count == 0) return;
        List<int> picked = [.. _anchors.Select(anchor => anchor.Index).Distinct()];
        ChangeChosen(() => PointEditing.SetSmooth(target, picked, smooth));
    }

    /// <summary>Closes the path, or opens it at the one point picked (or between its last point and its first).</summary>
    public void SetPathClosed(bool closed)
    {
        if (PointTarget is not { } target) return;
        int? cut = _anchors.Select(anchor => anchor.Index).Distinct().ToList() is [int only] ? only : null;
        ChangeChosen(() => PointEditing.SetClosed(target, closed, cut));
        _anchors.Clear();
        InvalidateVisual();
    }

    /// <summary>Takes the points picked out of the path.</summary>
    public void DeletePickedPoints() => DeletePoints();

    /// <summary>
    /// Chooses what is under a point, as a right-click does in other apps: the object there (with its group), unless
    /// the point is on what is chosen already; on empty paper the choice is let go.
    /// </summary>
    void ChooseAt(Point position)
    {
        if (_document is null || !ToPage(position, out int page, out Gdi.PointF at)) return;
        float tolerance = (float)(6 / _zoom);
        bool onSelection = page == _selectionPage && _selection.Count > 0 && Gdi.RectangleF.Inflate(
            _selection.Select(Core.Editing.ShapeGeometry.VisibleBounds).Aggregate(Gdi.RectangleF.Union), tolerance, tolerance).Contains(at);
        if (onSelection) return;
        List<Core.Editing.PageObject> objects = _document.Pages[page].Objects;
        Core.Editing.PageObject? hit = null;
        for (int i = objects.Count - 1; i >= 0; i--)
        {
            if (objects[i].Hidden || objects[i].Locked) continue;
            if (EditorGeometry.Hits(objects[i], at, tolerance)) { hit = objects[i]; break; }
        }
        _selection.Clear();
        _selectionPage = -1;
        if (hit is not null)
        {
            _selection.AddRange(hit.Group is { } group ? objects.Where(item => item.Group == group) : [hit]);
            _selectionPage = page;
        }
        SelectionChanged?.Invoke(this, EventArgs.Empty);
        InvalidateVisual();
    }
}
