using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace Sheaf.UI.Controls;

/// <summary>
/// One of Sheaf's stroke icons (<see cref="IconShapes"/>), drawn on its 24-unit grid with a round-capped line that
/// stays about 1.75 units wide at any size. Takes its colour from <see cref="Foreground"/>.
/// </summary>
public sealed class Icon : Control
{
    static readonly Dictionary<string, Geometry> Parsed = [];

    public static readonly StyledProperty<string?> ShapeProperty =
        AvaloniaProperty.Register<Icon, string?>(nameof(Shape));

    public static readonly StyledProperty<IBrush?> ForegroundProperty =
        TextBlock.ForegroundProperty.AddOwner<Icon>();

    public static readonly StyledProperty<double> StrokeUnitsProperty =
        AvaloniaProperty.Register<Icon, double>(nameof(StrokeUnits), 1.75);

    static Icon()
    {
        AffectsRender<Icon>(ShapeProperty, ForegroundProperty, StrokeUnitsProperty);
    }

    public Icon()
    {
        Width = Height = 20;
    }

    /// <summary>The icon's name in <see cref="IconShapes.Paths"/>, such as "plus".</summary>
    public string? Shape
    {
        get => GetValue(ShapeProperty);
        set => SetValue(ShapeProperty, value);
    }

    public IBrush? Foreground
    {
        get => GetValue(ForegroundProperty);
        set => SetValue(ForegroundProperty, value);
    }

    public double StrokeUnits
    {
        get => GetValue(StrokeUnitsProperty);
        set => SetValue(StrokeUnitsProperty, value);
    }

    public override void Render(DrawingContext context)
    {
        if (Shape is not { } name || !IconShapes.Paths.TryGetValue(name, out string? data)) return;
        if (!Parsed.TryGetValue(name, out Geometry? geometry)) Parsed[name] = geometry = Geometry.Parse(data);
        double scale = Math.Min(Bounds.Width, Bounds.Height) / 24;
        if (scale <= 0) return;
        var pen = new Pen(Foreground ?? Brushes.Gray, Math.Max(1 / scale, StrokeUnits), lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
        using (context.PushTransform(Matrix.CreateScale(scale, scale) * Matrix.CreateTranslation((Bounds.Width - 24 * scale) / 2, (Bounds.Height - 24 * scale) / 2)))
            context.DrawGeometry(null, pen, geometry);
    }
}
