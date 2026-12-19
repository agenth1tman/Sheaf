using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Sheaf.Core.Editing;
using Sheaf.Shared.Ink;
using Sheaf.UI.Controls;
using Sheaf.UI.Theme;

namespace Sheaf.UI.Editor;

/// <summary>
/// Brush Studio (phase 9l-b, as the mock-up): every setting of a brush, grouped, with a pad beside them to draw on.
/// Changing a built-in brush makes one's own copy of it (the built-in one stays, and Reset goes back to it); one's own
/// brush is changed in place, renamed, or deleted. Where there is no room for the pad beside the settings (a phone, a
/// small window, large text) the pad goes above them and the buttons take two rows.
/// </summary>
public sealed class BrushStudio : UserControl
{
    readonly BrushPad _pad;
    readonly TextBox _name = new() { MaxWidth = 260, MaxLength = 40, VerticalAlignment = VerticalAlignment.Center };
    readonly StackPanel _settings = new() { Spacing = 8 };
    readonly string _basedOn;
    readonly bool _own;
    OwnBrush _brush;
    bool _showing;

    /// <param name="room">The room the studio has inside its popover; it shrinks or stacks to fit.</param>
    public BrushStudio(BrushInfo brush, int colour, Size room)
    {
        _own = BrushSet.IsOwn(brush.Id);
        _basedOn = brush.BasedOn;
        _brush = OwnBrush.From(brush, _own ? brush.Id : OwnBrush.NewId(), _own ? brush.Name : brush.Name + " (Mine)", _basedOn);
        _pad = new BrushPad(_brush.ToInfo(), colour);
        _name.Text = _brush.Name;
        _name.TextChanged += (_, _) => Change(b => b with { Name = string.IsNullOrWhiteSpace(_name.Text) ? b.Name : _name.Text.Trim() });
        Avalonia.Automation.AutomationProperties.SetName(_name, "Brush Name");

        var reset = Action("Reset Brush", () => Replace(OwnBrush.From(BrushSet.BuiltIn(_basedOn)!, _brush.Id, _brush.Name, _basedOn)));
        var clear = Action("Clear Pad", _pad.Clear);
        var delete = Action("Delete Brush", () => Deleted?.Invoke(this, _brush.Id));
        delete.IsVisible = _own;
        var cancel = Action("Cancel", () => Closed?.Invoke(this, EventArgs.Empty));
        var done = new Button { Classes = { "primary" }, Content = "Done", MinWidth = 72 };
        done.Click += (_, _) => Finished?.Invoke(this, _brush);

        var head = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
        head.Children.Add(new TextBlock { Text = "Brush Studio", Classes = { "title" }, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 14, 0), [DockPanel.DockProperty] = Dock.Left });
        head.Children.Add(_name);

        // The mock-up's 460 × 400 pad beside 320-wide settings where it fits, the settings growing with the text.
        // (Up to 1.6 times as wide: the labels are short, and the pad needs the room more.)
        double settingsWidth = Math.Round(320 * Math.Clamp(TextLook.Scale, 1, 1.6));
        double rows = 56 + 52 * TextLook.Scale; // the name above, the buttons below
        bool beside = room.Width >= settingsWidth + 16 + 300;
        // The settings scroll with a bar that shows while scrolled or pointed at, in a gutter of its own beside the sliders.
        var settings = new ScrollViewer { Content = _settings, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled, AllowAutoHide = true };
        _settings.Margin = new Thickness(0, 0, 12, 0);
        var pad = new Border { CornerRadius = new CornerRadius(18), ClipToBounds = true, Child = _pad };
        var actions = new WrapPanel { ItemSpacing = 0, LineSpacing = 6, Children = { reset, clear, delete } };
        var close = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, Children = { cancel, done } };
        Control body, foot;
        if (beside)
        {
            double height = Math.Clamp(room.Height - rows, 160, 400);
            settings.Width = settingsWidth;
            settings.Height = height;
            pad.Width = Math.Min(460, room.Width - settingsWidth - 16);
            pad.Height = height;
            body = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16, Children = { settings, pad } };
            foot = new DockPanel { Margin = new Thickness(0, 12, 0, 0), Children = { new Panel { Children = { close }, [DockPanel.DockProperty] = Dock.Right }, actions } };
        }
        else
        {
            // Stacked: the pad across the top, the settings scrolling below it, the buttons in two rows.
            double width = Math.Min(room.Width, 520);
            rows += 44 * TextLook.Scale;
            double left = Math.Max(280, room.Height - rows);
            pad.Height = Math.Clamp(left * 0.4, 120, 300);
            settings.Height = Math.Max(140, left - pad.Height - 12);
            Width = width;
            body = new StackPanel { Spacing = 12, Children = { pad, settings } };
            foot = new StackPanel { Margin = new Thickness(0, 12, 0, 0), Spacing = 8, Children = { actions, close } };
        }
        Content = new StackPanel { Children = { head, body, foot } };
        Build();
        // The popover gives focus to the first thing that takes it, the name: on a phone or tablet that brings up the
        // keyboard over half the studio. The studio keeps focus itself; the name takes it when tapped.
        Focusable = true;
        AttachedToVisualTree += (_, _) => Avalonia.Threading.Dispatcher.UIThread.Post(() => Focus(), Avalonia.Threading.DispatcherPriority.Input);
    }

    /// <summary>Done: the brush as set, to keep as one's own.</summary>
    public event EventHandler<OwnBrush>? Finished;

    /// <summary>Delete Brush: one's own brush, by id.</summary>
    public event EventHandler<string>? Deleted;

    public event EventHandler? Closed;

    static Button Action(string name, Action act)
    {
        var button = new Button { Classes = { "segment" }, Content = name, Margin = new Thickness(0, 0, 6, 0) };
        Avalonia.Automation.AutomationProperties.SetName(button, name);
        button.Click += (_, _) => act();
        return button;
    }

    void Change(Func<OwnBrush, OwnBrush> change)
    {
        if (_showing) return;
        _brush = change(_brush);
        _pad.Use(_brush.ToInfo());
    }

    void Replace(OwnBrush brush)
    {
        _brush = brush;
        _pad.Use(brush.ToInfo());
        Build();
    }

    /// <summary>The settings, grouped as Procreate's Brush Studio groups them.</summary>
    void Build()
    {
        _showing = true;
        _settings.Children.Clear();
        OwnBrush b = _brush;
        BrushLook look = b.Look;
        Group("Stroke");
        Slider("Size", 0.25, 24, b.Width, v => $"{v:0.##} pt", v => Change(x => x with { Width = (float)Math.Round(v * 4) / 4 }));
        Slider("Opacity", 0.05, 1, b.Opacity, v => $"{Math.Round(v * 100)} %", v => Change(x => x with { Opacity = (float)Math.Round(v, 2) }));
        Slider("Streamline", 0, 12, b.Stabiliser, v => $"{Math.Round(v / 12 * 100)} %", v => Change(x => x with { Stabiliser = Math.Round(v, 1) }));
        Group("Taper");
        Slider("Start", 0, 8, b.TaperStart, v => $"{v:0.#} widths", v => Change(x => x with { TaperStart = Math.Round(v, 1) }));
        Slider("End", 0, 8, b.TaperEnd, v => $"{v:0.#} widths", v => Change(x => x with { TaperEnd = Math.Round(v, 1) }));
        Slider("Tip", 0, 1, b.Tip, v => $"{Math.Round(v * 100)} %", v => Change(x => x with { Tip = (float)Math.Round(v, 2) }));
        Group("Speed and Pressure");
        Slider("Thinner When Fast", 0, 1, b.Speed, v => $"{Math.Round(v * 100)} %", v => Change(x => x with { Speed = Math.Round(v, 2) }));
        Slider("Lightest Press", 0.05, 1, b.PressureLow, v => $"{Math.Round(v * 100)} %", v => Change(x => x with { PressureLow = (float)Math.Round(v, 2) }));
        Slider("Hardest Press", 1, 2, b.PressureHigh, v => $"{Math.Round(v * 100)} %", v => Change(x => x with { PressureHigh = (float)Math.Round(v, 2) }));
        Group("Grain");
        Choice([("None", BrushGrain.None), ("Paper", BrushGrain.Paper), ("Charcoal", BrushGrain.Charcoal), ("Wax", BrushGrain.Wax), ("Canvas", BrushGrain.Canvas), ("Spray", BrushGrain.Spray)],
            look.Grain, g => ChangeLook(l => { l.Grain = g; if (g != BrushGrain.None && l.GrainAmount <= 0) l.GrainAmount = 0.8f; }, rebuild: true));
        Slider("Amount", 0, 1, look.GrainAmount, v => $"{Math.Round(v * 100)} %", v => ChangeLook(l => l.GrainAmount = (float)Math.Round(v, 2)));
        Slider("Scale", 0.5, 3, look.GrainScale, v => $"{v:0.#}×", v => ChangeLook(l => l.GrainScale = (float)Math.Round(v, 1)));
        Group("Edge");
        Choice([("Hard", BrushEdge.Hard), ("Soft", BrushEdge.Soft), ("Wet", BrushEdge.Wet)], look.Edge,
            e => ChangeLook(l => { l.Edge = e; if (e == BrushEdge.Soft && l.Softness <= 0) l.Softness = 0.5f; }, rebuild: true));
        Slider("Softness", 0, 1, look.Softness, v => $"{Math.Round(v * 100)} %", v => ChangeLook(l => l.Softness = (float)Math.Round(v, 2)));
        _showing = false;
    }

    /// <param name="rebuild">A choice of grain or edge may have set an amount: show the settings again. Never for a
    /// slider, which would be taken away from under the finger mid-drag.</param>
    void ChangeLook(Action<BrushLook> change, bool rebuild = false)
    {
        if (_showing) return;
        BrushLook look = _brush.Look.Clone();
        change(look);
        _brush = _brush with { Look = look };
        _pad.Use(_brush.ToInfo());
        if (rebuild) Build();
    }

    void Group(string name) => _settings.Children.Add(new TextBlock { Text = name.ToUpperInvariant(), Classes = { "caps" }, Margin = new Thickness(0, 8, 0, 0) });

    void Slider(string name, double min, double max, double value, Func<double, string> show, Action<double> changed)
    {
        var text = new TextBlock { Text = show(value), Classes = { "caps" }, [DockPanel.DockProperty] = Dock.Right };
        var slider = new CapsuleSlider { Minimum = min, Maximum = max, Value = Math.Clamp(value, min, max), MinHeight = 28 };
        Avalonia.Automation.AutomationProperties.SetName(slider, name);
        slider.ValueChanged += (_, e) =>
        {
            text.Text = show(e.NewValue);
            changed(e.NewValue);
        };
        _settings.Children.Add(new DockPanel { Children = { text, new TextBlock { Text = name, Classes = { "small" } } } });
        _settings.Children.Add(slider);
    }

    void Choice<T>(IReadOnlyList<(string Name, T Value)> options, T current, Action<T> pick) where T : struct, Enum
    {
        var row = new WrapPanel { ItemSpacing = 4, LineSpacing = 4 };
        foreach (var (name, value) in options)
        {
            var button = new Button { Classes = { "segment" }, Content = name };
            button.Classes.Set("chosen", EqualityComparer<T>.Default.Equals(value, current));
            Avalonia.Automation.AutomationProperties.SetName(button, name);
            button.Click += (_, _) => pick(value);
            row.Children.Add(button);
        }
        _settings.Children.Add(row);
    }
}
