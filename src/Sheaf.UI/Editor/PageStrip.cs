using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Sheaf.Core.Editing;
using Sheaf.Shared.Drawing;
using Sheaf.Shared.Design;
using Sheaf.Shared.Editing;
using Sheaf.UI.Theme;
using SkiaSharp;

namespace Sheaf.UI.Editor;

/// <summary>
/// Every page small, one under another, for wide screens: the page in view is marked, and a tap goes to a page.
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
        ClipToBounds = true;
        Width = 140;
    }

    public void Follow(PageCanvas canvas)
    {
        _canvas = canvas;
        canvas.Scrolled += (_, _) => InvalidateVisual();
        canvas.Changed += (_, _) => InvalidateVisual();
        canvas.PicturesMade += (_, _) => InvalidateVisual();
        canvas.Laid += (_, _) =>
        {
            Lay();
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
    }

    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        Lay();
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        if (_canvas?.Document is not { } document) return;
        var placed = new List<PlacedPicture>();
        int current = _canvas.CurrentPage;
        TopLevel? window = TopLevel.GetTopLevel(this);
        Point origin = window is null ? default : this.TranslatePoint(default, window) ?? default;
        for (int i = 0; i < _tiles.Count && i < document.Pages.Count; i++)
        {
            Rect tile = _tiles[i].Translate(new Vector(0, -_offset));
            if (tile.Bottom < -Gap || tile.Top > Bounds.Height + Gap) continue;
            if (_canvas.PictureOf(i) is not { } picture) continue;
            var target = new SKRect((float)tile.Left, (float)tile.Top, (float)tile.Right, (float)tile.Bottom);
            placed.Add(new PlacedPicture(picture, PageRaster.OnPixels(PageDrawing.Transform(document.Pages[i], target), origin.X, origin.Y, window?.RenderScaling ?? 1), target));
        }
        var background = Application.Current?.Resources.TryGetResource("PanelColor", null, out object? value) == true && value is Color c
            ? new SKColor(c.R, c.G, c.B, c.A) : new SKColor(23, 23, 26);
        context.Custom(new PagesDrawing(new Rect(Bounds.Size), background, placed, null, raster: _raster));
        IBrush text = Resource("Text2") ?? Brushes.Gray;
        var chosen = new Pen(Resource("Accent") ?? Brushes.Gray, 2);
        for (int i = 0; i < _tiles.Count; i++)
        {
            Rect tile = _tiles[i].Translate(new Vector(0, -_offset));
            if (tile.Bottom < -Gap || tile.Top > Bounds.Height + Gap) continue;
            if (i == current) context.DrawRectangle(null, chosen, tile.Inflate(3), 4, 4);
            var number = new FormattedText((i + 1).ToString(System.Globalization.CultureInfo.CurrentCulture), System.Globalization.CultureInfo.CurrentCulture,
                FlowDirection.LeftToRight, new Typeface("avares://Sheaf.UI/Assets/Fonts#Sheaf Geist"), 11, text);
            context.DrawText(number, new Point(tile.Center.X - number.Width / 2, tile.Bottom + 3));
        }
        // Where the view is among the pages, as a slim bar at the edge, when they don't all fit.
        double total = Content, view = Bounds.Height;
        if (total > view + 0.5 && Resource("Line2") is { } bar)
        {
            double height = Math.Max(24, view * view / total), top = _offset / (total - view) * (view - height);
            context.DrawRectangle(bar, null, new RoundedRect(new Rect(Bounds.Width - 6, top + 2, 4, height - 4), 2));
        }
    }

    double Content => _tiles.Count == 0 ? 0 : _tiles[^1].Bottom + Label + Gap;

    static IBrush? Resource(string name) => Application.Current?.Resources.TryGetResource(name, null, out object? found) == true ? found as IBrush : null;

    double End => Math.Max(0, Content - Bounds.Height);

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        StopMotion();
        _offset = Math.Clamp(_offset - e.Delta.Y * 60, 0, End);
        InvalidateVisual();
        e.Handled = true;
    }

    // Dragging and flinging: the strip follows the finger, gives a little past either end and springs back, and a
    // throw carries on and slows down by itself, stopping at an end. A press while it moves catches it.

    Point _pressAt;
    double _pressOffset;
    bool _dragging, _caught;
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
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        // A strip still moving is caught where it is; that press doesn't also go to a page.
        _caught = _glide is { IsRunning: true };
        StopMotion();
        _offset = Math.Clamp(_offset, 0, End);
        _pressAt = e.GetPosition(this);
        _pressOffset = _offset;
        _dragging = false;
        _speed.Clear();
        _speed.Add(e.Timestamp / 1000.0, _offset);
        e.Pointer.Capture(this);
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (!Equals(e.Pointer.Captured, this)) return;
        double dy = e.GetPosition(this).Y - _pressAt.Y;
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
        // Decided before the capture goes: releasing it raises capture lost, which would end the drag a second time.
        bool dragged = _dragging;
        if (dragged) Fling(_speed.Speed(e.Timestamp / 1000.0));
        e.Pointer.Capture(null);
        if (dragged || _caught || _canvas is null) return;
        Point at = e.GetPosition(this) + new Vector(0, _offset);
        int page = _tiles.FindIndex(tile => tile.Inflate(new Thickness(4, 4, 4, Label)).Contains(at));
        if (page >= 0) _canvas.TurnToPage(page);
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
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
}
