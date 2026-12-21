using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;
using Sheaf.Shared;
using Sheaf.Shared.Ink;
using Sheaf.UI.Controls;
using Sheaf.UI.Theme;

namespace Sheaf.UI.Editor;

/// <summary>
/// A kept pen's own settings, opened in place above it by tapping the chosen pen again (phase 9l): its kind, a live
/// preview, its three widths, colour, opacity and feel (how much it thins when fast, how long its ends taper, how much
/// pressure matters), and More Brushes for the library. Changes go out as they are made; the panel updates in place,
/// so a slider being dragged is never rebuilt under the finger.
/// <para>
/// On a phone it is laid out for a thumb (<see cref="Fit"/>): the pen kinds in a row that scrolls sideways with names
/// that can be read, More Brushes as a row of its own across the sheet, every slider, width and colour a full
/// finger's target, and a button to close it.
/// </para>
/// </summary>
public sealed class PenSettings : UserControl
{
    const double Widest = 352;
    double _wide = Widest;
    readonly StackPanel _body;

    static readonly string[] Kinds = ["fountain", "ball", "fineliner", "pencil", "highlighter", "marker"];

    readonly TextBlock _title = new() { Classes = { "title" }, VerticalAlignment = VerticalAlignment.Center };
    const double PreviewWidth = Widest - 24, PreviewHeight = 66;
    readonly Image _preview = new() { Height = PreviewHeight, Width = PreviewWidth, Stretch = Stretch.Uniform };
    readonly StackPanel _kinds = new() { Orientation = Orientation.Horizontal, Spacing = 2 };
    // The kinds scroll sideways where six don't fit at a size a finger can hit.
    readonly ScrollViewer _kindsRow = new()
    {
        HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Hidden,
        VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
    };
    readonly Button _more, _moreRow, _close;
    readonly CapsuleSlider[] _sliders;
    bool _phone;
    readonly StackPanel _widths = new() { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
    readonly TextBlock _widthText = Label(""), _opacityText = Label(""), _speedText = Label(""), _taperText = Label(""), _pressureText = Label(""),
        _streamlineText = Label("");
    readonly CapsuleSlider _width = new() { Minimum = 0.25, Maximum = 24 }, _opacity = new() { Minimum = 0.05, Maximum = 1 };
    readonly CapsuleSlider _speed = new() { Minimum = 0, Maximum = 1 }, _taper = new() { Minimum = 0, Maximum = 2 }, _pressure = new() { Minimum = 0, Maximum = 1 },
        _streamline = new() { Minimum = 0, Maximum = KeptPens.MostStreamline };
    readonly WrapPanel _colours = new() { Orientation = Orientation.Horizontal, ItemSpacing = 8, LineSpacing = 8 };
    // Any colour, opened by +; a colour settled on joins the colours kept for every pen.
    readonly ColourPicker _picker = new() { IsVisible = false };
    PenPreset? _pen;
    bool _showing;

    public PenSettings()
    {
        var more = _more = new Button { Classes = { "segment", "chosen" }, Content = "More Brushes", VerticalAlignment = VerticalAlignment.Center };
        more.Click += (_, _) => LibraryRequested?.Invoke(this, EventArgs.Empty);
        // A phone's More Brushes: a row across the sheet, said in full, with the arrow rows that lead on have.
        _moreRow = new Button
        {
            Classes = { "segment", "chosen" },
            IsVisible = false,
            MinHeight = 48,
            CornerRadius = new CornerRadius(16),
            Padding = new Thickness(16, 0),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Content = new DockPanel
            {
                Children =
                {
                    new Icon { Shape = "chevron-right", Width = 18, Height = 18, [DockPanel.DockProperty] = Dock.Right, VerticalAlignment = VerticalAlignment.Center },
                    new TextBlock { Text = "More Brushes", VerticalAlignment = VerticalAlignment.Center },
                },
            },
        };
        Avalonia.Automation.AutomationProperties.SetName(_moreRow, "More Brushes");
        _moreRow.Click += (_, _) => LibraryRequested?.Invoke(this, EventArgs.Empty);
        _close = new Button { Classes = { "tool" }, IsVisible = false, Content = new Icon { Shape = "close", Width = 18, Height = 18, Foreground = Brushes.Gray }, VerticalAlignment = VerticalAlignment.Center };
        Avalonia.Automation.AutomationProperties.SetName(_close, "Close Pen Settings");
        _close.Click += (_, _) => CloseRequested?.Invoke(this, EventArgs.Empty);
        DockPanel.SetDock(_close, Dock.Right);
        var studio = new Button { Classes = { "tool" }, Content = new Icon { Shape = "sliders", Width = 18, Height = 18, Foreground = Brushes.Gray }, VerticalAlignment = VerticalAlignment.Center };
        ToolTip.SetTip(studio, "Brush Studio: every setting of this brush");
        Avalonia.Automation.AutomationProperties.SetName(studio, "Brush Studio");
        studio.Click += (_, _) => StudioRequested?.Invoke(this, EventArgs.Empty);
        var head = new DockPanel { LastChildFill = false };
        DockPanel.SetDock(more, Dock.Right);
        DockPanel.SetDock(studio, Dock.Right);
        head.Children.Add(_title);
        head.Children.Add(_close);
        head.Children.Add(more);
        head.Children.Add(studio);
        _kindsRow.Content = _kinds;

        Content = _body = new StackPanel
        {
            Width = Widest,
            Spacing = 10,
            Children =
            {
                head,
                new Border { Background = Brushes.White, CornerRadius = new CornerRadius(14), Padding = new Thickness(12, 2), Height = 70, Child = _preview },
                _moreRow,
                _kindsRow,
                Row("Width", _widthText),
                new DockPanel { Children = { _widths, _width } },
                Row("Colour", null),
                _colours,
                _picker,
                Row("Opacity", _opacityText),
                _opacity,
                Row("Thinner When Fast", _speedText),
                _speed,
                Row("Taper", _taperText),
                _taper,
                Row("Pressure", _pressureText),
                _pressure,
                // How much the line trails the pen to steady it: none for writing pens, some for calm drawing strokes.
                Row("Streamline", _streamlineText),
                _streamline,
            },
        };
        DockPanel.SetDock(_widths, Dock.Left);
        _width.Margin = new Thickness(8, 0, 0, 0);
        _width.ValueChanged += (_, e) => Slide(pen => KeptPens.WithWidth(pen, (float)Math.Round(e.NewValue * 4) / 4));
        _opacity.ValueChanged += (_, e) => Slide(pen => pen with { Opacity = (float)Math.Round(e.NewValue, 2) });
        _speed.ValueChanged += (_, e) => Slide(pen => pen with { Speed = (float)Math.Round(e.NewValue, 2) });
        _taper.ValueChanged += (_, e) => Slide(pen => pen with { Taper = (float)Math.Round(e.NewValue, 2) });
        _pressure.ValueChanged += (_, e) => Slide(pen => pen with { Pressure = (float)Math.Round(e.NewValue, 2) });
        _streamline.ValueChanged += (_, e) => Slide(pen => pen with { Streamline = (float)Math.Round(e.NewValue, 1) });
        _previewing.Tick += (_, _) =>
        {
            _previewing.Stop();
            if (_pen is not null) Preview(_pen);
        };
        _sliders = [_width, _opacity, _speed, _taper, _pressure, _streamline];
        foreach (CapsuleSlider slider in _sliders) slider.MinHeight = 30;
        _picker.Changed += (_, colour) => Change(pen => pen with { Color = colour.ToArgb() });
        _picker.Finished += (_, colour) =>
        {
            RecentColors.Add(colour);
            BuildColours(colour.ToArgb());
        };
        Avalonia.Automation.AutomationProperties.SetName(_width, "Width");
        Avalonia.Automation.AutomationProperties.SetName(_opacity, "Opacity");
        Avalonia.Automation.AutomationProperties.SetName(_speed, "Thinner When Fast");
        Avalonia.Automation.AutomationProperties.SetName(_taper, "Taper");
        Avalonia.Automation.AutomationProperties.SetName(_pressure, "Pressure");
        Avalonia.Automation.AutomationProperties.SetName(_streamline, "Streamline");
    }

    /// <summary>A change to the pen, as it is made.</summary>
    public event EventHandler<Func<PenPreset, PenPreset>>? Changed;

    /// <summary>
    /// A change made by a slider being dragged, up to once a frame: the pen should write with it at once, and show this
    /// panel again (<see cref="Show"/>) only once the slider rests. Rebuilding the panel and its preview every step was
    /// what made these sliders lag.
    /// </summary>
    public event EventHandler<Func<PenPreset, PenPreset>>? Sliding;

    // The preview stroke follows a drag at most this often: drawing it is the costly part.
    readonly Avalonia.Threading.DispatcherTimer _previewing = new() { Interval = TimeSpan.FromMilliseconds(60) };

    /// <summary>More Brushes was pressed: open the library.</summary>
    public event EventHandler? LibraryRequested;

    /// <summary>Brush Studio was pressed: open every setting of the pen's brush.</summary>
    public event EventHandler? StudioRequested;

    /// <summary>A phone's close button was pressed.</summary>
    public event EventHandler? CloseRequested;

    static TextBlock Label(string text) => new() { Text = text, Classes = { "caps" }, VerticalAlignment = VerticalAlignment.Center };

    static DockPanel Row(string name, TextBlock? value)
    {
        var row = new DockPanel { LastChildFill = false };
        // Section labels are small capitals, as Atelier's labels are.
        var label = Label(name.ToUpperInvariant());
        row.Children.Add(label);
        if (value is not null)
        {
            DockPanel.SetDock(value, Dock.Right);
            row.Children.Add(value);
        }
        return row;
    }

    void Change(Func<PenPreset, PenPreset> change)
    {
        if (_showing || _pen is null) return;
        Changed?.Invoke(this, change);
    }

    void Slide(Func<PenPreset, PenPreset> change)
    {
        if (_showing || _pen is null) return;
        _pen = change(_pen);
        ShowValues(_pen);
        if (!_previewing.IsEnabled) _previewing.Start();
        Sliding?.Invoke(this, change);
    }

    int _previewTicket;

    /// <summary>
    /// Draws the preview stroke on a worker thread (it takes 4 to 20 ms, which would hold up a slider being dragged or
    /// the panel rising), keeping only the latest. The preview of a pen as the panel opens on it is kept (see
    /// <see cref="Warm"/>), so it is there from the first frame.
    /// </summary>
    async void Preview(PenPreset pen, bool opening = false)
    {
        int ticket = ++_previewTicket;
        double scale = Math.Max(1, TopLevel.GetTopLevel(this)?.RenderScaling ?? 2);
        try
        {
            if (opening)
            {
                Task<Avalonia.Media.Imaging.Bitmap> kept = Kept(pen, scale);
                if (!kept.IsCompleted) _preview.Source = null;
                Avalonia.Media.Imaging.Bitmap shown = await kept;
                if (ticket == _previewTicket) _preview.Source = shown;
                return;
            }
            Avalonia.Media.Imaging.Bitmap picture = await Task.Run(() => BrushPreview.Render(pen, PreviewWidth, PreviewHeight, scale));
            if (ticket == _previewTicket) _preview.Source = picture;
            else picture.Dispose();
        }
        catch (Exception ex)
        {
            ActivityLog.Error("pen preview", ex);
        }
    }

    // Each kept pen's preview as its settings open, made on a worker: drawn on the screen's thread as the panel
    // opened (a textured brush's at three pixels a point), it held the rise up 150 ms or more. A handful of pens, so
    // a few pictures; the oldest go past a dozen (not disposed: one may still be showing).
    static readonly Dictionary<(PenPreset Pen, double Scale), Task<Avalonia.Media.Imaging.Bitmap>> Previews = [];
    static readonly List<(PenPreset, double)> PreviewOrder = [];

    static Task<Avalonia.Media.Imaging.Bitmap> Kept(PenPreset pen, double scale)
    {
        var key = (pen, scale);
        if (Previews.TryGetValue(key, out var kept) && !kept.IsFaulted) return kept;
        kept = Task.Run(() => BrushPreview.Render(pen, PreviewWidth, PreviewHeight, scale));
        Previews[key] = kept;
        PreviewOrder.Remove(key);
        PreviewOrder.Add(key);
        if (PreviewOrder.Count > 12)
        {
            Previews.Remove(PreviewOrder[0]);
            PreviewOrder.RemoveAt(0);
        }
        return kept;
    }

    /// <summary>Makes a pen's preview ahead on a worker, as the pen is chosen, so its settings open with it drawn.</summary>
    public static void Warm(PenPreset pen, double scale) => Kept(pen, Math.Max(1, scale));

    /// <summary>The numbers beside the sliders.</summary>
    void ShowValues(PenPreset pen)
    {
        InkFeel feel = KeptPens.FeelOf(pen);
        _widthText.Text = $"{pen.Width:0.##} pt";
        _opacityText.Text = $"{Math.Round(pen.Opacity * 100)} %";
        _streamlineText.Text = $"{Math.Round(feel.Stabiliser / KeptPens.MostStreamline * 100)} %";
        _speedText.Text = $"{Math.Round((pen.Speed ?? feel.Dynamics.Speed) * 100)} %";
        _taperText.Text = $"{Math.Round((pen.Taper ?? 1) * 100)} %";
        _pressureText.Text = $"{Math.Round((pen.Pressure ?? 1) * 100)} %";
    }

    /// <summary>
    /// Fits the panel to the room inside its popover: as wide as it is meant to be where there's room, narrower on a
    /// small phone or a narrow window (it was always 352 DIPs, and ran off the screen there).
    /// </summary>
    /// <param name="phone">Laid out for a thumb: a sheet as wide as the screen, with a finger's targets.</param>
    public void Fit(double room, bool phone = false)
    {
        double wide = phone ? Math.Max(240, room) : Math.Clamp(room, 240, Widest);
        if (Math.Abs(wide - _wide) < 0.5 && phone == _phone) return;
        _wide = wide;
        _phone = phone;
        _body.Width = wide;
        _body.Spacing = phone ? 12 : 10;
        _preview.Width = Math.Min(wide - 24, PreviewWidth * 1.3);
        _preview.Height = PreviewHeight * _preview.Width / PreviewWidth;
        _more.IsVisible = !phone;
        _moreRow.IsVisible = _close.IsVisible = phone;
        foreach (CapsuleSlider slider in _sliders) slider.MinHeight = phone ? 44 : 30;
        if (_pen is null) return;
        BuildKinds(KeptPens.BrushOf(_pen).BasedOn, _pen);
        BuildWidths(_pen);
        BuildColours(_pen.Color);
    }

    /// <summary>A finger's target on a phone, the pointer's elsewhere.</summary>
    void Size(Button button, double pointer, double finger)
    {
        double size = _phone ? finger : pointer;
        button.Width = button.Height = button.MinWidth = button.MinHeight = size;
        button.CornerRadius = new CornerRadius(size / 2);
    }

    /// <summary>Shows a pen: built the first time, updated in place after.</summary>
    public void Show(PenPreset pen)
    {
        bool kindChanged = _pen is null || KeptPens.BrushOf(_pen).Id != KeptPens.BrushOf(pen).Id || _pen.Color != pen.Color;
        _pen = pen;
        _showing = true;
        BrushInfo brush = KeptPens.BrushOf(pen);
        InkFeel feel = KeptPens.FeelOf(pen);
        _title.Text = brush.Name;
        _previewing.Stop();
        Preview(pen, opening: true);
        if (kindChanged) BuildKinds(brush.BasedOn, pen);
        BuildWidths(pen);
        if (kindChanged || _colours.Children.Count == 0) BuildColours(pen.Color);
        _width.Maximum = Math.Max(24, pen.Width);
        if (Math.Abs(_width.Value - pen.Width) > 0.01) _width.Value = pen.Width;
        if (Math.Abs(_opacity.Value - pen.Opacity) > 0.005) _opacity.Value = pen.Opacity;
        double speed = pen.Speed ?? feel.Dynamics.Speed, taper = pen.Taper ?? 1, pressure = pen.Pressure ?? 1;
        if (Math.Abs(_speed.Value - speed) > 0.005) _speed.Value = speed;
        if (Math.Abs(_taper.Value - taper) > 0.005) _taper.Value = taper;
        if (Math.Abs(_pressure.Value - pressure) > 0.005) _pressure.Value = pressure;
        if (Math.Abs(_streamline.Value - feel.Stabiliser) > 0.05) _streamline.Value = feel.Stabiliser;
        ShowValues(pen);
        _showing = false;
    }

    void BuildKinds(string current, PenPreset pen)
    {
        _kinds.Children.Clear();
        foreach (string id in Kinds)
        {
            BrushInfo brush = BrushSet.Find(id)!;
            var button = new Button
            {
                Classes = { "segment" },
                // On a phone each kind is wide enough for its name at a size that can be read; the row scrolls.
                Width = _phone ? Math.Max(76, (_wide - 10) / Kinds.Length) : (_wide - 10) / Kinds.Length,
                Padding = new Thickness(0, _phone ? 8 : 4),
                Content = new StackPanel
                {
                    Spacing = _phone ? 4 : 2,
                    Children =
                    {
                        new PenIcon { Art = PenArt.ArtOf(id), Ink = Palettes.ToColor(pen.Color), Width = 18, Height = 44, HorizontalAlignment = HorizontalAlignment.Center },
                        new TextBlock { Text = brush.Name.Replace(" Pen", ""), FontSize = _phone ? 12 : 10, HorizontalAlignment = HorizontalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis },
                    },
                },
            };
            button.Classes.Set("chosen", id == current);
            ToolTip.SetTip(button, brush.Name);
            Avalonia.Automation.AutomationProperties.SetName(button, brush.Name);
            button.Click += (_, _) => Change(p => KeptPens.WithBrush(p, brush));
            _kinds.Children.Add(button);
            // The pen's own kind is in sight when the row scrolls.
            if (id == current && _phone) Avalonia.Threading.Dispatcher.UIThread.Post(button.BringIntoView, Avalonia.Threading.DispatcherPriority.Loaded);
        }
    }

    void BuildWidths(PenPreset pen)
    {
        _widths.Children.Clear();
        float[] widths = KeptPens.WidthsOf(pen);
        for (int i = 0; i < 3; i++)
        {
            int choice = i;
            double size = new[] { 4.0, 7, 11 }[i];
            var dot = new Button { Classes = { "dot" }, Content = new Ellipse { Width = size, Height = size, Fill = new SolidColorBrush(Palettes.ToColor(pen.Color)) } };
            dot.Classes.Set("chosen", KeptPens.ChoiceOf(pen) == i);
            Size(dot, 30, 44);
            string name = $"Width {i + 1}: {widths[i]:0.##} pt";
            ToolTip.SetTip(dot, name);
            Avalonia.Automation.AutomationProperties.SetName(dot, name);
            dot.Click += (_, _) => Change(p => KeptPens.WithWidthChoice(p, choice));
            _widths.Children.Add(dot);
        }
    }

    void BuildColours(int current)
    {
        _colours.Children.Clear();
        string[] names = Shared.Design.Theme.InkColorNames;
        for (int i = 0; i < Shared.Design.Theme.InkColors.Length; i++)
        {
            int argb = Shared.Design.Theme.InkColors[i].ToArgb();
            var swatch = new Button { Classes = { "swatch" }, Background = new SolidColorBrush(Palettes.ToColor(argb)) };
            Size(swatch, 28, 40);
            swatch.Classes.Set("chosen", (argb & 0xFFFFFF) == (current & 0xFFFFFF));
            ToolTip.SetTip(swatch, names[i]);
            Avalonia.Automation.AutomationProperties.SetName(swatch, names[i]);
            swatch.Click += (_, _) => Change(p => p with { Color = argb });
            _colours.Children.Add(swatch);
        }
        int[] inks = [.. Shared.Design.Theme.InkColors.Select(c => c.ToArgb())];
        foreach (System.Drawing.Color kept in RecentColors.All.Where(c => !inks.Contains(c.ToArgb())))
        {
            int argb = kept.ToArgb();
            var swatch = new Button { Classes = { "swatch" }, Background = new SolidColorBrush(Palettes.ToColor(argb)) };
            Size(swatch, 28, 40);
            swatch.Classes.Set("chosen", (argb & 0xFFFFFF) == (current & 0xFFFFFF));
            string name = $"Colour #{argb & 0xFFFFFF:X6}";
            ToolTip.SetTip(swatch, name);
            Avalonia.Automation.AutomationProperties.SetName(swatch, name);
            swatch.Click += (_, _) => Change(p => p with { Color = argb });
            _colours.Children.Add(swatch);
        }
        var more = new Button { Classes = { "swatch", "more" }, Content = new Icon { Shape = "plus", Width = 14, Height = 14, Foreground = Brushes.Gray } };
        Size(more, 28, 40);
        ToolTip.SetTip(more, "Any Colour");
        Avalonia.Automation.AutomationProperties.SetName(more, "Any Colour");
        more.Click += (_, _) =>
        {
            _picker.Value = System.Drawing.Color.FromArgb(current);
            _picker.IsVisible = !_picker.IsVisible;
        };
        _colours.Children.Add(more);
    }
}
