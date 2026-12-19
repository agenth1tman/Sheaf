using Avalonia;
using Avalonia.Animation;
using Avalonia.Controls;
using Avalonia.Media;
using Sheaf.Shared.Design;
using Sheaf.UI.Theme;

namespace Sheaf.UI.Controls;

/// <summary>
/// The chosen one of a row of buttons, shown as a soft pill behind it that moves the way Apple's segmented controls do
/// (iOS 26), rather than one button's background going off and another's on. It lies behind the row across the same
/// panel and only draws: each frame redraws it, nothing is laid out.
/// <list type="bullet">
/// <item>Its two ends move on springs of their own: going to another choice, the leading end goes first and the
/// trailing end follows a little behind, so the pill stretches like a drop and gathers again as it lands, with a little
/// give (<see cref="MotionTokens.Release"/>). A choice taken mid-way turns both ends from where they are.</item>
/// <item>Taken hold of (<see cref="Hold"/>) it swells, popping up a little larger; dragged (<see cref="DragTo"/>) it
/// sits under the finger, stretching with its speed; let go (<see cref="Let"/>) it is thrown on to its choice with the
/// finger's speed and shrinks back as it lands.</item>
/// </list>
/// With reduced motion it moves at once.
/// </summary>
public sealed class ChoicePill : Control
{
    public static readonly StyledProperty<IBrush?> FillProperty = AvaloniaProperty.Register<ChoicePill, IBrush?>(nameof(Fill));

    public static readonly StyledProperty<double> RadiusProperty = AvaloniaProperty.Register<ChoicePill, double>(nameof(Radius), 12);

    static ChoicePill() => AffectsRender<ChoicePill>(FillProperty, RadiusProperty);

    /// <summary>The end going ahead, quick, and the end following, a little slower: together they stretch the pill on its way.</summary>
    static readonly SpringSpec Leading = new(0.24, 0.8), Trailing = new(0.34, 0.82);

    /// <summary>The swell when held: quick, with a little pop past its size and back.</summary>
    static readonly SpringSpec Swell = new(0.32, 0.6);

    /// <summary>How far the pill stretches along its way at speed while dragged: at most this share of its width.</summary>
    const double MostStretch = 0.2;

    SpringMotion _left, _right, _lift;
    readonly SpringMotion _stretch;
    Control? _target;
    double _top, _height;
    bool _shown, _held;

    public ChoicePill()
    {
        IsHitTestVisible = false;
        Opacity = 0;
        Transitions = [new DoubleTransition { Property = OpacityProperty, Duration = MotionTokens.ReducedFade }];
        _left = Edge(MotionTokens.Snappy, 0);
        _right = Edge(MotionTokens.Snappy, 0);
        _lift = new SpringMotion(this, Swell, _ => InvalidateVisual());
        _stretch = new SpringMotion(this, MotionTokens.Follow, _ => InvalidateVisual());
        // The row may move under it (the strip is rebuilt for another tool, the window is resized): it stays on its button.
        LayoutUpdated += (_, _) => Follow();
    }

    SpringMotion Edge(SpringSpec spec, double at) => new(this, spec, _ => InvalidateVisual(), at);

    public IBrush? Fill
    {
        get => GetValue(FillProperty);
        set => SetValue(FillProperty, value);
    }

    /// <summary>The pill's corner radius; a capsule when it is half the height or more.</summary>
    public double Radius
    {
        get => GetValue(RadiusProperty);
        set => SetValue(RadiusProperty, value);
    }

    /// <summary>
    /// Puts the pill behind <paramref name="target"/>, moving there from where it is when <paramref name="slide"/>, or
    /// fades it out when there is no choice to show.
    /// </summary>
    public void MoveTo(Control? target, bool slide = true)
    {
        _target = target;
        if (target is null || RectOf(target) is not { } rect)
        {
            _shown = false;
            Opacity = 0;
            return;
        }
        if (!_shown || !slide || Motion.Reduced) Place(rect);
        else Glide(rect, 0);
    }

    /// <summary>A finger took hold of the pill: it swells, popping up a little larger, until let go.</summary>
    public void Hold()
    {
        _held = true;
        _left.Catch();
        _right.Catch();
        double lift = _lift.Value;
        _lift.Catch();
        _lift = new SpringMotion(this, Swell, _ => InvalidateVisual(), lift);
        _lift.Target = 1;
    }

    /// <summary>
    /// Where a held pill is now, under the finger, and how fast the finger moves along the row (DIPs a second): it
    /// stretches with the speed and draws back in as the finger slows.
    /// </summary>
    public void DragTo(Rect rect, double speed)
    {
        if (!_held || !_shown) return;
        _left.Jump(rect.Left);
        _right.Jump(rect.Right);
        (_top, _height) = (rect.Top, rect.Height);
        _stretch.Target = Math.Min(MostStretch, Math.Abs(speed) / 2500);
        InvalidateVisual();
    }

    /// <summary>The finger has stopped while still holding: the stretch draws back in.</summary>
    public void Rest() => _stretch.Target = 0;

    /// <summary>Let go, still moving at <paramref name="speed"/> (DIPs a second): it is thrown on to its choice and lands.</summary>
    public void Let(Control? target, double speed)
    {
        _held = false;
        // The swell lets go at once, on a quick spring with no swing, so the pill doesn't stay big as it lands.
        double lift = _lift.Value;
        _lift.Catch();
        _lift = new SpringMotion(this, MotionTokens.Snappy, _ => InvalidateVisual(), lift);
        _lift.Target = 0;
        _stretch.Target = 0;
        _target = target;
        if (target is null || RectOf(target) is not { } rect || Motion.Reduced)
        {
            MoveTo(target, slide: false);
            return;
        }
        Glide(rect, speed);
    }

    void Place(Rect rect)
    {
        _left.Jump(rect.Left);
        _right.Jump(rect.Right);
        (_top, _height) = (rect.Top, rect.Height);
        _shown = true;
        Opacity = 1;
        InvalidateVisual();
    }

    /// <summary>Both ends to <paramref name="rect"/>, the leading one quicker, carrying the finger's speed into them.</summary>
    void Glide(Rect rect, double speed)
    {
        double left = _left.Value, right = _right.Value, leftSpeed = _left.Velocity, rightSpeed = _right.Velocity;
        bool rightwards = rect.Center.X >= (left + right) / 2;
        _left.Catch();
        _right.Catch();
        _left = Edge(rightwards ? Trailing : Leading, left);
        _right = Edge(rightwards ? Leading : Trailing, right);
        _left.Throw(rect.Left, leftSpeed + speed);
        _right.Throw(rect.Right, rightSpeed + speed);
        (_top, _height) = (rect.Top, rect.Height);
        _shown = true;
        Opacity = 1;
    }

    /// <summary>Where a control in the row is, in the pill's own space.</summary>
    public Rect? RectOf(Control target) =>
        target.IsEffectivelyVisible && target.TranslatePoint(default, this) is { } at ? new Rect(at, target.Bounds.Size) : null;

    bool Moving => Math.Abs(_left.Velocity) > 1 || Math.Abs(_right.Velocity) > 1 || Math.Abs(_left.Value - _left.Target) > 0.5 || Math.Abs(_right.Value - _right.Target) > 0.5;

    void Follow()
    {
        if (!_shown || _held || _target is null || Moving || RectOf(_target) is not { } rect) return;
        if (Math.Abs(rect.Left - _left.Value) < 0.5 && Math.Abs(rect.Right - _right.Value) < 0.5 && Math.Abs(rect.Top - _top) < 0.5) return;
        Place(rect);
    }

    public override void Render(DrawingContext context)
    {
        if (!_shown || Fill is null) return;
        double left = _left.Value, right = _right.Value;
        if (right - left <= 0) return;
        // Stretched along its way (and a little thinner for it), then swollen while held, as if lifted off the row.
        // Never smaller than its choice: the swell's swing only goes past full size, not under the resting one.
        double stretch = Math.Max(0, _stretch.Value), lift = Math.Max(0, _lift.Value);
        double centre = (left + right) / 2, middle = _top + _height / 2;
        double width = (right - left) * (1 + stretch) * (1 + 0.12 * lift), height = _height * (1 - stretch * 0.3) * (1 + 0.2 * lift);
        Rect shape = new(centre - width / 2, middle - height / 2, Math.Max(1, width), Math.Max(1, height));
        double radius = Math.Min(Radius * (1 + 0.2 * lift), Math.Min(shape.Width, shape.Height) / 2);
        context.DrawRectangle(Fill, null, new RoundedRect(shape, radius));
    }
}
