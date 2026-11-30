using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using Sheaf.Core.IO;
using Sheaf.Core.Notes;
using Sheaf.Core.Rendering;
using Sheaf.Platform;
using Sheaf.Shell;
using Sheaf.Tools;
using Sheaf.Ui;
using Sheaf.Ui.Controls;

namespace Sheaf.Pages;

/// <summary>Home: open or scan, the files you worked on last, and every tool by what it does.</summary>
internal sealed class HomePage : TabContent
{
    Surface? _scroller;
    TableLayoutPanel? _startRow, _toolsGrid;
    bool _searchBelow;
    readonly LibraryActions _actions;
    readonly InputBox _search = Make.Input("Find a notebook, a tool or a recent file", maxLength: 60);
    readonly RecentShelf _recent = new() { Anchor = AnchorStyles.Left | AnchorStyles.Right, Margin = new Padding(0, 12, 0, 0) };
    readonly TextLabel _recentHeading = Make.Section("Recent", topSpace: 0);
    // A fixed width, wide enough for "288–293 of 300": a label that sized itself to its text made the whole page lay
    // itself out again at every turn of the row, which showed as a stutter.
    readonly TextLabel _recentPosition = new("", Tone.Tertiary) { Font = AppFonts.Small, AutoSize = false, TextAlign = ContentAlignment.MiddleRight, Margin = new Padding(0, 0, 8, 0) };
    readonly AppButton _newer = new("", ButtonKind.Quiet, "chevron-left") { LogicalHeight = 28, AccessibleName = "Newer Files" };
    readonly AppButton _older = new("", ButtonKind.Quiet, "chevron-right") { LogicalHeight = 28, AccessibleName = "Older Files" };
    readonly ViewSwitch _recentView = new("Recent Files", ShelfView.Row, ShelfView.Grid, ShelfView.List);
    readonly AppButton _allRecent = new("", ButtonKind.Quiet, "expand") { LogicalHeight = 28, AccessibleName = "Show All Recent Files", Margin = Padding.Empty };
    readonly TableLayoutPanel _recentHeader = new()
    {
        ColumnCount = 2, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Dock = DockStyle.Top,
        Margin = new Padding(0, 36, 0, 0), Padding = Padding.Empty,
    };
    readonly NotebookShelf _shelf = new() { Anchor = AnchorStyles.Left | AnchorStyles.Right, Margin = Padding.Empty };
    readonly ViewSwitch _shelfView = new("Notebooks", ShelfView.Row, ShelfView.Grid, ShelfView.List);
    readonly AppButton _allNotebooks = new("", ButtonKind.Quiet, "expand") { LogicalHeight = 28, AccessibleName = "Show All Notebooks", Margin = Padding.Empty };
    // Under the grid or list: the rest of the notebooks or files, or back to the first rows of them.
    readonly AppButton _moreNotebooks = new("", ButtonKind.Quiet, "chevron-down") { LogicalHeight = 28, Margin = new Padding(0, 8, 0, 0) };
    readonly AppButton _moreRecent = new("", ButtonKind.Quiet, "chevron-down") { LogicalHeight = 28, Margin = new Padding(0, 8, 0, 0) };
    readonly AppButton _shelfBack = new("", ButtonKind.Quiet, "chevron-left") { LogicalHeight = 28, Visible = false, Margin = new Padding(8, 0, 0, 0) };
    readonly AppButton _addPdf = new("Add a PDF", ButtonKind.Quiet, "file-plus") { LogicalHeight = 28, Margin = new Padding(0, 0, 4, 0) };
    readonly AppButton _newShelf = new("New Shelf", ButtonKind.Quiet, "folder") { LogicalHeight = 28, Margin = new Padding(0, 0, 4, 0) };
    readonly AppButton _newNotebook = new("New Notebook", ButtonKind.Quiet, "plus") { LogicalHeight = 28, Margin = Padding.Empty };
    readonly TableLayoutPanel _notebooksHeader = new()
    {
        ColumnCount = 2, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Dock = DockStyle.Top,
        Margin = new Padding(0, 36, 0, 0), Padding = Padding.Empty,
    };
    // The shelf in view, or null for the library's top.
    string? _shelfFolder;
    // Pages of notebooks with what's typed in the search box: their text, text boxes and handwriting.
    readonly NoteResults _noteResults = new() { Anchor = AnchorStyles.Left | AnchorStyles.Right, Margin = new Padding(0, 8, 0, 0), Visible = false };
    readonly TextLabel _noteResultsHeading = Make.Section("In Your Notebooks", topSpace: 28);
    CancellationTokenSource? _noteSearch;
    readonly List<ToolRow> _toolRows = [];
    readonly List<(TextLabel Heading, Control Column)> _groups = [];
    readonly TextLabel _noMatch = Make.Line("", Tone.Tertiary);

    /// <summary>Takes the keyboard focus when it leaves the search box, so the box can be left without tabbing.</summary>
    readonly Control _focusSink = new() { Size = Size.Empty, TabStop = false, AccessibleName = "Home", AccessibleRole = AccessibleRole.Pane };

    public HomePage(IShell shell) : base(shell)
    {
        _actions = new LibraryActions(this, shell);
        SuspendLayout();
        var scroller = new Surface { Dock = DockStyle.Fill, AutoScroll = true, Padding = new Padding(64, 36, 64, 40) };
        _scroller = scroller;
        var content = Make.Stack(BuildStartRow(), Make.Hint("Drop PDFs, images or Office files anywhere in this window to open them."),
            _noteResultsHeading, _noteResults, BuildNotebooksHeader(), _shelf, _moreNotebooks, _recentHeader, _recent, _moreRecent, Make.Section("Tools", topSpace: 36), BuildTools(), _noMatch);
        content.Dock = DockStyle.Top;
        scroller.Controls.Add(content);
        Controls.Add(scroller);
        Controls.Add(_focusSink);
        LeaveSearchOnClick(scroller);

        _recentHeader.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        _recentHeader.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var paging = Make.Row(_recentPosition, _newer, _older, _recentView, _allRecent);
        paging.Anchor = AnchorStyles.Right | AnchorStyles.Top;
        _newer.Margin = new Padding(0, 0, 2, 0);
        _older.Margin = new Padding(0, 0, 12, 0);
        _recentView.Margin = new Padding(0, 0, 4, 0);
        _recentHeader.Controls.Add(_recentHeading, 0, 0);
        _recentHeader.Controls.Add(paging, 1, 0);
        Tips.Shared.SetToolTip(_newer, "Newer files");
        Tips.Shared.SetToolTip(_older, "Older files");
        Tips.Shared.SetToolTip(_allRecent, "Show all recent files in a tab, to open or remove several");
        _newer.Click += (_, _) => _recent.Page(-1);
        _older.Click += (_, _) => _recent.Page(1);
        _allRecent.Click += (_, _) => Shell.OpenLibrary(LibraryKind.Recent);
        _recent.View = _recentView.Value = shell.Settings.RecentView;
        _recent.CollapsedRows = CollapsedRows(_recent.View);
        _recentView.Changed += (_, _) => Reshape(() =>
        {
            _recent.View = Shell.Settings.RecentView = _recentView.Value;
            _recent.CollapsedRows = CollapsedRows(_recent.View);
            Shell.SaveSettings();
            UpdateRecentPaging();
        });
        _moreRecent.Click += (_, _) => Reshape(() => _recent.Expanded = !_recent.Expanded);
        _recent.PositionChanged += (_, _) => { UpdateRecentPaging(); UpdateMore(_moreRecent, _recent.Expanded, _recent.MoreCount, "files"); };
        _recent.Opened += (_, entry) => _actions.OpenRecent(entry);
        _recent.RemoveRequested += (_, entry) => _actions.RemoveRecent([entry]);
        _recent.DeleteRequested += (_, entries) => _actions.RemoveRecent(entries);
        _recent.MenuRequested += (_, request) => _actions.ShowRecentMenu([request.Item], _recent, request.At);
        _noMatch.Visible = false;
        _search.Caption = "Find a notebook, a tool or a recent file";
        _search.Icon = "search";
        _search.Clearable = true;
        _search.TextChanged += (_, _) => Filter(_search.Text);
        _search.EnterPressed += (_, _) => _toolRows.FirstOrDefault(row => row.Visible)?.PerformClick();
        History.Changed += OnHistoryChanged;
        ReloadRecent();
        NotebookLibrary.Changed += OnNotebooksChanged;
        ReloadNotebooks();
        _noteResultsHeading.Visible = false;
        _noteResults.Opened += (_, hit) => Shell.OpenDocumentAt(hit.Path, hit.Page, _search.Text.Trim());
        ResumeLayout(false);
    }

    public override void Activated() => ReloadNotebooks();

    // Notebooks ---------------------------------------------------------------------------------

    Control BuildNotebooksHeader()
    {
        _notebooksHeader.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        _notebooksHeader.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var heading = Make.Section("Notebooks", topSpace: 0);
        var left = Make.Row(heading, _shelfBack);
        _newNotebook.Margin = new Padding(0, 0, 12, 0);
        _shelfView.Margin = new Padding(0, 0, 4, 0);
        var right = Make.Row(_addPdf, _newShelf, _newNotebook, _shelfView, _allNotebooks);
        right.Anchor = AnchorStyles.Right | AnchorStyles.Top;
        _notebooksHeader.Controls.Add(left, 0, 0);
        _notebooksHeader.Controls.Add(right, 1, 0);
        _shelf.Margin = new Padding(0, 12, 0, 0);
        Tips.Shared.SetToolTip(_shelfBack, "Back to all notebooks");
        Tips.Shared.SetToolTip(_newShelf, "A shelf groups notebooks, as a folder in the library");
        Tips.Shared.SetToolTip(_newNotebook, "A new notebook to write in");
        Tips.Shared.SetToolTip(_addPdf, "Make notebooks of PDFs you have\nOr drop PDFs on the notebooks");
        _addPdf.Click += (_, _) => AddPdfs(Shell.PickFiles(FileKind.Pdf, multiple: true));
        _shelf.MoveRequested += (_, drop) => MoveToShelf(drop.Notebook, drop.Shelf);
        _shelf.FilesDropped += (_, paths) => AddPdfs(paths);
        _shelfBack.Click += (_, _) => ShowShelf(null);
        _newShelf.Click += (_, _) => NewShelf();
        _newNotebook.Click += (_, _) => NewNotebook();
        _shelf.Opened += (_, item) => OpenShelfItem(item);
        _shelf.MenuRequested += (_, request) => _actions.ShowNotebookMenu(request.Item, _shelf, request.At, OpenShelfItem);
        _shelf.DeleteRequested += (_, items) => _actions.Recycle(items);
        Tips.Shared.SetToolTip(_allNotebooks, "Show all notebooks in a tab, to open or move several");
        _allNotebooks.Click += (_, _) => Shell.OpenLibrary(LibraryKind.Notebooks);
        _shelf.View = _shelfView.Value = Shell.Settings.NotebookView;
        _shelf.CollapsedRows = CollapsedRows(_shelf.View);
        _shelfView.Changed += (_, _) => Reshape(() =>
        {
            _shelf.View = Shell.Settings.NotebookView = _shelfView.Value;
            _shelf.CollapsedRows = CollapsedRows(_shelf.View);
            Shell.SaveSettings();
        });
        _shelf.PositionChanged += (_, _) => UpdateMore(_moreNotebooks, _shelf.Expanded, _shelf.MoreCount, "notebooks");
        _moreNotebooks.Click += (_, _) => Reshape(() => _shelf.Expanded = !_shelf.Expanded);
        return _notebooksHeader;
    }

    string LibraryRoot => _actions.LibraryRoot;

    /// <summary>How many rows of a grid or list show on Home before Show More: two of tiles, six of lines.</summary>
    static int CollapsedRows(ShelfView view) => view == ShelfView.List ? 6 : 2;

    /// <summary>The Show More button under a grid or list: what showing all would add, or the way back to fewer.</summary>
    static void UpdateMore(AppButton more, bool expanded, int hidden, string things)
    {
        bool shown = hidden > 0;
        string text = expanded ? "Show Less" : $"Show {hidden} More";
        if (more.Visible != shown) more.Visible = shown;
        if (!shown) return;
        more.Text = text;
        more.Icon = expanded ? "chevron-up" : "chevron-down";
        more.AccessibleName = expanded ? $"Show fewer {things}" : $"Show {hidden} more {things}";
        more.Invalidate();
    }

    /// <summary>
    /// Changes the shape of the page with its drawing held, so it shows once in its new shape (a grid turned into a
    /// list, a list grown longer) rather than in the steps the layout takes to get there.
    /// </summary>
    void Reshape(Action change)
    {
        if (_scroller is not { IsHandleCreated: true } scroller)
        {
            change();
            return;
        }
        Native.PauseDrawing(scroller);
        try
        {
            change();
            scroller.PerformLayout();
        }
        finally { Native.ResumeDrawing(scroller); }
    }

    string ShelfFolder => _shelfFolder is not null && Directory.Exists(_shelfFolder) ? _shelfFolder : LibraryRoot;

    // Home stays behind the other tabs rather than hidden. While it is, a notebook saving itself at every pause of the
    // pen isn't read again each time (on the UI thread, a big notebook takes a moment): Home reads the shelf when it
    // comes to the front.
    bool InFront => Parent is null || Parent.Controls.GetChildIndex(this) == 0;

    void OnNotebooksChanged(object? sender, EventArgs e)
    {
        if (!IsDisposed && InFront) ReloadNotebooks();
    }

    /// <summary>
    /// Reads the shelf in view again: the way out (inside a shelf) or the shelves (at the top level), then notebooks,
    /// newest first, then a tile for a new one.
    /// </summary>
    void ReloadNotebooks() => ReloadNotebooks(ShelfMove.None, null);

    void ReloadNotebooks(ShelfMove move, string? shelf)
    {
        if (_shelfFolder is not null && !Directory.Exists(_shelfFolder)) _shelfFolder = null;
        string folder = ShelfFolder;
        var items = new List<ShelfItem>();
        if (_shelfFolder is not null) items.Add(new ShelfItem(ShelfItem.Kinds.Up, LibraryRoot, "All Notebooks"));
        if (_shelfFolder is null)
            items.AddRange(NotebookLibrary.Shelves(folder).Select(shelf => new ShelfItem(ShelfItem.Kinds.Shelf, shelf, Path.GetFileName(shelf), Count: NotebookLibrary.CountIn(shelf))));
        items.AddRange(NotebookLibrary.Notebooks(folder).Select(book => new ShelfItem(ShelfItem.Kinds.Notebook, book.Path, book.Title, book.Cover, book.Pages, book.Modified)));
        items.Add(new ShelfItem(ShelfItem.Kinds.New, "", "New Notebook"));
        _shelfBack.Text = _shelfFolder is null ? "" : Path.GetFileName(_shelfFolder);
        _shelfBack.Visible = _shelfFolder is not null;
        _newShelf.Visible = _shelfFolder is null;
        _shelf.SetItems(items, move, shelf);
    }

    /// <summary>Opens a shelf (its notebooks come out of it) or, with null, closes the one open (they go back in).</summary>
    void ShowShelf(string? folder)
    {
        string? leaving = _shelfFolder;
        _shelfFolder = folder;
        ReloadNotebooks(folder is null ? ShelfMove.Close : ShelfMove.Open, folder ?? leaving);
        _shelf.Focus();
    }

    /// <summary>A notebook dropped on a shelf goes onto it; dropped on the way out, back to the library's top.</summary>
    void MoveToShelf(ShelfItem notebook, ShelfItem shelf) => _actions.MoveTo(notebook, shelf.Kind == ShelfItem.Kinds.Up ? LibraryRoot : shelf.Path);

    /// <summary>Makes notebooks of PDFs: copies of them in the shelf in view, which open with the pen ready. The PDFs stay as they are.</summary>
    void AddPdfs(IReadOnlyList<string> paths)
    {
        if (paths.Count == 0) return;
        string? last = null;
        _actions.Change(() => { foreach (string path in paths) last = NotebookLibrary.Import(path, ShelfFolder); }, "adding PDFs as notebooks");
        if (paths.Count == 1 && last is not null) Shell.OpenDocument(last);
    }

    void OpenShelfItem(ShelfItem item)
    {
        switch (item.Kind)
        {
            case ShelfItem.Kinds.Notebook: Shell.OpenDocument(item.Path); break;
            case ShelfItem.Kinds.Shelf: ShowShelf(item.Path); break;
            case ShelfItem.Kinds.Up: ShowShelf(null); break;
            default: NewNotebook(); break;
        }
    }

    void NewNotebook()
    {
        if (NewNotebookDialog.Ask(FindForm()) is not { } choice) return;
        string path;
        try { path = NotebookLibrary.Create(ShelfFolder, choice.Title, choice.Cover, choice.Size, choice.PaperColour, choice.Paper); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ActivityLog.Error("making a notebook", ex);
            AskDialog.Tell(FindForm(), "Couldn’t Make the Notebook", ex.Message);
            return;
        }
        Shell.OpenDocument(path);
    }

    void NewShelf()
    {
        if (NameDialog.Ask(FindForm(), "New Shelf", "A shelf is a folder in your notebook library.", "Name", "", "Create") is not { } name) return;
        _actions.Change(() => NotebookLibrary.NewShelf(LibraryRoot, name), "making the shelf");
    }

    /// <summary>Searches inside the notebooks as the search box is typed in, a moment after the typing stops.</summary>
    async Task SearchNotebooksAsync(string query)
    {
        _noteSearch?.Cancel();
        var cancel = _noteSearch = new CancellationTokenSource();
        List<NoteHit> hits = [];
        if (query.Length >= 2)
        {
            try
            {
                await Task.Delay(250, cancel.Token);
                hits = await NoteIndex.SearchAsync(LibraryRoot, query, cancel.Token);
            }
            catch (OperationCanceledException) { return; }
        }
        if (cancel.IsCancellationRequested || IsDisposed) return;
        SuspendLayout();
        _noteResults.SetHits(hits);
        _noteResults.Visible = _noteResultsHeading.Visible = hits.Count > 0;
        _noteResultsHeading.Text = _noteResults.Total > 12 ? $"In Your Notebooks (the first 12 of {_noteResults.Total} pages)" : "In Your Notebooks";
        if (hits.Count > 0) _noMatch.Visible = false;
        ResumeLayout(true);
    }

    public override string Title => "Home";

    public override string Icon => "home";

    Control BuildStartRow()
    {
        var open = new AppButton("Open PDF…", ButtonKind.Primary, "folder") { LogicalHeight = 40 };
        var scan = new AppButton("Scan a Document", ButtonKind.Secondary, "scan") { LogicalHeight = 40 };
        var blank = new AppButton("Blank PDF", ButtonKind.Secondary, "file-plus") { LogicalHeight = 40, Chevron = true };
        var image = new AppButton("Image", ButtonKind.Secondary, "image") { LogicalHeight = 40, Chevron = true };
        image.Click += (_, _) => ShowImageMenu(image);
        Tips.Shared.SetToolTip(image, "Edit a picture, or start a blank one\nExport it as an image or a PDF");
        open.Click += (_, _) => { foreach (string file in Shell.PickFiles(FileKind.Pdf, multiple: true)) Shell.OpenDocument(file); };
        scan.Click += (_, _) => Shell.OpenScan();
        blank.Click += (_, _) => ShowBlankMenu(blank);
        Tips.Shared.SetToolTip(blank, "Start a blank PDF\nA4, Letter, Legal or any size you type");
        _search.Width = 380;
        _search.Height = 40;

        var row = new TableLayoutPanel { ColumnCount = 2, AutoSize = true, Anchor = AnchorStyles.Left | AnchorStyles.Right, Margin = Padding.Empty };
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        row.Controls.Add(Make.Row(open, scan, blank, image), 0, 0);
        _search.Anchor = AnchorStyles.Right;
        row.Controls.Add(_search, 1, 0);
        _startRow = row;
        return row;
    }

    static readonly (string Name, Size Pixels)[] ImageSizes =
    [
        ("Blank 1920 × 1080 (Wide)", new Size(1920, 1080)),
        ("Blank 1080 × 1080 (Square)", new Size(1080, 1080)),
        ("Blank 1080 × 1920 (Tall)", new Size(1080, 1920)),
        ("Blank 1200 × 630 (Link Preview)", new Size(1200, 630)),
    ];

    void ShowBlankMenu(AppButton button)
    {
        var menu = Menus.Create();
        foreach (string name in new[] { "A4", "Letter", "Legal", "A3", "A5" })
        {
            SizeF points = NewBlankDialog.Papers.First(paper => paper.Name == name).Points;
            menu.Items.Add(Menus.Item(name, () => Shell.OpenBlankDocument(new BlankChoice(false, points, unchecked((int)0xFFFFFFFF)))));
        }
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(Menus.Item("Other Size or Colour…", () =>
        {
            if (NewBlankDialog.Ask(FindForm(), image: false) is { } choice) Shell.OpenBlankDocument(choice);
        }));
        menu.Closed += (_, _) => BeginInvoke(menu.Dispose);
        Menus.Show(menu, button, Menus.Below(button));
    }

    void ShowImageMenu(AppButton button)
    {
        var menu = Menus.Create();
        menu.Items.Add(Menus.Item("Open a Picture to Edit…", () =>
        {
            if (Shell.PickFiles(FileKind.Image, multiple: false).FirstOrDefault() is { } path) Shell.OpenImageDocument(path, Size.Empty);
        }));
        menu.Items.Add(new ToolStripSeparator());
        foreach (var (name, pixels) in ImageSizes) menu.Items.Add(Menus.Item(name, () => Shell.OpenImageDocument(null, pixels)));
        menu.Items.Add(Menus.Item("Blank of Any Size…", () =>
        {
            if (NewBlankDialog.Ask(FindForm(), image: true) is { } choice) Shell.OpenBlankDocument(choice);
        }));
        menu.Closed += (_, _) => BeginInvoke(menu.Dispose);
        Menus.Show(menu, button, Menus.Below(button));
    }

    Control BuildTools()
    {
        var grid = new TableLayoutPanel { ColumnCount = 4, AutoSize = true, Anchor = AnchorStyles.Left | AnchorStyles.Right, Margin = Padding.Empty };
        for (int i = 0; i < 4; i++) grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25));
        _toolsGrid = grid;
        foreach (var category in ToolCatalog.All.GroupBy(info => info.Category).OrderBy(group => group.Key))
        {
            var heading = new TextLabel(ToolInfo.CategoryName(category.Key), Tone.Tertiary) { Font = AppFonts.Small, Margin = new Padding(10, 0, 0, 6) };
            var rows = new List<Control> { heading };
            foreach (ToolInfo info in category)
            {
                var row = new ToolRow(info);
                row.Click += (_, _) => Shell.OpenTool(info.Id);
                _toolRows.Add(row);
                rows.Add(row);
            }
            var column = Make.Stack([.. rows]);
            column.Margin = new Padding(0, 0, 24, 0);
            column.Anchor = AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Top;
            grid.Controls.Add(column);
            _groups.Add((heading, column));
        }
        return grid;
    }

    protected override void OnSizeChanged(EventArgs e)
    {
        base.OnSizeChanged(e);
        FitToWidth();
    }

    /// <summary>
    /// Fits Home to the window: narrower margins, the search box under the buttons, fewer recent files at a time
    /// and the tools in two columns as the window narrows, so nothing overlaps on a laptop screen.
    /// </summary>
    void FitToWidth()
    {
        if (_scroller is null || _startRow is null || _toolsGrid is null) return;
        int width = (int)Math.Round(Width * 96f / Math.Max(96, DeviceDpi));
        if (width <= 0) return;
        int side = width < 900 ? 24 : width < 1200 ? 40 : 64;
        _scroller.Padding = new Padding(LogicalToDeviceUnits(side), LogicalToDeviceUnits(width < 900 ? 24 : 36), LogicalToDeviceUnits(side), LogicalToDeviceUnits(40));
        int content = width - 2 * side - SystemInformation.VerticalScrollBarWidth;

        bool below = content < 1000;
        if (below != _searchBelow)
        {
            _searchBelow = below;
            _startRow.SuspendLayout();
            _startRow.SetCellPosition(_search, new TableLayoutPanelCellPosition(below ? 0 : 1, below ? 1 : 0));
            _startRow.SetColumnSpan(_search, below ? 2 : 1);
            _search.Anchor = below ? AnchorStyles.Left | AnchorStyles.Right : AnchorStyles.Right;
            _search.Margin = below ? new Padding(0, LogicalToDeviceUnits(10), 0, 0) : Padding.Empty;
            _startRow.ResumeLayout(true);
        }

        int columns = content < 760 ? 2 : 4;
        if (columns != _toolsGrid.ColumnCount)
        {
            _toolsGrid.SuspendLayout();
            _toolsGrid.ColumnStyles.Clear();
            _toolsGrid.ColumnCount = columns;
            for (int i = 0; i < columns; i++) _toolsGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f / columns));
            var groups = _groups.Select(group => group.Column).ToList();
            for (int i = 0; i < groups.Count; i++)
            {
                _toolsGrid.SetCellPosition(groups[i], new TableLayoutPanelCellPosition(i % columns, i / columns));
                groups[i].Margin = new Padding(0, 0, 24, columns == 2 && i < 2 ? 24 : 0);
            }
            _toolsGrid.ResumeLayout(true);
        }
    }

    /// <summary>A click on anything that isn't a control of its own (background, headings) leaves the search box.</summary>
    void LeaveSearchOnClick(Control parent)
    {
        parent.MouseDown += (_, _) => { if (_search.Box.Focused) _focusSink.Focus(); };
        foreach (Control child in parent.Controls)
            if (child is not (InputBox or ButtonBase)) LeaveSearchOnClick(child);
    }

    void OnHistoryChanged(object? sender, EventArgs e)
    {
        if (!IsDisposed) ReloadRecent();
    }

    /// <summary>Brings the Recent row up to date, and starts drawing the first pages it hasn't got yet.</summary>
    void ReloadRecent()
    {
        var all = History.Recent(int.MaxValue);
        _recent.SetItems(all);
        _recentHeader.Visible = _recent.Visible = all.Count > 0;
        UpdateRecentPaging();
    }

    /// <summary>The paging arrows and "7–12 of 20", shown only in the row, and only when there are more files than fit.</summary>
    void UpdateRecentPaging()
    {
        bool paged = _recent.View == ShelfView.Row && _recent.Count > _recent.ShownCount;
        _recentPosition.Visible = _newer.Visible = _older.Visible = paged;
        if (!paged) return;
        // Sized once for the widest it can be, at the screen's scale, so a new count never moves the arrows.
        var size = new Size(Draw.Measure("888–888 of 888", AppFonts.Small).Width + LogicalToDeviceUnits(8), LogicalToDeviceUnits(28));
        if (_recentPosition.Size != size) _recentPosition.Size = size;
        int first = _recent.FirstShown + 1, last = Math.Min(_recent.Count, first + _recent.ShownCount - 1);
        _recentPosition.Text = $"{first}–{last} of {_recent.Count}";
        _newer.Enabled = _recent.CanPage(-1);
        _older.Enabled = _recent.CanPage(1);
    }

    /// <summary>Puts the cursor in the search box and makes it glow for a moment: a new tab starts here.</summary>
    public void Beckon()
    {
        _search.Focus();
        _search.Pulse();
    }

    void Filter(string text)
    {
        string query = text.Trim();
        SuspendLayout();
        foreach (ToolRow row in _toolRows) row.Visible = query.Length == 0 || row.Matches(query);
        foreach (var (heading, column) in _groups) heading.Visible = column.Controls.OfType<ToolRow>().Any(row => row.Visible);
        _recent.Filter(query);
        _shelf.Filter(query);
        _ = SearchNotebooksAsync(query);
        _noMatch.Text = $"Nothing matches “{query}”.";
        _noMatch.Visible = _toolRows.All(row => !row.Visible) && _recent.MatchCount == 0 && _shelf.MatchCount == 0;
        ResumeLayout(true);
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == (Keys.Control | Keys.K) || keyData == (Keys.Control | Keys.F))
        {
            _search.Focus();
            _search.Box.SelectAll();
            return true;
        }
        if (keyData == Keys.Escape && _search.Box.Focused)
        {
            if (_search.Text.Length > 0) _search.Text = "";
            else _focusSink.Focus();
            return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            History.Changed -= OnHistoryChanged;
            NotebookLibrary.Changed -= OnNotebooksChanged;
        }
        base.Dispose(disposing);
    }
}

/// <summary>One tool on Home: an icon (or a file-type badge) and its name.</summary>
internal sealed class ToolRow : Button
{
    /// <summary>Small enough for "DOC" to fit the 22 px badge.</summary>
    static readonly Font BadgeFont = new(AppFonts.SemiBoldFamily, 6.5f);

    readonly ToolInfo _tool;
    readonly Fade _hover;
    readonly Fade _press;
    readonly RestPicture _rest = new();

    public ToolRow(ToolInfo tool)
    {
        _tool = tool;
        _hover = new Fade(this);
        _press = new Fade(this, 90);
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        Text = tool.Title;
        AccessibleDescription = tool.Summary;
        UseMnemonic = false;
        Height = 36;
        Margin = Padding.Empty;
        Anchor = AnchorStyles.Left | AnchorStyles.Right;
        Tips.Shared.SetToolTip(this, tool.Summary);
    }

    public bool Matches(string query) =>
        _tool.Title.Contains(query, StringComparison.CurrentCultureIgnoreCase) ||
        _tool.Summary.Contains(query, StringComparison.CurrentCultureIgnoreCase) ||
        ToolInfo.CategoryName(_tool.Category).Contains(query, StringComparison.CurrentCultureIgnoreCase);

    protected override void OnMouseEnter(EventArgs e) { _hover.To(1); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { _hover.To(0); _press.To(0); base.OnMouseLeave(e); }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Left) _press.To(1);
        base.OnMouseDown(e);
    }

    protected override void OnMouseUp(MouseEventArgs e) { _press.To(0); base.OnMouseUp(e); }

    protected override void OnPaint(PaintEventArgs e) =>
        _rest.Paint(this, e.Graphics, _hover.Value == 0 && _press.Value == 0 && !(Focused && ShowFocusCues), PaintRow);

    protected override void Dispose(bool disposing)
    {
        if (disposing) _rest.Dispose();
        base.Dispose(disposing);
    }

    void PaintRow(Graphics g)
    {
        Palette p = Theme.Current;
        g.Clear(Draw.BackgroundOf(this));
        int radius = LogicalToDeviceUnits(Theme.Radius);
        Draw.Box(g, ClientRectangle, radius, Theme.Blend(Theme.Blend(Color.FromArgb(0, p.Hover), p.Hover, _hover.Value), p.Active, _press.Value));
        if (Focused && ShowFocusCues) Draw.FocusRing(g, ClientRectangle, radius, LogicalToDeviceUnits(2));

        int pad = LogicalToDeviceUnits(10), badge = LogicalToDeviceUnits(22);
        var badgeBox = new Rectangle(pad, (Height - badge) / 2, badge, badge);
        if (_tool.FileBadge is { } label)
        {
            Draw.Box(g, badgeBox, LogicalToDeviceUnits(5), BadgeColor(label));
            // Smoothed with GDI+, not GDI: GDI's ClearType text drawn into the row's cached picture left coloured
            // fringes on the badge that vanished on hover, when the row is drawn live.
            var state = g.Save();
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
            using (var white = new SolidBrush(Color.White))
            using (var centred = new StringFormat(StringFormat.GenericTypographic) { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
            {
                // The letters' box, not the line's: capitals sit in the middle rather than above it.
                float drop = BadgeFont.SizeInPoints * g.DpiY / 72f * 0.06f;
                g.DrawString(label, BadgeFont, white, new RectangleF(badgeBox.X, badgeBox.Y + drop, badgeBox.Width, badgeBox.Height), centred);
            }
            g.Restore(state);
        }
        else
        {
            Draw.Box(g, badgeBox, LogicalToDeviceUnits(5), p.Raised);
            int icon = LogicalToDeviceUnits(14);
            Icons.Draw(g, _tool.Icon, new Rectangle(badgeBox.X + (badge - icon) / 2, badgeBox.Y + (badge - icon) / 2, icon, icon), p.Text2, 1.9f);
        }
        int textLeft = badgeBox.Right + LogicalToDeviceUnits(12);
        var title = new Rectangle(textLeft, 0, Width - textLeft - pad, Height);
        // At rest (and so in the cached picture) the row shows its background behind the name.
        if (_hover.Value == 0 && _press.Value == 0) Draw.Text(g, _tool.Title, AppFonts.Body, title, p.Text, Draw.BackgroundOf(this));
        else Draw.Text(g, _tool.Title, AppFonts.Body, title, p.Text);
    }

    static Color BadgeColor(string label) => label switch
    {
        "DOC" => Theme.Hex(0x2B5797),
        "XLS" => Theme.Hex(0x1E7145),
        "PPT" => Theme.Hex(0xC2410C),
        "JPG" => Theme.Hex(0xB7791F),
        "ONE" => Theme.Hex(0x7719AA),
        _ => Theme.Hex(0x6B7280),
    };
}
