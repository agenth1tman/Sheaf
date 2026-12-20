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

    Showing _showing = Showing.Home;
    string? _shelf;
    WidthClass _width = WidthClass.Expanded;
    bool _windowed;

    public HomeView()
    {
        InitializeComponent();
        NewButton.Click += (_, _) => NewNotebookRequested?.Invoke(this, EventArgs.Empty);
        PillNew.Click += (_, _) => NewNotebookRequested?.Invoke(this, EventArgs.Empty);
        FirstNotebook.Click += (_, _) => NewNotebookRequested?.Invoke(this, EventArgs.Empty);
        OpenButton.Click += async (_, _) => await PickPdfAsync();
        NewImageButton.Click += (_, _) => NewImageRequested?.Invoke(this, EventArgs.Empty);
        PillOpen.Click += async (_, _) => await PickPdfAsync();
        ShelfBack.Click += (_, _) => Show(Showing.Home);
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

    /// <summary>New Notebook was pressed.</summary>
    public event EventHandler? NewNotebookRequested;

    /// <summary>New Image was pressed.</summary>
    public event EventHandler? NewImageRequested;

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
        Reload();
        Scroll.Offset = new Vector(0, 0);
    }

    /// <summary>Reads the library and the Recent list again and shows what Home is set to show.</summary>
    public void Reload()
    {
        if (_shelf is not null && !Directory.Exists(_shelf)) (_showing, _shelf) = (Showing.Home, null);
        string root = NotebookLibrary.Root(App.Settings);
        List<LibraryItem> top = LibraryShelf.Items(App.Settings);
        List<LibraryItem> shelves = top.Where(item => item.Kind == LibraryItem.Kinds.Shelf).ToList();
        List<LibraryItem> everyNotebook = [.. top.Where(item => item.Kind == LibraryItem.Kinds.Notebook),
            .. shelves.SelectMany(shelf => LibraryShelf.Items(App.Settings, shelf.Path).Where(item => item.Kind == LibraryItem.Kinds.Notebook))];
        everyNotebook.Sort((a, b) => b.Modified.CompareTo(a.Modified));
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
                notebooks = LibraryShelf.Items(App.Settings, _shelf).Where(item => item.Kind == LibraryItem.Kinds.Notebook).ToList();
                recent = [];
                title = Path.GetFileName(_shelf!);
                meta = Count(notebooks.Count, "NOTEBOOK", "NOTEBOOKS");
                break;
            default:
                notebooks = top;
                recent = history.Take(RecentOnHome).ToList();
                title = "Notebooks";
                meta = Count(everyNotebook.Count, "NOTEBOOK", "NOTEBOOKS") + (shelves.Count > 0 ? " · " + Count(shelves.Count, "SHELF", "SHELVES") : "");
                break;
        }

        Notebooks.ItemsSource = notebooks;
        bool notebooksShown = _showing != Showing.Recent;
        Shelf.IsVisible = notebooksShown && notebooks.Count > 0;
        NoNotebooks.IsVisible = _showing == Showing.Home && notebooks.Count == 0;
        ShelfTitle.Text = title;
        ShelfMeta.Text = meta;
        ShelfBack.IsVisible = _showing == Showing.Shelf;
        NewShelfButton.IsVisible = _showing == Showing.Home;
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
            row.Classes.Set("on", _showing == Showing.Shelf && row.Tag is LibraryItem item && PathsEqual(item.Path, _shelf ?? ""));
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
            case LibraryItem.Kinds.Up: Show(Showing.Home); break;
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
        NoteHeldTile(sender);
        List<MenuChoice> items;
        if (item.Kind == LibraryItem.Kinds.Notebook)
        {
            string root = NotebookLibrary.Root(App.Settings), here = Path.GetDirectoryName(item.Path) ?? root;
            List<MenuChoice> shelves = [new("No Shelf", null, PathsEqual(here, root), () => Try("moving a notebook", () => NotebookLibrary.Move(item.Path, root)))];
            foreach (string shelf in NotebookLibrary.Shelves(root))
                shelves.Add(new(Path.GetFileName(shelf), null, PathsEqual(here, shelf), () => Try("moving a notebook", () => NotebookLibrary.Move(item.Path, shelf))));
            items =
            [
                new("Open", "book", false, () => Open(item.Path, sender as Control, item.Cover)),
                new("Rename…", "edit-text", false, () => _ = RenameNotebookAsync(item)),
                new("Cover Colour", "paint", Sub: [.. LibraryShelf.Covers.Select(c => new MenuChoice(c.Name, null, c.Argb == item.Cover,
                    () => Try("changing a cover", () => NotebookLibrary.SetCover(item.Path, c.Argb))))]),
                new("Move to Shelf", "folder", Sub: shelves),
                new("-"),
                new("Delete…", "trash", false, () => _ = DeleteAsync(item)),
            ];
        }
        else
            items =
            [
                new("Open", "folder", false, () => Show(Showing.Shelf, item.Path)),
                new("Rename…", "edit-text", false, () => _ = RenameShelfAsync(item)),
                new("-"),
                new("Delete…", "trash", false, () => _ = DeleteAsync(item)),
            ];
        ShowMenu(items, (Control)sender!, e);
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
    void ShowMenu(IReadOnlyList<MenuChoice> items, Control target, ContextRequestedEventArgs e)
    {
        if (SlideMenu.InUse)
        {
            _swallowClick = true;
            Haptics.Tick();
            Flyout popover = SlideMenu.Popover(items, PlacementMode.BottomEdgeAlignedLeft, 4, Math.Max(220, Bounds.Width - 38), Math.Max(200, Bounds.Height - 24));
            _tileMenu = popover;
            popover.ShowAt(target);
            return;
        }
        var menu = new MenuFlyout();
        _tileMenu = menu;
        foreach (object item in EditorView.MenuItems(items)) menu.Items.Add(item);
        if (e.TryGetPosition(target, out _)) menu.ShowAt(target, showAtPointer: true);
        else menu.ShowAt(target);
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
        if (Prompt is null || await Prompt.AskAsync("New Shelf", "A shelf holds notebooks that belong together, like one subject.", "Make Shelf", "") is not { } name) return;
        if (string.IsNullOrWhiteSpace(name)) return;
        Try("making a shelf", () => NotebookLibrary.NewShelf(NotebookLibrary.Root(App.Settings), name.Trim()));
    }

    async Task RenameNotebookAsync(LibraryItem item)
    {
        if (Prompt is null || await Prompt.AskAsync("Rename Notebook", null, "Rename", item.Title) is not { } title) return;
        if (string.IsNullOrWhiteSpace(title) || title.Trim() == item.Title) return;
        Try("renaming a notebook", () => NotebookLibrary.Rename(item.Path, title.Trim()));
    }

    async Task RenameShelfAsync(LibraryItem item)
    {
        if (Prompt is null || await Prompt.AskAsync("Rename Shelf", null, "Rename", item.Title) is not { } name) return;
        if (string.IsNullOrWhiteSpace(name) || name.Trim() == item.Title) return;
        Try("renaming a shelf", () => NotebookLibrary.RenameShelf(item.Path, name.Trim()));
    }

    async Task DeleteAsync(LibraryItem item)
    {
        if (Prompt is null) return;
        string what = item.Kind == LibraryItem.Kinds.Shelf
            ? $"The shelf and the {Core.Words.Count(item.Count, "notebook", "notebooks")} on it go to {PlatformFiles.Current.BinName}, from where they can be put back."
            : $"The notebook goes to {PlatformFiles.Current.BinName}, from where it can be put back.";
        if (!await Prompt.ConfirmAsync($"Delete {item.Title}?", what, "Delete", danger: true)) return;
        Try(item.Kind == LibraryItem.Kinds.Shelf ? "deleting a shelf" : "deleting a notebook", () => NotebookLibrary.Recycle(item.Path));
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
