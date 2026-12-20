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
/// </summary>
public sealed class BrushLibrary : UserControl
{
    const double RowWidth = 520, PreviewWidth = 330, PreviewHeight = 52;

    readonly StackPanel _sets = new() { Spacing = 2, Width = 168 };
    readonly StackPanel _rows = new() { Spacing = 2 };
    readonly string _current;
    readonly HashSet<string> _kept;
    string _set;

    public BrushLibrary(string current, IEnumerable<string> kept)
    {
        _current = current;
        _kept = [.. kept];
        _set = BrushSet.Find(current)?.Set ?? BrushSet.Writing;
        var title = new TextBlock { Text = "Brushes", Classes = { "title" }, Margin = new Thickness(4, 0, 0, 8) };
        Content = new StackPanel
        {
            Children =
            {
                title,
                new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 12,
                    Children = { _sets, new ScrollViewer { Content = _rows, Height = 420, Width = RowWidth, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled } },
                },
            },
        };
        BuildSets();
        BuildRows();
    }

    /// <summary>A brush was picked.</summary>
    public event EventHandler<BrushInfo>? Picked;

    void BuildSets()
    {
        _sets.Children.Clear();
        foreach (string set in BrushSet.Sets)
        {
            int count = BrushSet.Library.Count(b => b.Set == set);
            var button = new Button
            {
                Classes = { "segment" },
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Content = new DockPanel
                {
                    Children =
                    {
                        new TextBlock { Text = count.ToString(), Classes = { "caps" }, [DockPanel.DockProperty] = Dock.Right, VerticalAlignment = VerticalAlignment.Center },
                        new TextBlock { Text = set, VerticalAlignment = VerticalAlignment.Center },
                    },
                },
            };
            button.Classes.Set("chosen", set == _set);
            Avalonia.Automation.AutomationProperties.SetName(button, set);
            button.Click += (_, _) =>
            {
                _set = set;
                BuildSets();
                BuildRows();
            };
            _sets.Children.Add(button);
        }
    }

    void BuildRows()
    {
        _rows.Children.Clear();
        double scale = Math.Max(1, TopLevel.GetTopLevel(this)?.RenderScaling ?? 2);
        foreach (BrushInfo brush in BrushSet.Library.Where(b => b.Set == _set))
        {
            var row = new Button
            {
                Classes = { "segment" },
                CornerRadius = new CornerRadius(14),
                Padding = new Thickness(12, 6),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Content = new DockPanel
                {
                    Children =
                    {
                        new StackPanel
                        {
                            Width = RowWidth - PreviewWidth - 40,
                            VerticalAlignment = VerticalAlignment.Center,
                            [DockPanel.DockProperty] = Dock.Left,
                            Children =
                            {
                                new StackPanel
                                {
                                    Orientation = Orientation.Horizontal,
                                    Spacing = 6,
                                    Children =
                                    {
                                        new TextBlock { Text = brush.Name, FontWeight = FontWeight.Medium },
                                        new Icon { Shape = "star", Width = 12, Height = 12, IsVisible = _kept.Contains(brush.Id), Foreground = Brushes.Goldenrod },
                                    },
                                },
                                new TextBlock { Text = BrushSet.IsOwn(brush.Id) ? "Yours" : brush.About, Classes = { "small" }, Opacity = 0.7, TextTrimming = TextTrimming.CharacterEllipsis },
                            },
                        },
                        // On paper, as the stroke will be on the page.
                        new Border
                        {
                            Background = Brushes.White,
                            CornerRadius = new CornerRadius(10),
                            Child = Preview(brush, scale),
                        },
                    },
                },
            };
            row.Classes.Set("chosen", brush.Id == _current);
            Avalonia.Automation.AutomationProperties.SetName(row, brush.Name);
            row.Click += (_, _) => Picked?.Invoke(this, brush);
            _rows.Children.Add(row);
        }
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
