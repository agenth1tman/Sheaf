using Sheaf.Platform;
using Sheaf.Shell;
using Sheaf.Ui;
using Sheaf.Ui.Controls;

namespace Sheaf.Pages;

/// <summary>What a <see cref="LibraryPage"/> shows.</summary>
internal enum LibraryKind { Recent, Notebooks }

/// <summary>
/// Every recent file, or every notebook on every shelf, in a tab of its own: in a grid or a list, filtered by what is
/// typed, with several chosen at once (Ctrl, Shift, Ctrl+A) to open, move or remove together.
/// </summary>
internal sealed class LibraryPage : TabContent
{
    readonly LibraryActions _actions;
    readonly RecentShelf? _recent;
    readonly NotebookShelf? _notebooks;
    readonly InputBox _filter = Make.Input("", maxLength: 60);
    readonly ViewSwitch _view;
    readonly TextLabel _chosen = new("", Tone.Secondary) { Margin = new Padding(0, 0, 12, 0) };
    readonly AppButton _open = new("Open", ButtonKind.Primary) { LogicalHeight = 32 };
    readonly AppButton _folder = new("Show in Folder", ButtonKind.Secondary) { LogicalHeight = 32 };
    readonly AppButton _move = new("Move To", ButtonKind.Secondary) { LogicalHeight = 32, Chevron = true };
    readonly AppButton _remove;
    readonly AppButton _all = new("Select All", ButtonKind.Quiet) { LogicalHeight = 32 };
    readonly TextLabel _empty = Make.Line("", Tone.Tertiary);
    readonly Surface _scroller = new() { Dock = DockStyle.Fill, AutoScroll = true, Padding = new Padding(64, 36, 64, 40) };

    public LibraryPage(IShell shell, LibraryKind kind) : base(shell)
    {
        Kind = kind;
        _view = new ViewSwitch(kind == LibraryKind.Recent ? "Recent Files" : "Notebooks", ShelfView.Grid, ShelfView.List);
        _actions = new LibraryActions(this, shell);
        SuspendLayout();
        Control shelf;
        if (kind == LibraryKind.Recent)
        {
            _recent = new RecentShelf { MultiSelect = true, Anchor = AnchorStyles.Left | AnchorStyles.Right, Margin = new Padding(0, 16, 0, 0) };
            _recent.Opened += (_, entry) => _actions.OpenRecent(entry);
            _recent.RemoveRequested += (_, entry) => _actions.RemoveRecent([entry]);
            _recent.DeleteRequested += (_, entries) => _actions.RemoveRecent(entries);
            _recent.MenuRequested += (_, request) => _actions.ShowRecentMenu(_recent.Selection.Count > 0 ? _recent.Selection : [request.Item], _recent, request.At);
            _recent.SelectionChanged += (_, _) => UpdateActions();
            _remove = new AppButton("Remove from Recent", ButtonKind.Secondary) { LogicalHeight = 32 };
            shelf = _recent;
        }
        else
        {
            _notebooks = new NotebookShelf { MultiSelect = true, Anchor = AnchorStyles.Left | AnchorStyles.Right, Margin = new Padding(0, 16, 0, 0) };
            _notebooks.Opened += (_, item) => Shell.OpenDocument(item.Path);
            _notebooks.DeleteRequested += (_, items) => _actions.Recycle(items);
            _notebooks.MenuRequested += (_, request) => _actions.ShowNotebookMenu(request.Item, _notebooks, request.At, item => Shell.OpenDocument(item.Path));
            _notebooks.SelectionChanged += (_, _) => UpdateActions();
            _remove = new AppButton("Move to Recycle Bin", ButtonKind.Secondary) { LogicalHeight = 32 };
            shelf = _notebooks;
        }

        var header = new TableLayoutPanel { ColumnCount = 2, AutoSize = true, Dock = DockStyle.Top, Margin = Padding.Empty };
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        header.Controls.Add(Make.Title(Title), 0, 0);
        _filter.Width = 300;
        _filter.Icon = "search";
        _filter.Clearable = true;
        _filter.Caption = _filter.Placeholder = kind == LibraryKind.Recent ? "Find a recent file" : "Find a notebook";
        _view.Margin = new Padding(12, 0, 0, 0);
        var tools = Make.Row(_filter, _view);
        tools.Anchor = AnchorStyles.Right;
        header.Controls.Add(tools, 1, 0);

        _open.Margin = _folder.Margin = _move.Margin = _remove.Margin = new Padding(0, 0, 8, 0);
        var actions = Make.Row(_chosen, _open, _folder, _move, _remove, _all);
        actions.Margin = new Padding(0, 20, 0, 0);
        _folder.Visible = kind == LibraryKind.Recent;
        _move.Visible = kind == LibraryKind.Notebooks;
        var hint = Make.Hint("Click to choose, drag a box or Ctrl or Shift and click to choose several, double-click or Enter to open.");

        var content = Make.Stack(header, actions, hint, shelf, _empty);
        content.Dock = DockStyle.Top;
        _scroller.Controls.Add(content);
        Controls.Add(_scroller);

        _filter.TextChanged += (_, _) => Filter();
        _view.Value = kind == LibraryKind.Recent ? shell.Settings.RecentTabView : shell.Settings.NotebookTabView;
        SetView(_view.Value);
        _view.Changed += (_, _) =>
        {
            if (kind == LibraryKind.Recent) Shell.Settings.RecentTabView = _view.Value;
            else Shell.Settings.NotebookTabView = _view.Value;
            Shell.SaveSettings();
            SetView(_view.Value);
        };
        _open.Click += (_, _) => OpenChosen();
        _folder.Click += (_, _) => { if (_recent?.Selection is [var entry]) Native.ShowInExplorer(entry.Path); };
        _move.Click += (_, _) => ShowMoveMenu();
        _remove.Click += (_, _) => RemoveChosen();
        _all.Click += (_, _) => { _recent?.SelectAll(); _notebooks?.SelectAll(); shelf.Focus(); };
        _empty.Visible = false;

        History.Changed += OnLibraryChanged;
        NotebookLibrary.Changed += OnLibraryChanged;
        Reload();
        // As the tab opens, its tiles come in one after another.
        _recent?.BringInWhenShown();
        _notebooks?.BringInWhenShown();
        ResumeLayout(false);
    }

    public LibraryKind Kind { get; }

    public override string Title => Kind == LibraryKind.Recent ? "Recent Files" : "All Notebooks";

    public override string Icon => Kind == LibraryKind.Recent ? "history" : "draw";

    public override void Activated() => Reload();

    void OnLibraryChanged(object? sender, EventArgs e)
    {
        // Read again when this tab is in front; otherwise when it comes back (Activated).
        if (!IsDisposed && Visible) Reload();
    }

    /// <summary>Lays the tiles out another way, with the page's drawing held so it shows once in its new shape.</summary>
    void SetView(ShelfView view)
    {
        bool hold = _scroller.IsHandleCreated;
        if (hold) Native.PauseDrawing(_scroller);
        try
        {
            if (_recent is not null) _recent.View = view;
            if (_notebooks is not null) _notebooks.View = view;
            _scroller.PerformLayout();
        }
        finally { if (hold) Native.ResumeDrawing(_scroller); }
    }

    void Reload()
    {
        if (_recent is not null)
        {
            var all = History.Recent(int.MaxValue);
            _recent.SetItems(all);
        }
        if (_notebooks is not null)
        {
            // Every notebook, on a shelf or not, the one written to last first.
            string root = _actions.LibraryRoot;
            var books = new[] { root }.Concat(NotebookLibrary.Shelves(root)).SelectMany(NotebookLibrary.Notebooks).OrderByDescending(book => book.Modified);
            _notebooks.SetItems([.. books.Select(book => new ShelfItem(ShelfItem.Kinds.Notebook, book.Path, book.Title, book.Cover, book.Pages, book.Modified))]);
        }
        Filter();
    }

    void Filter()
    {
        _recent?.Filter(_filter.Text);
        _notebooks?.Filter(_filter.Text);
        int count = _recent?.Count ?? _notebooks?.Count ?? 0;
        _empty.Text = _filter.Text.Trim().Length > 0 ? $"Nothing matches “{_filter.Text.Trim()}”."
            : Kind == LibraryKind.Recent ? "Files you open or make show here." : "Notebooks you make show here.";
        _empty.Visible = count == 0;
        UpdateActions();
    }

    int ChosenCount => _recent?.Selection.Count ?? _notebooks?.Selection.Count ?? 0;

    void UpdateActions()
    {
        int chosen = ChosenCount;
        _chosen.Text = chosen == 0 ? "None chosen" : $"{chosen} chosen";
        _open.Enabled = _remove.Enabled = _move.Enabled = chosen > 0;
        _folder.Enabled = chosen == 1;
    }

    void OpenChosen()
    {
        if (_recent is not null) foreach (HistoryEntry entry in _recent.Selection) _actions.OpenRecent(entry);
        if (_notebooks is not null) foreach (ShelfItem item in _notebooks.Selection) Shell.OpenDocument(item.Path);
    }

    void RemoveChosen()
    {
        if (_recent is { Selection.Count: > 0 } recent) _actions.RemoveRecent(recent.Selection);
        if (_notebooks is { Selection.Count: > 0 } notebooks) _actions.Recycle(notebooks.Selection);
    }

    void ShowMoveMenu()
    {
        if (_notebooks is not { Selection: { Count: > 0 } chosen }) return;
        string root = _actions.LibraryRoot;
        var menu = Menus.Create();
        foreach (string folder in new[] { root }.Concat(NotebookLibrary.Shelves(root)))
        {
            string name = folder == root ? "No Shelf" : Path.GetFileName(folder);
            menu.Items.Add(Menus.Item(name, () =>
            {
                foreach (ShelfItem item in chosen)
                    if (!string.Equals(Path.GetDirectoryName(item.Path), folder, StringComparison.OrdinalIgnoreCase)) _actions.MoveTo(item, folder);
            }));
        }
        menu.Closed += (_, _) => BeginInvoke(menu.Dispose);
        Menus.Show(menu, _move, Menus.Below(_move));
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == (Keys.Control | Keys.F))
        {
            _filter.Focus();
            _filter.Box.SelectAll();
            return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            History.Changed -= OnLibraryChanged;
            NotebookLibrary.Changed -= OnLibraryChanged;
        }
        base.Dispose(disposing);
    }
}
