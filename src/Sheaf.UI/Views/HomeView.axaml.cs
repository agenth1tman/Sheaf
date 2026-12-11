using Avalonia.Controls;
using Avalonia.Data.Converters;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;

namespace Sheaf.UI.Views;

/// <summary>A file on Home's Recent list.</summary>
public sealed record RecentItem(string Path, string Name, string Folder, string When);

/// <summary>Home: the notebook library (shelves, then notebooks) and the files opened lately.</summary>
public partial class HomeView : UserControl
{
    public static readonly IValueConverter IsNotebook = new FuncValueConverter<LibraryItem.Kinds, bool>(kind => kind == LibraryItem.Kinds.Notebook);
    public static readonly IValueConverter IsNotNotebook = new FuncValueConverter<LibraryItem.Kinds, bool>(kind => kind != LibraryItem.Kinds.Notebook);
    public static readonly IValueConverter FolderIcon = new FuncValueConverter<LibraryItem.Kinds, string>(kind => kind == LibraryItem.Kinds.Up ? "chevron-left" : "folder");

    string? _shelf;

    public HomeView()
    {
        InitializeComponent();
        NewButton.Click += (_, _) => NewNotebookRequested?.Invoke(this, EventArgs.Empty);
        ShelfBack.Click += (_, _) => OpenShelf(null);
        NewShelfButton.Click += async (_, _) => await NewShelfAsync();
        OpenButton.Click += async (_, _) => await PickPdfAsync();
        Reload();
    }

    /// <summary>New Notebook was pressed.</summary>
    public event EventHandler? NewNotebookRequested;

    /// <summary>A notebook or a PDF should open.</summary>
    public event EventHandler<string>? OpenRequested;

    public void Fit(WidthClass width)
    {
        foreach (WidthClass each in Enum.GetValues<WidthClass>()) Classes.Set(each.ToString().ToLowerInvariant(), each == width);
    }

    /// <summary>Reads the library and the Recent list again.</summary>
    public void Reload()
    {
        if (_shelf is not null && !Directory.Exists(_shelf)) _shelf = null;
        List<LibraryItem> items = LibraryShelf.Items(App.Settings, _shelf);
        Notebooks.ItemsSource = items;
        NoNotebooks.IsVisible = items.Count == 0;
        ShelfTitle.Text = _shelf is null ? "Notebooks" : Path.GetFileName(_shelf);
        ShelfBack.IsVisible = _shelf is not null;
        NewShelfButton.IsVisible = _shelf is null;

        string root = NotebookLibrary.Root(App.Settings);
        var recent = History.Recent(12)
            .Select(entry => new RecentItem(entry.Path, Path.GetFileName(entry.Path), LibraryShelf.Where(entry.Path, root, OpenedFiles.Folder), LibraryShelf.Opened(entry.Made)))
            .ToList();
        Recent.ItemsSource = recent;
        NoRecent.IsVisible = recent.Count == 0;
    }

    void OpenShelf(string? shelf)
    {
        _shelf = shelf;
        Reload();
    }

    void OnTileClick(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.Tag is not LibraryItem item) return;
        switch (item.Kind)
        {
            case LibraryItem.Kinds.Shelf: OpenShelf(item.Path); break;
            case LibraryItem.Kinds.Up: OpenShelf(null); break;
            default: OpenRequested?.Invoke(this, item.Path); break;
        }
    }

    /// <summary>Asks the questions Home needs (a name, a yes); set by the main view.</summary>
    public PromptSheet? Prompt { get; set; }

    // Menus on notebooks, shelves and recent files: right-click, or a long press on a touch screen.

    void OnTileMenu(object? sender, ContextRequestedEventArgs e)
    {
        if ((sender as Control)?.Tag is not LibraryItem item || item.Kind == LibraryItem.Kinds.Up) return;
        e.Handled = true;
        var menu = new MenuFlyout();
        if (item.Kind == LibraryItem.Kinds.Notebook)
        {
            menu.Items.Add(Item("Open", () => OpenRequested?.Invoke(this, item.Path)));
            menu.Items.Add(Item("Rename…", async () => await RenameNotebookAsync(item)));
            var covers = new MenuItem { Header = "Cover Colour" };
            foreach (var (name, argb) in LibraryShelf.Covers)
                covers.Items.Add(Item(name, () => Try("changing a cover", () => NotebookLibrary.SetCover(item.Path, argb)), argb == item.Cover));
            menu.Items.Add(covers);
            var shelves = new MenuItem { Header = "Move to Shelf" };
            string root = NotebookLibrary.Root(App.Settings), here = Path.GetDirectoryName(item.Path) ?? root;
            shelves.Items.Add(Item("No Shelf", () => Try("moving a notebook", () => NotebookLibrary.Move(item.Path, root)), PathsEqual(here, root)));
            foreach (string shelf in NotebookLibrary.Shelves(root))
                shelves.Items.Add(Item(Path.GetFileName(shelf), () => Try("moving a notebook", () => NotebookLibrary.Move(item.Path, shelf)), PathsEqual(here, shelf)));
            menu.Items.Add(shelves);
            menu.Items.Add(new Separator());
            menu.Items.Add(Item("Delete…", async () => await DeleteAsync(item)));
        }
        else
        {
            menu.Items.Add(Item("Open", () => OpenShelf(item.Path)));
            menu.Items.Add(Item("Rename…", async () => await RenameShelfAsync(item)));
            menu.Items.Add(new Separator());
            menu.Items.Add(Item("Delete…", async () => await DeleteAsync(item)));
        }
        menu.ShowAt((Control)sender!);
    }

    void OnRecentMenu(object? sender, ContextRequestedEventArgs e)
    {
        if ((sender as Control)?.Tag is not RecentItem item) return;
        e.Handled = true;
        var menu = new MenuFlyout();
        menu.Items.Add(Item("Open", () => OpenRequested?.Invoke(this, item.Path)));
        menu.Items.Add(Item("Remove from Recent", () =>
        {
            History.Remove(History.Entries.Where(entry => PathsEqual(entry.Path, item.Path)).ToList());
            Reload();
        }));
        menu.ShowAt((Control)sender!);
    }

    static MenuItem Item(string header, Action act, bool chosen = false)
    {
        var item = new MenuItem { Header = header };
        if (chosen) item.Icon = new Controls.Icon { Shape = "check", Width = 14, Height = 14, Foreground = Avalonia.Media.Brushes.Gray };
        item.Click += (_, _) => act();
        return item;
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
        if (!await Prompt.ConfirmAsync($"Delete {item.Title}?", what, "Delete")) return;
        Try(item.Kind == LibraryItem.Kinds.Shelf ? "deleting a shelf" : "deleting a notebook", () => NotebookLibrary.Recycle(item.Path));
    }

    void OnRecentClick(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.Tag is RecentItem item) OpenRequested?.Invoke(this, item.Path);
    }

    async Task PickPdfAsync()
    {
        if (TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage) return;
        var files = await storage.OpenFilePickerAsync(new Avalonia.Platform.Storage.FilePickerOpenOptions
        {
            Title = "Open PDF",
            AllowMultiple = false,
            FileTypeFilter = [new Avalonia.Platform.Storage.FilePickerFileType("PDF") { Patterns = ["*.pdf"], MimeTypes = ["application/pdf"] }],
        });
        if (files.Count > 0) OpenRequested?.Invoke(this, await OpenedFiles.PathOfAsync(files[0]));
    }
}
