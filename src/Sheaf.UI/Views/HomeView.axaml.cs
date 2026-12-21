using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Data.Converters;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using Sheaf.UI.Editor;
using Sheaf.UI.Theme;

namespace Sheaf.UI.Views;

/// <summary>A file on Home's Recent list.</summary>
public sealed record RecentItem(string Path, string Name, string Folder, string When)
{
    /// <summary>The card's small line: where it is and when it was opened, in gallery capitals.</summary>
    public string Where => $"{Folder} · {When}".ToUpper(System.Globalization.CultureInfo.CurrentCulture);
}

/// <summary>
/// Home: the notebook library (shelves, then notebooks) and the files opened lately. On a wide screen a sidebar
/// chooses between Home, every notebook, Recent and each shelf; search finds notebooks and files by name.
/// </summary>
public partial class HomeView : UserControl
{
    public static readonly IValueConverter IsNotebook = new FuncValueConverter<LibraryItem.Kinds, bool>(kind => kind == LibraryItem.Kinds.Notebook);
    public static readonly IValueConverter IsNotNotebook = new FuncValueConverter<LibraryItem.Kinds, bool>(kind => kind != LibraryItem.Kinds.Notebook);
    public static readonly IValueConverter Capitals = new FuncValueConverter<string, string>(text => text?.ToUpper(System.Globalization.CultureInfo.CurrentCulture) ?? "");

    /// <summary>What Home is showing: the usual page, every notebook, all recent files, one shelf, or what a search found.</summary>
    enum Showing { Home, AllNotebooks, Recent, Shelf, Search }

    const int RecentOnHome = 8, RecentAll = 40;

    /// <summary>How many rows of the shelf Home shows until Show More, as 1.2 does.</summary>
    const int RowsOnHome = 2;

    Showing _showing = Showing.Home;
    string? _shelf;
    bool _expanded;
    WidthClass _width = WidthClass.Expanded;
    bool _windowed;

    public HomeView()
    {
        InitializeComponent();
        // New offers a notebook (onto the shelf or into the folder in view), a PDF or an image.
        NewButton.Click += (_, _) => ShowNewMenu(NewButton, up: false);
        PillNew.Click += (_, _) => ShowNewMenu(PillNew, up: true);
        FirstNotebook.Click += (_, _) => NewNotebookRequested?.Invoke(this, ShelfInView);
        NewHereButton.Click += (_, _) => NewNotebookRequested?.Invoke(this, ShelfInView);
        OpenButton.Click += async (_, _) => await PickPdfAsync();
        NewImageButton.Click += (_, _) => NewImageRequested?.Invoke(this, EventArgs.Empty);
        PillOpen.Click += async (_, _) => await PickPdfAsync();
        ShelfBack.Click += (_, _) => GoUp();
        // Only the shelf's rows change: the cells past two rows are already made.
        MoreNotebooks.Click += (_, _) =>
        {
            _expanded = !_expanded;
            if (Notebooks.ItemsPanelRoot is Controls.ShelfPanel panel) panel.MaxRows = ShelfRows;
        };
        NewShelfButton.Click += async (_, _) => await NewShelfAsync();
        NavHome.Click += (_, _) => Show(Showing.Home);
        NavNotebooks.Click += (_, _) => Show(Showing.AllNotebooks);
        NavRecent.Click += (_, _) => Show(Showing.Recent);
        ShowAllRecent.Click += (_, _) => Show(Showing.Recent);
        SideSettings.Click += (_, _) => SettingsRequested?.Invoke(this, EventArgs.Empty);
        SettingsButton.Click += (_, _) => SettingsRequested?.Invoke(this, EventArgs.Empty);
        ThemeButton.Click += (_, _) => ToggleTheme();
        SearchButton.Click += (_, _) => ToggleSearch();
        Search.TextChanged += (_, _) => Show(string.IsNullOrWhiteSpace(Search.Text) ? (_showing == Showing.Search ? Showing.Home : _showing) : Showing.Search);
        Search.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            Search.Text = "";
            e.Handled = true;
        };
        Palettes.Changed += (_, _) => Paint();
        InitLibrary();
        // A new press starts afresh: a long press's swallowed lift was another press's.
        AddHandler(PointerPressedEvent, (_, _) => _swallowClick = false, RoutingStrategies.Tunnel);
        Paint();
        Reload();
    }

    /// <summary>New Notebook was pressed; the folder it goes into (the library's top, a shelf or a folder in one).</summary>
    public event EventHandler<string>? NewNotebookRequested;

    /// <summary>New Image was pressed.</summary>
    public event EventHandler? NewImageRequested;

    /// <summary>New PDF was chosen, with the paper's name and size in points.</summary>
    public event EventHandler<(string Name, float Width, float Height)>? NewPdfRequested;

    /// <summary>Settings was pressed.</summary>
    public event EventHandler? SettingsRequested;

    /// <summary>A notebook or a PDF should open.</summary>
    public event EventHandler<string>? OpenRequested;

    /// <summary>
    /// Where the notebook last opened from Home stood, in this view's coordinates, and its cover colour: the editor
    /// grows out of it. Null for a file opened another way.
    /// </summary>
    public (Rect Bounds, int Cover)? OpenedFrom { get; private set; }

    /// <summary>Nothing to show yet: no notebooks and no recent files (a first run).</summary>
    public bool IsEmpty { get; private set; }

    /// <summary>In a window the bar leaves room at its right end for the window's own buttons.</summary>
    public bool Windowed
    {
        set
        {
            _windowed = value;
            Fit(_width);
        }
    }

    public void Fit(WidthClass width)
    {
        _width = width;
        foreach (WidthClass each in Enum.GetValues<WidthClass>()) Classes.Set(each.ToString().ToLowerInvariant(), each == width);
        bool phone = width == WidthClass.Compact, wide = width == WidthClass.Expanded;
        Sidebar.IsVisible = wide;
        Brand.IsVisible = !wide;
        BrandMark.IsVisible = !phone;
        BrandName.FontSize = phone ? 46 : 25;
        Bar.Height = phone ? 76 : 64;
        BarGrid.Margin = new Thickness(phone ? 20 : wide ? 20 : 24, 0, (phone ? 16 : wide ? 20 : 24) + (_windowed ? 138 : 0), 0);
        OpenButton.IsVisible = NewButton.IsVisible = !phone;
        ActionPill.IsVisible = phone && !_choosing;
        SearchButton.IsVisible = phone;
        ThemeButton.IsVisible = !phone;
        SettingsButton.IsVisible = !wide;
        // A phone's search field sits under the title, shown when asked for; elsewhere it is in the bar.
        Panel searchHome = phone ? PhoneSearch : BarGridSearchSlot;
        if (SearchBox.Parent is Panel from && from != searchHome) from.Children.Remove(SearchBox);
        if (SearchBox.Parent is null) searchHome.Children.Add(SearchBox);
        SearchBox.Width = phone ? double.NaN : width == WidthClass.Medium ? 220 : 300;
        PhoneSearch.IsVisible = phone && (_searchOpen || !string.IsNullOrEmpty(Search.Text));
        if (Notebooks.ItemsPanelRoot is Controls.ShelfPanel shelves)
        {
            if (Ledges.Shelf != shelves)
            {
                shelves.MaxRows = ShelfRows;
                shelves.Arranged += (_, _) => ShowMore(shelves);
            }
            Ledges.Shelf = shelves;
            shelves.Columns = phone ? 3 : 0;
            shelves.Gap = phone ? 14 : 26;
            shelves.LineGap = phone ? 20 : 28;
        }
        Shelf.Margin = new Thickness(phone ? 0 : 14, 0, 0, phone ? 32 : 44);
        ShelfTitle.FontSize = phone ? 26 : 50;
        // A phone has no room for the count beside the title.
        ShelfMeta.IsVisible = !phone;
        ShelfTitle.Classes.Set("display", !phone);
        ShelfTitle.Classes.Set("heading", phone);
    }

    // The bar's search slot: column 1 of the bar's grid.
    Panel BarGridSearchSlot => _barSlot ??= MakeBarSlot();
    Panel? _barSlot;
    bool _searchOpen;

    Panel MakeBarSlot()
    {
        var slot = new Panel { VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center };
        Grid.SetColumn(slot, 1);
        BarGrid.Children.Remove(SearchBox);
        BarGrid.Children.Add(slot);
        return slot;
    }

    void ToggleSearch()
    {
        _searchOpen = !_searchOpen || !string.IsNullOrEmpty(Search.Text);
        if (!_searchOpen) Search.Text = "";
        PhoneSearch.IsVisible = _searchOpen;
        if (_searchOpen) Avalonia.Threading.Dispatcher.UIThread.Post(() => Search.Focus(), Avalonia.Threading.DispatcherPriority.Loaded);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Avalonia.Threading.Dispatcher.UIThread.Post(() => Fit(_width), Avalonia.Threading.DispatcherPriority.Loaded);
    }

    /// <summary>The wall's light: a soft wash from the top left, white by day, a lighter charcoal at night.</summary>
    void Paint()
    {
        bool dark = App.Settings.Theme == ThemeMode.Dark;
        Color glow = dark ? Color.FromRgb(0x1D, 0x1D, 0x21) : Colors.White;
        Wash.Background = new RadialGradientBrush
        {
            Center = new RelativePoint(0.12, -0.12, RelativeUnit.Relative),
            GradientOrigin = new RelativePoint(0.12, -0.12, RelativeUnit.Relative),
            RadiusX = new RelativeScalar(0.75, RelativeUnit.Relative),
            RadiusY = new RelativeScalar(0.75, RelativeUnit.Relative),
            GradientStops = { new GradientStop(glow, 0), new GradientStop(Color.FromArgb(0, glow.R, glow.G, glow.B), 0.62) },
        };
        ThemeIcon.Shape = dark ? "sun" : "moon";
    }

    void ToggleTheme()
    {
        App.Settings.Theme = App.Settings.Theme == ThemeMode.Dark ? ThemeMode.Light : ThemeMode.Dark;
        App.SaveSettings();
        if (Application.Current is { } app) Palettes.Use(app, App.Settings.Theme);
    }

    void Show(Showing showing, string? shelf = null)
    {
        if (showing != Showing.Search && !string.IsNullOrEmpty(Search.Text))
        {
            _showing = showing;
            _shelf = shelf;
            Search.Text = "";
            return;
        }
        _showing = showing;
        _shelf = showing == Showing.Shelf ? shelf : null;
        _expanded = false;
        Reload();
        Scroll.Offset = new Vector(0, 0);
    }

    /// <summary>Out of a folder to the shelf or folder it is in, or out of a shelf (or a list) to Home.</summary>
    void GoUp()
    {
        string root = NotebookLibrary.Root(App.Settings);
        string? up = _showing == Showing.Shelf && _shelf is not null ? Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(_shelf)) : null;
        if (up is not null && !PathsEqual(up, root)) Show(Showing.Shelf, up);
        else Show(Showing.Home);
    }

    /// <summary>Rows of the shelf shown: two on Home until Show More, every one elsewhere.</summary>
    int ShelfRows => _showing == Showing.Home && !_expanded ? RowsOnHome : 0;

    /// <summary>Show More under Home's two rows, saying how many it would add; Show Less once they show.</summary>
    void ShowMore(Controls.ShelfPanel shelves)
    {
        bool shown = _showing == Showing.Home && Shelf.IsVisible && (shelves.Hidden > 0 || _expanded);
        if (MoreNotebooks.IsVisible != shown) MoreNotebooks.IsVisible = shown;
        if (!shown) return;
        string text = _expanded ? "Show Less" : $"Show {shelves.Hidden} More";
        if (MoreText.Text != text) MoreText.Text = text;
        MoreIcon.Shape = _expanded ? "chevron-up" : "chevron-down";
        Avalonia.Automation.AutomationProperties.SetName(MoreNotebooks, _expanded ? "Show Fewer Notebooks" : $"Show {shelves.Hidden} More Notebooks");
    }

    /// <summary>Reads the library and the Recent list again and shows what Home is set to show.</summary>
    public void Reload()
    {
        if (_shelf is not null && !Directory.Exists(_shelf)) (_showing, _shelf) = (Showing.Home, null);
        string root = NotebookLibrary.Root(App.Settings);
        List<LibraryItem> top = LibraryShelf.Items(App.Settings);
        List<LibraryItem> shelves = top.Where(item => item.Kind == LibraryItem.Kinds.Shelf).ToList();
        // Every notebook, those in folders inside shelves too.
        List<LibraryItem> everyNotebook = [.. NotebookLibrary.AllNotebooks(root).Select(info =>
            new LibraryItem(LibraryItem.Kinds.Notebook, info.Path, info.Title, info.Cover, info.Pages, info.Modified))];
        ShelfList.ItemsSource = shelves;
        ShelvesCaption.IsVisible = shelves.Count > 0;
        NotebookCount.Text = everyNotebook.Count.ToString(System.Globalization.CultureInfo.CurrentCulture);

        var history = History.Recent(_showing == Showing.Home ? RecentOnHome + 1 : RecentAll)
            .Select(entry => new RecentItem(entry.Path, Path.GetFileName(entry.Path), LibraryShelf.Where(entry.Path, root, OpenedFiles.Folder), LibraryShelf.Opened(entry.Made)))
            .ToList();
        IsEmpty = everyNotebook.Count == 0 && shelves.Count == 0 && history.Count == 0;

        string query = Search.Text?.Trim() ?? "";
        List<LibraryItem> notebooks;
        List<RecentItem> recent;
        string title, meta;
        switch (_showing)
        {
            case Showing.Search:
                notebooks = everyNotebook.Where(item => item.Title.Contains(query, StringComparison.CurrentCultureIgnoreCase)).ToList();
                recent = History.Recent(RecentAll)
                    .Where(entry => Path.GetFileName(entry.Path).Contains(query, StringComparison.CurrentCultureIgnoreCase))
                    .Select(entry => new RecentItem(entry.Path, Path.GetFileName(entry.Path), LibraryShelf.Where(entry.Path, root, OpenedFiles.Folder), LibraryShelf.Opened(entry.Made)))
                    .ToList();
                title = "Search";
                meta = notebooks.Count + recent.Count == 0 ? "NOTHING FOUND" : Count(notebooks.Count, "NOTEBOOK", "NOTEBOOKS") + " · " + Count(recent.Count, "FILE", "FILES");
                break;
            case Showing.AllNotebooks:
                notebooks = everyNotebook;
                recent = [];
                title = "Notebooks";
                meta = Count(notebooks.Count, "NOTEBOOK", "NOTEBOOKS") + " · ALL SHELVES";
                break;
            case Showing.Recent:
                notebooks = [];
                recent = history;
                title = "Recent";
                meta = Count(recent.Count, "FILE", "FILES");
                break;
            case Showing.Shelf:
                // Its folders, then its notebooks (the way back out is the link by the title).
                notebooks = LibraryShelf.Items(App.Settings, _shelf).Where(item => item.Kind != LibraryItem.Kinds.Up).ToList();
                recent = [];
                title = Path.GetFileName(_shelf!);
                int folders = notebooks.Count(item => item.Kind == LibraryItem.Kinds.Shelf);
                meta = Count(notebooks.Count - folders, "NOTEBOOK", "NOTEBOOKS") + (folders > 0 ? " · " + Count(folders, "FOLDER", "FOLDERS") : "");
                break;
            default:
                notebooks = top;
                recent = history.Take(RecentOnHome).ToList();
                title = "Notebooks";
                meta = Count(everyNotebook.Count, "NOTEBOOK", "NOTEBOOKS") + (shelves.Count > 0 ? " · " + Count(shelves.Count, "SHELF", "SHELVES") : "");
                break;
        }

        if (Notebooks.ItemsPanelRoot is Controls.ShelfPanel panel) panel.MaxRows = ShelfRows;
        Notebooks.ItemsSource = notebooks;
        bool notebooksShown = _showing != Showing.Recent;
        Shelf.IsVisible = notebooksShown && notebooks.Count > 0;
        if (!Shelf.IsVisible || _showing != Showing.Home) MoreNotebooks.IsVisible = false;
        // An empty shelf or folder says what can go on it, as Home with no notebooks does.
        bool inShelf = _showing == Showing.Shelf;
        NoNotebooks.IsVisible = _showing is Showing.Home or Showing.Shelf && notebooks.Count == 0;
        NoNotebooksText.Text = inShelf
            ? "Nothing here yet. Make a notebook here, add a PDF, or carry a notebook onto it from Home."
            : "No notebooks yet. Make one, write in it with a pen or a finger, and it saves itself as you go.";
        ShelfTitle.Text = title;
        ShelfMeta.Text = meta;
        ShelfBack.IsVisible = inShelf;
        string up = inShelf ? Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(_shelf!)) ?? root : root;
        ShelfBackText.Text = PathsEqual(up, root) ? "All Notebooks" : Path.GetFileName(up);
        Avalonia.Automation.AutomationProperties.SetName(ShelfBack, "Back to " + ShelfBackText.Text);
        NewHereButton.IsVisible = inShelf;
        // Shelves at the top; inside a shelf, folders (as deep as wanted).
        NewShelfButton.IsVisible = _showing is Showing.Home or Showing.Shelf;
        NewShelfText.Text = inShelf ? "New Folder" : "New Shelf";
        Avalonia.Automation.AutomationProperties.SetName(NewShelfButton, NewShelfText.Text);
        // Every notebook, from every shelf (the sidebar's Notebooks does the same on a wide screen).
        ShowAllButton.IsVisible = _showing == Showing.Home && shelves.Count > 0;
        AddPdfButton.IsVisible = _showing is Showing.Home or Showing.Shelf;
        SelectButton.IsVisible = notebooksShown && notebooks.Any(item => item.Kind == LibraryItem.Kinds.Notebook);
        if (_choosing && !SelectButton.IsVisible) _choosing = false;
        Avalonia.Threading.Dispatcher.UIThread.Post(ShowChoice, Avalonia.Threading.DispatcherPriority.Loaded);

        Recent.ItemsSource = recent;
        bool recentShown = _showing is Showing.Home or Showing.Recent or Showing.Search;
        Recent.IsVisible = recentShown && recent.Count > 0;
        NoRecent.IsVisible = recentShown && recent.Count == 0 && _showing != Showing.Search && !NoNotebooks.IsVisible;
        // With no notebooks either, the empty shelf says what to do; a heading over nothing would only add a blank.
        // On Home it always shows, for New Image; elsewhere only over something.
        RecentHead.IsVisible = _showing == Showing.Home || (recentShown && _showing != Showing.Recent && recent.Count > 0);
        ShowAllRecent.IsVisible = _showing == Showing.Home && history.Count > RecentOnHome;

        foreach (var (nav, which) in new[] { (NavHome, Showing.Home), (NavNotebooks, Showing.AllNotebooks), (NavRecent, Showing.Recent) })
            nav.Classes.Set("on", _showing == which);
        foreach (Button row in ShelfList.GetRealizedContainers().OfType<ContentPresenter>().Select(p => p.Child).OfType<Button>())
            row.Classes.Set("on", _showing == Showing.Shelf && row.Tag is LibraryItem item && _shelf is not null && Inside(_shelf, item.Path));
    }

    /// <summary>Whether this click is the lift of a long press that opened a menu (and so does nothing more).</summary>
    bool TakeSwallowed()
    {
        bool swallowed = _swallowClick;
        _swallowClick = false;
        return swallowed;
    }

    static string Count(int n, string one, string many) => $"{n} {(n == 1 ? one : many)}";

    void OnTileClick(object? sender, RoutedEventArgs e)
    {
        if (TakeSwallowed() || (sender as Control)?.Tag is not LibraryItem item || ChooseTile(item)) return;
        switch (item.Kind)
        {
            case LibraryItem.Kinds.Shelf: Show(Showing.Shelf, item.Path); break;
            case LibraryItem.Kinds.Up: GoUp(); break;
            default: Open(item.Path, sender as Control, item.Cover); break;
        }
    }

    void OnShelfClick(object? sender, RoutedEventArgs e)
    {
        if (!TakeSwallowed() && (sender as Control)?.Tag is LibraryItem item) Show(Showing.Shelf, item.Path);
    }

    /// <summary>Opens a notebook, remembering where its cover stood so the editor can grow out of it.</summary>
    void Open(string path, Control? tile, int? cover)
    {
        OpenedFrom = null;
        if (tile?.GetVisualDescendants().OfType<Controls.NotebookCover>().FirstOrDefault() is { } board && cover is { } argb &&
            board.TranslatePoint(new Point(0, 0), this) is { } at)
            OpenedFrom = (new Rect(at, board.Bounds.Size), argb);
        OpenRequested?.Invoke(this, path);
    }

    /// <summary>Where a notebook's cover stands now, in this view's coordinates, and its pigment; null when it isn't in view.</summary>
    public (Rect Bounds, int Cover)? CoverOf(string path)
    {
        // A blank image never saved anywhere has no file, so no cover.
        if (string.IsNullOrEmpty(path)) return null;
        foreach (Button tile in Notebooks.GetVisualDescendants().OfType<Button>())
            if (tile.Tag is LibraryItem { Kind: LibraryItem.Kinds.Notebook } item && PathsEqual(item.Path, path) &&
                tile.GetVisualDescendants().OfType<Controls.NotebookCover>().FirstOrDefault() is { } board &&
                board.TranslatePoint(new Point(0, 0), this) is { } at)
            {
                var bounds = new Rect(at, board.Bounds.Size);
                return new Rect(Bounds.Size).Intersects(bounds) ? (bounds, item.Cover) : null;
            }
        return null;
    }

    /// <summary>Asks the questions Home needs (a name, a yes); set by the main view.</summary>
    public PromptSheet? Prompt { get; set; }

    // Menus on notebooks, shelves and recent files: right-click, or a long press on a touch screen.

    void OnTileMenu(object? sender, ContextRequestedEventArgs e)
    {
        if ((sender as Control)?.Tag is not LibraryItem item || item.Kind == LibraryItem.Kinds.Up) return;
        e.Handled = true;
        // A finger or pen held on a cover picks it up to carry (Library); its menu is the three dots by its name. A
        // right click, the menu key, and a hold on a shelf's row in the sidebar still open it here.
        if (_pressDevice != PointerType.Mouse && sender is Button tile && tile.Classes.Contains("tile") && e.TryGetPosition(tile, out _)) return;
        ShowMenu(TileMenu(item, (Control)sender!), (Control)sender!, e);
    }

    /// <summary>The three dots beside a notebook's or shelf's name: its menu, dropping from them.</summary>
    void OnTileMore(object? sender, RoutedEventArgs e)
    {
        // The cover's own click mustn't follow (the dots sit inside its button).
        e.Handled = true;
        if (sender is not Button dots || dots.FindAncestorOfType<Button>() is not { Tag: LibraryItem item } tile || item.Kind == LibraryItem.Kinds.Up) return;
        ShowMenu(TileMenu(item, tile), dots, null);
    }

    /// <summary>What can be done with a notebook, or with a shelf or folder.</summary>
    List<MenuChoice> TileMenu(LibraryItem item, Control sender)
    {
        List<MenuChoice> items;
        if (item.Kind == LibraryItem.Kinds.Notebook)
        {
            string root = NotebookLibrary.Root(App.Settings), here = Path.GetDirectoryName(item.Path) ?? root;
            // Every shelf and every folder inside one, the one it is in ticked.
            List<MenuChoice> shelves = [.. NotebookLibrary.Folders(root).Select(folder => new MenuChoice(LibraryShelf.FolderName(root, folder), null,
                PathsEqual(here, folder), () => Try("moving a notebook", () => NotebookLibrary.Move(item.Path, folder))))];
            items =
            [
                new("Open", "book", false, () => Open(item.Path, sender, item.Cover)),
                new("Rename…", "edit-text", false, () => _ = RenameNotebookAsync(item)),
                new("Cover Colour", "paint", Sub: [.. LibraryShelf.Covers.Select(c => new MenuChoice(c.Name, null, c.Argb == item.Cover,
                    () => Try("changing a cover", () => NotebookLibrary.SetCover(item.Path, c.Argb))))]),
                new("Move To", "folder", Sub: shelves),
                new("-"),
                new("Delete…", "trash", false, () => _ = DeleteAsync(item)),
            ];
        }
        else
            items =
            [
                new("Open", "folder", false, () => Show(Showing.Shelf, item.Path)),
                new("Rename…", "edit-text", false, () => _ = RenameShelfAsync(item)),
                new("New Notebook Here…", "plus", false, () => NewNotebookRequested?.Invoke(this, item.Path)),
                new("-"),
                new("Delete…", "trash", false, () => _ = DeleteAsync(item)),
            ];
        return items;
    }

    void OnRecentMenu(object? sender, ContextRequestedEventArgs e)
    {
        if ((sender as Control)?.Tag is not RecentItem item) return;
        e.Handled = true;
        ShowMenu(
        [
            new("Open", "file", false, () => OpenRequested?.Invoke(this, item.Path)),
            new("Remove from Recent", "close", false, () =>
            {
                History.Remove(History.Entries.Where(entry => PathsEqual(entry.Path, item.Path)).ToList());
                Reload();
            }),
        ], (Control)sender!, e);
    }

    // A long press opens the menu while the finger is still down; its lift would else open the notebook as well.
    bool _swallowClick;

    /// <summary>
    /// A menu as the platform has them: on Android a popover whose submenus slide in place, opened beside what was held,
    /// with a tick felt in the hand; on Windows a menu at the pointer with submenus beside.
    /// </summary>
    /// <param name="e">The hold or right click that asked for it; null when a button did (the three dots).</param>
    void ShowMenu(IReadOnlyList<MenuChoice> items, Control target, ContextRequestedEventArgs? e)
    {
        if (SlideMenu.InUse)
        {
            // A hold's lift would else press what is under the finger; a button's tap has already been and gone.
            _swallowClick = e is not null;
            if (e is not null) Haptics.Tick();
            Flyout popover = SlideMenu.Popover(items, e is null ? PlacementMode.BottomEdgeAlignedRight : PlacementMode.BottomEdgeAlignedLeft, 4,
                Math.Max(220, Bounds.Width - 38), Math.Max(200, Bounds.Height - 24));
            if (e is null) PopoverMotion.Attach(popover, () => (popover.Content as Control)?.FindAncestorOfType<FlyoutPresenter>(), fromBottom: false);
            _tileMenu = popover;
            popover.ShowAt(target);
            return;
        }
        var menu = new MenuFlyout();
        _tileMenu = menu;
        foreach (object item in EditorView.MenuItems(items)) menu.Items.Add(item);
        if (e is null)
        {
            // From the dots: dropping from them and settling, as New's menu does from its button.
            menu.Placement = PlacementMode.BottomEdgeAlignedLeft;
            menu.VerticalOffset = 4;
            PopoverMotion.Attach(menu, () => menu.Items.OfType<Control>().FirstOrDefault()?.FindAncestorOfType<MenuFlyoutPresenter>(), fromBottom: false);
            menu.ShowAt(target);
        }
        else if (e.TryGetPosition(target, out _)) menu.ShowAt(target, showAtPointer: true);
        else menu.ShowAt(target);
    }

    /// <summary>
    /// New's menu: a notebook, a PDF of a paper size (the usual one where you live first) or an image. It drops from the
    /// bar's button (rises from the phone's pill) and settles, as the editor's menus do; on touch screens it is the
    /// sliding menu.
    /// </summary>
    void ShowNewMenu(Control from, bool up)
    {
        IReadOnlyList<MenuChoice> items =
        [
            new("New Notebook…", "book", false, () => NewNotebookRequested?.Invoke(this, ShelfInView)),
            new("New PDF", "file-plus", Sub: [.. Shared.Editing.BlankDocuments.Papers().Select(paper => new MenuChoice(paper.Name, null, false, () => NewPdfRequested?.Invoke(this, paper)))]),
            new("New Image…", "image", false, () => NewImageRequested?.Invoke(this, EventArgs.Empty)),
        ];
        PlacementMode placement = up ? PlacementMode.Top : PlacementMode.BottomEdgeAlignedRight;
        Avalonia.Controls.Primitives.PopupFlyoutBase menu;
        Func<Control?> surface;
        if (SlideMenu.InUse)
        {
            Flyout popover = SlideMenu.Popover(items, placement, up ? -8 : 8, Math.Max(220, Bounds.Width - 38), Math.Max(200, Bounds.Height - 24));
            menu = popover;
            surface = () => (popover.Content as Control)?.FindAncestorOfType<FlyoutPresenter>();
        }
        else
        {
            var flyout = new MenuFlyout { Placement = placement, VerticalOffset = up ? -8 : 8 };
            foreach (object item in EditorView.MenuItems(items)) flyout.Items.Add(item);
            menu = flyout;
            surface = () => flyout.Items.OfType<Control>().FirstOrDefault()?.FindAncestorOfType<MenuFlyoutPresenter>();
        }
        PopoverMotion.Attach(menu, surface, fromBottom: up);
        _tileMenu = menu;
        menu.ShowAt(from);
    }

    static bool PathsEqual(string a, string b) =>
        string.Equals(Path.GetFullPath(a).TrimEnd(Path.DirectorySeparatorChar), Path.GetFullPath(b).TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase);

    /// <summary>Does something to the library; when it can't be done, says why on Home and in the log.</summary>
    void Try(string doing, Action act)
    {
        try { act(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Core.ToolException)
        {
            ActivityLog.Error(doing, ex);
            NoRecent.Text = $"Couldn’t finish {doing}: {ex.Message}";
            NoRecent.IsVisible = true;
        }
        Reload();
    }

    async Task NewShelfAsync()
    {
        if (Prompt is null) return;
        string into = ShelfInView;
        bool folder = _showing == Showing.Shelf;
        string? name = folder
            ? await Prompt.AskAsync("New Folder", $"A folder in {Path.GetFileName(into)} for notebooks that belong together, like one topic.", "Make Folder", "")
            : await Prompt.AskAsync("New Shelf", "A shelf holds notebooks that belong together, like one subject.", "Make Shelf", "");
        if (string.IsNullOrWhiteSpace(name)) return;
        Try(folder ? "making a folder" : "making a shelf", () => NotebookLibrary.NewShelf(into, name.Trim()));
    }

    /// <summary>A shelf at the library's top, or a folder inside one, in words for menus and questions.</summary>
    static string ShelfWord(string path) => LibraryShelf.Depth(NotebookLibrary.Root(App.Settings), path) <= 1 ? "Shelf" : "Folder";

    /// <summary>Whether a path is a folder, or inside it.</summary>
    static bool Inside(string path, string folder)
    {
        string a = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        string b = Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        return a.StartsWith(b, StringComparison.OrdinalIgnoreCase);
    }

    async Task RenameNotebookAsync(LibraryItem item)
    {
        if (Prompt is null || await Prompt.AskAsync("Rename Notebook", null, "Rename", item.Title) is not { } title) return;
        if (string.IsNullOrWhiteSpace(title) || title.Trim() == item.Title) return;
        Try("renaming a notebook", () => NotebookLibrary.Rename(item.Path, title.Trim()));
    }

    async Task RenameShelfAsync(LibraryItem item)
    {
        string word = ShelfWord(item.Path);
        if (Prompt is null || await Prompt.AskAsync("Rename " + word, null, "Rename", item.Title) is not { } name) return;
        if (string.IsNullOrWhiteSpace(name) || name.Trim() == item.Title) return;
        Try("renaming a " + word.ToLowerInvariant(), () => NotebookLibrary.RenameShelf(item.Path, name.Trim()));
    }

    async Task DeleteAsync(LibraryItem item)
    {
        if (Prompt is null) return;
        string word = item.Kind == LibraryItem.Kinds.Shelf ? ShelfWord(item.Path).ToLowerInvariant() : "notebook";
        string what = item.Kind == LibraryItem.Kinds.Shelf
            ? $"The {word} and the {Core.Words.Count(item.Count, "notebook", "notebooks")} {(word == "shelf" ? "on" : "in")} it go to {PlatformFiles.Current.BinName}, from where they can be put back."
            : $"The notebook goes to {PlatformFiles.Current.BinName}, from where it can be put back.";
        if (!await Prompt.ConfirmAsync($"Delete {item.Title}?", what, "Delete", danger: true)) return;
        Try("deleting a " + word, () => NotebookLibrary.Recycle(item.Path));
    }

    void OnRecentClick(object? sender, RoutedEventArgs e)
    {
        if (!TakeSwallowed() && (sender as Control)?.Tag is RecentItem item)
        {
            OpenedFrom = null;
            OpenRequested?.Invoke(this, item.Path);
        }
    }

    async Task PickPdfAsync()
    {
        if (TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage) return;
        var files = await Pickers.OpenFilesAsync(storage, new FilePickerOpenOptions
        {
            Title = "Open",
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType("PDFs and pictures") { Patterns = ["*.pdf", "*.png", "*.jpg", "*.jpeg"], MimeTypes = ["application/pdf", "image/png", "image/jpeg"] },
                new FilePickerFileType("PDF") { Patterns = ["*.pdf"], MimeTypes = ["application/pdf"] },
                new FilePickerFileType("Pictures") { Patterns = ["*.png", "*.jpg", "*.jpeg"], MimeTypes = ["image/png", "image/jpeg"] },
            ],
        });
        if (files.Count == 0) return;
        OpenedFrom = null;
        OpenRequested?.Invoke(this, await OpenedFiles.PathOfAsync(files[0]));
    }
}
