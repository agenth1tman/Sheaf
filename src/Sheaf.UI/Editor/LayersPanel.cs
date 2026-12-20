using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using Sheaf.Core.Editing;
using Sheaf.Shared.Design;
using Sheaf.Shared.Editing;
using Sheaf.UI.Controls;
using Sheaf.UI.Theme;

namespace Sheaf.UI.Editor;

/// <summary>Which tab of the Layers card shows.</summary>
public enum LayersTab { Layers, History, Comments }

/// <summary>
/// The Layers list, the History list and the Comments list, as tabs of one frosted card from the top bar. Layers: the objects of the
/// page in view, top first, groups as headings with their members under them; a tap chooses on the page, the eye
/// hides or shows, the lock locks; a row held and dragged lifts, follows the finger while the others slide aside, and
/// settles into its new place (into a group when let go among its members). History: every step by name, the one
/// shown marked; a tap goes back or forward to it. Comments: every note and mark of the document with its comment,
/// page by page; a tap goes there and chooses it.
/// </summary>
public sealed class LayersPanel : UserControl
{
    readonly PageCanvas _canvas;
    readonly Func<(EditHistory History, EditDocument Document)?> _history;
    readonly bool _touch;
    readonly StackPanel _rows = new();
    readonly ScrollViewer _scroller;
    readonly TextBlock _caption = new() { Classes = { "caps" }, Margin = new Thickness(4, 0, 0, 6) };
    readonly Button _layersTab, _historyTab, _commentsTab;
    LayersTab _tab;
    int _page = -1;
    List<LayerRow> _layers = [];

    /// <summary>A row of the Comments list was tapped twice: its comment is to be written.</summary>
    public event EventHandler<CommentRow>? CommentChosen;

    /// <summary>A row of the History list was tapped: the document goes to that version.</summary>
    public event EventHandler<int>? StepChosen;

    /// <summary>Esc was pressed in the card.</summary>
    public event EventHandler? Escaped;

    double RowHeight => _touch ? 48 : 38;

    public LayersPanel(PageCanvas canvas, Func<(EditHistory, EditDocument)?> history, bool touch, double width, double maxHeight, LayersTab tab = LayersTab.Layers)
    {
        _canvas = canvas;
        _history = history;
        _touch = touch;
        _layersTab = Tab("Layers", "layers", () => Show(LayersTab.Layers));
        _historyTab = Tab("History", "history", () => Show(LayersTab.History));
        _commentsTab = Tab("Comments", "comment", () => Show(LayersTab.Comments));
        var tabs = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Children = { _layersTab, _historyTab, _commentsTab } };
        _scroller = new ScrollViewer
        {
            Content = _rows,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            AllowAutoHide = true,
            MaxHeight = Math.Max(160, maxHeight - 90),
        };
        Content = new StackPanel
        {
            Width = width,
            Spacing = 10,
            Children = { tabs, new StackPanel { Children = { _caption, _scroller } } },
        };
        AddHandler(KeyDownEvent, (_, e) =>
        {
            // While a row is being named, Esc only stops the naming (the field takes it).
            if (e.Key != Key.Escape || _renaming is not null) return;
            e.Handled = true;
            Escaped?.Invoke(this, EventArgs.Empty);
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        // The card keeps the keyboard's focus itself, so Esc still closes it after a row it held was made afresh.
        Focusable = true;
        Show(tab);
    }

    /// <summary>Builds the rows again after something done in the card, keeping the focus in it.</summary>
    void Again()
    {
        bool had = IsKeyboardFocusWithin;
        Refresh();
        if (had && !IsKeyboardFocusWithin) Focus();
    }

    static Button Tab(string name, string icon, Action act)
    {
        var button = new Button
        {
            Classes = { "segment" },
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                Children =
                {
                    new Icon { Shape = icon, Width = 16, Height = 16, Foreground = Brushes.Gray },
                    new TextBlock { Text = name, VerticalAlignment = VerticalAlignment.Center },
                },
            },
        };
        Avalonia.Automation.AutomationProperties.SetName(button, name);
        button.Click += (_, _) => act();
        return button;
    }

    /// <summary>Shows one of the card's tabs.</summary>
    public void Show(LayersTab tab)
    {
        _tab = tab;
        _layersTab.Classes.Set("chosen", tab == LayersTab.Layers);
        _historyTab.Classes.Set("chosen", tab == LayersTab.History);
        _commentsTab.Classes.Set("chosen", tab == LayersTab.Comments);
        Refresh();
    }

    /// <summary>Builds the rows again from the document as it is now (after a change, an undo, a new choice).</summary>
    public void Refresh()
    {
        if (_dragging is not null || _renaming is not null) return;
        switch (_tab)
        {
            case LayersTab.History: ShowHistory(); break;
            case LayersTab.Comments: ShowComments(); break;
            default: ShowLayers(); break;
        }
    }

    // Layers --------------------------------------------------------------------------------------------------------

    void ShowLayers()
    {
        _rows.Children.Clear();
        _names.Clear();
        EditDocument? document = _canvas.Document;
        if (document is null || document.Pages.Count == 0) return;
        _page = _canvas.SelectionPage >= 0 ? _canvas.SelectionPage : _canvas.CurrentPage;
        _caption.Text = $"PAGE {_page + 1}";
        // A folded group shows only its heading.
        _layers = [.. ArrangeLists.Layers(document.Pages[_page]).Where(row => !(row.Depth == 1 && row.Group is { } group && Folded.Contains(group)))];
        if (_layers.Count == 0)
        {
            _rows.Children.Add(new TextBlock { Text = "Nothing on this page yet. What you write, draw or add shows here, the top first.", Classes = { "small", "secondary" }, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(4, 8) });
            return;
        }
        for (int i = 0; i < _layers.Count; i++) _rows.Children.Add(LayerRowView(_layers[i], i));
    }

    Control LayerRowView(LayerRow row, int index)
    {
        IReadOnlyList<PageObject> chosen = _canvas.Selection;
        bool isChosen = row.Members.All(m => chosen.Contains(m)) && _canvas.SelectionPage == _page;
        var name = new TextBlock
        {
            Text = row.Name,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Opacity = row.Hidden ? 0.45 : 1,
            FontWeight = row.IsGroup ? FontWeight.SemiBold : FontWeight.Normal,
        };
        Control icon = new Icon { Shape = row.Icon, Width = 16, Height = 16, Foreground = Brushes.Gray, VerticalAlignment = VerticalAlignment.Center, Opacity = row.Hidden ? 0.45 : 1 };
        // A group's heading has a chevron before its icon that folds its members away and back.
        if (row.IsGroup && row.Group is { } folding)
        {
            bool folded = Folded.Contains(folding);
            Button fold = Toggle(folded ? "chevron-right" : "chevron-down", folded ? $"Unfold {row.Name}" : $"Fold {row.Name}", true, () =>
            {
                if (!Folded.Remove(folding)) Folded.Add(folding);
            });
            fold.Width = fold.Height = _touch ? 36 : 22;
            icon = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, Margin = new Thickness(-6, 0, 0, 0), Children = { fold, icon } };
        }
        Button eye = Toggle(row.Hidden ? "eye-off" : "eye", row.Hidden ? $"Show {row.Name}" : $"Hide {row.Name}", row.Hidden, () =>
            _canvas.ChangeObjects(_page, () => Arranging.SetHidden(row.Members, !row.Hidden)));
        Button lockButton = Toggle(row.Locked ? "lock" : "unlock", row.Locked ? $"Unlock {row.Name}" : $"Lock {row.Name}", row.Locked, () =>
            _canvas.ChangeObjects(_page, () => Arranging.SetLocked(row.Members, !row.Locked)));
        var grid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto,Auto"),
            ColumnSpacing = 8,
            Margin = new Thickness(10 + row.Depth * 18, 0, 4, 0),
            Children = { icon, name, eye, lockButton },
        };
        Grid.SetColumn(name, 1);
        Grid.SetColumn(eye, 2);
        Grid.SetColumn(lockButton, 3);
        var surface = new Border
        {
            Classes = { "layer" },
            Height = RowHeight,
            CornerRadius = new CornerRadius(RowHeight / 2.6),
            Background = isChosen ? Resource("AccentSoft") : Brushes.Transparent,
            Child = grid,
            Tag = index,
            RenderTransform = new TranslateTransform(),
            Cursor = new Cursor(StandardCursorType.Hand),
        };
        Avalonia.Automation.AutomationProperties.SetName(surface, row.IsGroup ? $"{row.Name}, a group" : row.Name);
        surface.PointerPressed += (_, e) => Pressed(surface, index, e);
        _names[index] = (grid, name);
        surface.PointerMoved += (_, e) => Dragged(e);
        surface.PointerReleased += (_, e) => Released(index, e);
        surface.PointerCaptureLost += (_, _) => Lost();
        // The pointer over a row lights it a little, as menu rows do (not under a finger).
        surface.PointerEntered += (_, e) => { if (e.Pointer.Type == PointerType.Mouse && !isChosen && _dragging is null) surface.Background = Resource("Hover"); };
        surface.PointerExited += (_, _) => { if (!isChosen && _dragging is null) surface.Background = Brushes.Transparent; };
        return surface;
    }

    // Each row's grid and name, to put a name field in; and the last tap on a row, for telling a double tap.
    readonly Dictionary<int, (Grid Grid, TextBlock Name)> _names = [];
    long _lastTap;
    int _lastTapRow = -1;

    /// <summary>Groups folded in the Layers list: only their heading shows. Kept while the app runs.</summary>
    static readonly HashSet<Guid> Folded = [];

    // Naming a row: the field that stands in for its name until Enter, a tap elsewhere, or Esc.
    TextBox? _renaming;

    /// <summary>Puts a field in place of a row's name, its text chosen, to type a new name into.</summary>
    void StartRenaming(LayerRow row, Grid grid, TextBlock name)
    {
        if (_renaming is not null) return;
        var field = new TextBox { Text = row.Name, VerticalAlignment = VerticalAlignment.Center, MinHeight = 0, Padding = new Thickness(6, 2), MaxLength = 80 };
        Avalonia.Automation.AutomationProperties.SetName(field, "Layer Name");
        Grid.SetColumn(field, 1);
        grid.Children.Remove(name);
        grid.Children.Add(field);
        _renaming = field;
        bool done = false;
        void Finish(bool keep)
        {
            if (done) return;
            done = true;
            _renaming = null;
            string text = field.Text?.Trim() ?? "";
            if (keep && text != row.Name)
                _canvas.ChangeObjects(_page, () =>
                {
                    // An empty name goes back to what the object is ("Rectangle") or how many a group has.
                    if (row.IsGroup) foreach (PageObject member in row.Members) member.GroupName = text;
                    else row.Item!.Name = text;
                    return true;
                });
            Focus();
            Refresh();
        }
        field.KeyDown += (_, e) =>
        {
            if (e.Key is not (Key.Enter or Key.Escape)) return;
            e.Handled = true;
            Finish(keep: e.Key == Key.Enter);
        };
        field.LostFocus += (_, _) => Finish(keep: true);
        // Once the press that asked for it is done with (it would take the focus on its way).
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            field.Focus();
            field.SelectAll();
        }, Avalonia.Threading.DispatcherPriority.Background);
    }

    static IBrush Resource(string key) =>
        Application.Current?.Resources.TryGetResource(key, null, out object? value) == true && value is IBrush brush ? brush : Brushes.Transparent;

    Button Toggle(string icon, string name, bool on, Action act)
    {
        var button = new Button
        {
            Classes = { "dot" },
            Width = _touch ? 40 : 28,
            Height = _touch ? 40 : 28,
            Content = new Icon { Shape = icon, Width = 15, Height = 15, Foreground = Brushes.Gray, Opacity = on ? 1 : 0.55 },
        };
        ToolTip.SetTip(button, name);
        Avalonia.Automation.AutomationProperties.SetName(button, name);
        button.Click += (_, _) =>
        {
            act();
            Again();
        };
        return button;
    }

    // Choosing and dragging a row ---------------------------------------------------------------------------------------

    // The row pressed and where; once past a little it is a drag, its block (a group heading brings its members)
    // following the pointer.
    Border? _pressed;
    int _pressedIndex;
    double _pressY;
    int[]? _dragging;
    int _target;

    void Pressed(Border surface, int index, PointerPressedEventArgs e)
    {
        if ((e.Source as Visual)?.FindAncestorOfType<Button>(includeSelf: true) is not null) return;
        _pressed = surface;
        _pressedIndex = index;
        _pressY = e.GetPosition(_rows).Y;
        e.Pointer.Capture(surface);
        e.Handled = true;
    }

    /// <summary>The rows that move together with row <paramref name="index"/>: a group's heading and its members, or the row alone.</summary>
    int[] BlockOf(int index)
    {
        if (!_layers[index].IsGroup) return [index];
        int end = index + 1;
        while (end < _layers.Count && _layers[end].Depth == 1) end++;
        return [.. Enumerable.Range(index, end - index)];
    }

    void Dragged(PointerEventArgs e)
    {
        if (_pressed is null) return;
        double dy = e.GetPosition(_rows).Y - _pressY;
        if (_dragging is null)
        {
            if (Math.Abs(dy) < 6) return;
            _dragging = BlockOf(_pressedIndex);
            foreach (int i in _dragging)
            {
                var lifted = (Border)_rows.Children[i];
                lifted.ZIndex = 10;
                lifted.Background = Resource("Raised");
                lifted.BoxShadow = new BoxShadows(new BoxShadow { OffsetY = 6, Blur = 18, Color = Color.FromArgb(70, 0, 0, 0) });
            }
        }
        // The block follows the pointer exactly; the place it would land is where its top is nearest a row's top.
        foreach (int i in _dragging) ((TranslateTransform)_rows.Children[i].RenderTransform!).Y = dy;
        int others = _layers.Count - _dragging.Length;
        int target = Math.Clamp((int)Math.Round(_dragging[0] + dy / RowHeight), 0, others);
        MakeRoom(target);
    }

    /// <summary>The rows not dragged slide to their places with the block at <paramref name="target"/>, on a quick spring.</summary>
    void MakeRoom(int target)
    {
        _target = target;
        int[] block = _dragging!;
        int slot = 0;
        for (int i = 0; i < _layers.Count; i++)
        {
            if (block.Contains(i)) continue;
            if (slot == target) slot += block.Length;
            var row = (Border)_rows.Children[i];
            double y = (slot - i) * RowHeight;
            if (row.RenderTransform is TranslateTransform t && Math.Abs(t.Y - y) > 0.5) Slide(row, y);
            slot++;
        }
    }

    readonly Dictionary<Border, SpringMotion> _slides = [];

    void Slide(Border row, double to)
    {
        var shift = (TranslateTransform)row.RenderTransform!;
        if (Motion.Reduced)
        {
            shift.Y = to;
            return;
        }
        if (!_slides.TryGetValue(row, out SpringMotion? spring))
            _slides[row] = spring = new SpringMotion(row, MotionTokens.Snappy, y => shift.Y = y, shift.Y);
        spring.Target = to;
    }

    void Released(int index, PointerReleasedEventArgs e)
    {
        Border? pressed = _pressed;
        _pressed = null;
        int[]? block = _dragging;
        _dragging = null;
        e.Pointer.Capture(null);
        if (pressed is null) return;
        if (block is null)
        {
            // A second tap on the same row soon after the first names it (a group's heading names the group). Counted
            // here, as the first tap makes the rows afresh and the pointer's own count starts again on a new row.
            long now = Environment.TickCount64;
            if (index == _lastTapRow && now - _lastTap < 500 && _names.TryGetValue(index, out var parts) && index < _layers.Count)
            {
                _lastTapRow = -1;
                StartRenaming(_layers[index], parts.Grid, parts.Name);
                return;
            }
            (_lastTap, _lastTapRow) = (now, index);
            Choose(index);
            return;
        }
        Drop(block, _target, ((TranslateTransform)pressed.RenderTransform!).Y);
    }

    void Lost()
    {
        if (_pressed is null) return;
        _pressed = null;
        if (_dragging is not null)
        {
            _dragging = null;
            _slides.Clear();
            Refresh();
        }
    }

    /// <summary>A tap on a row chooses what it stands for on the page (a group's heading chooses the whole group).</summary>
    void Choose(int index)
    {
        if (index < 0 || index >= _layers.Count) return;
        _canvas.ChooseObjects(_page, _layers[index].Members);
        Focus();
        Refresh();
    }

    /// <summary>
    /// The dragged block let go at <paramref name="target"/> among the other rows: the page is restacked in that order,
    /// and a single object let go among a group's members joins that group (one let go anywhere else leaves its own).
    /// A group never lands inside another group. The block then settles from where it was let go into its place.
    /// </summary>
    void Drop(int[] block, int target, double draggedBy)
    {
        List<LayerRow> others = [.. _layers.Where((_, i) => !block.Contains(i))];
        List<LayerRow> moving = [.. block.Select(i => _layers[i])];
        bool isGroup = moving[0].IsGroup;
        // A group let go between another group's members goes after that group instead.
        if (isGroup)
            while (target > 0 && target < others.Count && others[target].Depth == 1) target++;
        Guid? joins = null;
        if (!isGroup && target < others.Count && others[target].Depth == 1) joins = others[target].Group;
        List<LayerRow> order = [.. others.Take(target), .. moving, .. others.Skip(target)];
        var stack = new List<(PageObject, Guid?)>();
        foreach (LayerRow row in order)
        {
            // A folded group's members have no rows of their own: they go where its heading is.
            if (row.IsGroup && row.Group is { } group && Folded.Contains(group)) stack.AddRange(row.Members.Select(member => (member, (Guid?)group)));
            else if (!row.IsGroup) stack.Add((row.Item!, moving.Contains(row) && !isGroup ? joins : row.Item!.Group));
        }
        double fromTop = block[0] * RowHeight + draggedBy;
        _slides.Clear();
        _canvas.Restack(_page, stack);
        Focus();
        Refresh();
        // Where the block now is, and the spring that brings it there from where the pointer let it go.
        int landed = order.IndexOf(moving[0]);
        double offset = fromTop - landed * RowHeight;
        if (Motion.Reduced || Math.Abs(offset) < 1 || landed < 0) return;
        var rows = Enumerable.Range(landed, moving.Count).Where(i => i < _rows.Children.Count).Select(i => (Border)_rows.Children[i]).ToList();
        foreach (Border row in rows)
        {
            var shift = (TranslateTransform)row.RenderTransform!;
            shift.Y = offset;
            new SpringMotion(row, MotionTokens.Settle, t => shift.Y = offset * (1 - t)) { Target = 1 };
        }
    }

    // History ---------------------------------------------------------------------------------------------------------

    void ShowHistory()
    {
        _rows.Children.Clear();
        _caption.Text = "STEPS";
        if (_history() is not { } now) return;
        var (steps, current) = ArrangeLists.History(now.History, now.Document);
        Control? shown = null;
        for (int i = 0; i < steps.Count; i++)
        {
            int step = i;
            bool isCurrent = i == current, undone = i > current;
            var dot = new Avalonia.Controls.Shapes.Ellipse { Width = 7, Height = 7, Fill = isCurrent ? Resource("Accent") : Brushes.Transparent, VerticalAlignment = VerticalAlignment.Center };
            var text = new TextBlock { Text = steps[i], VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Opacity = undone ? 0.45 : 1 };
            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = 10, Margin = new Thickness(10, 0), Children = { dot, text } };
            Grid.SetColumn(text, 1);
            var row = new Button
            {
                Classes = { "row" },
                Content = grid,
                Height = RowHeight,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Background = isCurrent ? Resource("AccentSoft") : Brushes.Transparent,
            };
            Avalonia.Automation.AutomationProperties.SetName(row, isCurrent ? $"{steps[i]}, shown now" : steps[i]);
            row.Click += (_, _) =>
            {
                StepChosen?.Invoke(this, step);
                Again();
            };
            _rows.Children.Add(row);
            if (isCurrent) shown = row;
        }
        // The step shown now in view, as the newest steps are at the bottom of a long list.
        if (shown is not null) Avalonia.Threading.Dispatcher.UIThread.Post(() => shown.BringIntoView(), Avalonia.Threading.DispatcherPriority.Loaded);
    }

    // Comments ------------------------------------------------------------------------------------------------------

    /// <summary>
    /// Every note and mark of the document, page by page, each with its comment (or what it is) and a swatch of its
    /// colour; a tap goes to it and chooses it, a second tap writes its comment.
    /// </summary>
    void ShowComments()
    {
        _rows.Children.Clear();
        EditDocument? document = _canvas.Document;
        if (document is null) return;
        List<CommentRow> rows = Comments.Rows(document, _canvas.WordsOf);
        _caption.Text = rows.Count == 0 ? "COMMENTS" : rows.Count == 1 ? "1 COMMENT" : $"{rows.Count} COMMENTS";
        if (rows.Count == 0)
        {
            _rows.Children.Add(new TextBlock { Text = "No comments yet. In Comment mode, highlight, underline or strike through words, or put a note anywhere.", Classes = { "small", "secondary" }, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(4, 8) });
            return;
        }
        foreach (CommentRow comment in rows)
        {
            var swatch = new Border { Width = 10, Height = 10, CornerRadius = new CornerRadius(3), VerticalAlignment = VerticalAlignment.Center, Background = new SolidColorBrush(Palettes.ToColor(comment.Item.StrokeColor | unchecked((int)0xFF000000))) };
            var icon = new Icon { Shape = ToolStyles.IconOf(comment.Item), Width = 16, Height = 16, Foreground = Brushes.Gray, VerticalAlignment = VerticalAlignment.Center };
            var title = new TextBlock { Text = comment.Title, TextTrimming = TextTrimming.CharacterEllipsis };
            var detail = new TextBlock { Text = comment.Detail, Classes = { "small", "secondary" }, TextTrimming = TextTrimming.CharacterEllipsis };
            var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { title, detail } };
            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,Auto,*"), ColumnSpacing = 10, Margin = new Thickness(10, 0), Children = { swatch, icon, words } };
            Grid.SetColumn(icon, 1);
            Grid.SetColumn(words, 2);
            bool chosen = _canvas.Selection.Contains(comment.Item);
            var row = new Button
            {
                Classes = { "row" },
                Content = grid,
                Height = _touch ? 58 : 48,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Background = chosen ? Resource("AccentSoft") : Brushes.Transparent,
            };
            Avalonia.Automation.AutomationProperties.SetName(row, $"{comment.Title}, {comment.Detail}");
            row.Click += (_, _) =>
            {
                // Chosen already: a second tap writes its comment.
                if (_canvas.Selection.Contains(comment.Item))
                {
                    CommentChosen?.Invoke(this, comment);
                    return;
                }
                List<PageObject> members = comment.Item.Group is { } group ? [.. document.Pages[comment.Page].Objects.Where(item => item.Group == group)] : [comment.Item];
                _canvas.ChooseObjects(comment.Page, members);
                _canvas.Reveal(comment.Page, comment.Item.Bounds);
                Again();
            };
            _rows.Children.Add(row);
        }
    }
}
