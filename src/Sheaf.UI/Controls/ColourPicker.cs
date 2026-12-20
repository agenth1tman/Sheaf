using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Sheaf.Shared.Design;
using Sheaf.UI.Theme;

namespace Sheaf.UI.Controls;

/// <summary>
/// Chooses any colour: a square for saturation (left to right) and brightness (bottom to top), a strip of hues, and
/// a hex code. Drag or tap either, or use the arrow keys on them. <see cref="Changed"/> follows every move;
/// <see cref="Finished"/> comes when a drag ends or a code is entered, the moment to remember the colour.
/// </summary>
public sealed class ColourPicker : UserControl
{
    const double Knob = 18;

    readonly Border _square = new() { Height = 132, CornerRadius = new CornerRadius(6), ClipToBounds = true, Focusable = true, Cursor = new Cursor(StandardCursorType.Cross) };
    readonly Ellipse _squareKnob = Ring();
    readonly Border _hues = new() { Height = 24, CornerRadius = new CornerRadius(12), Focusable = true, Cursor = new Cursor(StandardCursorType.Hand) };
    readonly Ellipse _hueKnob = Ring();
    readonly Canvas _squareKnobs = new(), _hueKnobs = new();
    readonly TextBox _hex = new() { MaxLength = 7, Width = 104, FontFamily = new FontFamily("avares://Sheaf.UI/Assets/Fonts#Sheaf Geist Mono") };
    readonly Border _preview = new() { Width = 32, Height = 32, CornerRadius = new CornerRadius(16), BorderThickness = new Thickness(1) };
    Hsv _value = new(0, 1, 1);
    bool _syncing, _dragged, _typed;

    public ColourPicker()
    {
        var whiteToHue = new Border { Background = Gradient(horizontal: true, Colors.White, Color.FromArgb(0, 255, 255, 255)) };
        var clearToBlack = new Border { Background = Gradient(horizontal: false, Color.FromArgb(0, 0, 0, 0), Colors.Black) };
        _squareKnobs.Children.Add(_squareKnob);
        _square.Child = new Panel { Children = { whiteToHue, clearToBlack, _squareKnobs } };
        _hues.Background = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0.5, RelativeUnit.Relative),
            EndPoint = new RelativePoint(1, 0.5, RelativeUnit.Relative),
            GradientStops = [.. Enumerable.Range(0, 7).Select(i => new GradientStop(Palettes.ToColor(new Hsv(i * 60 % 360, 1, 1).ToColor()), i / 6.0))],
        };
        _hueKnobs.Children.Add(_hueKnob);
        _hues.Child = _hueKnobs;
        _preview[!Border.BorderBrushProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("Line2");
        Avalonia.Automation.AutomationProperties.SetName(_square, "Saturation and Brightness");
        Avalonia.Automation.AutomationProperties.SetName(_hues, "Hue");
        Avalonia.Automation.AutomationProperties.SetName(_hex, "Hex Code");
        ToolTip.SetTip(_hex, "A colour as a hex code, like #2563EB");
        var codeRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 10,
            Children = { _preview, new TextBlock { Text = "Hex", VerticalAlignment = VerticalAlignment.Center, Classes = { "secondary" } }, _hex },
        };
        Content = new StackPanel { Spacing = 10, Children = { _square, _hues, codeRow } };

        Track(_square, at => SetValue(_value with { S = at.X, V = 1 - at.Y }));
        Track(_hues, at => SetValue(_value with { H = Math.Min(359.9, at.X * 360) }));
        _square.KeyDown += (_, e) => Nudge(e, (dx, dy) => _value with { S = Math.Clamp(_value.S + dx * 0.02, 0, 1), V = Math.Clamp(_value.V - dy * 0.02, 0, 1) });
        _hues.KeyDown += (_, e) => Nudge(e, (dx, _) => _value with { H = Math.Clamp(_value.H + dx * 2, 0, 359.9) });
        _square.SizeChanged += (_, _) => PlaceKnobs();
        _hues.SizeChanged += (_, _) => PlaceKnobs();
        _hex.TextChanged += (_, _) =>
        {
            if (_syncing || ColourCode.Parse(_hex.Text) is not { } colour) return;
            // The code of the colour already shown is no change. The box reports its text again after it is set (as
            // the pen's settings open, say), which went on as a new colour: the pen was changed, saved and drawn
            // again, about 240 ms each time the settings opened.
            if (colour.ToArgb() == Value.ToArgb()) return;
            _typed = true;
            Show(Hsv.From(colour), updateHex: false);
            Changed?.Invoke(this, colour);
        };
        _hex.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter || ColourCode.Parse(_hex.Text) is not { } colour) return;
            e.Handled = true;
            _typed = false;
            Finished?.Invoke(this, colour);
        };
        // A code typed and left without Enter counts too; just passing through the field doesn't.
        _hex.LostFocus += (_, _) =>
        {
            if (!_typed || ColourCode.Parse(_hex.Text) is not { } colour) return;
            _typed = false;
            Finished?.Invoke(this, colour);
        };
        Show(_value, updateHex: true);
    }

    /// <summary>Every change of colour, as it is dragged or typed.</summary>
    public event EventHandler<Gdi.Color>? Changed;

    /// <summary>A colour settled on: a drag let go, a key let go, or a code entered.</summary>
    public event EventHandler<Gdi.Color>? Finished;

    /// <summary>The colour shown, opaque. Setting it doesn't raise <see cref="Changed"/>.</summary>
    public Gdi.Color Value
    {
        get => _value.ToColor();
        set
        {
            // The same colour keeps the hue it has, so a grey doesn't throw the hue strip back to red.
            if (value.ToArgb() == Value.ToArgb()) return;
            Hsv next = Hsv.From(value);
            Show(next.S == 0 || next.V == 0 ? next with { H = _value.H } : next, updateHex: true);
        }
    }

    void SetValue(Hsv value)
    {
        Show(value, updateHex: true);
        Changed?.Invoke(this, value.ToColor());
    }

    void Show(Hsv value, bool updateHex)
    {
        _value = value;
        _square.Background = new SolidColorBrush(Palettes.ToColor(new Hsv(value.H, 1, 1).ToColor()));
        _preview.Background = new SolidColorBrush(Palettes.ToColor(value.ToColor()));
        if (updateHex)
        {
            _syncing = true;
            _hex.Text = ColourCode.Hex(value.ToColor());
            _syncing = false;
        }
        PlaceKnobs();
    }

    void PlaceKnobs()
    {
        Size square = _square.Bounds.Size, hues = _hues.Bounds.Size;
        Canvas.SetLeft(_squareKnob, _value.S * square.Width - Knob / 2);
        Canvas.SetTop(_squareKnob, (1 - _value.V) * square.Height - Knob / 2);
        // The hue knob's middle runs from end to end inside the strip, so it never hangs off.
        Canvas.SetLeft(_hueKnob, Math.Max(0, hues.Width - Knob) * _value.H / 360);
        Canvas.SetTop(_hueKnob, (hues.Height - Knob) / 2);
        _squareKnob.Fill = new SolidColorBrush(Palettes.ToColor(_value.ToColor()));
        _hueKnob.Fill = new SolidColorBrush(Palettes.ToColor(new Hsv(_value.H, 1, 1).ToColor()));
    }

    /// <summary>Follows a press and drag on <paramref name="area"/>, giving where it is as fractions of its size.</summary>
    void Track(Border area, Action<Point> moved)
    {
        Point Fraction(PointerEventArgs e)
        {
            Point at = e.GetPosition(area);
            return new Point(Math.Clamp(at.X / Math.Max(1, area.Bounds.Width), 0, 1), Math.Clamp(at.Y / Math.Max(1, area.Bounds.Height), 0, 1));
        }
        area.PointerPressed += (_, e) =>
        {
            e.Pointer.Capture(area);
            area.Focus();
            _dragged = true;
            moved(Fraction(e));
            e.Handled = true;
        };
        area.PointerMoved += (_, e) =>
        {
            if (!_dragged || e.Pointer.Captured != area) return;
            moved(Fraction(e));
        };
        area.PointerReleased += (_, e) =>
        {
            if (!_dragged) return;
            _dragged = false;
            e.Pointer.Capture(null);
            Finished?.Invoke(this, Value);
        };
        area.PointerCaptureLost += (_, _) =>
        {
            if (!_dragged) return;
            _dragged = false;
            Finished?.Invoke(this, Value);
        };
        area.KeyUp += (_, e) =>
        {
            if (e.Key is Key.Left or Key.Right or Key.Up or Key.Down) Finished?.Invoke(this, Value);
        };
    }

    void Nudge(KeyEventArgs e, Func<int, int, Hsv> step)
    {
        (int dx, int dy) = e.Key switch { Key.Left => (-1, 0), Key.Right => (1, 0), Key.Up => (0, -1), Key.Down => (0, 1), _ => (0, 0) };
        if (dx == 0 && dy == 0) return;
        e.Handled = true;
        SetValue(step(dx, dy));
    }

    static Ellipse Ring() => new()
    {
        Width = Knob,
        Height = Knob,
        Stroke = Brushes.White,
        StrokeThickness = 2.5,
        IsHitTestVisible = false,
        Effect = new DropShadowEffect { BlurRadius = 3, OffsetX = 0, OffsetY = 0, Opacity = 0.6, Color = Colors.Black },
    };

    static LinearGradientBrush Gradient(bool horizontal, Color from, Color to) => new()
    {
        StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
        EndPoint = horizontal ? new RelativePoint(1, 0, RelativeUnit.Relative) : new RelativePoint(0, 1, RelativeUnit.Relative),
        GradientStops = [new GradientStop(from, 0), new GradientStop(to, 1)],
    };
}
