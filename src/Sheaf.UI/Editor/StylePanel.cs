using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Collections;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Sheaf.Core.Editing;
using Sheaf.Shared.Editing;
using Sheaf.UI.Controls;

namespace Sheaf.UI.Editor;

/// <summary>A change the Style panel asks for, and the undo step it belongs to (null for a step of its own).</summary>
public sealed record StyleEdit(Action<PageObject> Change, object? Session);

/// <summary>
/// How the chosen objects look, or how the current tool draws when nothing is chosen: colour, fill, width, opacity,
/// dashes and line ends; a text box's font, size, bold, italic, underline and alignment; a picture's crop, corners,
/// opacity and tint. Docked beside the page on wide screens and a sheet from the bottom on phones (the editor
/// decides which). Which parts show comes from <see cref="StyleChoices.Sections"/>.
/// </summary>
public sealed class StylePanel : UserControl
{
    static readonly (string Name, LineEnd End)[] EndChoices =
        [("None", LineEnd.None), ("Arrow", LineEnd.Arrow), ("Triangle", LineEnd.Triangle), ("Dot", LineEnd.Dot), ("Bar", LineEnd.Bar)];

    readonly TextBlock _title = new() { Classes = { "title" }, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
    readonly Button _close = new() { Classes = { "tool" } };
    readonly TextBlock _nothing = new() { Classes = { "secondary" }, TextWrapping = TextWrapping.Wrap };
    readonly ColourRow _colour = new("Colour", allowNone: false), _fill = new("Fill", allowNone: true), _tint = new("Tint", allowNone: true);
    readonly StyleSlider _width = new("Width", 0, StyleChoices.LargestWidth, 0.5, width => width <= 0 ? "None" : Points(width),
        (now, step) => StyleChoices.Step((float)now, step, StyleChoices.Widths));
    readonly StyleSlider _opacity = new("Opacity", 5, 100, 1, value => $"{value:0} %", (now, step) => Math.Clamp(Math.Round(now / 5) * 5 + step * 5, 5, 100));
    readonly StyleSlider _corners = new("Corners", 0, StyleChoices.LargestCorner, 1, radius => radius <= 0 ? "Square" : Points(radius),
        (now, step) => Math.Clamp(Math.Round(now / 2) * 2 + step * 2, 0, StyleChoices.LargestCorner));
    readonly StyleSlider _size = new("Size", StyleChoices.SmallestFont, 144, 1, Points, (now, step) => StyleChoices.Step((float)now, step, StyleChoices.FontSizes));
    readonly ComboBox _font = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    readonly Button _bold, _italic, _underline, _super, _sub, _left, _centre, _right, _justify, _symbol, _equation;
    readonly StackPanel _text;
    readonly Button _solid, _dashed, _dotted;
    readonly StackPanel _dashes;
    readonly ComboBox _startEnd = Ends(), _endEnd = Ends();
    readonly Grid _ends;
    readonly Button _crop = new() { HorizontalAlignment = HorizontalAlignment.Left };
    readonly ComboBox _pen = new() { HorizontalAlignment = HorizontalAlignment.Stretch, ItemsSource = PenKinds.All.Select(kind => kind.Name).ToList() };
    readonly StackPanel _pens;
    readonly StyleSlider _sweep = new("Sweep", 10, 350, 5, degrees => $"{degrees:0}°", (now, step) => Math.Clamp(Math.Round(now / 15) * 15 + step * 15, 10, 350));
    StyleFamily _family = (StyleFamily)(-1);
    PageObject? _source;
    bool _syncing;

    public StylePanel()
    {
        _close.Content = new Icon { Shape = "close", Width = 16, Height = 16, [!Icon.ForegroundProperty] = new DynamicResourceExtension("Text2") };
        ToolTip.SetTip(_close, "Close the style panel");
        AutomationProperties.SetName(_close, "Close Style");
        _close.Click += (_, _) => CloseRequested?.Invoke(this, EventArgs.Empty);
        var header = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Margin = new Thickness(14, 8, 6, 4) };
        header.Children.Add(_title);
        Grid.SetColumn(_close, 1);
        header.Children.Add(_close);

        AutomationProperties.SetName(_font, "Font");
        _font.SelectionChanged += (_, _) =>
        {
            if (_font.SelectedItem is string family) Edit(item => item.FontFamily = family);
        };
        _bold = Toggle("bold", "Bold", button => Edit(item => StyleChoices.SetBold(item, !On(button))));
        _italic = Toggle("italic", "Italic", button => Edit(item => StyleChoices.SetItalic(item, !On(button))));
        _underline = Toggle("underline", "Underline", button => Edit(item => StyleChoices.SetUnderline(item, !On(button))));
        // Raising and lowering go through the editor: while typing they style the chosen words, else the whole box.
        _super = Toggle("superscript", "Superscript", _ => { if (!_syncing) ScriptRequested?.Invoke(this, TextScript.Super); });
        _sub = Toggle("subscript", "Subscript", _ => { if (!_syncing) ScriptRequested?.Invoke(this, TextScript.Sub); });
        _symbol = Labelled("symbol", "Symbol", "Insert Symbol", button => SymbolRequested?.Invoke(this, button));
        _equation = Labelled("equation", "Equation", "Insert Equation", _ => EquationRequested?.Invoke(this, EventArgs.Empty));
        _left = Toggle("align-left", "Align Left", _ => Edit(item => item.Align = TextAlign.Left));
        _centre = Toggle("align-center", "Centre", _ => Edit(item => item.Align = TextAlign.Center));
        _right = Toggle("align-right", "Align Right", _ => Edit(item => item.Align = TextAlign.Right));
        _justify = Toggle("align-justify", "Justify", _ => Edit(item => item.Align = TextAlign.Justify));
        _text = new StackPanel
        {
            Spacing = 8,
            Children =
            {
                Caption("Font"), _font, _size,
                new WrapPanel { ItemSpacing = 2, LineSpacing = 2, Children = { _bold, _italic, _underline, Divider(), _super, _sub } },
                new WrapPanel { ItemSpacing = 2, LineSpacing = 2, Children = { _left, _centre, _right, _justify } },
                new WrapPanel { ItemSpacing = 6, LineSpacing = 6, Children = { _symbol, _equation } },
            },
        };

        _solid = Toggle(DashSample(null), "Solid", _ => Edit(item => item.Dash = LineDash.Solid));
        _dashed = Toggle(DashSample([3, 2]), "Dashed", _ => Edit(item => item.Dash = LineDash.Dashed));
        _dotted = Toggle(DashSample([0.01, 2]), "Dotted", _ => Edit(item => item.Dash = LineDash.Dotted));
        _dashes = new StackPanel { Spacing = 8, Children = { Caption("Line"), new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, Children = { _solid, _dashed, _dotted } } } };

        AutomationProperties.SetName(_startEnd, "Start of the Line");
        AutomationProperties.SetName(_endEnd, "End of the Line");
        _startEnd.SelectionChanged += (_, _) => SetEnd(start: true, _startEnd);
        _endEnd.SelectionChanged += (_, _) => SetEnd(start: false, _endEnd);
        _ends = new Grid { ColumnDefinitions = new ColumnDefinitions("*,12,*"), RowDefinitions = new RowDefinitions("Auto,8,Auto") };
        _ends.Children.Add(Caption("Start"));
        _ends.Children.Add(Place(Caption("End"), 0, 2));
        _ends.Children.Add(Place(_startEnd, 2, 0));
        _ends.Children.Add(Place(_endEnd, 2, 2));

        // A shape, line or drawing in any of the pens: a circle drawn in pencil stays pencil.
        AutomationProperties.SetName(_pen, "Pen Kind");
        _pen.SelectionChanged += (_, _) =>
        {
            if (_pen.SelectedIndex >= 0) Edit(item => item.Pen = PenKinds.All[_pen.SelectedIndex].Pen);
        };
        _pens = new StackPanel { Spacing = 8, Children = { Caption("Pen"), _pen } };
        _sweep.Moved += (_, move) => Edit(item => { if (item.Kind == MarkKind.Pie) item.Sweep = (float)move.Value; }, move.Session);

        _crop.Content = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            Children = { new Icon { Shape = "crop", Width = 16, Height = 16, [!Icon.ForegroundProperty] = new DynamicResourceExtension("Text2") }, new TextBlock { Text = "Crop…" } },
        };
        ToolTip.SetTip(_crop, "Keep part of the picture");
        AutomationProperties.SetName(_crop, "Crop Picture");
        _crop.Click += (_, _) => CropRequested?.Invoke(this, EventArgs.Empty);

        _colour.Picked += (_, choice) => Edit(item => StyleChoices.SetColour(item, choice.Argb), choice.Session);
        _fill.Picked += (_, choice) => Edit(item => item.FillColor = choice.Argb, choice.Session);
        _tint.Picked += (_, choice) => Edit(item => { if (item.Kind == MarkKind.Image) item.Tint = choice.Argb; }, choice.Session);
        _width.Moved += (_, move) => Edit(item => item.StrokeWidth = (float)move.Value, move.Session);
        _opacity.Moved += (_, move) => Edit(item => item.Opacity = (float)(move.Value / 100), move.Session);
        _corners.Moved += (_, move) => Edit(item => item.CornerRadius = (float)move.Value, move.Session);
        _size.Moved += (_, move) => Edit(item => item.FontSize = (float)move.Value, move.Session);

        var body = new StackPanel
        {
            Spacing = 18,
            Margin = new Thickness(14, 4, 14, 18),
            Children = { _nothing, _text, _colour, _fill, _pens, _width, _dashes, _ends, _sweep, _corners, _opacity, _tint, _crop },
        };
        // Escape (and Android's Back, which comes as Escape) leaves the panel even from a slider, which would
        // otherwise keep it; an open list closes first, as usual.
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key != Avalonia.Input.Key.Escape || _font.IsDropDownOpen || _startEnd.IsDropDownOpen || _endEnd.IsDropDownOpen || _pen.IsDropDownOpen) return;
            e.Handled = true;
            Escaped?.Invoke(this, EventArgs.Empty);
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        var scroller = new ScrollViewer { Content = body, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        var frame = new DockPanel();
        DockPanel.SetDock(header, Dock.Top);
        frame.Children.Add(header);
        frame.Children.Add(scroller);
        Content = frame;
    }

    /// <summary>A change to make to what the panel is styling.</summary>
    public event EventHandler<StyleEdit>? Edited;

    public event EventHandler? CloseRequested;

    /// <summary>Escape or Back was pressed in the panel.</summary>
    public event EventHandler? Escaped;

    /// <summary>The chosen picture is to be cropped.</summary>
    public event EventHandler? CropRequested;

    /// <summary>The words chosen (or the box) are to be raised or lowered, or put back on the line.</summary>
    public event EventHandler<TextScript>? ScriptRequested;

    /// <summary>The symbols are to be shown, from this button.</summary>
    public event EventHandler<Button>? SymbolRequested;

    public event EventHandler? EquationRequested;

    /// <summary>Whether there is a text box to put a symbol or an equation in (one being typed in, or one chosen).</summary>
    public bool CanInsert
    {
        set => _symbol.IsEnabled = _equation.IsEnabled = value;
    }

    /// <summary>Shows the parts that apply and the settings of <paramref name="source"/> (the object or tool style shown).</summary>
    public void Show(StyleSections sections, PageObject? source)
    {
        _syncing = true;
        _source = source;
        if (sections.Family != _family)
        {
            // Something else to style: any open picker goes away, so the panel starts short.
            _family = sections.Family;
            _colour.Fold();
            _fill.Fold();
            _tint.Fold();
        }
        _title.Text = sections.Title.Length > 0 ? sections.Title : "Style";
        _nothing.IsVisible = sections.Nothing;
        _nothing.Text = sections.Family == StyleFamily.None && sections.Title.Length > 0
            ? "These objects have no style in common. Choose ones of one kind to style them together."
            : "Choose something on the page, or the pen, a shape or text, to change how it looks.";
        _text.IsVisible = sections.Text;
        _colour.IsVisible = sections.Colour;
        _colour.Caption = sections.ColourName;
        _colour.Family = sections.Family;
        _fill.IsVisible = sections.Fill;
        _width.IsVisible = sections.Width;
        _width.Minimum = sections.SmallestWidth;
        _dashes.IsVisible = sections.Dash;
        _ends.IsVisible = sections.Ends;
        _corners.IsVisible = sections.Corners;
        _opacity.IsVisible = sections.Opacity;
        _tint.IsVisible = sections.Tint;
        _crop.IsVisible = sections.Crop;
        _pens.IsVisible = sections.PenKind;
        _sweep.IsVisible = sections.Sweep;
        if (source is not null)
        {
            _pen.SelectedIndex = PenKinds.All.Select(kind => kind.Pen).ToList().IndexOf(source.Pen);
            _sweep.Show(source.Sweep);
            _colour.Show(source.StrokeColor);
            _fill.Show(source.FillColor);
            _tint.Show(source.Tint);
            _width.Show(source.StrokeWidth);
            _opacity.Show(Math.Round(source.Opacity * 100));
            _corners.Show(source.CornerRadius);
            _size.Show(source.FontSize);
            IReadOnlyList<string> fonts = StyleChoices.Fonts(source.FontFamily);
            if (_font.ItemsSource is not IReadOnlyList<string> listed || !listed.SequenceEqual(fonts)) _font.ItemsSource = fonts;
            _font.SelectedItem = fonts.FirstOrDefault(font => font.Equals(source.FontFamily, StringComparison.OrdinalIgnoreCase));
            Choose(_bold, source.Bold);
            Choose(_italic, source.Italic);
            Choose(_underline, StyleChoices.IsUnderlined(source));
            Choose(_super, StyleChoices.ScriptOf(source) == TextScript.Super);
            Choose(_sub, StyleChoices.ScriptOf(source) == TextScript.Sub);
            Choose(_left, source.Align == TextAlign.Left);
            Choose(_centre, source.Align == TextAlign.Center);
            Choose(_right, source.Align == TextAlign.Right);
            Choose(_justify, source.Align == TextAlign.Justify);
            Choose(_solid, source.Dash == LineDash.Solid);
            Choose(_dashed, source.Dash == LineDash.Dashed);
            Choose(_dotted, source.Dash == LineDash.Dotted);
            (LineEnd start, LineEnd end) = ShapeGeometry.IsLine(source.Kind) ? ShapeGeometry.Ends(source) : (LineEnd.None, LineEnd.None);
            _startEnd.SelectedIndex = Array.FindIndex(EndChoices, choice => choice.End == start);
            _endEnd.SelectedIndex = Array.FindIndex(EndChoices, choice => choice.End == end);
        }
        _syncing = false;
    }

    void Edit(Action<PageObject> change, object? session = null)
    {
        if (_syncing) return;
        Edited?.Invoke(this, new StyleEdit(change, session));
    }

    void SetEnd(bool start, ComboBox box)
    {
        if (box.SelectedIndex < 0) return;
        LineEnd end = EndChoices[box.SelectedIndex].End;
        Edit(item => StyleChoices.SetEnd(item, start, end));
    }

    static bool On(Button button) => button.Classes.Contains("chosen");

    static void Choose(Button button, bool chosen) => button.Classes.Set("chosen", chosen);

    static string Points(double value) => $"{value.ToString("0.#", CultureInfo.CurrentCulture)} pt";

    static TextBlock Caption(string text) => new() { Text = text, Classes = { "small" } };

    static Control Place(Control control, int row, int column)
    {
        Grid.SetRow(control, row);
        Grid.SetColumn(control, column);
        return control;
    }

    static Border Divider() => new() { Width = 1, Height = 20, Margin = new Thickness(4, 0), VerticalAlignment = VerticalAlignment.Center, [!Border.BackgroundProperty] = new DynamicResourceExtension("Line") };

    static ComboBox Ends() => new()
    {
        HorizontalAlignment = HorizontalAlignment.Stretch,
        ItemsSource = EndChoices.Select(choice => choice.Name).ToList(),
    };

    static Button Toggle(string icon, string name, Action<Button> act) =>
        Toggle(new Icon { Shape = icon, Width = 18, Height = 18, [!Icon.ForegroundProperty] = new DynamicResourceExtension("Text2") }, name, act);

    /// <summary>A button with its icon and a word, for what opens something rather than switching.</summary>
    static Button Labelled(string icon, string label, string name, Action<Button> act) =>
        Toggle(new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            Children =
            {
                new Icon { Shape = icon, Width = 16, Height = 16, VerticalAlignment = VerticalAlignment.Center, [!Icon.ForegroundProperty] = new DynamicResourceExtension("Text2") },
                new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center },
            },
        }, name, act, null);

    static Button Toggle(Control content, string name, Action<Button> act)
        => Toggle(content, name, act, "tool");

    static Button Toggle(Control content, string name, Action<Button> act, string? kind)
    {
        var button = new Button { Content = content };
        if (kind is not null) button.Classes.Add(kind);
        ToolTip.SetTip(button, name);
        AutomationProperties.SetName(button, name);
        button.Click += (_, _) => act(button);
        return button;
    }

    /// <summary>A short line drawn the way a dash setting draws, for its button.</summary>
    static Line DashSample(double[]? dashes) => new()
    {
        StartPoint = new Point(2, 9),
        EndPoint = new Point(30, 9),
        Width = 32,
        Height = 18,
        StrokeThickness = 2.5,
        StrokeLineCap = PenLineCap.Round,
        StrokeDashArray = dashes is null ? null : new AvaloniaList<double>(dashes),
        [!Shape.StrokeProperty] = new DynamicResourceExtension("Text2"),
    };
}

/// <summary>A value moved by the panel, and the undo step it belongs to.</summary>
public readonly record struct StyleMove(double Value, object? Session);

/// <summary>
/// A number set with a slider, or a step at a time with − and +: a width, an opacity, a radius or a text size.
/// A drag of the slider (or quick presses of a button) is one undo step.
/// </summary>
public sealed class StyleSlider : StackPanel
{
    readonly TextBlock _value = new() { Classes = { "secondary" }, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
    readonly CapsuleSlider _slider = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0) };
    readonly Func<double, string> _format;
    readonly Func<double, int, double> _step;
    readonly object _buttons = new();
    double _shown;
    bool _syncing;

    public StyleSlider(string caption, double minimum, double maximum, double tick, Func<double, string> format, Func<double, int, double> step)
    {
        _format = format;
        _step = step;
        Spacing = 4;
        _slider.Minimum = minimum;
        _slider.Maximum = maximum;
        _slider.TickFrequency = tick;
        _slider.IsSnapToTickEnabled = true;
        _slider.SmallChange = tick;
        _slider.LargeChange = tick * 4;
        AutomationProperties.SetName(_slider, caption);
        _slider.ValueChanged += (_, e) =>
        {
            if (_syncing) return;
            _shown = e.NewValue;
            _value.Text = _format(e.NewValue);
            Moved?.Invoke(this, new StyleMove(e.NewValue, _slider));
        };
        Button less = Stepper("minus", $"Less {caption}", -1), more = Stepper("plus", $"More {caption}", +1);
        var title = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        title.Children.Add(new TextBlock { Text = caption, Classes = { "small" }, VerticalAlignment = VerticalAlignment.Center });
        Grid.SetColumn(_value, 1);
        title.Children.Add(_value);
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto") };
        row.Children.Add(less);
        Grid.SetColumn(_slider, 1);
        row.Children.Add(_slider);
        Grid.SetColumn(more, 2);
        row.Children.Add(more);
        Children.Add(title);
        Children.Add(row);
    }

    public event EventHandler<StyleMove>? Moved;

    public double Minimum
    {
        get => _slider.Minimum;
        set
        {
            _syncing = true;
            _slider.Minimum = value;
            _syncing = false;
        }
    }

    /// <summary>Shows a value without raising <see cref="Moved"/>; one past the slider's end still reads true.</summary>
    public void Show(double value)
    {
        _syncing = true;
        _slider.Value = Math.Clamp(value, _slider.Minimum, _slider.Maximum);
        _syncing = false;
        _value.Text = _format(value);
        _shown = value;
    }

    Button Stepper(string icon, string name, int direction)
    {
        var button = new Button { Classes = { "tool" }, Content = new Icon { Shape = icon, Width = 14, Height = 14, [!Icon.ForegroundProperty] = new DynamicResourceExtension("Text2") } };
        ToolTip.SetTip(button, name);
        AutomationProperties.SetName(button, name);
        button.Click += (_, _) =>
        {
            double next = Math.Clamp(_step(_shown, direction), _slider.Minimum, Math.Max(_slider.Maximum, _shown));
            if (next == _shown) return;
            Show(next);
            Moved?.Invoke(this, new StyleMove(next, _buttons));
        };
        return button;
    }
}
