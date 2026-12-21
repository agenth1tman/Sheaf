using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Sheaf.Shared.Design;
using Sheaf.UI.Controls;
using Sheaf.UI.Theme;

namespace Sheaf.UI.Editor;

/// <summary>
/// A menu for fingers (phase 9l-b, as the mock-up's tablet menu): rows 44 high with an icon, a name and a tick, and a
/// chevron on a row that opens a submenu. A submenu slides in place of the menu, with Back at its top, rather than
/// opening beside it out of a finger's reach; the menu's height follows. The slide is one spring over the levels, so a
/// tap on Back mid-way turns it round with the speed it has. With reduced motion the levels only fade.
/// </summary>
/// <remarks>
/// A level is built when it is first slid to, and kept. (All built from the start, the More menu's sixty rows held a
/// phone's screen for most of a second before it opened.) So that it doesn't change width as deeper levels come,
/// the menu is from the start as wide as its widest row will be, worked out from the rows' names. The height is the
/// one thing laid out per frame: a menu is a few rows, and the popup has to grow with it.
/// </remarks>
sealed class SlideMenu : Panel
{
    const double RowHeight = 44;
    static bool _forced;

    /// <summary>Sliding menus are used on Android, or on Windows when a sandbox run says "--slide-menus".</summary>
    public static bool InUse => _forced || OperatingSystem.IsAndroid();

    public static void Force() => _forced = true;

    /// <summary>
    /// A popover holding a sliding menu of <paramref name="items"/>, ready to show: a tap runs its row once the menu has
    /// closed; Esc and Android's Back go back a level before they close it.
    /// </summary>
    public static Flyout Popover(IReadOnlyList<MenuChoice> items, Avalonia.Controls.PlacementMode placement, double offset, double maxWidth, double maxHeight = double.PositiveInfinity)
    {
        var menu = new SlideMenu(items) { MaxWidth = maxWidth };
        var flyout = new Flyout { Content = menu, Placement = placement, VerticalOffset = offset, FlyoutPresenterClasses = { "slide" } };
        menu.Chose += (_, act) =>
        {
            flyout.Hide();
            act();
        };
        // The flyout's presenter closes it when Esc goes down, and the flyout again when it comes up: when the menu went
        // back a level, both are kept from them. Caught on the presenter on the way in and on the menu on the way out,
        // as Android's Back doesn't come down from the window's root.
        bool wentBack = false;
        void Down(object? sender, Avalonia.Input.KeyEventArgs e)
        {
            if (e.Key != Avalonia.Input.Key.Escape || e.Handled) return;
            wentBack = menu.Back();
            e.Handled = wentBack;
        }
        void Up(object? sender, Avalonia.Input.KeyEventArgs e)
        {
            if (e.Key != Avalonia.Input.Key.Escape || !wentBack) return;
            wentBack = false;
            e.Handled = true;
        }
        const Avalonia.Interactivity.RoutingStrategies Both = Avalonia.Interactivity.RoutingStrategies.Tunnel | Avalonia.Interactivity.RoutingStrategies.Bubble;
        menu.AddHandler(KeyDownEvent, Down, Both);
        menu.AddHandler(KeyUpEvent, Up, Both);
        flyout.Opened += (_, _) =>
        {
            if (Avalonia.VisualTree.VisualExtensions.FindAncestorOfType<FlyoutPresenter>(menu) is not { } presenter) return;
            // A long menu with large text on a small screen scrolls inside its popover rather than running off the screen.
            presenter.MaxHeight = maxHeight;
            presenter.AddHandler(KeyDownEvent, Down, Avalonia.Interactivity.RoutingStrategies.Tunnel);
            presenter.AddHandler(KeyUpEvent, Up, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        };
        return flyout;
    }

    readonly Dictionary<IReadOnlyList<MenuChoice>, StackPanel> _levels = [];
    readonly IReadOnlyList<MenuChoice> _items;
    // The widest name among the top level's rows and among every level's, once measured (see WidestRow).
    double _widestRow = -1;
    readonly List<StackPanel> _open = [];
    readonly SpringMotion _slide;
    // Levels slid past on the way back, taken off the stack once the slide has settled there.
    int _keep = 1;

    public SlideMenu(IReadOnlyList<MenuChoice> items)
    {
        ClipToBounds = true;
        MinWidth = 220;
        _slide = new SpringMotion(this, MotionTokens.Settle, _ => Place());
        _items = items;
        _open.Add(Level(items, null));
        Place();
    }

    /// <summary>A row was tapped: what it does, for the menu's owner to run once the menu has closed.</summary>
    public event EventHandler<Action>? Chose;

    /// <summary>How many levels deep the menu is; 0 at its top.</summary>
    public int Depth => _keep - 1;

    /// <summary>Back one level (the Back row, Esc or Android's Back). False at the top, where the menu should close.</summary>
    public bool Back()
    {
        if (_keep <= 1) return false;
        _keep--;
        Go();
        return true;
    }

    StackPanel Level(IReadOnlyList<MenuChoice> items, string? from)
    {
        if (_levels.TryGetValue(items, out StackPanel? built)) return built;
        var level = new StackPanel { VerticalAlignment = VerticalAlignment.Top };
        if (from is not null)
        {
            level.Children.Add(Row("Back", "chevron-left", false, false, () => Back(), back: true));
            level.Children.Add(Line());
        }
        foreach (MenuChoice choice in items)
        {
            if (choice.Name == "-")
            {
                level.Children.Add(Line());
                continue;
            }
            if (choice.Sub is { } sub) level.Children.Add(Row(choice.Name, choice.Icon, false, true, () => Open(Level(sub, choice.Name))));
            else if (choice.Act is { } act)
            {
                Button row = Row(choice.Name, choice.Icon, choice.Chosen, false, () => Chose?.Invoke(this, act));
                row.IsEnabled = !choice.Off;
                level.Children.Add(row);
            }
            // A row with nothing to do says something about the menu, such as why a page has no paper to choose.
            else level.Children.Add(new TextBlock { Text = choice.Name, Classes = { "small", "secondary" }, TextWrapping = TextWrapping.Wrap, MaxWidth = 300, Margin = new Thickness(12, 10) });
        }
        _levels[items] = level;
        // Out of sight until the slide places it (a level built as it is opened would show for a frame where it was made).
        if (from is not null) level.Opacity = 0;
        Children.Add(level);
        return level;
    }

    static Button Row(string name, string? icon, bool chosen, bool sub, Action act, bool back = false)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("28,*,Auto") };
        if (icon is not null)
            grid.Children.Add(new Icon { Shape = icon, Width = 18, Height = 18, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Left });
        // A long name with large text wraps rather than pushing the menu off a phone's screen.
        var text = new TextBlock { Text = name, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 16, 0), [Grid.ColumnProperty] = 1 };
        grid.Children.Add(text);
        string? end = sub ? "chevron-right" : chosen ? "check" : null;
        if (end is not null)
            grid.Children.Add(new Icon { Shape = end, Width = 16, Height = 16, VerticalAlignment = VerticalAlignment.Center, Classes = { end }, [Grid.ColumnProperty] = 2 });
        var row = new Button { Classes = { "row", "slide" }, Content = grid, MinHeight = RowHeight };
        row.Classes.Set("back", back);
        row.Classes.Set("chosen", chosen);
        Avalonia.Automation.AutomationProperties.SetName(row, name);
        row.Click += (_, _) => act();
        return row;
    }

    static Border Line() => new() { Height = 1, Margin = new Thickness(8, 4), Background = Brushes.Gray, Opacity = 0.25 };

    void Open(StackPanel level)
    {
        // A level being slid away from (Back tapped, then another row before it settled) gives up its place.
        _open.RemoveRange(_keep, _open.Count - _keep);
        _open.Add(level);
        _keep = _open.Count;
        Go();
    }

    void Go()
    {
        if (Motion.Reduced)
        {
            _slide.Jump(Depth);
            return;
        }
        _slide.Target = Depth;
    }

    /// <summary>Each level where the slide puts it: the one at the slide's place in view, those before it off to the left, after it off to the right.</summary>
    void Place()
    {
        double at = _slide.Value;
        double width = Bounds.Width;
        foreach (StackPanel level in _levels.Values)
        {
            int index = _open.IndexOf(level);
            bool shown = index >= 0 && Math.Abs(index - at) < 1;
            level.IsHitTestVisible = index == Depth;
            if (Motion.Reduced)
            {
                level.RenderTransform = null;
                Fade(level, index == Depth ? 1 : 0);
                continue;
            }
            level.Transitions = null;
            level.Opacity = shown ? 1 : 0;
            level.RenderTransform = new TranslateTransform(index < 0 ? width : (index - at) * width, 0);
        }
        // Settled back: the levels slid past are no longer on the stack.
        if (!Motion.Reduced && Math.Abs(at - Depth) < 1e-3 && _open.Count > _keep) _open.RemoveRange(_keep, _open.Count - _keep);
        InvalidateMeasure();
    }

    static void Fade(Control level, double to)
    {
        level.Transitions ??= [new Avalonia.Animation.DoubleTransition { Property = OpacityProperty, Duration = MotionTokens.ReducedFade }];
        level.Opacity = to;
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        double width = 0;
        foreach (Control level in Children)
        {
            level.Measure(new Size(availableSize.Width, double.PositiveInfinity));
            width = Math.Max(width, level.DesiredSize.Width);
        }
        return new Size(Math.Min(Math.Max(Math.Max(width, MinWidth), WidestRow()), availableSize.Width), SlidHeight());
    }

    /// <summary>
    /// How wide the widest row of any level will be: the top level's width as built, more by as much as the longest
    /// name below is longer than the top level's longest.
    /// </summary>
    double WidestRow()
    {
        if (_widestRow >= 0) return _widestRow;
        if (_open.Count == 0 || _open[0].DesiredSize.Width <= 0) return 0;
        var face = new Typeface(Avalonia.Controls.Documents.TextElement.GetFontFamily(this));
        double size = Avalonia.Controls.Documents.TextElement.GetFontSize(this);
        double Longest(IReadOnlyList<MenuChoice> items, bool deep)
        {
            double longest = 0;
            foreach (MenuChoice choice in items)
            {
                if (choice.Name == "-") continue;
                // A row that only says something wraps (see Level); the rest are one line.
                if (choice.Sub is not null || choice.Act is not null)
                    longest = Math.Max(longest, new Avalonia.Media.TextFormatting.TextLayout(choice.Name, face, size, null).Width);
                if (deep && choice.Sub is { } sub) longest = Math.Max(longest, Longest(sub, true));
            }
            return longest;
        }
        double top = Longest(_items, false), all = Math.Max(Longest(_items, true), new Avalonia.Media.TextFormatting.TextLayout("Back", face, size, null).Width);
        return _widestRow = _open[0].DesiredSize.Width + Math.Max(0, all - top);
    }

    /// <summary>Between two levels' heights as the slide goes from one to the other.</summary>
    double SlidHeight()
    {
        if (Motion.Reduced) return _open[Depth].DesiredSize.Height;
        double at = Math.Clamp(_slide.Value, 0, _open.Count - 1);
        int low = (int)Math.Floor(at), high = Math.Min(low + 1, _open.Count - 1);
        double share = at - low;
        return _open[low].DesiredSize.Height * (1 - share) + _open[high].DesiredSize.Height * share;
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        foreach (Control level in Children) level.Arrange(new Rect(0, 0, finalSize.Width, level.DesiredSize.Height));
        return finalSize;
    }

    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        // The offsets are measured in the menu's width, known once it is laid out.
        if (e.WidthChanged) Place();
    }
}
