using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;
using Sheaf.UI.Controls;
using Sheaf.UI.Theme;

namespace Sheaf.UI.Editor;

/// <summary>A colour the row settled on (ARGB, 0 for none), and the undo step it belongs to (null for a step of its own).</summary>
public sealed record ColourChoice(int Argb, object? Session);

/// <summary>
/// One colour setting in the Style panel: Sheaf's ink colours (a highlighter's or a note's own colours for those), the
/// colours picked by hand lately, a "none" where the setting can be left off (fill, tint), and a full picker that opens
/// under them.
/// </summary>
public sealed class ColourRow : StackPanel
{
    readonly TextBlock _caption = new() { Classes = { "small" } };
    readonly WrapPanel _swatches = new() { ItemSpacing = 6, LineSpacing = 6 };
    readonly Button _more = new() { Classes = { "swatch", "more" } };
    readonly ColourPicker _picker = new() { IsVisible = false, Margin = new Thickness(0, 4, 0, 0) };
    readonly bool _allowNone;
    List<int> _recent = [];
    (Gdi.Color[] Colors, string[] Names) _palette = (Shared.Design.Theme.InkColors, Shared.Design.Theme.InkColorNames);
    // Every palette's swatches, made once and kept in the row, only the family's showing: making them again (or
    // moving them in and out of the row, which styles them afresh) took 3 to 5 ms at each change of what is styled.
    readonly Dictionary<Gdi.Color[], List<Button>> _palettes = [];
    readonly List<Button> _recentSwatches = [];
    int _shown;
    bool _syncing;

    public ColourRow(string caption, bool allowNone)
    {
        _allowNone = allowNone;
        Spacing = 8;
        _caption.Text = caption;
        _more.Content = new Icon { Shape = "plus", Width = 14, Height = 14, [!Icon.ForegroundProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("Text2") };
        _more.Click += (_, _) =>
        {
            _picker.IsVisible = !_picker.IsVisible;
            _more.Classes.Set("chosen", _picker.IsVisible);
            NameMore();
            if (_picker.IsVisible) _picker.Value = Gdi.Color.FromArgb(255, Gdi.Color.FromArgb(_shown >> 24 == 0 ? unchecked((int)0xFF2563EB) : _shown));
        };
        // A drag in the picker is one undo step; letting go remembers the colour among the recent ones.
        _picker.Changed += (_, colour) => { if (!_syncing) Pick(colour.ToArgb(), _picker); };
        _picker.Finished += (_, colour) =>
        {
            RecentColors.Add(colour);
            Rebuild(force: true);
        };
        Children.Add(_caption);
        Children.Add(_swatches);
        Children.Add(_picker);
        Rebuild(force: true);
    }

    public event EventHandler<ColourChoice>? Picked;

    public string Caption
    {
        get => _caption.Text ?? "";
        set
        {
            if (value == _caption.Text) return;
            // The swatches are named after the setting, so they're named again.
            _caption.Text = value;
            foreach (Button swatch in _swatches.Children.OfType<Button>().Where(button => button.Tag is int)) NameSwatch(swatch);
            NameMore();
        }
    }

    /// <summary>What the row colours, for the colours it offers first (a highlighter's, a note's, or the ink colours).</summary>
    public Shared.Editing.StyleFamily Family
    {
        set
        {
            var palette = Shared.Design.Theme.ColorsFor(value);
            if (palette.Colors == _palette.Colors) return;
            _palette = palette;
            Rebuild(force: false);
            foreach (var (colours, swatches) in _palettes)
                foreach (Button swatch in swatches) swatch.IsVisible = colours == _palette.Colors;
        }
    }

    /// <summary>Shows the setting's colour (ARGB, 0 for none) without raising <see cref="Picked"/>.</summary>
    public void Show(int argb)
    {
        _shown = argb;
        Rebuild(force: false);
        foreach (Button swatch in _swatches.Children.OfType<Button>().Where(button => button.Tag is int))
            swatch.Classes.Set("chosen", (int)swatch.Tag! >> 24 == 0 ? argb >> 24 == 0 : argb >> 24 != 0 && ((int)swatch.Tag! & 0xFFFFFF) == (argb & 0xFFFFFF));
        if (!_picker.IsVisible || argb >> 24 == 0) return;
        _syncing = true;
        _picker.Value = Gdi.Color.FromArgb(255, Gdi.Color.FromArgb(argb));
        _syncing = false;
    }

    /// <summary>Puts the picker away, for when the panel shows something else.</summary>
    public void Fold()
    {
        _picker.IsVisible = false;
        _more.Classes.Set("chosen", false);
        NameMore();
    }

    void Pick(int argb, object? session)
    {
        _shown = argb;
        Picked?.Invoke(this, new ColourChoice(argb, session));
    }

    /// <summary>
    /// The first time, makes every palette's swatches; after, makes the recent colours' again when they changed (or
    /// always, when forced), leaving the rest in place.
    /// </summary>
    void Rebuild(bool force)
    {
        if (_swatches.Children.Count == 0)
        {
            if (_allowNone) _swatches.Children.Add(Swatch(0, "None"));
            foreach (var (colours, names) in new[] { Shared.Design.Theme.ColorsFor(Shared.Editing.StyleFamily.Ink), Shared.Design.Theme.ColorsFor(Shared.Editing.StyleFamily.Highlight), Shared.Design.Theme.ColorsFor(Shared.Editing.StyleFamily.Note) })
            {
                List<Button> swatches = [.. colours.Select((colour, i) => Swatch(colour.ToArgb(), names[i]))];
                foreach (Button swatch in swatches) swatch.IsVisible = colours == _palette.Colors;
                _palettes[colours] = swatches;
                _swatches.Children.AddRange(swatches);
            }
            _swatches.Children.Add(_more);
            force = true;
        }
        List<int> recent = [.. RecentColors.All.Select(colour => colour.ToArgb())
            .Where(argb => !_palette.Colors.Any(ink => (ink.ToArgb() & 0xFFFFFF) == (argb & 0xFFFFFF)))];
        if (!force && recent.SequenceEqual(_recent)) return;
        _recent = recent;
        foreach (Button swatch in _recentSwatches) _swatches.Children.Remove(swatch);
        _recentSwatches.Clear();
        _recentSwatches.AddRange(recent.Select(argb => Swatch(argb, $"Recent colour {ColourCode.Hex(Gdi.Color.FromArgb(argb))}")));
        _swatches.Children.InsertRange(_swatches.Children.IndexOf(_more), _recentSwatches);
        NameMore();
        Show(_shown);
    }

    Button Swatch(int argb, string name)
    {
        var swatch = new Button { Classes = { "swatch" }, Tag = argb };
        if (argb >> 24 == 0)
        {
            // None: an empty circle struck through.
            swatch.Background = Brushes.Transparent;
            swatch.Content = new Line
            {
                StartPoint = new Point(4, 20),
                EndPoint = new Point(20, 4),
                StrokeThickness = 1.5,
                [!Shape.StrokeProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("Danger"),
            };
        }
        else swatch.Background = new SolidColorBrush(Palettes.ToColor(argb));
        ToolTip.SetTip(swatch, name);
        NameSwatch(swatch);
        swatch.Click += (_, _) => Pick(argb, null);
        return swatch;
    }

    /// <summary>A swatch is named after the setting and its colour ("Line Colour: Blue"), its colour being its tip.</summary>
    void NameSwatch(Button swatch) => AutomationProperties.SetName(swatch, $"{Caption}: {ToolTip.GetTip(swatch)}");

    void NameMore()
    {
        ToolTip.SetTip(_more, _more.Classes.Contains("chosen") ? "Put the colour picker away" : "Any colour: a picker and a hex code");
        AutomationProperties.SetName(_more, $"Custom {Caption}");
    }
}
