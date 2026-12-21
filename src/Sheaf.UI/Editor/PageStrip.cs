using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using Sheaf.Core.Editing;
using Sheaf.Shared.Drawing;
using Sheaf.Shared.Design;
using Sheaf.Shared.Editing;
using Sheaf.UI.Theme;
using SkiaSharp;

namespace Sheaf.UI.Editor;

/// <summary>
/// Every page small, one under another, for wide screens: the page in view is marked, a section's name is tagged on
/// the page it starts at, and a tap goes to a page. A page can be picked up and moved (dragged with the mouse, or held
/// a moment with a finger or pen first); a right-click, or a hold let go without moving, asks for its menu.
/// The pictures are the canvas's own (<see cref="PageCanvas.PictureOf"/>), drawn small.
/// </summary>
public sealed class PageStrip : Control
{
    const double Pad = 12, Gap = 18, Label = 16;
    PageCanvas? _canvas;
    double _offset;
    readonly PageRaster _raster;
    readonly List<Rect> _tiles = [];

    public PageStrip()
    {
        _raster = new PageRaster(InvalidateVisual);
        _hold.Tick += (_, _) => HeldLongEnough();
        ClipToBounds = true;
        Width = 140;
    }

    /// <summary>A page was dragged to another place: from its index to the index it should have once moved.</summary>
    public event EventHandler<(int From, int To)>? MoveAsked;

    /// <summary>A page's menu was asked for (right-click, or a hold let go without moving), at a point in this control.</summary>
    public event EventHandler<(int Page, Point At)>? MenuAsked;

    public void Follow(PageCanvas canvas)
    {
        _canvas = canvas;
        canvas.Scrolled += (_, _) =>
        {
            FollowPage();
            InvalidateVisual();
        };
        canvas.Changed += (_, _) => InvalidateVisual();
        canvas.PicturesMade += (_, _) => InvalidateVisual();
        canvas.Laid += (_, _) =>
        {
            Lay();
            FollowPage();
            InvalidateVisual();
        };
        Lay();
    }

    void Lay()
    {
        _tiles.Clear();
        if (_canvas?.Document is not { } document) return;
        double width = Bounds.Width - 2 * Pad, y = Pad;
        if (width <= 0) return;
        foreach (PageEntry entry in document.Pages)
        {
            Gdi.SizeF size = PageOperations.DisplaySize(entry);
            double height = width * size.Height / Math.Max(1, size.Width);
            _tiles.Add(new Rect(Pad, y, width, height));
            y += height + Label + Gap;
        }
        _offset = Math.Clamp(_offset, 0, Math.Max(0, y - Bounds.Height));
        // Pages of earlier versions (undo makes copies) have no tile any more.
        if (_shifts.Count > document.Pages.Count)
            foreach (PageEntry gone in _shifts.Keys.Where(entry => !document.Pages.Contains(entry)).ToList()) _shifts.Remove(gone);
    }

    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        Lay();
    }

    // Drawing --------------------------------------------------------------------------------------------------

    static readonly Typeface Face = new("avares://Sheaf.UI/Assets/Fonts#Sheaf Geist");
    static readonly Typeface Mono = new("avares://Sheaf.UI/Assets/Fonts#Sheaf Geist Mono", FontStyle.Normal, FontWeight.Medium);
    // Page numbers and section tags as laid-out text, kept: making them afresh for every tile in every frame of a drag
    // was most of the strip's work.
    readonly Dictionary<int, FormattedText> _numbers = [];
    readonly Dictionary<(string Name, int Width), FormattedText> _tags = [];
    IBrush? _numbersFor;

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        if (_canvas?.Document is not { } document) return;
        var placed = new List<PlacedPicture>();
        int current = _canvas.CurrentPage;
        TopLevel? window = TopLevel.GetTopLevel(this);
        Point origin = window is null ? default : this.TranslatePoint(default, window) ?? default;
        double scaling = window?.RenderScaling ?? 1;
        PlacedPicture? lifted = null;
        for (int i = 0; i < _tiles.Count && i < document.Pages.Count; i++)
        {
            bool held = _lift is { } lift && lift.Page == i;
            Rect tile = held ? LiftedTile() : TileShown(i, document.Pages[i]);
            if (tile.Bottom < -Gap || tile.Top > Bounds.Height + Gap) continue;
            if (_canvas.PictureOf(i) is not { } picture) continue;
            var target = new SKRect((float)tile.Left, (float)tile.Top, (float)tile.Right, (float)tile.Bottom);
            var place = new PlacedPicture(picture, PageRaster.OnPixels(PageDrawing.Transform(document.Pages[i], target), origin.X, origin.Y, scaling), target,
                Slot: document.Pages[i], Heavy: _canvas.IsHeavy(i));
            if (held) lifted = place with { Shadow = SKRect.Inflate(target, 2, 2) };
            else placed.Add(place);
        }
        var background = Application.Current?.Resources.TryGetResource("PanelColor", null, out object? value) == true && value is Color c
            ? new SKColor(c.R, c.G, c.B, c.A) : new SKColor(23, 23, 26);
        context.Custom(new PagesDrawing(new Rect(Bounds.Size), background, placed, lifted, raster: _raster, liveAsPixels: true));
        IBrush text = Resource("Text2") ?? Brushes.Gray;
        if (!ReferenceEquals(text, _numbersFor))
        {
            _numbers.Clear();
            _numbersFor = text;
        }
        var chosen = new Pen(Resource("Accent") ?? Brushes.Gray, 2);
        for (int i = 0; i < _tiles.Count && i < document.Pages.Count; i++)
        {
            bool held = _lift is { } lift && lift.Page == i;
            Rect tile = held ? LiftedTile() : TileShown(i, document.Pages[i]);
            if (tile.Bottom < -Gap || tile.Top > Bounds.Height + Gap) continue;
            if (i == current && _lift is null) context.DrawRectangle(null, chosen, tile.Inflate(3), 4, 4);
            if (!_numbers.TryGetValue(i, out FormattedText? number))
                _numbers[i] = number = new FormattedText((i + 1).ToString(System.Globalization.CultureInfo.CurrentCulture), System.Globalization.CultureInfo.CurrentCulture,
                    FlowDirection.LeftToRight, Face, 11, text);
            if (!held) context.DrawText(number, new Point(tile.Center.X - number.Width / 2, tile.Bottom + 3));
            if (NotebookSections.StartingAt(document, i) is { } section) DrawTag(context, section, tile);
        }
        // Where the view is among the pages, as a slim bar at the edge, when they don't all fit.
        double total = Content, view = Bounds.Height;
        if (total > view + 0.5 && Resource("Line2") is { } bar)
        {
            double height = Math.Max(24, view * view / total), top = Math.Clamp(_offset, 0, End) / (total - view) * (view - height);
            context.DrawRectangle(bar, null, new RoundedRect(new Rect(Bounds.Width - 6, top + 2, 4, height - 4), 2));
        }
    }

    /// <summary>A section's name as a small brass tab on the top left of the page it starts at, like a bookmark.</summary>
    void DrawTag(DrawingContext context, string name, Rect tile)
    {
        int width = (int)Math.Max(24, tile.Width - 10);
        if (!_tags.TryGetValue((name, width), out FormattedText? label))
        {
            label = new FormattedText(name.ToUpper(System.Globalization.CultureInfo.CurrentCulture), System.Globalization.CultureInfo.CurrentCulture,
                FlowDirection.LeftToRight, Mono, 9, Brushes.White) { MaxTextWidth = width - 12, MaxLineCount = 1, Trimming = TextTrimming.CharacterEllipsis };
            if (_tags.Count > 200) _tags.Clear();
            _tags[(name, width)] = label;
        }
        var tab = new Rect(tile.Left + 4, tile.Top + 4, Math.Min(width, label.Width + 12), 17);
        context.DrawRectangle(Resource("Accent") ?? Brushes.Peru, null, new RoundedRect(tab, 8.5), TagShadow);
        context.DrawText(label, new Point(tab.Left + 6, tab.Top + (tab.Height - label.Height) / 2));
    }

    static readonly BoxShadows TagShadow = new(new BoxShadow { OffsetY = 1, Blur = 3, Color = Color.FromArgb(60, 0, 0, 0) });

    double Content => _tiles.Count == 0 ? 0 : _tiles[^1].Bottom + Label + Gap;

    static IBrush? Resource(string name) => Application.Current?.Resources.TryGetResource(name, null, out object? found) == true ? found as IBrush : null;

    double End => Math.Max(0, Content - Bounds.Height);

    /// <summary>Where a page's tile shows now: in its place, moved by however far it is stepping aside for a page being moved.</summary>
    Rect TileShown(int index, PageEntry entry) =>
        _tiles[index].Translate(new Vector(0, -_offset + (_shifts.TryGetValue(entry, out Spring? shift) ? shift.Value : 0)));

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        StopMotion();
        _offset = Math.Clamp(_offset - e.Delta.Y * 60, 0, End);
        if (_lift is not null) FollowLift();
        InvalidateVisual();
        e.Handled = true;
    }

    // Dragging and flinging: the strip follows the finger, gives a little past either end and springs back, and a
    // throw carries on and slows down by itself, stopping at an end. A press while it moves catches it.

    Point _pressAt;
    double _pressOffset;
    bool _dragging, _caught, _pressMouse, _rightPress, _pressed;
    int _pressPage = -1;
    double _lastMove;
    readonly VelocityTracker _speed = new();
    FrameLoop? _glide;
    SpringMotion? _settle;

    void StopMotion()
    {
        _glide?.Stop();
        _glide = null;
        _settle?.Catch();
        _settle = null;
        _follow?.Catch();
        _follow = null;
    }

    // Following the page in view: when the page shown changes to one whose tile is out of sight, the strip glides to
    // it (to the middle when it was nowhere in sight, else just far enough), unless it is in someone's hands or moving
    // by itself. A document just opened jumps there.
    int _followed = -1;
    EditDocument? _followedIn;
    SpringMotion? _follow;

    void FollowPage()
    {
        if (_canvas?.Document is not { } document || _tiles.Count != document.Pages.Count || Bounds.Height <= 0) return;
        int current = _canvas.CurrentPage;
        bool opened = !ReferenceEquals(document, _followedIn) && _followedIn?.Pages.FirstOrDefault()?.Id != document.Pages.FirstOrDefault()?.Id;
        if (current == _followed && !opened) return;
        _followed = current;
        _followedIn = document;
        if (current < 0 || current >= _tiles.Count) return;
        if (!opened && (_lift is not null || _dragging || _pressed || _glide is { IsRunning: true } || _settle is not null)) return;
        Rect tile = _tiles[current];
        double top = tile.Top - Pad, bottom = tile.Bottom + Label + Pad, view = Bounds.Height, target = _offset;
        if (bottom < _offset || top > _offset + view) target = (top + bottom - view) / 2;
        else if (top < _offset) target = top;
        else if (bottom > _offset + view) target = bottom - view;
        target = Math.Clamp(target, 0, End);
        if (Math.Abs(target - _offset) < 0.5) return;
        _follow?.Catch();
        if (opened || Motion.Reduced)
        {
            _follow = null;
            _offset = target;
            return;
        }
        _follow = new SpringMotion(this, MotionTokens.Settle, value =>
        {
            _offset = value;
            InvalidateVisual();
        }, _offset);
        _follow.Target = target;
    }

    int TileAt(Point at)
    {
        Point inContent = at + new Vector(0, _offset);
        return _tiles.FindIndex(tile => tile.Inflate(new Thickness(4, 4, 4, Label)).Contains(inContent));
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        PointerPoint point = e.GetCurrentPoint(this);
        _rightPress = point.Properties.IsRightButtonPressed;
        // A strip still moving is caught where it is; that press doesn't also go to a page.
        _caught = _glide is { IsRunning: true };
        StopMotion();
        _offset = Math.Clamp(_offset, 0, End);
        _pressAt = point.Position;
        _pressOffset = _offset;
        _pressMouse = e.Pointer.Type == PointerType.Mouse;
        _pressPage = TileAt(_pressAt);
        _pressed = true;
        _dragging = false;
        _speed.Clear();
        _speed.Add(e.Timestamp / 1000.0, _offset);
        e.Pointer.Capture(this);
        // A finger or pen held still on a page picks it up; the mouse picks one up by dragging it.
        if (!_pressMouse && !_caught && _pressPage >= 0) _hold.Start();
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (!Equals(e.Pointer.Captured, this) || _rightPress) return;
        Point at = e.GetPosition(this);
        _pointer = at;
        double dy = at.Y - _pressAt.Y;
        if (_lift is { } lift)
        {
            if (!lift.Moved && Math.Abs(dy) + Math.Abs(at.X - _pressAt.X) > 8) _lift = lift with { Moved = true };
            FollowLift();
            return;
        }
        if (Math.Abs(dy) > 6 || Math.Abs(at.X - _pressAt.X) > 6) _hold.Stop();
        if (_pressMouse && _pressPage >= 0 && !_caught && (Math.Abs(dy) > 6 || Math.Abs(at.X - _pressAt.X) > 6))
        {
            Lift(_pressPage, moved: true);
            FollowLift();
            return;
        }
        if (Math.Abs(dy) > 6) _dragging = true;
        if (!_dragging) return;
        double raw = _pressOffset - dy, end = End;
        // Past an end the strip follows less and less, as a list does at its end.
        _offset = raw < 0 ? -Rubber.Band(-raw, Bounds.Height) : raw > end ? end + Rubber.Band(raw - end, Bounds.Height) : raw;
        _speed.Add(_lastMove = e.Timestamp / 1000.0, _offset);
        InvalidateVisual();
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        _hold.Stop();
        _pressed = false;
        // Decided before the capture goes: releasing it raises capture lost, which would end the drag a second time.
        bool dragged = _dragging;
        if (_lift is { } lift)
        {
            _lift = null;
            if (lift.Moved) Drop(lift);
            else
            {
                SettleLift(lift);
                MenuAsked?.Invoke(this, (lift.Page, e.GetPosition(this)));
            }
            e.Pointer.Capture(null);
            return;
        }
        if (dragged) Fling(_speed.Speed(e.Timestamp / 1000.0));
        e.Pointer.Capture(null);
        if (_rightPress)
        {
            _rightPress = false;
            if (TileAt(e.GetPosition(this)) is int page and >= 0) MenuAsked?.Invoke(this, (page, e.GetPosition(this)));
            return;
        }
        if (dragged || _caught || _canvas is null) return;
        int tapped = TileAt(e.GetPosition(this));
        if (tapped >= 0) _canvas.TurnToPage(tapped);
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        _hold.Stop();
        _pressed = false;
        // A page held when the pointer is taken away lands where it is.
        if (_lift is { } lift)
        {
            _lift = null;
            if (lift.Moved) Drop(lift);
            else SettleLift(lift);
        }
        // A touch's capture can be taken before it lifts: the throw is judged from the last move.
        if (_dragging) Fling(_speed.Speed(_lastMove));
        _dragging = false;
    }

    void Fling(double speed)
    {
        _dragging = false;
        double end = End;
        if (_offset < 0 || _offset > end || Motion.Reduced || Math.Abs(speed) < 30)
        {
            SettleInside(speed);
            return;
        }
        var glide = new Glide(_offset, speed);
        _glide = Motion.Run(this, seconds =>
        {
            glide.Step(seconds);
            _offset = glide.Position;
            InvalidateVisual();
            if (_offset < 0 || _offset > End)
            {
                // Reaching an end with speed left: it settles there, carrying the speed into the spring.
                SettleInside(glide.Velocity);
                return false;
            }
            return !glide.Stopped;
        });
    }

    /// <summary>Back inside the ends, on a spring, from wherever the strip is (past an end after a drag or a throw).</summary>
    void SettleInside(double speed)
    {
        double target = Math.Clamp(_offset, 0, End);
        if (Math.Abs(target - _offset) < 0.5)
        {
            _offset = target;
            InvalidateVisual();
            return;
        }
        _settle = new SpringMotion(this, MotionTokens.Edge, value =>
        {
            _offset = value;
            InvalidateVisual();
        }, _offset);
        _settle.Throw(target, speed);
    }

    // Moving a page ----------------------------------------------------------------------------------------------
    // The page picked up grows a little and casts a shadow, and follows the pointer; the others step aside on a quick
    // spring to show where it would land; near an end the strip scrolls by itself. Let go, the pages are moved and
    // each tile glides from where it showed to its new place (the held one settling into its gap).

    const int HoldMs = 350;
    readonly DispatcherTimer _hold = new() { Interval = TimeSpan.FromMilliseconds(HoldMs) };

    /// <summary>The page held: which, where the pointer holds it (from the tile's top), where its top is in the strip's content, whether it has moved.</summary>
    record struct Lifted(int Page, PageEntry Entry, double Grab, double Top, bool Moved);

    Lifted? _lift;
    Point _pointer;
    // How far each page is from its place while pages step aside or glide to new places, on springs.
    readonly Dictionary<PageEntry, Spring> _shifts = new(ReferenceEqualityComparer.Instance);
    // How big the held page is drawn: 1 in place, a little more while held.
    readonly Spring _grow = MotionTokens.Snappy.Make(1);
    FrameLoop? _moving;

    void HeldLongEnough()
    {
        _hold.Stop();
        if (_lift is not null || _dragging || _pressPage < 0) return;
        Haptics.Tick();
        Lift(_pressPage, moved: false);
    }

    void Lift(int page, bool moved)
    {
        if (_canvas?.Document is not { } document || page < 0 || page >= _tiles.Count || page >= document.Pages.Count) return;
        PageEntry entry = document.Pages[page];
        Rect tile = TileShown(page, entry);
        _lift = new Lifted(page, entry, _pressAt.Y - tile.Top, tile.Top + _offset, moved);
        _pointer = _pressAt;
        _grow.Target = Motion.Reduced ? 1 : 1.06;
        if (Motion.Reduced) _grow.Snap();
        RunMotion();
        InvalidateVisual();
    }

    /// <summary>The held page under the pointer, the others aside for where it would land, and the strip scrolling near its ends.</summary>
    void FollowLift()
    {
        if (_lift is not { } lift || _canvas?.Document is not { } document) return;
        lift = lift with { Top = _pointer.Y + _offset - lift.Grab };
        _lift = lift;
        int target = Target(lift);
        double room = _tiles[lift.Page].Height + Label + Gap;
        for (int i = 0; i < _tiles.Count && i < document.Pages.Count; i++)
        {
            if (i == lift.Page) continue;
            Spring shift = ShiftOf(document.Pages[i]);
            shift.Target = Reordering.Shift(i, lift.Page, target, room);
            if (Motion.Reduced) shift.Snap();
        }
        RunMotion();
        InvalidateVisual();
    }

    int Target(Lifted lift)
    {
        double[] starts = [.. _tiles.Select(tile => tile.Top)], sizes = [.. _tiles.Select(tile => tile.Height + Label)];
        return Reordering.Target(starts, sizes, lift.Page, lift.Top + _tiles[lift.Page].Height / 2);
    }

    Spring ShiftOf(PageEntry entry)
    {
        if (!_shifts.TryGetValue(entry, out Spring? shift)) _shifts[entry] = shift = MotionTokens.Snappy.Make(0);
        return shift;
    }

    /// <summary>Where the held page shows: under the pointer, grown about its middle.</summary>
    Rect LiftedTile()
    {
        if (_lift is not { } lift) return default;
        Rect place = _tiles[lift.Page];
        var tile = new Rect(place.X, lift.Top - _offset, place.Width, place.Height);
        double grow = _grow.Value;
        return new Rect(tile.Center.X - tile.Width * grow / 2, tile.Center.Y - tile.Height * grow / 2, tile.Width * grow, tile.Height * grow);
    }

    /// <summary>
    /// Let go of a page that moved: the pages move (one undo step, by the owner), and every tile glides from where it
    /// showed to its new place, the held one settling into its gap.
    /// </summary>
    void Drop(Lifted lift)
    {
        if (_canvas?.Document is not { } document) return;
        int target = Target(lift);
        // Where each page shows now, in the strip's content, to glide from once they are laid out in their new order.
        var shown = new Dictionary<PageEntry, double>(ReferenceEqualityComparer.Instance);
        for (int i = 0; i < _tiles.Count && i < document.Pages.Count; i++)
            shown[document.Pages[i]] = i == lift.Page ? lift.Top : _tiles[i].Top + (_shifts.TryGetValue(document.Pages[i], out Spring? s) ? s.Value : 0);
        if (target != lift.Page) MoveAsked?.Invoke(this, (lift.Page, target));
        if (_canvas.Document is not { } now) return;
        for (int i = 0; i < _tiles.Count && i < now.Pages.Count; i++)
        {
            PageEntry entry = now.Pages[i];
            Spring shift = ShiftOf(entry);
            if (shown.TryGetValue(entry, out double was)) shift.Value = was - _tiles[i].Top;
            shift.Target = 0;
            if (ReferenceEquals(entry, lift.Entry))
            {
                shift.Velocity = 0;
                shift.Response = MotionTokens.Settle.Response;
                shift.Damping = MotionTokens.Settle.Damping;
            }
            if (Motion.Reduced) shift.Snap();
        }
        _grow.Target = 1;
        if (Motion.Reduced) _grow.Snap();
        RunMotion();
        InvalidateVisual();
    }

    /// <summary>A page held and let go where it was (its menu opens): it shrinks back into place.</summary>
    void SettleLift(Lifted lift)
    {
        Spring shift = ShiftOf(lift.Entry);
        shift.Value = lift.Top - _tiles[Math.Min(lift.Page, _tiles.Count - 1)].Top;
        shift.Target = 0;
        _grow.Target = 1;
        if (Motion.Reduced)
        {
            shift.Snap();
            _grow.Snap();
        }
        RunMotion();
        InvalidateVisual();
    }

    /// <summary>Steps the springs once a frame while anything moves, and scrolls the strip while a held page is near an end.</summary>
    void RunMotion()
    {
        if (_moving is { IsRunning: true }) return;
        _moving = Motion.Run(this, seconds =>
        {
            bool more = false;
            foreach (Spring shift in _shifts.Values)
            {
                if (shift.IsSettled(0.05))
                {
                    shift.Snap();
                    continue;
                }
                shift.Step(seconds);
                more = true;
            }
            if (!_grow.IsSettled(0.0005))
            {
                _grow.Step(seconds);
                more = true;
            }
            else _grow.Snap();
            if (_lift is not null)
            {
                // Near an end, the strip scrolls towards it, faster the closer the pointer is.
                const double edge = 44;
                double speed = _pointer.Y < edge ? -(edge - _pointer.Y) / edge : _pointer.Y > Bounds.Height - edge ? (_pointer.Y - (Bounds.Height - edge)) / edge : 0;
                if (speed != 0)
                {
                    double before = _offset;
                    _offset = Math.Clamp(_offset + Math.Clamp(speed, -1, 1) * 900 * seconds, 0, End);
                    if (_offset != before) FollowLift();
                }
                more = true;
            }
            // Springs at rest go back to the quick one pages step aside on.
            if (!more)
                foreach (Spring shift in _shifts.Values)
                {
                    shift.Response = MotionTokens.Snappy.Response;
                    shift.Damping = MotionTokens.Snappy.Damping;
                }
            InvalidateVisual();
            return more;
        });
    }
}
