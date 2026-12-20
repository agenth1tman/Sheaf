using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Sheaf.UI.Theme;

namespace Sheaf.UI.Controls;

/// <summary>
/// A surface with continuous corners (<see cref="ContinuousCorners"/>), as Apple draws them: Sheaf's cards, panels,
/// bars, sheets and buttons. A radius of half the height or more makes a true capsule. It can cast an Atelier
/// shadow (<see cref="Elevation"/>), clip what's inside to its shape, and draw a focus ring just outside its edge.
/// </summary>
public class SmoothBorder : Decorator
{
    public static readonly StyledProperty<IBrush?> BackgroundProperty = Border.BackgroundProperty.AddOwner<SmoothBorder>();
    public static readonly StyledProperty<IBrush?> BorderBrushProperty = Border.BorderBrushProperty.AddOwner<SmoothBorder>();
    public static readonly StyledProperty<Thickness> BorderThicknessProperty = Border.BorderThicknessProperty.AddOwner<SmoothBorder>();
    public static readonly StyledProperty<CornerRadius> CornerRadiusProperty = Border.CornerRadiusProperty.AddOwner<SmoothBorder>();
    public static readonly StyledProperty<int> ElevationProperty = AvaloniaProperty.Register<SmoothBorder, int>(nameof(Elevation));
    public static readonly StyledProperty<bool> ClipContentProperty = AvaloniaProperty.Register<SmoothBorder, bool>(nameof(ClipContent));
    public static readonly StyledProperty<IBrush?> RingProperty = AvaloniaProperty.Register<SmoothBorder, IBrush?>(nameof(Ring));
    public static readonly StyledProperty<bool> FadeBackgroundProperty = AvaloniaProperty.Register<SmoothBorder, bool>(nameof(FadeBackground));

    /// <summary>
    /// A change of background fades over <see cref="FadeSeconds"/> (a button's hover and press) instead of switching.
    /// The fade mixes with transparency taken into account (<see cref="ColourMix"/>), so fading in from clear never
    /// flashes lighter or darker than where it ends.
    /// </summary>
    public bool FadeBackground { get => GetValue(FadeBackgroundProperty); set => SetValue(FadeBackgroundProperty, value); }

    const double FadeSeconds = 0.12;
    Gdi.Color _fadeFrom;
    double _fade = 1;
    FrameLoop? _fadeLoop;

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property != BackgroundProperty || !FadeBackground) return;
        // From what shows now: partway through a fade, the fade carries on from there.
        Gdi.Color from = _fade < 1 ? Shown() : ColourOf(change.OldValue as IBrush);
        _fadeLoop?.Stop();
        _fade = 1;
        if (Motion.Reduced || TopLevel.GetTopLevel(this) is null || change.OldValue is not (null or ISolidColorBrush) || change.NewValue is not (null or ISolidColorBrush)) return;
        _fadeFrom = from;
        _fade = 0;
        _fadeLoop = Motion.Run(this, seconds =>
        {
            _fade = Math.Min(1, _fade + seconds / FadeSeconds);
            InvalidateVisual();
            return _fade < 1;
        });
    }

    static Gdi.Color ColourOf(IBrush? brush) => brush is ISolidColorBrush solid
        ? Gdi.Color.FromArgb((int)Math.Round(solid.Color.A * solid.Opacity), solid.Color.R, solid.Color.G, solid.Color.B)
        : Gdi.Color.Transparent;

    /// <summary>The background as it shows now, partway through a fade or not.</summary>
    Gdi.Color Shown()
    {
        double eased = 1 - Math.Pow(1 - _fade, 3);
        return ColourMix.Between(_fadeFrom, ColourOf(Background), eased);
    }

    static SmoothBorder()
    {
        AffectsRender<SmoothBorder>(BackgroundProperty, BorderBrushProperty, BorderThicknessProperty, CornerRadiusProperty, ElevationProperty, RingProperty);
        ClipContentProperty.Changed.AddClassHandler<SmoothBorder>((border, _) => border.UpdateClip());
        CornerRadiusProperty.Changed.AddClassHandler<SmoothBorder>((border, _) => border.UpdateClip());
        // The shadows' colours depend on the theme.
        Palettes.Changed += (_, _) => _shadows.Clear();
    }

    public IBrush? Background { get => GetValue(BackgroundProperty); set => SetValue(BackgroundProperty, value); }

    public IBrush? BorderBrush { get => GetValue(BorderBrushProperty); set => SetValue(BorderBrushProperty, value); }

    /// <summary>The edge's width (its left value: the same all round), drawn just inside the outline.</summary>
    public Thickness BorderThickness { get => GetValue(BorderThicknessProperty); set => SetValue(BorderThicknessProperty, value); }

    /// <summary>Only the top-left value is used: continuous corners are the same all round.</summary>
    public CornerRadius CornerRadius { get => GetValue(CornerRadiusProperty); set => SetValue(CornerRadiusProperty, value); }

    /// <summary>0 for none; 1 on the surface, 2 for cards and covers, 3 for floating bars and sheets.</summary>
    public int Elevation { get => GetValue(ElevationProperty); set => SetValue(ElevationProperty, value); }

    public bool ClipContent { get => GetValue(ClipContentProperty); set => SetValue(ClipContentProperty, value); }

    /// <summary>A focus ring drawn 3 pixels outside the edge, or none.</summary>
    public IBrush? Ring { get => GetValue(RingProperty); set => SetValue(RingProperty, value); }

    Geometry? _shape, _edge;
    Rect _shapeFor, _edgeFor;
    double _radiusFor, _edgeRadiusFor;

    /// <summary>The outline for a rectangle, worked out again only when its size or radius changes.</summary>
    Geometry Shape(Rect rect, double radius)
    {
        if (_shape is not null && rect == _shapeFor && radius == _radiusFor) return _shape;
        _shape = Outline(rect, radius);
        (_shapeFor, _radiusFor) = (rect, radius);
        return _shape;
    }

    /// <summary>A continuous-cornered outline; a capsule's ends are true half circles, as Apple's are.</summary>
    public static Geometry Outline(Rect rect, double radius)
    {
        bool capsule = radius >= Math.Min(rect.Width, rect.Height) / 2 - 0.5;
        var points = ContinuousCorners.Outline(rect.X, rect.Y, rect.Width, rect.Height, radius, capsule ? 2 : null);
        return new PolylineGeometry(points.Select(point => new Point(point.X, point.Y)), true);
    }

    static readonly Dictionary<(int, ThemeMode), BoxShadows> _shadows = [];

    static BoxShadows ShadowsFor(int level)
    {
        ThemeMode mode = App.Settings.Theme;
        if (_shadows.TryGetValue((level, mode), out BoxShadows shadows)) return shadows;
        Gdi.Color tint = Atelier.ExtrasFor(mode).Shadow;
        BoxShadow[] each = [.. Atelier.Elevation(level, mode).Select(shadow => new BoxShadow
        {
            OffsetY = shadow.OffsetY,
            Blur = shadow.Blur,
            Spread = shadow.Spread,
            Color = Color.FromArgb((byte)Math.Round(shadow.Opacity * 255), tint.R, tint.G, tint.B),
        })];
        shadows = each.Length == 1 ? new BoxShadows(each[0]) : new BoxShadows(each[0], each[1..]);
        _shadows[(level, mode)] = shadows;
        return shadows;
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        Size arranged = base.ArrangeOverride(finalSize);
        UpdateClip();
        return arranged;
    }

    /// <summary>What's inside is clipped, not the surface itself, so the surface keeps its shadow.</summary>
    void UpdateClip()
    {
        if (Child is not { } child) return;
        child.Clip = ClipContent && Bounds.Width > 0
            ? Outline(new Rect(-child.Bounds.X, -child.Bounds.Y, Bounds.Width, Bounds.Height), CornerRadius.TopLeft)
            : null;
    }

    public override void Render(DrawingContext context)
    {
        var rect = new Rect(Bounds.Size);
        if (rect.Width <= 0 || rect.Height <= 0) return;
        double radius = CornerRadius.TopLeft;
        // Shadows are blurred, so a circular corner underneath can't be told from a continuous one.
        if (Elevation > 0)
            ShadowCache.Draw(context, this, new RoundedRect(rect, Math.Min(radius, Math.Min(rect.Width, rect.Height) / 2)), ShadowsFor(Elevation));
        Geometry shape = Shape(rect, radius);
        IBrush? fill = _fade < 1 ? new Avalonia.Media.Immutable.ImmutableSolidColorBrush(Palettes.ToColor(Shown())) : Background;
        if (fill is not null) context.DrawGeometry(fill, null, shape);
        double edge = BorderThickness.Left;
        if (BorderBrush is not null && edge > 0)
        {
            double half = edge / 2;
            // Kept like the fill's outline: a button's hover fade draws it again every frame.
            Rect inner = rect.Deflate(half);
            double innerRadius = Math.Max(0, radius - half);
            if (_edge is null || inner != _edgeFor || innerRadius != _edgeRadiusFor)
                (_edge, _edgeFor, _edgeRadiusFor) = (Outline(inner, innerRadius), inner, innerRadius);
            context.DrawGeometry(null, new Pen(BorderBrush, edge), _edge);
        }
        if (Ring is not null) context.DrawGeometry(null, new Pen(Ring, 2), Outline(rect.Inflate(3), radius + 3));
    }
}
