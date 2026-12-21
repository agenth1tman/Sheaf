using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Sheaf.Shared.Ink;
using Sheaf.UI.Controls;

namespace Sheaf.UI.Editor;

/// <summary>
/// The brush library, as Procreate's (phase 9l): the sets on the left, and each brush of the chosen set with its own
/// live stroke. Picking a brush puts it in the chosen pen's place in the case. Brushes already in the case carry a star.
/// Where there isn't room for the sets beside the brushes (a tablet upright, a narrow window), the sets sit
/// above them in a row that wraps, and each brush's stroke goes under its name, the width of the card.
/// <para>
/// On a phone it is a sheet made for a thumb: a heading with the way back to the pen and a button to close, the sets
/// as one row of chips that scrolls sideways, and under them the brushes scrolling on their own, each a card a finger
/// can't miss with its name, what it is like in words that wrap rather than being cut, and its stroke.
/// </para>
/// </summary>
public sealed class BrushLibrary : UserControl
{
    const double RowWidth = 520, PreviewWidth = 330, PreviewHeight = 52;

    const double SetsWidth = 168, Gap = 12;

    readonly Panel _sets;
    readonly StackPanel _rows = new() { Spacing = 2 };
    string _current;
    HashSet<string> _kept;
    readonly bool _narrow, _phone;
    readonly double _rowWidth;
    string _set;

    /// <param name="room">The room inside the popover: the library fits its width, and scrolls its brushes within its height.</param>
    /// <param name="phone">Laid out as a phone's sheet.</param>
    public BrushLibrary(string current, IEnumerable<string> kept, Size room, bool phone = false)
    {
        _current = current;
        _kept = [.. kept];
        _set = BrushSet.Find(current)?.Set ?? BrushSet.Writing;
        _phone = phone;
        _narrow = phone || room.Width < SetsWidth + Gap + RowWidth;
        _rowWidth = _narrow ? Math.Max(240, room.Width) : RowWidth;
        var title = new TextBlock { Text = "Brushes", Classes = { "title" }, Margin = new Thickness(4, 0, 0, 8) };
        if (phone)
        {
            Button Round(string icon, string name)
            {
                var button = new Button { Classes = { "tool" }, MinWidth = 44, MinHeight = 44, Content = new Icon { Shape = icon, Width = 20, Height = 20, Foreground = Brushes.Gray }, VerticalAlignment = VerticalAlignment.Center };
                Avalonia.Automation.AutomationProperties.SetName(button, name);
                return button;
            }
            Button back = Round("chevron-left", "Back to the Pen"), close = Round("close", "Close Brushes");
            back.Click += (_, _) => BackRequested?.Invoke(this, EventArgs.Empty);
            close.Click += (_, _) => BackRequested?.Invoke(this, EventArgs.Empty);
            DockPanel.SetDock(back, Dock.Left);
            DockPanel.SetDock(close, Dock.Right);
            title.Margin = new Thickness(6, 0, 0, 0);
            title.VerticalAlignment = VerticalAlignment.Center;
            var head = new DockPanel { Margin = new Thickness(-6, -6, -6, 6), Children = { back, close, title } };
            // One row of sets, scrolling sideways: wrapped onto two lines, the last set sat alone under the others.
            _sets = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            var setsRow = new ScrollViewer
            {
                Content = _sets, Margin = new Thickness(0, 0, 0, 10),
                HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Hidden,
                VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            };
            _rows.Spacing = 6;
            var brushes = new ScrollViewer { Content = _rows, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled, AllowAutoHide = true };
            DockPanel.SetDock(head, Dock.Top);
            DockPanel.SetDock(setsRow, Dock.Top);
            Content = new DockPanel { Width = _rowWidth, Height = Math.Max(200, room.Height), Children = { head, setsRow, brushes } };
        }
        else if (_narrow)
        {
            // The sets in a row above the brushes; the popover scrolls the whole when it is taller than the room.
            _sets = new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 4, LineSpacing = 4, Margin = new Thickness(0, 0, 0, 8) };
            Content = new StackPanel { Width = _rowWidth, Children = { title, _sets, _rows } };
        }
        else
        {
            _sets = new StackPanel { Spacing = 2, Width = SetsWidth };
            Content = new StackPanel
            {
                Children =
                {
                    title,
                    new StackPanel
                    {
                        Orientation = Orientation.Horizontal,
                        Spacing = Gap,
                        Children =
                        {
                            _sets,
                            new ScrollViewer
                            {
                                Content = _rows, Height = Math.Clamp(room.Height - 50, 100, 420), Width = RowWidth,
                                HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
                            },
                        },
                    },
                },
            };
        }
        BuildSets();
        BuildRows();
    }

    /// <summary>
    /// A library kept between openings shown again: the pen's brush chosen, the kept pens' brushes starred, and the
    /// brush's own set in front. Its rows are made again only when the set or its brushes changed.
    /// </summary>
    public void Show(string current, IEnumerable<string> kept)
    {
        _current = current;
        _kept = [.. kept];
        string set = BrushSet.Find(current)?.Set ?? _set;
        bool rebuilt = set != _set || !_rowsOf.SequenceEqual(BrushSet.Library.Where(b => b.Set == set).Select(b => b.Id));
        _set = set;
        foreach (Button chip in _sets.Children.OfType<Button>())
        {
            bool chosen = Equals(chip.Tag, set);
            chip.Classes.Set("chosen", chosen);
            if (_phone) chip.BorderThickness = new Thickness(chosen ? 0 : 1);
        }
        if (rebuilt)
        {
            BuildRows();
            return;
        }
        foreach (Button row in _rows.Children.OfType<Button>())
        {
            if (row.Tag is not BrushInfo brush) continue;
            row.Classes.Set("chosen", brush.Id == _current);
            if (_stars.TryGetValue(row, out Icon? star)) star.IsVisible = _kept.Contains(brush.Id);
        }
    }

    readonly Dictionary<Button, Icon> _stars = [];
    // The brushes the rows are of (or will be, while a phone's rows are still being made).
    List<string> _rowsOf = [];
    int _making;

    /// <summary>A brush was picked.</summary>
    public event EventHandler<BrushInfo>? Picked;

    /// <summary>A phone's rows, made a few at a time, are all there.</summary>
    public event EventHandler? Made;

    /// <summary>A phone's back or close button was pressed: back to the pen's settings.</summary>
    public event EventHandler? BackRequested;

    void BuildSets()
    {
        _sets.Children.Clear();
        foreach (string set in BrushSet.Sets)
        {
            int count = BrushSet.Library.Count(b => b.Set == set);
            var button = new Button
            {
                Classes = { "segment" },
                HorizontalAlignment = _narrow ? HorizontalAlignment.Left : HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Content = _narrow
                    ? new TextBlock { Text = set, VerticalAlignment = VerticalAlignment.Center }
                    : new DockPanel
                    {
                        Children =
                        {
                            new TextBlock { Text = count.ToString(), Classes = { "caps" }, [DockPanel.DockProperty] = Dock.Right, VerticalAlignment = VerticalAlignment.Center },
                            new TextBlock { Text = set, VerticalAlignment = VerticalAlignment.Center },
                        },
                    },
            };
            button.Classes.Set("chosen", set == _set);
            if (_phone)
            {
                // Chips a finger can hit: the unchosen ones outlined, so they read as buttons.
                button.MinHeight = 40;
                button.Padding = new Thickness(16, 0);
                button.CornerRadius = new CornerRadius(20);
                button.BorderThickness = new Thickness(set == _set ? 0 : 1);
            }
            Avalonia.Automation.AutomationProperties.SetName(button, set);
            button.Tag = set;
            button.Click += (_, _) =>
            {
                _set = set;
                // The same buttons, marked again: made afresh, the one just tapped was gone and the keys with it, so
                // Android's Back then went past the library to the document and closed that.
                foreach (Button other in _sets.Children.OfType<Button>())
                {
                    bool chosen = Equals(other.Tag, set);
                    other.Classes.Set("chosen", chosen);
                    if (_phone) other.BorderThickness = new Thickness(chosen ? 0 : 1);
                }
                BuildRows();
            };
            _sets.Children.Add(button);
            if (_phone && set == _set) Avalonia.Threading.Dispatcher.UIThread.Post(button.BringIntoView, Avalonia.Threading.DispatcherPriority.Loaded);
        }
    }

    void BuildRows()
    {
        _rows.Children.Clear();
        _stars.Clear();
        List<BrushInfo> brushes = [.. BrushSet.Library.Where(b => b.Set == _set)];
        _rowsOf = [.. brushes.Select(b => b.Id)];
        int making = ++_making;
        if (!_phone)
        {
            foreach (BrushInfo brush in brushes) AddRow(brush);
            return;
        }
        // On a phone a row at a time, between frames: a set's sixteen rows made at once held the screen for a
        // fifth of a second (on a fast computer's emulator), as the sheet opened or just behind the pen's settings.
        void More(int from)
        {
            if (making != _making) return;
            if (from < brushes.Count) AddRow(brushes[from]);
            if (from + 1 < brushes.Count) Avalonia.Threading.Dispatcher.UIThread.Post(() => More(from + 1), Avalonia.Threading.DispatcherPriority.Background);
            else Made?.Invoke(this, EventArgs.Empty);
        }
        More(0);
    }

    void AddRow(BrushInfo brush)
    {
        double scale = Math.Max(1, TopLevel.GetTopLevel(this)?.RenderScaling ?? 2);
        var star = new Icon { Shape = "star", Width = 12, Height = 12, IsVisible = _kept.Contains(brush.Id), Foreground = Brushes.Goldenrod };
        var name = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 6,
                    Children =
                    {
                        new TextBlock { Text = brush.Name, FontWeight = FontWeight.Medium },
                        star,
                    },
                },
                new TextBlock
                {
                    Text = BrushSet.IsOwn(brush.Id) ? "Yours" : brush.About, Classes = { "small" }, Opacity = 0.7,
                    TextTrimming = _phone ? TextTrimming.None : TextTrimming.CharacterEllipsis, TextWrapping = _phone ? TextWrapping.Wrap : TextWrapping.NoWrap,
                },
            },
        };
        // On paper, as the stroke will be on the page.
        Image stroke = Preview(brush, scale);
        var paper = new Border { Background = Brushes.White, CornerRadius = new CornerRadius(10), Child = stroke };
        Control content;
        if (_narrow)
        {
            // The stroke under the name, as wide as the card allows (drawn at its usual size, scaled to fit).
            stroke.Width = _phone ? _rowWidth - 32 : Math.Min(PreviewWidth, _rowWidth - 24);
            stroke.Height = PreviewHeight * stroke.Width / PreviewWidth;
            stroke.Stretch = Stretch.Uniform;
            paper.HorizontalAlignment = HorizontalAlignment.Left;
            paper.Margin = new Thickness(0, _phone ? 8 : 6, 0, 0);
            content = new StackPanel { Children = { name, paper } };
        }
        else
        {
            name.Width = RowWidth - PreviewWidth - 40;
            DockPanel.SetDock(name, Dock.Left);
            content = new DockPanel { Children = { name, paper } };
        }
        var row = new Button
        {
            Classes = { "segment" },
            CornerRadius = new CornerRadius(_phone ? 18 : 14),
            Padding = _phone ? new Thickness(16, 12) : new Thickness(12, 6),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Content = content,
        };
        row.Classes.Set("chosen", brush.Id == _current);
        row.Tag = brush;
        _stars[row] = star;
        Avalonia.Automation.AutomationProperties.SetName(row, brush.Name);
        row.Click += (_, _) => Picked?.Invoke(this, brush);
        _rows.Children.Add(row);
    }

    // Each brush's preview, made on a worker and kept: sixteen drawn on the screen's thread held the library's opening
    // up 80 to 130 ms. A brush changed in Brush Studio is a new one, so it is drawn again.
    static readonly Dictionary<(BrushInfo Brush, double Scale), Task<Avalonia.Media.Imaging.Bitmap>> Previews = [];

    static Image Preview(BrushInfo brush, double scale)
    {
        var image = new Image { Width = PreviewWidth, Height = PreviewHeight };
        if (!Previews.TryGetValue((brush, scale), out var made) || made.IsFaulted)
            Previews[(brush, scale)] = made = Task.Run(() => BrushPreview.Render(brush, brush.Feel, PreviewColour(brush),
                brush.Width * (brush.Set == BrushSet.Writing ? 1.3f : 1), brush.Opacity, PreviewWidth, PreviewHeight, scale));
        Show(image, made);
        return image;
    }

    static async void Show(Image image, Task<Avalonia.Media.Imaging.Bitmap> made)
    {
        try { image.Source = await made; }
        catch (Exception ex) { Shared.ActivityLog.Error("brush preview", ex); }
    }

    /// <summary>Each brush in a colour that shows it off, as Procreate's library does.</summary>
    static int PreviewColour(BrushInfo brush) => unchecked((int)(brush.Id switch
    {
        "highlighter" => 0xFFF4D35E,
        "watercolour" => 0xFF3F78B5,
        "gouache" => 0xFFC2671C,
        "crayon" => 0xFF2F7A4F,
        "air" => 0xFF7B4FA0,
        "spray" => 0xFFB23A2E,
        "inkbrush" or "charcoal" => 0xFF1A1A1A,
        _ => 0xFF1F2A44,
    }));
}
