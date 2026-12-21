using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Media;
using Sheaf.UI.Theme;

namespace Sheaf.UI.Controls;

/// <summary>
/// An on/off switch that looks as the platform's own do, its label on the left and the track at the right end.
/// On Windows it is Windows 11's toggle: a slim outlined track with a small dot when off, filled with the accent when
/// on, the dot growing under the pointer and stretching while pressed. On Android it is Material's switch: a taller
/// track whose thumb is small when off and grows when on, and grows again while pressed. The thumb slides on a spring,
/// so a quick second tap turns it round mid-way. The thumb can also be dragged, deliberately: past a tap's wobble it
/// follows the finger both ways and, let go most of the way across (or flicked), goes over; less than that it settles
/// back. A press that barely moves is a tap; one that moves up or down is the page being scrolled. Keyboard Space
/// toggles it; screen readers see a toggle.
/// </summary>
public sealed class Switch : ToggleButton
{
    // Windows 11: 40 × 20, a 12 dot (14 under the pointer, 17 wide while pressed). Android: 52 × 32, a 16 thumb off
    // and 24 on (28 pressed).
    static readonly bool Material = OperatingSystem.IsAndroid();
    static double TrackWidth => Material ? 52 : 40;
    static double TrackHeight => Material ? 32 : 20;

    readonly SpringMotion _on, _hover, _press;
    double _onShown, _hoverShown, _pressShown;
    bool _keyboardFocus;
    // A drag of the thumb: where the press began, the thumb's place then, whether it has become a drag, which way it
    // last went, how fast, and a click to swallow (the drag has set the switch itself, or the press was a scroll).
    Point _pressAt;
    double _pressOn, _lastX, _dragFrom;
    bool _pressing, _dragging, _swallowClick, _notATap;
    int _heading;
    readonly VelocityTracker _speed = new();

    /// <summary>
    /// How far sideways the pointer moves before a press becomes a drag (DIPs): well past a tap's wobble, more for a
    /// finger than a mouse. At 4 a tap that slid a little became a drag and the switch stayed as it was.
    /// </summary>
    static double SlopFor(PointerType device) => device == PointerType.Mouse ? 6 : 12;

    /// <summary>A drag sets the switch only when the thumb was taken this much of the way across, or flicked that way.</summary>
    const double Deliberate = 0.6, FlickSpeed = 300;

    static Switch()
    {
        AffectsRender<Switch>(IsEnabledProperty);
    }

    public Switch()
    {
        // The label keeps clear of the track.
        Padding = new Thickness(0, 0, TrackWidth + 14, 0);
        MinHeight = Material ? 48 : 36;
        _on = new SpringMotion(this, MotionTokens.Snappy, v => { _onShown = v; InvalidateVisual(); });
        _hover = new SpringMotion(this, MotionTokens.Snappy, v => { _hoverShown = v; InvalidateVisual(); });
        _press = new SpringMotion(this, MotionTokens.Press, v => { _pressShown = v; InvalidateVisual(); });
    }

    protected override Type StyleKeyOverride => typeof(Switch);

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _on.Jump(IsChecked == true ? 1 : 0);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == IsCheckedProperty) _on.Target = IsChecked == true ? 1 : 0;
        else if (change.Property == IsPointerOverProperty) _hover.Target = IsPointerOver ? 1 : 0;
        else if (change.Property == IsPressedProperty) _press.Target = IsPressed ? 1 : 0;
    }

    /// <summary>How far the thumb's centre travels from off to on (DIPs).</summary>
    static double Travel => TrackWidth - 2 * ((TrackHeight - (Material ? 24 : 12)) / 2 + (Material ? 12 : 6));

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!IsEnabled || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        (_pressing, _dragging, _notATap, _heading) = (true, false, false, 0);
        _pressAt = e.GetPosition(this);
        _lastX = _pressAt.X;
        _pressOn = Math.Clamp(_onShown, 0, 1);
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (!_pressing || _notATap) return;
        Point at = e.GetPosition(this);
        double dx = at.X - _pressAt.X, dy = at.Y - _pressAt.Y;
        if (!_dragging)
        {
            double slop = SlopFor(e.Pointer.Type);
            // Up or down first: the page under the switch is being scrolled, and the switch stays out of it.
            if (Math.Abs(dy) > slop && Math.Abs(dy) > Math.Abs(dx))
            {
                _notATap = true;
                return;
            }
            if (Math.Abs(dx) < slop || Math.Abs(dx) < Math.Abs(dy) * 1.5) return;
            _dragging = true;
            // The thumb starts from where the drag was recognised, so it doesn't jump the slop.
            _dragFrom = at.X;
            _speed.Clear();
        }
        _speed.Add(e.Timestamp / 1000.0, at.X);
        // The thumb stays under the finger, held at the track's ends.
        _on.Jump(Math.Clamp(_pressOn + (at.X - _dragFrom) / Travel, 0, 1));
        if (Math.Abs(at.X - _lastX) > 0.5) (_heading, _lastX) = (Math.Sign(at.X - _lastX), at.X);
        InvalidateVisual();
        e.Handled = true;
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        bool dragged = _dragging;
        double place = _onShown, speed = dragged ? _speed.Speed(e.Timestamp / 1000.0) : 0;
        // A drag sets the switch itself; a press that turned into a scroll sets nothing. Either way the click a button
        // makes on release is swallowed.
        _swallowClick = dragged || _notATap;
        _pressing = _dragging = _notATap = false;
        base.OnPointerReleased(e);
        _swallowClick = false;
        if (!dragged) return;
        // Taken most of the way across, or flicked across: it goes over. Anything less settles back where it was.
        bool was = _pressOn >= 0.5;
        bool crossed = was ? place <= 1 - Deliberate || speed < -FlickSpeed && place < 0.9 : place >= Deliberate || speed > FlickSpeed && place > 0.1;
        bool on = crossed ? !was : was;
        if ((IsChecked == true) != on) IsChecked = on;
        // From where the finger left it, with the speed it had.
        _on.Throw(on ? 1 : 0, Math.Clamp(speed / Travel, -12, 12));
        e.Handled = true;
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        if (!_pressing) return;
        // Taken away mid-drag (a sheet closing, the page starting to scroll): back to the side it is set to.
        _pressing = _dragging = _notATap = false;
        _on.Target = IsChecked == true ? 1 : 0;
    }

    protected override void OnClick()
    {
        if (_swallowClick) return;
        base.OnClick();
    }

    protected override void OnGotFocus(FocusChangedEventArgs e)
    {
        base.OnGotFocus(e);
        _keyboardFocus = e.NavigationMethod is NavigationMethod.Tab or NavigationMethod.Directional;
        InvalidateVisual();
    }

    protected override void OnLostFocus(FocusChangedEventArgs e)
    {
        base.OnLostFocus(e);
        _keyboardFocus = false;
        InvalidateVisual();
    }

    IBrush? Brush(string name) => this.TryFindResource(name, ActualThemeVariant, out object? found) ? found as IBrush : null;

    static Color Mix(Color a, Color b, double t) => Color.FromArgb(
        (byte)Math.Round(a.A + (b.A - a.A) * t), (byte)Math.Round(a.R + (b.R - a.R) * t),
        (byte)Math.Round(a.G + (b.G - a.G) * t), (byte)Math.Round(a.B + (b.B - a.B) * t));

    Color ColourOf(string name) => (Brush(name) as ISolidColorBrush)?.Color ?? Colors.Gray;

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        double on = Math.Clamp(_onShown, 0, 1), hover = Math.Clamp(_hoverShown, 0, 1), press = Math.Clamp(_pressShown, 0, 1);
        var track = new Rect(Bounds.Width - TrackWidth, (Bounds.Height - TrackHeight) / 2, TrackWidth, TrackHeight);
        var shape = new RoundedRect(track, TrackHeight / 2);
        bool enabled = IsEnabled;
        Color accent = enabled ? ColourOf("Accent") : ColourOf("Disabled");
        Color off = enabled ? ColourOf(Material ? "Text3" : "Text2") : ColourOf("Disabled");
        Color clear = Color.FromArgb(0, accent.R, accent.G, accent.B);

        // The track: outlined when off, filling with the accent as it turns on (the outline fades with it).
        Color fill = Material ? Mix(ColourOf("Raised"), accent, on) : Mix(clear, accent, on);
        if (!Material && hover > 0 && on < 1) fill = Mix(fill, Mix(ColourOf("Hover"), accent, on), hover * (1 - on));
        context.DrawRectangle(new SolidColorBrush(fill), null, shape);
        if (on < 1)
        {
            Color edge = Color.FromArgb((byte)(off.A * (1 - on)), off.R, off.G, off.B);
            double thickness = Material ? 2 : 1;
            context.DrawRectangle(null, new Pen(new SolidColorBrush(edge), thickness), shape.Deflate(thickness / 2, thickness / 2));
        }

        // The thumb.
        double height, width;
        if (Material)
        {
            height = 16 + 8 * on + (28 - (16 + 8 * on)) * press;
            width = height;
        }
        else
        {
            height = 12 + 2 * hover;
            width = height + 3 * press;
        }
        double inset = (TrackHeight - (Material ? 24 : 12)) / 2;
        double left = track.X + inset + (Material ? 12 : 6), right = track.Right - inset - (Material ? 12 : 6);
        double centre = left + (right - left) * on;
        // While pressed on Windows the dot stretches towards the side it would go to, or the way it is dragged.
        int towards = _dragging && _heading != 0 ? _heading : on < 0.5 ? 1 : -1;
        if (!Material) centre += towards * 1.5 * press;
        var thumb = new Rect(centre - width / 2, track.Center.Y - height / 2, width, height);
        Color thumbColour = Mix(off, enabled ? ColourOf("OnAccent") : ColourOf("Chrome"), on);
        context.DrawRectangle(new SolidColorBrush(thumbColour), null, new RoundedRect(thumb, height / 2));

        if (_keyboardFocus && Brush("Focus") is { } ring)
            context.DrawRectangle(null, new Pen(ring, 2), shape.Inflate(3, 3));
    }
}
