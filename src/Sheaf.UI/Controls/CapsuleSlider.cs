using Avalonia;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Media;
using Sheaf.UI.Theme;

namespace Sheaf.UI.Controls;

/// <summary>
/// Sheaf's slider: a soft capsule that fills with the accent up to its value, with no knob (the fill's edge is the
/// value). A drag anywhere moves the value by how far the finger goes, not to where it is; the fill's edge stays with
/// the finger, and settles on the nearest step when let go. (It trailed the finger on a stiff spring at first, meant as
/// a little resistance; it read as lag.) Held, it swells; pulled past an end it stretches, and
/// springs back on letting go. A tap without a drag glides the fill to that point. Arrow keys, Page Up and Down, Home
/// and End step it, and screen readers and UI Automation see it as a range they can read and set.
/// </summary>
public sealed class CapsuleSlider : RangeBase
{
    public static readonly StyledProperty<double> TickFrequencyProperty = AvaloniaProperty.Register<CapsuleSlider, double>(nameof(TickFrequency));
    public static readonly StyledProperty<bool> IsSnapToTickEnabledProperty = AvaloniaProperty.Register<CapsuleSlider, bool>(nameof(IsSnapToTickEnabled));

    const double CapsuleHeight = 28;

    readonly SpringMotion _fill, _press, _stretch;
    readonly ScaleTransform _scale = new();
    double _shown, _pressed, _stretched;
    bool _dragging, _moved, _keyboardFocus;
    double _startX, _startFraction;

    static CapsuleSlider()
    {
        FocusableProperty.OverrideDefaultValue<CapsuleSlider>(true);
        AffectsRender<CapsuleSlider>(IsEnabledProperty);
    }

    public CapsuleSlider()
    {
        MinHeight = 36;
        RenderTransform = _scale;
        _fill = new SpringMotion(this, MotionTokens.Follow, shown =>
        {
            _shown = shown;
            InvalidateVisual();
        });
        _press = new SpringMotion(this, MotionTokens.Press, pressed =>
        {
            _pressed = pressed;
            Reshape();
        });
        _stretch = new SpringMotion(this, MotionTokens.Stretch, stretched =>
        {
            _stretched = stretched;
            Reshape();
        });
    }

    /// <summary>The step values snap to when <see cref="IsSnapToTickEnabled"/>.</summary>
    public double TickFrequency { get => GetValue(TickFrequencyProperty); set => SetValue(TickFrequencyProperty, value); }

    public bool IsSnapToTickEnabled { get => GetValue(IsSnapToTickEnabledProperty); set => SetValue(IsSnapToTickEnabledProperty, value); }

    double Range => Math.Max(1e-9, Maximum - Minimum);

    double Fraction => Math.Clamp((Value - Minimum) / Range, 0, 1);

    protected override AutomationPeer OnCreateAutomationPeer() => new Peer(this);

    /// <summary>Seen by screen readers and UI Automation as a slider whose value can be read and set.</summary>
    sealed class Peer(CapsuleSlider owner) : RangeBaseAutomationPeer(owner)
    {
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Slider;
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _fill.Jump(Fraction);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        // While dragged, the fill is where the finger is (see OnPointerMoved), not where the value snapped to.
        if ((change.Property == ValueProperty || change.Property == MinimumProperty || change.Property == MaximumProperty) && !(_dragging && _moved))
            _fill.Target = Fraction;
    }

    double Snapped(double value)
    {
        if (IsSnapToTickEnabled && TickFrequency > 0) value = Minimum + Math.Round((value - Minimum) / TickFrequency) * TickFrequency;
        return Math.Clamp(value, Minimum, Maximum);
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!IsEnabled || Bounds.Width <= 0) return;
        e.Pointer.Capture(this);
        _dragging = true;
        _moved = false;
        _startX = e.GetPosition(this).X;
        _startFraction = Fraction;
        _press.Target = 1;
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (!_dragging) return;
        double dx = e.GetPosition(this).X - _startX;
        if (!_moved && Math.Abs(dx) < 3) return;
        _moved = true;
        double raw = _startFraction + dx / Bounds.Width;
        Value = Snapped(Minimum + Math.Clamp(raw, 0, 1) * Range);
        _fill.Jump(Math.Clamp(raw, 0, 1));
        double over = raw > 1 ? raw - 1 : raw < 0 ? -raw : 0;
        RenderTransformOrigin = new RelativePoint(raw < 0 ? 1 : 0, 0.5, RelativeUnit.Relative);
        _stretch.Target = over > 0 ? Rubber.Band(over * Bounds.Width, Bounds.Width) / Bounds.Width * MotionTokens.MostStretch : 0;
        e.Handled = true;
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (!_dragging) return;
        if (!_moved) Value = Snapped(Minimum + Math.Clamp(e.GetPosition(this).X / Bounds.Width, 0, 1) * Range);
        e.Pointer.Capture(null);
        LetGo();
        e.Handled = true;
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        if (_dragging) LetGo();
    }

    void LetGo()
    {
        bool moved = _dragging && _moved;
        _dragging = false;
        // The fill settles from the finger onto the step the value snapped to.
        if (moved) _fill.Target = Fraction;
        _press.Target = 0;
        _stretch.Target = 0;
    }

    void Reshape()
    {
        _scale.ScaleX = 1 + Math.Max(0, _stretched);
        _scale.ScaleY = 1 + MotionTokens.PressSwell * Math.Max(0, _pressed);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        double? next = e.Key switch
        {
            Key.Left or Key.Down => Value - SmallChange,
            Key.Right or Key.Up => Value + SmallChange,
            Key.PageDown => Value - LargeChange,
            Key.PageUp => Value + LargeChange,
            Key.Home => Minimum,
            Key.End => Maximum,
            _ => null,
        };
        if (next is not { } value) return;
        Value = Snapped(value);
        e.Handled = true;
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

    public override void Render(DrawingContext context)
    {
        double width = Bounds.Width;
        if (width <= 0) return;
        // The whole control takes a press, not only the capsule drawn in its middle (it is taller, for the finger).
        context.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));
        var capsule = new RoundedRect(new Rect(0, (Bounds.Height - CapsuleHeight) / 2, width, CapsuleHeight), CapsuleHeight / 2);
        context.DrawRectangle(Brush("AccentSoft"), new Pen(Brush("Line"), 0.5), capsule);
        double filled = Math.Clamp(_shown, 0, 1) * width;
        if (filled > 0.5)
            using (context.PushClip(capsule))
                context.FillRectangle(Brush(IsEnabled ? "Accent" : "Disabled") ?? Brushes.Gray, new Rect(0, capsule.Rect.Y, filled, CapsuleHeight));
        if (_keyboardFocus && Brush("Focus") is { } ring)
            context.DrawRectangle(null, new Pen(ring, 2), capsule.Inflate(3, 3));
    }
}
