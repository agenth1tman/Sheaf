using System.Globalization;
using Sheaf.Core;
using Sheaf.Core.Editing;
using Sheaf.Core.IO;
using Sheaf.Core.Notes;
using Sheaf.Core.Rendering;
using Sheaf.Platform;
using Sheaf.Shell;
using Sheaf.Ui;
using Sheaf.Ui.Controls;
using FormField = Sheaf.Core.Editing.FormField;

namespace Sheaf.Pages.Document;

/// <summary>A picture to edit (its path), or a blank image of a size in pixels when the path is null.</summary>
internal sealed record ImageStart(string? Path, Size Pixels, int Background = unchecked((int)0xFFFFFFFF));

/// <summary>
/// A PDF in its own tab. One working document (a private copy of the file plus everything added to it) is
/// shown in five modes: Edit, Comment, Fill &amp; Sign, Redact and Pages. Every change is an undo step, and
/// nothing touches the file until Save.
/// </summary>
internal sealed class DocumentPage : TabContent
{
    const int UndoLimit = 100;
    static readonly Color PdfBadge = Theme.Hex(0xE5484D);

    readonly string _workFolder = AppPaths.NewWorkFolder();
    readonly ToolStyles _styles = new();
    readonly DocumentCanvas _canvas = new() { Dock = DockStyle.Fill };
    readonly PageStrip _strip = new(112) { Dock = DockStyle.Fill };
    readonly PageStrip _grid = new(168) { Dock = DockStyle.Fill, Visible = false };
    readonly ToolRail _rail = new() { Dock = DockStyle.Left, Width = Theme.RailWidth };
    readonly Surface _pagesPanel = new() { Dock = DockStyle.Left, Width = Theme.PagesPanelWidth, Borders = AnchorStyles.Right };
    readonly TextLabel _pagesHeading = new("Pages", Tone.Secondary) { Font = AppFonts.SmallStrong };
    readonly AppButton _addPages = new("", ButtonKind.Quiet, "plus") { LogicalHeight = 28, AccessibleName = "Add Pages" };
    readonly Inspector _inspector;
    readonly SignPanel _signPanel = new() { Dock = DockStyle.Right, Width = Theme.InspectorWidth, Visible = false };
    readonly RedactPanel _redactPanel = new() { Dock = DockStyle.Right, Width = Theme.InspectorWidth, Visible = false };
    readonly Surface _redactBar = new() { Dock = DockStyle.Top, Height = Theme.ContextBarHeight, Borders = AnchorStyles.Bottom, Visible = false };
    // Ctrl+F: finds words in the file's own text, in text boxes and in handwriting.
    readonly Surface _findBar = new() { Dock = DockStyle.Top, Height = Theme.ContextBarHeight, Borders = AnchorStyles.Bottom, Visible = false };
    readonly InputBox _findBox = Make.Input("Find text and handwriting", maxLength: 100);
    readonly TextLabel _findCount = new("", Tone.Tertiary) { Font = AppFonts.Small, Margin = new Padding(10, 9, 8, 0) };
    readonly AppButton _findPrevious = new("", ButtonKind.Quiet, "chevron-up") { LogicalHeight = 28, AccessibleName = "Previous Match" };
    readonly AppButton _findNext = new("", ButtonKind.Quiet, "chevron-down") { LogicalHeight = 28, AccessibleName = "Next Match" };
    readonly AppButton _findClose = new("", ButtonKind.Quiet, "close") { LogicalHeight = 28, AccessibleName = "Close Find" };
    List<(int Page, RectangleF Box)> _matches = [];
    int _match = -1, _findRun;
    // Handwriting is read a moment after it changes, page by page, off the UI thread.
    readonly System.Windows.Forms.Timer _reading = new() { Interval = 4000 };
    // Tidying as you write: a moment after the pen lifts, what was just written is lined up with the rest.
    readonly System.Windows.Forms.Timer _tidyTimer = new() { Interval = 1200 };
    bool _readingNow;
    static readonly Lazy<bool> CanReadHandwriting = new(() => HandwritingReader.Available);
    // A search asked for before the file finished opening (from Home's results).
    (string Query, int Page)? _pendingFind;
    readonly ColorButton _pagePaper = new("Page colour", Color.White) { AllowNone = true, LogicalHeight = 28 };
    readonly DropDown<PaperStyle> _pageRuling = new("Ruling", [.. PaperPattern.Styles]) { LogicalHeight = 28 };
    readonly AppButton _preview = new("Preview Result", ButtonKind.Quiet, "eye") { LogicalHeight = 28, Margin = new Padding(0, 2, 4, 0) };
    readonly Dictionary<int, Task<List<List<PageWord>>>> _words = [];
    readonly StyleBar _styleBar;
    readonly Surface _pageBar = new() { Dock = DockStyle.Top, Height = Theme.ContextBarHeight, Borders = AnchorStyles.Bottom, Visible = false };
    readonly ChoiceGroup<DocumentMode> _modes = new("Mode", true, EditorModes.Choices) { Large = true };
    readonly AppButton _file = new("File", ButtonKind.Quiet) { Chevron = true };
    readonly AppButton _undo = new("", ButtonKind.Quiet, "undo") { AccessibleName = "Undo" };
    readonly AppButton _redo = new("", ButtonKind.Quiet, "redo") { AccessibleName = "Redo" };
    readonly AppButton _history = new("", ButtonKind.Quiet, "history") { AccessibleName = "History" };
    readonly AppButton _export = new("Export", ButtonKind.Secondary) { Chevron = true };
    // Show or hide the page thumbnails and the panel on the right; on a narrow window they start hidden.
    readonly AppButton _pagesToggle = new("", ButtonKind.Quiet, "panel-left") { AccessibleName = "Page Thumbnails", NeutralSelection = true };
    readonly AppButton _sideToggle = new("", ButtonKind.Quiet, "panel-right") { AccessibleName = "Side Panel", NeutralSelection = true };
    readonly List<(AppButton Button, string Text)> _pageBarButtons = [];
    TextLabel? _redactHint;
    bool? _showPages, _showSide;
    bool _narrowPages, _narrowSide, _narrowBars, _narrowHeader;
    readonly AppButton _save = new("Save", ButtonKind.Primary);
    readonly TextLabel _status = new("", Tone.Secondary) { Font = AppFonts.Small, Dock = DockStyle.Fill, AutoSize = false, TextAlign = ContentAlignment.MiddleLeft };
    readonly InputBox _zoomBox = new() { NumberRange = (DocumentCanvas.MinimumZoom, DocumentCanvas.MaximumZoom), Caption = "Zoom, in per cent", Width = 50 };
    readonly TextLabel _zoomUnit = new("%", Tone.Secondary) { Font = AppFonts.MonoSmall, Margin = new Padding(4, 5, 4, 0) };
    readonly AppButton _zoomOut = new("", ButtonKind.Quiet, "minus") { LogicalHeight = 24, AccessibleName = "Zoom Out" };
    readonly AppButton _zoomIn = new("", ButtonKind.Quiet, "plus") { LogicalHeight = 24, AccessibleName = "Zoom In" };
    readonly AppButton _fit = new("Fit Width", ButtonKind.Quiet) { LogicalHeight = 24 };
    readonly BusyBar _busy = new();
    readonly Surface _body = new(SurfaceRole.Canvas) { Dock = DockStyle.Fill };
    FlowLayoutPanel _zoomBar = new();
    readonly Surface _message = new(SurfaceRole.Canvas) { Dock = DockStyle.Fill, Visible = false };
    readonly List<(EditDocument Document, long State)> _undoStack = [];
    readonly List<(EditDocument Document, long State)> _redoStack = [];
    EditDocument? _document;
    PageRenderer? _renderer;
    string? _path;
    DocumentMode _mode;
    readonly bool _modeChosen;
    long _state, _savedState, _nextState;
    // A notebook from the library: it saves itself a moment after each change, keeps everything editable, and
    // opens where it was left, with the pen ready.
    readonly bool _notebook;
    // Saves a few seconds after the last change; while changes keep coming, at least every 20 seconds.
    readonly System.Windows.Forms.Timer _autosave = new() { Interval = 3000 };
    long _unsavedSince, _lastSaveMs;
    const int AutosaveAtLeastMs = 20_000;
    readonly AppButton _autosaveToggle = new("", ButtonKind.Quiet) { LogicalHeight = 24 };
    // The file write under way, so closing can wait for it rather than refuse.
    Task? _writing;
    bool _saving, _loaded, _failed;
    string _notice = "";

    public DocumentPage(IShell shell, string? path, string? mode, ImageStart? image = null, BlankChoice? blank = null, bool notebook = false) : base(shell)
    {
        _path = path;
        _notebook = notebook && path is not null;
        _image = image;
        _blank = blank;
        _mode = EditorModes.Parse(mode);
        _modeChosen = mode is not null;
        _inspector = new Inspector(_canvas) { Dock = DockStyle.Right, Width = Theme.InspectorWidth };
        _styleBar = new StyleBar(_canvas, _styles) { Dock = DockStyle.Top, Height = Theme.ContextBarHeight };
        SuspendLayout();
        BuildLayout();
        WireEvents();
        _built = true;
        ResumeLayout(false);
    }

    // Set once the constructor has made every part. Windows rescales a new tab to the screen's scaling (125 %, 150 %)
    // while it is still being built, and fitting it to its width before then would reach parts not made yet.
    bool _built;

    public string? FilePath => _path;

    /// <summary>The mode in view, as <see cref="SetMode(string)"/> takes it ("edit", "pages"…).</summary>
    public string ModeName => _mode.ToString().ToLowerInvariant();

    public override string Title => _path is not null ? Path.GetFileName(_path)
        : _name is not null ? _name + (IsImage ? Path.GetExtension(_imageTarget ?? ".png") : ".pdf")
        : _image?.Path is { } picture ? Path.GetFileName(picture)
        : _image is not null ? "Untitled image" : "Untitled";

    /// <summary>A name given to a document that isn't saved as a file yet (or an image not exported yet).</summary>
    string? _name;

    public override bool CanRename => _document is not null && !_saving;

    /// <summary>
    /// Renames the document: a saved PDF (or an exported image) is renamed in its folder, anything else takes the name
    /// for when it is saved. A PDF's title, which browsers show, is set too.
    /// </summary>
    public override void Rename()
    {
        if (_document is null || _saving) return;
        _canvas.CommitTextEdit();
        string? file = IsImage ? _imageTarget : _path;
        bool saved = file is not null && File.Exists(file);
        string extension = file is not null ? Path.GetExtension(file) : IsImage ? ".png" : ".pdf";
        string current = saved ? Path.GetFileNameWithoutExtension(file!) : _name ?? BaseName;
        if (RenameDialog.Ask(FindForm(), current, extension, _document.Title, saved, pdf: !IsImage) is not var (name, title)) return;
        if (saved && name != current)
        {
            string target = Path.Combine(Path.GetDirectoryName(file!)!, name + extension);
            bool sameFile = string.Equals(target, file, StringComparison.OrdinalIgnoreCase);
            if (!sameFile && File.Exists(target))
            {
                Notify($"There’s already a file called {name}{extension} in that folder. Choose another name.");
                return;
            }
            try { File.Move(file!, target); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Notify($"Couldn’t rename {Path.GetFileName(file)}: {(ex is IOException ? "it is open in another app." : ex.Message)}");
                return;
            }
            History.Remove(History.Entries.Where(entry => string.Equals(entry.Path, file, StringComparison.OrdinalIgnoreCase)).ToList());
            History.Remember(target);
            if (IsImage) _imageTarget = target; else _path = target;
            ActivityLog.Write($"Renamed {file} to {target}");
            Notify($"Renamed to {name}{extension}.", target);
        }
        else if (!saved) _name = name;
        // Cleared, a title the file had is taken out when it is saved; none at all is left alone.
        string? newTitle = title is null ? _document.Title : title.Length > 0 ? title : _document.Title is null ? null : "";
        if (!IsImage && newTitle != _document.Title)
        {
            PushUndo();
            _document.Title = newTitle;
            AfterChange();
        }
        UpdateState();
    }

    /// <summary>What this document was started from when it is an image to edit, not a PDF.</summary>
    readonly ImageStart? _image;

    /// <summary>The size and paper of a new blank PDF; null for A4 and white.</summary>
    readonly BlankChoice? _blank;

    /// <summary>Where the edited image was last exported, so Ctrl+S exports there again.</summary>
    string? _imageTarget;

    bool IsImage => _image is not null && _path is null;

    public override Color? Badge => PdfBadge;

    public override bool IsDirty => _state != _savedState;

    public override bool IsBusy => _saving;

    // Layout ------------------------------------------------------------------------------------

    void BuildLayout()
    {
        var body = _body;
        body.Controls.Add(_canvas);
        body.Controls.Add(_grid);
        body.Controls.Add(_message);
        body.Controls.Add(_inspector);
        body.Controls.Add(_signPanel);
        body.Controls.Add(_redactPanel);
        body.Controls.Add(_pagesPanel);
        body.Controls.Add(_rail);

        var pagesHeader = new TableLayoutPanel { Dock = DockStyle.Top, Height = 44, ColumnCount = 2, RowCount = 1, Padding = new Padding(14, 8, 8, 4) };
        pagesHeader.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        pagesHeader.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        _pagesHeading.Anchor = AnchorStyles.Left;
        _addPages.Anchor = AnchorStyles.Right;
        _addPages.Margin = Padding.Empty;
        pagesHeader.Controls.Add(_pagesHeading, 0, 0);
        pagesHeader.Controls.Add(_addPages, 1, 0);
        _pagesPanel.Controls.Add(_strip);
        _pagesPanel.Controls.Add(pagesHeader);
        Tips.Shared.SetToolTip(_addPages, "Add pages");

        BuildPageBar();
        BuildRedactBar();
        BuildFindBar();
        Controls.Add(body);
        Controls.Add(_findBar);
        Controls.Add(_redactBar);
        Controls.Add(_pageBar);
        Controls.Add(_styleBar);
        Controls.Add(BuildHeader());
        Controls.Add(_busy);
        Controls.Add(BuildStatusBar());
    }

    // The bar at the top, and how it fits a narrow or upright window: on two rows, or one that scrolls sideways.
    Surface? _header;
    TableLayoutPanel? _headerLayout;
    FlowLayoutPanel? _headerRight;
    readonly AppButton _headerBack = new("", ButtonKind.Quiet, "chevron-left") { LogicalHeight = 28, AccessibleName = "Show earlier buttons", TabStop = false, Visible = false };
    readonly AppButton _headerMore = new("", ButtonKind.Quiet, "chevron-right") { LogicalHeight = 28, AccessibleName = "Show more buttons", TabStop = false, Visible = false };
    int _headerScroll;
    // Whether the window is narrow or upright, and how the bars are laid out for it; null before the first fitting.
    (bool Compact, bool TwoRows)? _barLayout;

    Control BuildHeader()
    {
        var header = new Surface { Dock = DockStyle.Top, Height = Theme.HeaderHeight, Borders = AnchorStyles.Bottom };
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 1, Padding = new Padding(10, 0, 12, 0) };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        _header = header;
        _headerLayout = layout;
        header.Controls.Add(_headerBack);
        header.Controls.Add(_headerMore);
        _headerBack.Click += (_, _) => ScrollHeader(-header.ClientSize.Width * 2 / 3);
        _headerMore.Click += (_, _) => ScrollHeader(header.ClientSize.Width * 2 / 3);
        header.MouseWheel += (_, e) => ScrollHeader(-Math.Sign(e.Delta) * LogicalToDeviceUnits(120));
        layout.MouseWheel += (_, e) => ScrollHeader(-Math.Sign(e.Delta) * LogicalToDeviceUnits(120));
        header.Resize += (_, _) => PlaceHeader();
        _file.Margin = new Padding(0, 0, 12, 0);
        _pagesToggle.Margin = new Padding(0, 0, 4, 0);
        _sideToggle.Margin = new Padding(8, 0, 0, 0);
        _pagesToggle.Click += (_, _) => { _showPages = !PagesOpen; ApplyPanels(); };
        _sideToggle.Click += (_, _) => { _showSide = !SideOpen; ApplyPanels(); };
        Tips.Shared.SetToolTip(_pagesToggle, "Show or hide the page thumbnails");
        Tips.Shared.SetToolTip(_sideToggle, "Show or hide the panel on the right\nLayers, page colour, signing and redaction");
        var left = Make.Row(_pagesToggle, _file, _modes);
        left.Anchor = AnchorStyles.Left;
        _undo.Margin = new Padding(0, 0, 2, 0);
        _redo.Margin = new Padding(0, 0, 2, 0);
        _history.Margin = new Padding(0, 0, 12, 0);
        _save.ReserveWidthFor("Saving…");
        _save.Margin = Padding.Empty;
        var right = Make.Row(_undo, _redo, _history, _export, _save, _sideToggle);
        right.Anchor = AnchorStyles.Right;
        _headerRight = right;
        layout.Controls.Add(left, 0, 0);
        layout.Controls.Add(right, 2, 0);
        header.Controls.Add(layout);
        Tips.Shared.SetToolTip(_undo, "Undo (Ctrl+Z)");
        Tips.Shared.SetToolTip(_redo, "Redo (Ctrl+Y)");
        Tips.Shared.SetToolTip(_history, "History: go back to any step");
        Tips.Shared.SetToolTip(_save, "Save (Ctrl+S)");
        return header;
    }

    void BuildPageBar()
    {
        AppButton Action(string text, string icon, Action run, string? tip = null)
        {
            var button = new AppButton(text, ButtonKind.Quiet, icon) { LogicalHeight = 28, Margin = new Padding(0, 2, 4, 0), AccessibleName = text };
            button.Click += (_, _) => run();
            Tips.Shared.SetToolTip(button, tip is null ? text : $"{text}\n{tip}");
            _pageBarButtons.Add((button, text));
            return button;
        }
        _pagePaper.Margin = new Padding(0, 2, 4, 0);
        _pagePaper.Changed += (_, _) => PaintPages(_pagePaper.Color);
        _pageRuling.Margin = new Padding(0, 2, 4, 0);
        _pageRuling.Changed += (_, _) => RulePages(_pageRuling.Value);
        Tips.Shared.SetToolTip(_pageRuling, "Lines, a grid or dots on the blank pages chosen");
        Tips.Shared.SetToolTip(_pagePaper, "Colours the blank pages chosen\nPages from a PDF keep their own paper");
        var size = new Slider { Minimum = 96, Maximum = 280, Width = 120, Margin = new Padding(8, 6, 0, 0), AccessibleName = "Thumbnail size" };
        size.Value = _grid.ThumbWidth;
        size.ValueChanged += (_, _) => _grid.ThumbWidth = size.Value;
        var row = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, Padding = new Padding(12, 4, 12, 0) };
        row.Controls.AddRange([
            Action("Turn Left", "rotate-left", () => RotatePages(270)),
            Action("Turn Right", "rotate", () => RotatePages(90)),
            Action("Mirror", "mirror", () => MirrorPages(leftToRight: true), "Mirror left to right"),
            Action("Flip", "flip-vertical", () => MirrorPages(leftToRight: false), "Flip upside down"),
            Action("Duplicate", "copy", DuplicatePages),
            Action("Delete", "trash", DeletePages, "Delete (Del)"),
            new Divider(vertical: true) { Margin = new Padding(8, 8, 8, 0) },
            Action("Insert Blank Page", "file-plus", InsertBlankPage),
            Action("Insert from File…", "folder", () => _ = InsertFromFileAsync()),
            Action("Extract…", "extract", () => _ = ExtractPagesAsync()),
            new Divider(vertical: true) { Margin = new Padding(8, 8, 8, 0) },
            new TextLabel("Page colour", Tone.Tertiary) { Font = AppFonts.Small, Margin = new Padding(0, 9, 6, 0) },
            _pagePaper,
            new TextLabel("Ruling", Tone.Tertiary) { Font = AppFonts.Small, Margin = new Padding(12, 9, 6, 0) },
            _pageRuling,
            new TextLabel("Size", Tone.Tertiary) { Font = AppFonts.Small, Margin = new Padding(16, 9, 0, 0) },
            size,
        ]);
        _pageBar.Controls.Add(row);
    }

    void BuildRedactBar()
    {
        var clear = new AppButton("Clear Marks", ButtonKind.Quiet, "trash") { LogicalHeight = 28, Margin = new Padding(0, 2, 4, 0) };
        clear.Click += (_, _) => ClearMarks();
        _preview.Click += (_, _) =>
        {
            _preview.Selected = !_preview.Selected;
            _canvas.PreviewRedactions = _preview.Selected;
        };
        var hint = new TextLabel("Marks stay see-through until you apply them. Preview shows how the copy will look.", Tone.Tertiary) { Font = AppFonts.Small, Margin = new Padding(12, 9, 0, 0) };
        _redactHint = hint;
        var row = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, Padding = new Padding(12, 4, 12, 0) };
        row.Controls.AddRange([_preview, clear, new Divider(vertical: true) { Margin = new Padding(8, 8, 0, 0) }, hint]);
        _redactBar.Controls.Add(row);
    }

    void BuildFindBar()
    {
        _findBox.Icon = "search";
        _findBox.Clearable = true;
        _findBox.Width = 280;
        _findBox.Margin = new Padding(0, 2, 0, 0);
        _findBox.Caption = "Find text and handwriting";
        foreach (AppButton button in new[] { _findPrevious, _findNext, _findClose }) button.Margin = new Padding(0, 2, 2, 0);
        Tips.Shared.SetToolTip(_findPrevious, "Previous (Shift+Enter)");
        Tips.Shared.SetToolTip(_findNext, "Next (Enter)");
        Tips.Shared.SetToolTip(_findClose, "Close (Esc)");
        _findBox.TextChanged += (_, _) => _ = FindAsync(keepPlace: false);
        _findBox.Box.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Enter) { StepFind(e.Shift ? -1 : 1); e.Handled = e.SuppressKeyPress = true; }
            else if (e.KeyCode == Keys.Escape) { CloseFind(); e.Handled = e.SuppressKeyPress = true; }
        };
        _findPrevious.Click += (_, _) => StepFind(-1);
        _findNext.Click += (_, _) => StepFind(1);
        _findClose.Click += (_, _) => CloseFind();
        var row = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, Padding = new Padding(12, 4, 12, 0) };
        row.Controls.AddRange([_findBox, _findCount, _findPrevious, _findNext, _findClose]);
        _findBar.Controls.Add(row);
        _reading.Tick += (_, _) => _ = ReadHandwritingAsync();
    }

    void OpenFind()
    {
        _findBar.Visible = true;
        _findBox.Focus();
        _findBox.Box.SelectAll();
        if (_findBox.Text.Length > 0) _ = FindAsync(keepPlace: true);
    }

    void CloseFind()
    {
        _findBar.Visible = false;
        _findRun++;
        _matches = [];
        _match = -1;
        _canvas.ShowFound([], -1);
        _canvas.Focus();
    }

    /// <summary>Opens the find bar with <paramref name="query"/> and shows its first match on or after a page (from Home's search).</summary>
    public void ShowFind(string query, int page)
    {
        if (!_loaded)
        {
            _pendingFind = (query, page);
            return;
        }
        _canvas.GoToPage(page);
        _findBar.Visible = true;
        _findBox.Text = query;
        _findBox.Focus();
    }

    /// <summary>
    /// Every place the words in the box appear: the file's own text, text boxes, and handwriting as read so far.
    /// With <paramref name="keepPlace"/> the current match stays where it was (the search ran again as handwriting
    /// was read); otherwise it's the first one from the page in view.
    /// </summary>
    async Task FindAsync(bool keepPlace)
    {
        int run = ++_findRun;
        string query = _findBox.Text.Trim();
        var found = new List<(int Page, RectangleF Box)>();
        if (query.Length > 0 && _document is { } document)
        {
            for (int i = 0; i < document.Pages.Count; i++)
            {
                PageEntry entry = document.Pages[i];
                if (!entry.IsBlank)
                {
                    List<List<PageWord>> words;
                    try { words = await WordsAsync(entry.Source); }
                    catch (Exception ex) when (ex is ToolException or IOException or InvalidOperationException) { words = []; }
                    if (run != _findRun || _document != document) return;
                    if (entry.SourcePage < words.Count)
                        found.AddRange(Finders.FindText([words[entry.SourcePage]], query).Select(match => (i, PagePainter.Unmirror(entry, match.Bounds))));
                }
                found.AddRange(Finders.FindText([entry.Handwriting], query).Select(match => (i, match.Bounds)));
                foreach (PageObject item in entry.Objects)
                    if (item.Kind == MarkKind.Text && !item.Hidden && item.Text.Contains(query, StringComparison.CurrentCultureIgnoreCase))
                        found.Add((i, ShapeGeometry.VisibleBounds(item)));
            }
        }
        if (run != _findRun) return;
        found = [.. found.OrderBy(match => match.Page).ThenBy(match => match.Box.Top).ThenBy(match => match.Box.Left)];
        (int Page, RectangleF Box)? was = keepPlace && _match >= 0 && _match < _matches.Count ? _matches[_match] : null;
        _matches = found;
        _match = found.Count == 0 ? -1
            : was is { } place ? Math.Max(0, found.FindIndex(match => match.Page > place.Page || match.Page == place.Page && match.Box.Top >= place.Box.Top - 1))
            : Math.Max(0, found.FindIndex(match => match.Page >= _canvas.CurrentPage));
        ShowMatch(reveal: !keepPlace);
    }

    void StepFind(int step)
    {
        if (_matches.Count == 0) return;
        _match = (_match + step + _matches.Count) % _matches.Count;
        ShowMatch(reveal: true);
    }

    void ShowMatch(bool reveal)
    {
        string query = _findBox.Text.Trim();
        _findCount.Text = query.Length == 0 ? "" : _matches.Count == 0 ? "No matches" : $"{_match + 1} of {_matches.Count}";
        _findPrevious.Enabled = _findNext.Enabled = _matches.Count > 1;
        _canvas.ShowFound(_matches, _match, reveal);
        if (query.Length > 0) ScreenReader.Say(this, _findCount.Text);
    }

    // Tidying handwriting -----------------------------------------------------------------------

    // Strokes already tidied, or written before tidying as you write was on: left alone by it.
    readonly HashSet<Guid> _tidied = [];

    void MarkTidied(EditDocument document)
    {
        foreach (PageObject item in document.Pages.SelectMany(page => page.Objects)) _tidied.Add(item.Id);
    }

    /// <summary>
    /// Tidying as you write: a moment after the pen lifts, what was written since is lined up with what's already on
    /// its line (or set on the ruling), at the page's size. Its own undo step, so Ctrl+Z gives the writing back.
    /// </summary>
    void TidyAsYouWrite()
    {
        _tidyTimer.Stop();
        if (!Shell.Settings.TidyAsYouWrite || _document is not { } document || IsDisposed) return;
        if (_canvas.IsInteracting)
        {
            _tidyTimer.Start();
            return;
        }
        var pages = document.Pages.Where(page => HandwritingReader.Writing(page).Any(item => !_tidied.Contains(item.Id))).ToList();
        if (pages.Count == 0) return;
        PushUndo();
        // The undo step above copied the document; the tidy changes the pages in use now.
        foreach (PageEntry page in pages)
        {
            var writing = HandwritingReader.Writing(page).ToList();
            var fresh = writing.Where(item => !_tidied.Contains(item.Id)).Select(item => item.Id).ToHashSet();
            List<PageWord> known = page.HandwritingSignature.Length > 0 ? page.Handwriting : [];
            HandwritingTidy.Tidy(writing, known, HandwritingTidy.Ruling(page), only: fresh);
            _tidied.UnionWith(fresh);
        }
        AfterChange();
    }

    /// <summary>The words in some writing: the page's, when read since it last changed, or read now.</summary>
    async Task<List<PageWord>> WordsInAsync(PageEntry page, IReadOnlyList<PageObject> writing, bool pageWords)
    {
        if (pageWords && page.Handwriting.Count > 0 && page.HandwritingSignature == HandwritingReader.Signature(page)) return page.Handwriting;
        if (!CanReadHandwriting.Value) return [];
        List<PageObject> copies = [.. writing.Select(item => item.Clone())];
        try { return await Task.Run(() => HandwritingReader.ReadAsync(copies)); }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or InvalidOperationException) { return []; }
    }

    /// <summary>The chosen pen strokes, and their page, while they are all still there.</summary>
    (int Page, List<PageObject> Writing)? ChosenWriting()
    {
        if (_document is null || _canvas.Selection.Count == 0) return null;
        int page = _canvas.SelectionPage;
        var writing = _canvas.Selection.Where(DocumentCanvas.IsWriting).ToList();
        return page < 0 || page >= _document.Pages.Count || writing.Count == 0 ? null : (page, writing);
    }

    async Task TidySelectionAsync()
    {
        if (ChosenWriting() is not var (page, writing)) return;
        EditDocument document = _document!;
        List<PageWord> words = await WordsInAsync(document.Pages[page], writing, pageWords: true);
        if (_document != document || IsDisposed) return;
        var live = writing.Where(document.Pages[page].Objects.Contains).ToList();
        if (live.Count == 0) return;
        PushUndo();
        int tidied = HandwritingTidy.Tidy(live, words, HandwritingTidy.Ruling(document.Pages[page]));
        foreach (PageObject item in live) _tidied.Add(item.Id);
        AfterChange();
        _canvas.Select(page, live, withGroups: false);
        Notify(tidied == 0 ? "Nothing there to tidy." : $"Tidied {Words.Count(tidied, "word", "words")}. Ctrl+Z puts it back as written.");
    }

    /// <summary>Replaces the chosen handwriting with a text box of what it says, where it was and about its size.</summary>
    async Task ConvertSelectionToTextAsync()
    {
        if (ChosenWriting() is not var (page, writing)) return;
        if (!CanReadHandwriting.Value)
        {
            Notify("Windows has no handwriting recogniser for your language. Add one in Settings › Time & language › Language.");
            return;
        }
        EditDocument document = _document!;
        List<PageWord> words = await WordsInAsync(document.Pages[page], writing, pageWords: false);
        if (_document != document || IsDisposed) return;
        if (words.Count == 0)
        {
            Notify("Couldn’t read any words there.");
            return;
        }
        // Lines top to bottom, words left to right.
        float height = words.Select(word => word.Bounds.Height).Order().ElementAt(words.Count / 2);
        var lines = new List<List<PageWord>>();
        foreach (PageWord word in words.OrderBy(word => word.Bounds.Top + word.Bounds.Height / 2))
        {
            float middle = word.Bounds.Top + word.Bounds.Height / 2;
            if (lines.LastOrDefault() is { } line && Math.Abs(line.Average(other => other.Bounds.Top + other.Bounds.Height / 2) - middle) < height * 0.6f) line.Add(word);
            else lines.Add([word]);
        }
        string text = string.Join("\n", lines.Select(line => string.Join(" ", line.OrderBy(word => word.Bounds.Left).Select(word => word.Text))));
        RectangleF area = writing.Select(item => item.Bounds).Aggregate(RectangleF.Union);
        if (_styles.Create(EditTool.Text) is not { } box) return;
        float size = Math.Clamp(MathF.Round(height * 0.8f), 6, 96);
        box.Text = text;
        box.FontSize = size;
        box.StrokeColor = writing[0].StrokeColor;
        box.Bounds = new RectangleF(area.X, area.Y, Math.Max(area.Width + size, size * 6), Math.Max(area.Height, lines.Count * size * 1.5f));
        var live = writing.Where(document.Pages[page].Objects.Contains).ToList();
        PushUndo();
        foreach (PageObject item in live) document.Pages[page].Objects.Remove(item);
        document.Pages[page].Objects.Add(box);
        AfterChange();
        _canvas.Select(page, [box]);
        Notify($"Turned the writing into text: “{(text.Length > 40 ? text[..40] + "…" : text)}”");
    }

    // Handwriting -------------------------------------------------------------------------------

    void QueueReading()
    {
        if (!CanReadHandwriting.Value || _document is null) return;
        _reading.Stop();
        _reading.Start();
    }

    /// <summary>
    /// Reads the handwriting of pages whose writing changed since it was last read. A page written on again while
    /// it is read keeps its new state; it's read again next time.
    /// </summary>
    async Task ReadHandwritingAsync()
    {
        _reading.Stop();
        if (_readingNow || _document is not { } document || IsDisposed) return;
        if (_canvas.IsInteracting)
        {
            _reading.Start();
            return;
        }
        _readingNow = true;
        bool changed = false;
        try
        {
            foreach (PageEntry page in document.Pages.ToList())
            {
                string signature = HandwritingReader.Signature(page);
                if (signature == page.HandwritingSignature) continue;
                var current = HandwritingReader.Writing(page).ToList();
                // Only the lines that changed are read again: a page full of writing takes the recogniser seconds of
                // every core. The first reading of a page reads all of it.
                RectangleF? band = page.HandwritingSignature.Length > 0 && _readStrokes.TryGetValue(page.Id, out var known) ? ChangedBand(page, current, known) : null;
                List<PageObject> writing = band is { } area
                    ? [.. current.Where(item => item.Bounds.Bottom >= area.Top && item.Bounds.Top <= area.Bottom).Select(item => item.Clone())]
                    : [.. current.Select(item => item.Clone())];
                // Grown to the whole of every stroke read, so no word is both kept and read again.
                if (band is not null && writing.Count > 0)
                    band = RectangleF.FromLTRB(0, Math.Min(band.Value.Top, writing.Min(item => item.Bounds.Top)), page.Width, Math.Max(band.Value.Bottom, writing.Max(item => item.Bounds.Bottom)));
                List<PageWord> words;
                try { words = writing.Count == 0 ? [] : await Task.Run(() => HandwritingReader.ReadAsync(writing)); }
                catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or InvalidOperationException)
                {
                    ActivityLog.Error("reading handwriting", ex);
                    return;
                }
                if (IsDisposed || _document != document) return;
                // The page as it is now: written on meanwhile, it waits for the next reading.
                if (document.Pages.FirstOrDefault(entry => entry.Id == page.Id) is not { } now || HandwritingReader.Signature(now) != signature) continue;
                if (band is { } read)
                    words = [.. now.Handwriting.Where(word => word.Bounds.Top + word.Bounds.Height / 2 is var middle && (middle < read.Top || middle > read.Bottom)), .. words];
                now.Handwriting = words;
                now.HandwritingSignature = signature;
                NoteRead(now);
                changed = true;
            }
        }
        finally { _readingNow = false; }
        if (!changed || IsDisposed) return;
        if (_findBar.Visible) _ = FindAsync(keepPlace: true);
        // A notebook saves the words with it, so other apps can search them and Sheaf needn't read them again.
        if (_notebook)
        {
            _state = ++_nextState;
            UpdateState();
        }
    }

    // For each page, the strokes its words were read from and where they were, so a change re-reads only its lines.
    readonly Dictionary<Guid, Dictionary<Guid, RectangleF>> _readStrokes = [];

    void NoteRead(PageEntry page) => _readStrokes[page.Id] = HandwritingReader.Writing(page).ToDictionary(item => item.Id, item => item.Bounds);

    /// <summary>
    /// The band of the page (its full width) where writing was added, moved, changed or erased since it was read,
    /// half a line taller at either side; null when nothing there changed.
    /// </summary>
    static RectangleF? ChangedBand(PageEntry page, List<PageObject> current, Dictionary<Guid, RectangleF> known)
    {
        var ids = current.Select(item => item.Id).ToHashSet();
        var boxes = current.Where(item => !known.TryGetValue(item.Id, out RectangleF was) || was != item.Bounds).Select(item => item.Bounds)
            .Concat(known.Where(pair => !ids.Contains(pair.Key)).Select(pair => pair.Value)).ToList();
        if (boxes.Count == 0) return null;
        float line = page.Handwriting.Count > 0 ? page.Handwriting.Select(word => word.Bounds.Height).Order().ElementAt(page.Handwriting.Count / 2) : 20;
        return RectangleF.FromLTRB(0, boxes.Min(box => box.Top) - line / 2, page.Width, boxes.Max(box => box.Bottom) + line / 2);
    }

    Control BuildStatusBar()
    {
        var bar = new Surface { Dock = DockStyle.Bottom, Height = Theme.StatusBarHeight, Borders = AnchorStyles.Top };
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Padding = new Padding(14, 0, 8, 0) };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        _zoomBox.Height = 24;
        _zoomBox.Box.Font = AppFonts.MonoSmall;
        _zoomBox.Box.TextAlign = HorizontalAlignment.Center;
        _zoomBox.Box.MaxLength = 3;
        foreach (Control control in new Control[] { _zoomOut, _zoomBox, _zoomIn, _fit }) control.Margin = Padding.Empty;
        _zoomBox.Margin = new Padding(4, 0, 0, 0);
        _autosaveToggle.Margin = new Padding(0, 0, 12, 0);
        _autosaveToggle.Click += (_, _) => ToggleAutosave();
        _zoomBar = Make.Row(_autosaveToggle, _zoomOut, _zoomBox, _zoomUnit, _zoomIn, _fit);
        _zoomBar.Anchor = AnchorStyles.Right;
        layout.Controls.Add(_status, 0, 0);
        layout.Controls.Add(_zoomBar, 1, 0);
        bar.Controls.Add(layout);
        Tips.Shared.SetToolTip(_zoomOut, "Zoom out (Ctrl+−)");
        Tips.Shared.SetToolTip(_zoomIn, "Zoom in (Ctrl++)");
        Tips.Shared.SetToolTip(_fit, "Fit the page width (Ctrl+0)");
        Tips.Shared.SetToolTip(_zoomBox, "Type a zoom and press Enter");
        _zoomBox.EnterPressed += (_, _) => ApplyZoom();
        _zoomBox.Box.KeyDown += (_, e) =>
        {
            if (e.KeyCode != Keys.Escape) return;
            e.SuppressKeyPress = true;
            _canvas.Focus();
        };
        _zoomBox.Box.GotFocus += (_, _) => _zoomBox.Box.BeginInvoke(_zoomBox.Box.SelectAll);
        _zoomBox.Box.Leave += (_, _) => UpdateStatus();
        return bar;
    }

    /// <summary>Zooms to the percentage typed in the status bar (25 to 400).</summary>
    void ApplyZoom()
    {
        if (_zoomBox.Number is { } percent) _canvas.ZoomTo(percent);
        _canvas.Focus();
        UpdateStatus();
    }

    void WireEvents()
    {
        _canvas.NewObject = _styles.Create;
        _canvas.EditingTools = _styleBar;
        _canvas.EditorSelectionChanged += (_, _) => _styleBar.SyncEditing();
        _canvas.PickImage = PickImage;
        _canvas.CurrentSignature = CurrentSignature;
        _canvas.Placed += (_, item) => { if (item.Kind == MarkKind.Note) _inspector.EditComment(); };
        _canvas.FieldClicked += (_, field) => ClickField(field);
        _canvas.SelectText = SelectText;
        _canvas.TextBetween = TextBetween;
        _canvas.IsOverText = IsOverText;
        _canvas.RenderForLift = (entry, width) => _renderer?.RenderOnceAsync(entry, width) ?? Task.FromResult<Bitmap?>(null);
        _styleBar.Notice += (_, text) => Notify(text);
        _redactPanel.CoverChanged += (_, _) => ChangeCover();
        _redactPanel.FindRequested += (_, request) => _ = FindAsync(request);
        _redactPanel.MarkPicked += (_, row) => _canvas.Reveal(row.Page, row.Item);
        _redactPanel.MarkRemoved += (_, row) => { _canvas.Select(row.Page, [row.Item]); _canvas.DeleteSelection(); };
        _redactPanel.ApplyRequested += (_, _) => _ = ApplyRedactionsAsync();
        _signPanel.FieldChanged += (_, pair) => SetField(pair.Key, pair.Value);
        _canvas.BeforeChange += (_, _) => PushUndo();
        _canvas.Changed += (_, _) => AfterChange(_canvas.ChangedPage, onCanvas: true);
        _canvas.SelectionChanged += (_, _) => SyncPanels();
        _canvas.ViewChanged += (_, _) => { _strip.ShowCurrent(_canvas.CurrentPage); UpdateStatus(); _inspector.Sync(); };
        _canvas.ToolFinished += (_, _) => { _rail.Show(_canvas.Tool); _styleBar.Sync(); };
        _rail.ToolChosen += (_, tool) => ChooseTool(tool, announce: true);
        _modes.Changed += (_, _) => SetMode(_modes.Value);
        _inspector.KeepEditableChanged += (_, _) => _canvas.Focus();
        _canvas.AddPageRequested += (_, _) => AppendPage();
        _canvas.TidyRequested += (_, _) => _ = TidySelectionAsync();
        _canvas.ConvertToTextRequested += (_, _) => _ = ConvertSelectionToTextAsync();
        _styleBar.TidyRequested += (_, _) => _ = TidySelectionAsync();
        _styleBar.ConvertToTextRequested += (_, _) => _ = ConvertSelectionToTextAsync();
        _styleBar.TidyAsYouWrite = () => Shell.Settings.TidyAsYouWrite;
        _styleBar.TidyAsYouWriteToggled += (_, _) =>
        {
            Shell.Settings.TidyAsYouWrite = !Shell.Settings.TidyAsYouWrite;
            Shell.SaveSettings();
            // What's already written stays as it is; from now on, new writing is tidied a moment after each pause.
            if (_document is not null) MarkTidied(_document);
            Notify(Shell.Settings.TidyAsYouWrite ? "Handwriting is tidied a moment after you pause." : "Handwriting stays as you write it.");
        };
        // The first time a pen is used on this PC, fingers stop drawing (unless that was turned off).
        _canvas.PenUsed += (_, _) =>
        {
            if (Shell.Settings.PenSeen) return;
            Shell.Settings.PenSeen = true;
            Shell.SaveSettings();
        };
        _styleBar.PenSeen = () => Shell.Settings.PenSeen;
        _styleBar.PenOnlyToggled += (_, _) =>
        {
            Shell.Settings.PenOnly = !Shell.Settings.PenOnly;
            Shell.SaveSettings();
            Notify(Shell.Settings.PenOnly ? "Fingers scroll and zoom; the pen draws." : "Fingers draw too.");
        };
        SettingsStore.Saved += OnSettingsSaved;
        ApplyPenSettings();
        foreach (PageStrip strip in new[] { _strip, _grid })
            strip.SectionAt = index => _document?.Notebook is { } notebook && index < _document.Pages.Count
                ? notebook.Sections.FirstOrDefault(section => section.PageId == _document.Pages[index].Id)?.Name : null;
        _autosave.Tick += (_, _) => _ = AutosaveAsync();
        _tidyTimer.Tick += (_, _) => TidyAsYouWrite();
        _inspector.PaperChosen += (_, color) => PaintPage(_canvas.CurrentPage, color);
        _inspector.RulingChosen += (_, change) => RulePage(_canvas.CurrentPage, change);
        _inspector.PaperToAllRequested += (_, _) => PaperToAll(_canvas.CurrentPage);

        foreach (PageStrip strip in new[] { _strip, _grid })
        {
            strip.MoveRequested += (_, target) => MovePages(strip.SelectedPages, target);
            strip.MenuRequested += (_, point) => ShowPageMenu(strip, point);
            strip.DeleteRequested += (_, _) => DeletePages();
        }
        _strip.PageActivated += (_, page) => _canvas.GoToPage(page);
        _grid.PageOpened += (_, page) => { SetMode(DocumentMode.Edit); _canvas.GoToPage(page); };
        _addPages.Click += (_, _) => ShowAddPagesMenu();

        _file.Click += (_, _) => ShowFileMenu();
        _export.Click += (_, _) => ShowExportMenu();
        _save.Click += (_, _) => _ = SaveAsync();
        _undo.Click += (_, _) => Undo();
        _redo.Click += (_, _) => Redo();
        _history.Click += (_, _) => ShowHistory();
        _zoomIn.Click += (_, _) => _canvas.ZoomIn();
        _zoomOut.Click += (_, _) => _canvas.ZoomOut();
        _fit.Click += (_, _) => _canvas.FitWidth();
        _status.Click += (_, _) => { if (_status.Tag is string file && File.Exists(file)) Native.ShowInExplorer(file); };
    }

    // Loading -----------------------------------------------------------------------------------

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        SetMode(_mode);
        UpdateState();
        _ = LoadAsync();
    }

    // A renderer made as the file starts opening, so Windows' PDF engine opens it while Sheaf reads it and lays the tab
    // out: the first page can then render as soon as the views are set up, rather than only start opening then.
    PageRenderer? _earlyRenderer;

    async Task LoadAsync()
    {
        _failed = false;
        _message.Visible = false;
        SetBusy(true, _path is null ? "" : "Opening…");
        if (_path is { } opening && _renderer is null && _earlyRenderer is null)
        {
            _earlyRenderer = new PageRenderer(source => _document?.Sources[source] ?? opening);
            _ = WarmAsync(_earlyRenderer);
        }
        string? password = null;
        bool retry = false;
        while (true)
        {
            try
            {
                string? path = _path;
                string folder = _workFolder;
                string? attempt = password;
                ImageStart? image = _image;
                EditDocument document = await Task.Run(() => path is not null ? DocumentStore.Open(path, folder, attempt)
                    : image is not null ? ImageDocument(image, folder)
                    : NewBlank(_blank, folder));
                if (IsDisposed) return;
                Show(document);
                break;
            }
            catch (PasswordException)
            {
                password = PasswordDialog.Ask(FindForm(), Title, retry);
                retry = true;
                if (password is not null) continue;
                ShowMessage("This PDF Is Locked", "Sheaf needs its password to open it.", "Enter Password…");
                break;
            }
            catch (Exception ex)
            {
                // Damaged files fail deep inside the PDF reader in many ways; all of them end here.
                ActivityLog.Error($"opening {_path}", ex);
                ShowMessage("Sheaf Couldn’t Open This File", ex is ToolException or IOException ? ex.Message : "The file looks damaged, or it isn’t a PDF.", "Try Again");
                break;
            }
        }
        if (!IsDisposed) SetBusy(false, "");
    }

    static async Task WarmAsync(PageRenderer renderer)
    {
        // Only a head start: a file the engine can't open is reported when its page is drawn.
        try { await renderer.PreviewAsync(0); }
        catch (Exception) { }
    }

    void Show(EditDocument document)
    {
        _document = document;
        MarkTidied(document);
        // Pages whose words were saved with them: what they were read from is what's there now.
        foreach (PageEntry entry in document.Pages.Where(entry => entry.HandwritingSignature.Length > 0 && entry.HandwritingSignature == HandwritingReader.Signature(entry)))
            NoteRead(entry);
        _renderer?.Dispose();
        _renderer = _earlyRenderer ?? new PageRenderer(source => _document!.Sources[source]);
        // The early renderer read the file being opened; from now on pages come from the working copy, and the file
        // itself is let go of, or saving over it would be refused.
        if (_earlyRenderer is not null) _renderer.Reopen();
        _earlyRenderer = null;
        _renderer.ThumbnailWidth = 360;
        _renderer.ThumbnailReady += (_, _) => { _strip.Invalidate(); _grid.Invalidate(); };
        _canvas.Load(document, _renderer);
        _strip.Load(document, _renderer);
        _grid.Load(document, _renderer);
        _signPanel.Sync(document);
        _loaded = true;
        if (document.Fields.Count > 0 && !_modeChosen) _mode = DocumentMode.Sign;
        if (_notebook)
        {
            document.Notebook ??= new NotebookMeta();
            _inspector.NotebookMode = true;
            _canvas.ShowAddPage = true;
        }
        SetMode(_mode);
        SyncPanels();
        UpdateState();
        if (_notebook && _mode == DocumentMode.Edit)
        {
            // Where it was left, once the pages are laid out at the window's width.
            int last = document.Notebook!.LastPage;
            BeginInvoke(() =>
            {
                if (IsDisposed || _document != document) return;
                if (last > 0 && _pendingFind is null) _canvas.GoToPage(last);
                ChooseTool(EditTool.Draw);
            });
        }
        if (_pendingFind is var (query, page))
        {
            _pendingFind = null;
            BeginInvoke(() => { if (!IsDisposed) ShowFind(query, page); });
        }
        if (_path is not null) ActivityLog.Write($"Opened {_path} ({Words.Pages(document.Pages.Count)}, {Words.Count(document.ObjectCount, "object", "objects")} kept editable)");
    }

    void ShowMessage(string title, string text, string action)
    {
        _message.Controls.Clear();
        var retry = new AppButton(action, ButtonKind.Secondary);
        retry.Click += (_, _) => _ = LoadAsync();
        var stack = Make.Stack(Make.Title(title), Make.Paragraph(text), retry);
        retry.Margin = new Padding(0, 16, 0, 0);
        retry.Anchor = AnchorStyles.Left;
        stack.Anchor = AnchorStyles.None;
        stack.Width = 420;
        stack.MaximumSize = new Size(420, 0);
        var center = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 1 };
        center.Controls.Add(stack);
        _message.Controls.Add(center);
        _failed = true;
        _canvas.Visible = _grid.Visible = false;
        _message.Visible = true;
        _message.BringToFront();
    }

    // Modes and tools ---------------------------------------------------------------------------

    public void SetMode(string mode) => SetMode(EditorModes.Parse(mode));

    void SetMode(DocumentMode mode)
    {
        _mode = mode;
        _canvas.CommitTextEdit();
        // The panels change in one go: nothing below the header draws until the new mode is laid out, so the
        // switch shows as one clean frame while the mode bar's highlight keeps moving.
        Control[] changing = [_body, _styleBar, _redactBar, _pageBar];
        bool frozen = IsHandleCreated && Visible;
        if (frozen) foreach (Control part in changing) Native.PauseDrawing(part);
        // The panels are laid out once, in their new places: laid out after each one shows or hides, the page
        // would stretch to the full width and back, and its pages be measured for each step.
        SuspendLayout();
        _body.SuspendLayout();
        _modes.Value = mode;
        bool pages = mode == DocumentMode.Pages;
        bool ready = !_failed;
        _rail.Visible = !pages;
        ApplyPanels();
        _redactBar.Visible = mode == DocumentMode.Redact;
        _canvas.ShowFields = mode == DocumentMode.Sign;
        if (mode != DocumentMode.Redact && _preview.Selected) { _preview.Selected = false; _canvas.PreviewRedactions = false; }
        if (mode is DocumentMode.Edit or DocumentMode.Comment or DocumentMode.Redact) ReadWordsInBackground();
        _styleBar.Visible = !pages && mode != DocumentMode.Redact;
        _pageBar.Visible = pages;
        _canvas.Visible = ready && !pages;
        _grid.Visible = ready && pages;
        _zoomBar.Visible = !pages;
        _rail.SetTools(mode);
        _inspector.ShowComments(mode == DocumentMode.Comment);
        _styleBar.IdleHint = mode switch
        {
            DocumentMode.Comment => "Highlight, underline or strike through text, or add a note. Notes become comments every PDF app shows.",
            DocumentMode.Sign => "Place your signature, text, the date or a tick where the form needs them.",
            DocumentMode.Redact => "Mark what to hide with the tools on the left.",
            _ => "Pick a tool on the left, or select something on the page to change it.",
        };
        _body.ResumeLayout(true);
        ResumeLayout(true);
        ChooseTool(EditTool.Select);
        if (pages)
        {
            _grid.SelectPages([_canvas.CurrentPage]);
            _grid.Focus();
        }
        else if (_loaded) _canvas.Focus();
        // The pages are placed for the canvas's new size before anything draws, not a moment after it.
        _canvas.SettleLayout();
        if (frozen) foreach (Control part in changing) if (part.Visible) Native.ResumeDrawing(part); else Native.EnableDrawing(part);
    }

    bool PagesOpen => _showPages ?? !_narrowPages;

    bool SideOpen => _showSide ?? !_narrowSide;

    /// <summary>Shows the side panels the mode has, unless the window is too narrow for them or they were hidden.</summary>
    void ApplyPanels()
    {
        bool pages = _mode == DocumentMode.Pages;
        SuspendLayout();
        _body.SuspendLayout();
        _pagesPanel.Visible = !pages && PagesOpen;
        _inspector.Visible = !pages && _mode is not (DocumentMode.Sign or DocumentMode.Redact) && SideOpen;
        _signPanel.Visible = _mode == DocumentMode.Sign && SideOpen;
        _redactPanel.Visible = _mode == DocumentMode.Redact && SideOpen;
        _pagesToggle.Selected = PagesOpen;
        _sideToggle.Selected = SideOpen;
        // Greyed rather than hidden in Pages: hiding them would slide the mode bar along under the pointer.
        _pagesToggle.Enabled = _sideToggle.Enabled = !pages;
        _body.ResumeLayout(true);
        ResumeLayout(true);
    }

    /// <summary>
    /// Fits the editor to the window: as it narrows, the thumbnails and then the right-hand panel fold away (the
    /// buttons at the ends of the header bring them back), the Pages bar shows icons only, and the header drops
    /// the buttons that have keys (Ctrl+Z, Ctrl+Y; History stays in the File menu).
    /// </summary>
    /// <summary>
    /// Lays the bars out for the window's shape. Upright or narrow, the top bar and the style bar either take two rows
    /// (or more for the style bar) or keep one row that scrolls sideways, as chosen in Settings; a change of shape
    /// fades from the old layout to the new.
    /// </summary>
    void ApplyBarLayout(int width, int height)
    {
        bool compact = height > width || width < 980;
        bool twoRows = compact && Shell.Settings.BarLayout == BarLayout.TwoRows;
        if (_barLayout == (compact, twoRows) || _header is null || _headerLayout is null || _headerRight is null) return;
        bool first = _barLayout is null;
        void Change()
        {
            _barLayout = (compact, twoRows);
            _headerLayout.SuspendLayout();
            _headerLayout.RowStyles.Clear();
            _headerLayout.RowCount = twoRows ? 2 : 1;
            for (int row = 0; row < _headerLayout.RowCount; row++) _headerLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100f / _headerLayout.RowCount));
            _headerLayout.SetCellPosition(_headerRight, new TableLayoutPanelCellPosition(twoRows ? 0 : 2, twoRows ? 1 : 0));
            _headerLayout.SetColumnSpan(_headerRight, twoRows ? 3 : 1);
            _headerLayout.ResumeLayout(true);
            _header.Height = LogicalToDeviceUnits(Theme.HeaderHeight) * (twoRows ? 2 : 1) - (twoRows ? LogicalToDeviceUnits(10) : 0);
            _styleBar.Wrap = twoRows;
            _headerScroll = 0;
            PlaceHeader();
        }
        // Not while the window is being dragged to a new size, nor the first time.
        if (first || Control.MouseButtons != MouseButtons.None || !IsHandleCreated || !Visible || !Motion.Enabled) Change();
        else LayoutFade.Run(this, Change);
    }

    /// <summary>One scrolling row: the top bar's buttons slide sideways within it, with arrows at the ends while some are out of sight.</summary>
    void PlaceHeader()
    {
        if (_header is null || _headerLayout is null) return;
        bool scrolls = _barLayout is { Compact: true, TwoRows: false };
        int needed = _headerLayout.GetPreferredSize(new Size(0, _header.ClientSize.Height)).Width;
        int overflow = scrolls ? Math.Max(0, needed - _header.ClientSize.Width) : 0;
        _headerScroll = Math.Clamp(_headerScroll, 0, overflow);
        if (overflow > 0)
        {
            _headerLayout.Dock = DockStyle.None;
            _headerLayout.SetBounds(-_headerScroll, 0, needed, _header.ClientSize.Height - 1);
        }
        else _headerLayout.Dock = DockStyle.Fill;
        int arrow = LogicalToDeviceUnits(28), top = (_header.ClientSize.Height - _headerBack.Height) / 2;
        _headerBack.SetBounds(0, top, arrow, _headerBack.Height);
        _headerMore.SetBounds(_header.ClientSize.Width - arrow, top, arrow, _headerMore.Height);
        _headerBack.Visible = overflow > 0 && _headerScroll > 0;
        _headerMore.Visible = overflow > 0 && _headerScroll < overflow;
        _headerBack.BringToFront();
        _headerMore.BringToFront();
    }

    void ScrollHeader(int by)
    {
        if (_barLayout is not { Compact: true, TwoRows: false }) return;
        _headerScroll += by;
        PlaceHeader();
    }

    void FitToWidth()
    {
        if (!_built) return;
        int width = (int)Math.Round(Width * 96f / Math.Max(96, DeviceDpi));
        if (width <= 0) return;
        ApplyBarLayout(width, (int)Math.Round(Height * 96f / Math.Max(96, DeviceDpi)));
        bool narrowPages = width < 1150, narrowSide = width < 940, narrowBars = width < 1120, narrowHeader = width < 900;
        if (narrowPages != _narrowPages || narrowSide != _narrowSide)
        {
            _narrowPages = narrowPages;
            _narrowSide = narrowSide;
            ApplyPanels();
        }
        if (narrowBars != _narrowBars)
        {
            _narrowBars = narrowBars;
            foreach (var (button, text) in _pageBarButtons) button.Text = narrowBars ? "" : text;
            if (_redactHint is not null) _redactHint.Visible = !narrowBars;
        }
        // Room on two rows, or a row that scrolls, keeps every button; one fixed row lets the keyed ones go.
        bool roomy = _barLayout is { Compact: true };
        if (narrowHeader != _narrowHeader || roomy)
        {
            _narrowHeader = narrowHeader;
            _history.Visible = !narrowHeader || roomy;
        }
        _undo.Visible = _redo.Visible = width >= 840 || roomy;
    }

    protected override void OnSizeChanged(EventArgs e)
    {
        base.OnSizeChanged(e);
        FitToWidth();
    }

    void ChooseTool(EditTool tool, bool announce = false)
    {
        _canvas.Tool = tool;
        _rail.Show(tool);
        _styleBar.Sync();
        if (_loaded && _canvas.Visible) _canvas.Focus();
        if (announce && _rail.Tools.FirstOrDefault(railTool => railTool.Tool == tool) is { } chosen)
            ScreenReader.Say(_canvas, tool is EditTool.Select or EditTool.Hand ? $"{chosen.Name} tool" : $"{chosen.Name} tool. Drag on the page, or press Enter to place one in the middle.");
    }

    byte[]? PickImage()
    {
        string? path = Shell.PickFiles(FileKind.Image, multiple: false).FirstOrDefault();
        if (path is null) return null;
        try
        {
            return ImageLook.Fit(File.ReadAllBytes(path));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Notify($"Couldn’t read {Path.GetFileName(path)}: {ex.Message}");
            return null;
        }
    }

    /// <summary>The saved signature, ready to place; asks for one the first time.</summary>
    PageObject? CurrentSignature()
    {
        PageObject? signature = SignatureStore.Load() ?? _signPanel.CreateSignature();
        if (signature is null) return null;
        PageObject copy = signature.Clone();
        copy.Id = Guid.NewGuid();
        return copy;
    }

    void ClickField(FormField field)
    {
        if (field.Kind == FieldKind.CheckBox)
            SetField(field.Name, _document!.FieldValues.GetValueOrDefault(field.Name, field.Value) == "true" ? "false" : "true");
        else
            _signPanel.FocusField(field.Name);
    }

    void SetField(string name, string value)
    {
        if (_document is null || _document.FieldValues.GetValueOrDefault(name) == value) return;
        PushUndo();
        _document.FieldValues[name] = value;
        _signPanel.Sync(_document);
        AfterChange();
    }

    public override bool AcceptDrop(string[] paths)
    {
        if (_document is null || _mode == DocumentMode.Pages) return false;
        var images = paths.Where(path => FileKinds.Of(path) == FileKind.Image).ToList();
        if (images.Count == 0) return false;
        PlaceImages(images);
        return true;
    }

    /// <summary>Puts dropped images in the middle of the page in view, one slightly below the other.</summary>
    void PlaceImages(IEnumerable<string> paths)
    {
        int page = _canvas.CurrentPage;
        PageEntry entry = _document!.Pages[page];
        var added = new List<PageObject>();
        PushUndo();
        foreach (string path in paths)
        {
            PageObject item = _styles.Create(EditTool.Image);
            try { item.ImageData = ImageLook.Fit(File.ReadAllBytes(path)); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }
            if (ImageCache.Get(item) is not { } image) continue;
            float width = Math.Min(entry.Width * 0.6f, image.Width * 72f / Math.Max(1, image.HorizontalResolution));
            float height = width * image.Height / image.Width;
            item.Bounds = new RectangleF((entry.Width - width) / 2, (entry.Height - height) / 2 + added.Count * 16, width, height);
            entry.Objects.Add(item);
            added.Add(item);
        }
        if (added.Count == 0) { DropUndo(); return; }
        AfterChange();
        SetMode(_mode == DocumentMode.Edit ? _mode : DocumentMode.Edit);
        _canvas.Select(page, added);
    }

    // Undo --------------------------------------------------------------------------------------

    void PushUndo()
    {
        if (_document is null) return;
        _undoStack.Add((_document.Clone(), _state));
        if (_undoStack.Count > UndoLimit) _undoStack.RemoveAt(0);
        _redoStack.Clear();
        _state = ++_nextState;
    }

    /// <summary>Takes back an undo step that ended up changing nothing.</summary>
    void DropUndo()
    {
        if (_undoStack.Count == 0) return;
        _state = _undoStack[^1].State;
        _undoStack.RemoveAt(_undoStack.Count - 1);
    }

    void Undo()
    {
        _canvas.CommitTextEdit();
        if (_undoStack.Count == 0 || _document is null) return;
        _redoStack.Add((_document.Clone(), _state));
        var (document, state) = _undoStack[^1];
        _undoStack.RemoveAt(_undoStack.Count - 1);
        Restore(document, state);
    }

    void Redo()
    {
        _canvas.CommitTextEdit();
        if (_redoStack.Count == 0 || _document is null) return;
        _undoStack.Add((_document.Clone(), _state));
        var (document, state) = _redoStack[^1];
        _redoStack.RemoveAt(_redoStack.Count - 1);
        Restore(document, state);
    }

    /// <summary>Every step that can be undone or redone, newest at the top; picking one goes straight to it.</summary>
    void ShowHistory()
    {
        if (_document is null) return;
        _canvas.CommitTextEdit();
        // Oldest first: what undo would bring back, then now, then what redo would.
        var states = _undoStack.Select(step => step.Document).Append(_document).Concat(Enumerable.Reverse(_redoStack).Select(step => step.Document)).ToList();
        int now = _undoStack.Count;
        var menu = Menus.Create();
        for (int step = states.Count - 1; step >= 1; step--)
        {
            int target = step;
            ToolStripMenuItem item = Menus.Item(StepName(states[step - 1], states[step]), () => GoToStep(target), isChecked: step == now);
            // Undone steps stay greyed until they are redone or something new replaces them.
            if (step > now) item.ForeColor = Theme.Current.Text3;
            menu.Items.Add(item);
            if (menu.Items.Count == 30) break;
        }
        if (menu.Items.Count > 0) menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(Menus.Item(_undoStack.Count + _redoStack.Count >= UndoLimit ? "Earliest Kept Step" : "As Opened", () => GoToStep(0), isChecked: now == 0));
        menu.Closed += (_, _) => BeginInvoke(menu.Dispose);
        Menus.Show(menu, _history, Menus.Below(_history));
    }

    /// <summary>Undoes or redoes as many steps as it takes to reach <paramref name="target"/>, redrawing once.</summary>
    void GoToStep(int target)
    {
        if (_document is null || target == _undoStack.Count) return;
        EditDocument document = _document.Clone();
        long state = _state;
        while (_undoStack.Count > target)
        {
            _redoStack.Add((document, state));
            (document, state) = _undoStack[^1];
            _undoStack.RemoveAt(_undoStack.Count - 1);
        }
        while (_undoStack.Count < target && _redoStack.Count > 0)
        {
            _undoStack.Add((document, state));
            (document, state) = _redoStack[^1];
            _redoStack.RemoveAt(_redoStack.Count - 1);
        }
        Restore(document, state);
    }

    /// <summary>A name for what changed between two versions, worked out by comparing them.</summary>
    static string StepName(EditDocument before, EditDocument after)
    {
        static string Title(string text) => CultureInfo.CurrentCulture.TextInfo.ToTitleCase(text);
        if (before.Pages.Count != after.Pages.Count)
        {
            int difference = after.Pages.Count - before.Pages.Count;
            return Title($"{(difference > 0 ? "Added" : "Removed")} {Words.Pages(Math.Abs(difference))}");
        }
        if (!before.Pages.Select(page => page.Id).SequenceEqual(after.Pages.Select(page => page.Id))) return "Moved Pages";
        var pairs = before.Pages.Zip(after.Pages).ToList();
        if (pairs.Any(pair => pair.First.Rotation != pair.Second.Rotation)) return "Turned Pages";
        if (pairs.Any(pair => pair.First.MirrorX != pair.Second.MirrorX || pair.First.MirrorY != pair.Second.MirrorY)) return "Mirrored Pages";
        if (pairs.Any(pair => pair.First.Background != pair.Second.Background)) return "Paper Colour";
        if (pairs.Any(pair => (pair.First.Paper, pair.First.PaperSpacing, pair.First.PaperLines) != (pair.Second.Paper, pair.Second.PaperSpacing, pair.Second.PaperLines))) return "Paper Lines";
        if (!(before.Notebook?.Sections ?? []).SequenceEqual(after.Notebook?.Sections ?? [])) return "Sections";

        var old = before.Pages.SelectMany(page => page.Objects).ToDictionary(item => item.Id);
        var now = after.Pages.SelectMany(page => page.Objects).ToDictionary(item => item.Id);
        var added = now.Values.Where(item => !old.ContainsKey(item.Id)).ToList();
        var removed = old.Values.Where(item => !now.ContainsKey(item.Id)).ToList();
        string Name(PageObject item) => item.Kind == MarkKind.Text ? "Text" : Title(ToolStyles.Describe(item));
        string Several(List<PageObject> items) => items.Count == 1 ? Name(items[0]) : $"{items.Count} Objects";
        if (added.Any(item => item.Comment == "Lifted area")) return "Lifted an Area";
        if (added.Count > 0 && removed.Count == 0) return $"Added {Several(added)}";
        if (removed.Count > 0 && added.Count == 0) return $"Deleted {Several(removed)}";
        if (added.Count > 0) return "Replaced Objects";

        var changed = now.Values.Where(item => old.TryGetValue(item.Id, out PageObject? earlier) && !Same(earlier, item)).ToList();
        if (changed.Count > 0)
        {
            PageObject first = changed[0], earlier = old[first.Id];
            string what = changed.Count == 1 ? Name(first) : $"{changed.Count} Objects";
            if (first.Text != earlier.Text) return "Edited Text";
            if (first.Group != earlier.Group) return first.Group is null ? "Ungrouped" : "Grouped";
            if (first.Hidden != earlier.Hidden) return first.Hidden ? $"Hid {what}" : $"Showed {what}";
            if (first.Bounds.Size != earlier.Bounds.Size) return $"Resized {what}";
            if (first.Bounds != earlier.Bounds) return $"Moved {what}";
            return $"Restyled {what}";
        }
        bool reordered = before.Pages.Zip(after.Pages).Any(pair => !pair.First.Objects.Select(item => item.Id).SequenceEqual(pair.Second.Objects.Select(item => item.Id)));
        if (reordered) return "Arranged Objects";
        if (!before.FieldValues.OrderBy(pair => pair.Key).SequenceEqual(after.FieldValues.OrderBy(pair => pair.Key))) return "Filled In the Form";
        return "Change";
    }

    static bool Same(PageObject a, PageObject b) =>
        a.Bounds == b.Bounds && a.Text == b.Text && a.StrokeColor == b.StrokeColor && a.FillColor == b.FillColor && a.StrokeWidth == b.StrokeWidth
        && a.Opacity == b.Opacity && a.CornerRadius == b.CornerRadius && a.FontFamily == b.FontFamily && a.FontSize == b.FontSize && a.Bold == b.Bold
        && a.Italic == b.Italic && a.Align == b.Align && a.Anchor == b.Anchor && a.Hidden == b.Hidden && a.Group == b.Group && a.Pen == b.Pen
        && a.StartEnd == b.StartEnd && a.EndEnd == b.EndEnd && a.Sweep == b.Sweep && a.Kind == b.Kind && a.Comment == b.Comment
        && a.Cover == b.Cover && (a.ImageData?.Length ?? 0) == (b.ImageData?.Length ?? 0)
        && a.Strokes.Count == b.Strokes.Count && a.Strokes.Zip(b.Strokes).All(pair => pair.First.SequenceEqual(pair.Second));

    /// <summary>Shows an earlier or later version. Source files only ever get added, so the newest list is kept.</summary>
    void Restore(EditDocument document, long state)
    {
        if (document.Sources.Count < _document!.Sources.Count) document.Sources = _document.Sources;
        _document = document;
        _state = state;
        ReloadViews();
        UpdateState();
    }

    void ReloadViews(bool keepOffset = false)
    {
        _canvas.Reload(_document!, keepOffset);
        _strip.Load(_document!, _renderer!);
        _grid.Load(_document!, _renderer!);
        _signPanel.Sync(_document!);
        SyncPanels();
    }

    /// <summary>
    /// After an edit: the thumbnails of <paramref name="page"/> (all of them when it isn't known) and the panels are
    /// brought up to date; the canvas too, unless the edit was made on it, which then drew just what changed.
    /// </summary>
    void AfterChange(int page = -1, bool onCanvas = false)
    {
        _strip.ForgetThumbnails(page);
        _grid.ForgetThumbnails(page);
        if (!onCanvas) _canvas.Invalidate();
        SyncPanels();
        UpdateState();
    }

    void SyncPanels()
    {
        _styleBar.Sync();
        _inspector.Sync();
        if (_document is not null) _redactPanel.Sync(_document, _canvas.Selection.Count == 1 ? _canvas.Selection[0].Id : null);
    }

    // Text and redaction ------------------------------------------------------------------------

    /// <summary>The words of a source file, read once in the background.</summary>
    Task<List<List<PageWord>>> WordsAsync(int source)
    {
        if (_words.TryGetValue(source, out var words)) return words;
        string path = _document!.Sources[source];
        return _words[source] = Task.Run(() =>
        {
            try { return Finders.ReadWords(path); }
            catch (Exception ex)
            {
                // PdfPig can't read some files' text; marking by hand still works for them.
                ActivityLog.Error($"reading the text of {Path.GetFileName(path)}", ex);
                return new List<List<PageWord>>();
            }
        });
    }

    void ReadWordsInBackground()
    {
        if (_document is null) return;
        foreach (int source in _document.Pages.Where(page => !page.IsBlank).Select(page => page.Source).Distinct()) _ = WordsAsync(source);
    }

    /// <summary>The words between two points of a page, in reading order, as one box per line.</summary>
    IReadOnlyList<RectangleF>? SelectText(int page, PointF from, PointF to)
    {
        if (WordsBetween(page, from, to) is not { } words) return null;
        PageEntry entry = _document!.Pages[page];
        return [.. Finders.LineBoxes(words).Select(box => PagePainter.Unmirror(entry, box))];
    }

    /// <summary>The text between two points of a page: words joined by spaces, lines by line breaks.</summary>
    string? TextBetween(int page, PointF from, PointF to)
    {
        if (WordsBetween(page, from, to) is not { } words) return null;
        var text = new System.Text.StringBuilder();
        PageWord? previous = null;
        foreach (PageWord word in words)
        {
            if (previous is not null)
            {
                float middle = word.Bounds.Top + word.Bounds.Height / 2, before = previous.Bounds.Top + previous.Bounds.Height / 2;
                text.Append(Math.Abs(middle - before) > Math.Min(word.Bounds.Height, previous.Bounds.Height) / 2 ? Environment.NewLine : " ");
            }
            text.Append(word.Text);
            previous = word;
        }
        return text.ToString();
    }

    /// <summary>Whether a point is on the page's text: on a word, or in the space between two words of a line.</summary>
    bool IsOverText(int page, PointF point)
    {
        PageEntry entry = _document!.Pages[page];
        if (entry.IsBlank || !_words.TryGetValue(entry.Source, out var task) || !task.IsCompletedSuccessfully || entry.SourcePage >= task.Result.Count) return false;
        PointF at = PagePainter.Unmirror(entry, new RectangleF(point, SizeF.Empty)).Location;
        return task.Result[entry.SourcePage].Any(word => RectangleF.Inflate(word.Bounds, 4, 1).Contains(at));
    }

    /// <summary>The words from the one nearest <paramref name="from"/> to the one nearest <paramref name="to"/>, in reading order.</summary>
    List<PageWord>? WordsBetween(int page, PointF from, PointF to)
    {
        PageEntry entry = _document!.Pages[page];
        if (entry.IsBlank || !_words.TryGetValue(entry.Source, out var task) || !task.IsCompletedSuccessfully || entry.SourcePage >= task.Result.Count) return null;
        List<PageWord> words = task.Result[entry.SourcePage];
        // The words are where the page's own content has them; on a mirrored page, that is the other way round.
        PointF Unmirrored(PointF point) => PagePainter.Unmirror(entry, new RectangleF(point, SizeF.Empty)).Location;
        int first = NearestWord(words, Unmirrored(from)), last = NearestWord(words, Unmirrored(to));
        if (first < 0 || last < 0) return null;
        if (first > last) (first, last) = (last, first);
        return words.GetRange(first, last - first + 1);
    }

    static int NearestWord(List<PageWord> words, PointF point)
    {
        const float Reach = 14;
        int best = -1;
        double bestDistance = Reach;
        for (int i = 0; i < words.Count; i++)
        {
            RectangleF box = words[i].Bounds;
            double dx = Math.Max(0, Math.Max(box.Left - point.X, point.X - box.Right));
            double dy = Math.Max(0, Math.Max(box.Top - point.Y, point.Y - box.Bottom)) * 2;
            double distance = Math.Sqrt(dx * dx + dy * dy);
            if (distance < bestDistance) { bestDistance = distance; best = i; }
            if (distance == 0) break;
        }
        return best;
    }

    async Task FindAsync(FindRequest request)
    {
        if (_document is null) return;
        SetBusy(true, "Looking…");
        try
        {
            var found = new List<(int Source, Found Item)>();
            foreach (int source in _document.Pages.Where(page => !page.IsBlank).Select(page => page.Source).Distinct().ToList())
            {
                if (request is FindRequest.Codes)
                {
                    var pages = _document.Pages.Where(page => page.Source == source && !page.IsBlank).Select(page => page.SourcePage).ToList();
                    found.AddRange((await Finders.FindCodesAsync(_document.Sources[source], pages)).Select(item => (source, item)));
                    continue;
                }
                List<List<PageWord>> words = await WordsAsync(source);
                var hits = request is FindRequest.Phrase phrase ? Finders.FindText(words, phrase.Text) : Finders.FindPattern(words, ((FindRequest.Pattern)request).Kind);
                found.AddRange(hits.Select(item => (source, item)));
            }
            if (IsDisposed || _document is null) return;
            int marked = MarkFound(found, words: request is not FindRequest.Codes);
            string what = request switch
            {
                FindRequest.Codes => "QR codes or barcodes",
                FindRequest.Pattern { Kind: FindKind.Emails } => "email addresses",
                FindRequest.Pattern { Kind: FindKind.PhoneNumbers } => "phone numbers",
                FindRequest.Pattern => "bank or card numbers",
                _ => "matches",
            };
            string result = found.Count == 0 ? $"No {what} found."
                : marked == found.Count ? $"Marked {Words.Count(marked, "match", "matches")}."
                : $"Found {found.Count}; {found.Count - marked} were already marked.";
            _redactPanel.ShowResult(result);
            Notify(result);
        }
        catch (Exception ex) when (ex is ToolException or IOException)
        {
            Notify($"Couldn’t look through the file: {ex.Message}");
        }
        finally
        {
            if (!IsDisposed) SetBusy(false, "");
        }
    }

    /// <summary>
    /// Marks each find on every page that shows its source page, skipping places already marked. Found
    /// <paramref name="words"/> get text marks, which take just the letters out; codes get area marks.
    /// </summary>
    int MarkFound(List<(int Source, Found Item)> found, bool words)
    {
        var added = new List<(int Page, PageObject Mark)>();
        PushUndo();
        for (int page = 0; page < _document!.Pages.Count; page++)
        {
            PageEntry entry = _document.Pages[page];
            if (entry.IsBlank) continue;
            foreach (var (_, item) in found.Where(hit => hit.Source == entry.Source && hit.Item.SourcePage == entry.SourcePage))
            {
                RectangleF bounds = PagePainter.Unmirror(entry, item.Bounds);
                if (entry.Objects.Any(mark => mark.Kind == MarkKind.Redaction && RectangleF.Inflate(mark.Bounds, 1, 1).Contains(bounds))) continue;
                PageObject mark = _styles.Create(words ? EditTool.RedactText : EditTool.RedactRectangle);
                mark.Bounds = bounds;
                mark.Comment = item.Text;
                entry.Objects.Add(mark);
                added.Add((page, mark));
            }
        }
        if (added.Count == 0)
        {
            DropUndo();
            return 0;
        }
        AfterChange();
        _canvas.Reveal(added[0].Page, added[0].Mark);
        return added.Count;
    }

    void ChangeCover()
    {
        _styles.Cover = _redactPanel.Cover;
        _styles.CoverColor = _redactPanel.CoverColor;
        var marks = _document?.Pages.SelectMany(page => page.Objects).Where(item => item.Kind == MarkKind.Redaction).ToList() ?? [];
        if (marks.Count == 0) return;
        PushUndo();
        foreach (PageObject mark in marks)
        {
            mark.Cover = _styles.Cover;
            mark.FillColor = _styles.CoverColor;
        }
        AfterChange();
    }

    void ClearMarks()
    {
        if (_document is null || !_document.Pages.Any(page => page.Objects.Any(item => item.Kind == MarkKind.Redaction))) return;
        PushUndo();
        foreach (PageEntry page in _document.Pages) page.Objects.RemoveAll(item => item.Kind == MarkKind.Redaction);
        _canvas.Reload(_document);
        AfterChange();
        Notify("Cleared every mark.");
    }

    async Task ApplyRedactionsAsync()
    {
        if (_document is null || _saving) return;
        _canvas.CommitTextEdit();
        string? target = Shell.PickSavePath(Path.Combine(SuggestedFolder, BaseName + " (redacted).pdf"), FileDialogs.Filter(FileKind.Pdf));
        if (target is null) return;
        if (_path is not null && string.Equals(Path.GetFullPath(target), _path, StringComparison.OrdinalIgnoreCase))
        {
            Notify("Choose a new name for the redacted copy, so this file stays as it is.");
            return;
        }
        _saving = true;
        SetBusy(true, "Redacting…");
        _redactPanel.SetBusy(true);
        UpdateState();
        try
        {
            int applied = await Redactor.ApplyAsync(_document.Clone(), target, _workFolder, _redactPanel.Clean, _redactPanel.Searchable);
            ActivityLog.Write($"Redacted {target} ({Words.Count(applied, "mark", "marks")})");
            History.Add([target], "Redact");
            Notify($"Applied {Words.Count(applied, "redaction", "redactions")} to {Path.GetFileName(target)}.", target);
            Shell.OpenDocument(target);
        }
        catch (Exception ex)
        {
            ActivityLog.Error($"redacting to {target}", ex);
            Notify($"Couldn’t redact: {(ex is ToolException or IOException ? ex.Message : "something in the file stopped it.")}");
        }
        finally
        {
            _saving = false;
            if (!IsDisposed)
            {
                SetBusy(false, "");
                _redactPanel.SetBusy(false);
                SyncPanels();
                UpdateState();
            }
        }
    }

    // Pages -------------------------------------------------------------------------------------

    IReadOnlyList<int> SelectedPages => _mode == DocumentMode.Pages ? _grid.SelectedPages : _strip.SelectedPages;

    /// <summary>Changes the page list as one undo step, then selects <paramref name="select"/>.</summary>
    void ChangePages(Action<List<PageEntry>> change, Func<IReadOnlyList<int>>? select = null)
    {
        if (_document is null) return;
        _canvas.CommitTextEdit();
        PushUndo();
        change(_document.Pages);
        ReloadViews();
        if (select?.Invoke() is { Count: > 0 } pages)
        {
            _strip.SelectPages(pages);
            _grid.SelectPages(pages);
            if (_mode != DocumentMode.Pages) _canvas.GoToPage(pages[0]);
        }
        UpdateState();
    }

    /// <summary>The pages a page action works on; with none selected it says so and gives nothing.</summary>
    IReadOnlyList<int> PagesToChange()
    {
        var pages = SelectedPages;
        if (pages.Count == 0) Notify("Select a page first: click it, or drag a box around several.");
        return pages;
    }

    void RotatePages(int degrees)
    {
        var pages = PagesToChange();
        if (pages.Count == 0) return;
        ChangePages(list => { foreach (int i in pages) list[i].Rotation = (list[i].Rotation + degrees) % 360; }, () => pages);
    }

    /// <summary>Mirrors the selected pages left to right, or flips them upside down; doing it again undoes it.</summary>
    void MirrorPages(bool leftToRight)
    {
        var pages = PagesToChange();
        if (pages.Count == 0) return;
        ChangePages(list =>
        {
            foreach (int i in pages)
            {
                if (leftToRight) list[i].MirrorX = !list[i].MirrorX;
                else list[i].MirrorY = !list[i].MirrorY;
            }
        }, () => pages);
        Notify(leftToRight ? $"Mirrored {Words.Pages(pages.Count)}." : $"Flipped {Words.Pages(pages.Count)}.");
    }

    void DeletePages()
    {
        if (_document is null) return;
        var pages = PagesToChange();
        if (pages.Count == 0) return;
        if (pages.Count >= _document.Pages.Count)
        {
            Notify("A PDF needs at least one page. Add a page before deleting this one.");
            return;
        }
        int first = pages.Min();
        ChangePages(list => { foreach (int i in pages.OrderDescending()) list.RemoveAt(i); },
            () => [Math.Min(first, _document.Pages.Count - 1)]);
        Notify($"Deleted {Words.Pages(pages.Count)}.");
    }

    void DuplicatePages()
    {
        var pages = PagesToChange();
        if (pages.Count == 0) return;
        int at = pages.Max() + 1;
        ChangePages(list => list.InsertRange(at, pages.Select(i => CopyOf(list[i]))), () => [.. Enumerable.Range(at, pages.Count)]);
    }

    static PageEntry CopyOf(PageEntry entry)
    {
        PageEntry copy = entry.Clone();
        copy.Id = Guid.NewGuid();
        foreach (PageObject item in copy.Objects) item.Id = Guid.NewGuid();
        return copy;
    }

    void MovePages(IReadOnlyList<int> pages, int target)
    {
        if (_document is null || pages.Count == 0) return;
        int before = target - pages.Count(i => i < target);
        if (pages.Count == 1 && (pages[0] == before)) return;
        ChangePages(list =>
        {
            var moving = pages.Select(i => list[i]).ToList();
            foreach (int i in pages.OrderDescending()) list.RemoveAt(i);
            list.InsertRange(before, moving);
        }, () => [.. Enumerable.Range(before, pages.Count)]);
    }

    int InsertionPoint => _document is null ? 0 : _mode == DocumentMode.Pages || _strip.Focused
        ? (SelectedPages.Count > 0 ? SelectedPages.Max() + 1 : _document.Pages.Count)
        : _canvas.CurrentPage + 1;

    /// <summary>
    /// Adds a page after the last one, like it in size, colour and ruling: the notebook's next sheet. The view stays
    /// where it is, so the new page appears in place of the "Add Page" sheet and a stroke started there goes on it.
    /// </summary>
    void AppendPage()
    {
        if (_document is null || _document.Pages.Count == 0) return;
        PageEntry last = _document.Pages[^1];
        SizeF size = PagePainter.DisplaySize(last);
        var page = new PageEntry { SourcePage = -1, Width = size.Width, Height = size.Height };
        if (last.IsBlank) CopyPaper(last, page);
        _canvas.CommitTextEdit();
        PushUndo();
        _document.Pages.Add(page);
        ReloadViews(keepOffset: true);
        UpdateState();
    }

    void InsertBlankPage()
    {
        if (_document is null) return;
        int at = Math.Min(InsertionPoint, _document.Pages.Count);
        PageEntry reference = _document.Pages[Math.Max(0, at - 1)];
        SizeF size = PagePainter.DisplaySize(reference);
        // A new page continues the one before it: the same colour and ruling, as the next sheet of a notebook.
        var page = new PageEntry { SourcePage = -1, Width = size.Width, Height = size.Height };
        if (reference.IsBlank) CopyPaper(reference, page);
        ChangePages(list => list.Insert(at, page), () => [at]);
    }

    async Task InsertFromFileAsync()
    {
        // One at a time: a click while the last one is still asking does nothing.
        if (_document is null || _inserting) return;
        _inserting = true;
        string? path = null;
        bool busy = false;
        try
        {
            path = Shell.PickFiles(FileKind.Pdf, multiple: false).FirstOrDefault();
            if (path is null) return;
            int at = Math.Min(InsertionPoint, _document.Pages.Count);
            var probe = new EditDocument { Sources = [.. _document.Sources] };
            // Which of its pages to add, as a print dialog asks which to print; a one-page file is asked about too.
            int count = await Task.Run(() => Core.Pdf.PdfFiles.PageCount(path));
            if (IsDisposed || FindForm() is not { } owner) return;
            IReadOnlyList<int>? pages = PagePickDialog.Ask(owner, Path.GetFileName(path), count);
            if (pages is not { Count: > 0 } || _document is null) return;
            SetBusy(busy = true, "Adding pages…");
            IReadOnlyList<PageEntry> all = await Task.Run(() => DocumentStore.AddSource(probe, path, _workFolder));
            if (IsDisposed) return;
            var entries = pages.Where(page => page < all.Count).Select(page => all[page]).ToList();
            _document.Sources.Add(probe.Sources[^1]);
            ChangePages(list => list.InsertRange(at, entries), () => [.. Enumerable.Range(at, entries.Count)]);
            Notify($"Added {Words.Pages(entries.Count)} from {Path.GetFileName(path)}.");
        }
        catch (PasswordException)
        {
            Notify($"{Path.GetFileName(path)} has a password. Unlock it with Unlock PDF first, then add its pages.");
        }
        catch (Exception ex) when (ex is ToolException or IOException or UnauthorizedAccessException)
        {
            Notify($"Couldn’t add pages from {Path.GetFileName(path)}: {ex.Message}");
        }
        finally
        {
            _inserting = false;
            if (busy && !IsDisposed) SetBusy(false, "");
        }
    }

    bool _inserting;

    async Task ExtractPagesAsync()
    {
        if (_document is null) return;
        var pages = PagesToChange();
        if (pages.Count == 0) return;
        string name = $"{BaseName} (page{(pages.Count == 1 ? "" : "s")} {PageList(pages)}).pdf";
        if (Shell.PickSavePath(Path.Combine(SuggestedFolder, name), FileDialogs.Filter(FileKind.Pdf)) is not { } target) return;
        EditDocument copy = _document.Clone();
        copy.Pages = [.. pages.Select(i => copy.Pages[i])];
        if (await WriteAsync(copy, target, _inspector.KeepEditable, "Extracting…"))
        {
            History.Add([target], "Extract pages");
            Notify($"Saved {Words.Pages(pages.Count)} to {Path.GetFileName(target)}.", target);
        }
    }

    static string PageList(IReadOnlyList<int> pages)
    {
        var parts = new List<string>();
        for (int i = 0; i < pages.Count; i++)
        {
            int start = pages[i];
            while (i + 1 < pages.Count && pages[i + 1] == pages[i] + 1) i++;
            parts.Add(start == pages[i] ? $"{start + 1}" : $"{start + 1}-{pages[i] + 1}");
        }
        return string.Join(",", parts);
    }

    void ShowPageMenu(PageStrip strip, Point point)
    {
        int count = SelectedPages.Count;
        string pages = count == 1 ? "Page" : $"{count} Pages";
        var menu = Menus.Create();
        menu.Items.Add(Menus.Item("Turn Right", () => RotatePages(90)));
        menu.Items.Add(Menus.Item("Turn Left", () => RotatePages(270)));
        menu.Items.Add(Menus.Item("Mirror", () => MirrorPages(leftToRight: true)));
        menu.Items.Add(Menus.Item("Flip Upside Down", () => MirrorPages(leftToRight: false)));
        menu.Items.Add(Menus.Item($"Duplicate {pages}", DuplicatePages));
        menu.Items.Add(Menus.Item($"Delete {pages}", DeletePages, "Del"));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(Menus.Item("Insert Blank Page After", InsertBlankPage));
        if (_document?.Notebook is { } notebook && count == 1)
        {
            Guid page = _document.Pages[SelectedPages[0]].Id;
            NotebookSection? section = notebook.Sections.FirstOrDefault(item => item.PageId == page);
            menu.Items.Add(Menus.Item(section is null ? "Start a Section Here…" : "Rename Section…", () => NameSection(page)));
            if (section is not null) menu.Items.Add(Menus.Item("Remove Section", () => ChangeSections(list => list.RemoveAll(item => item.PageId == page))));
        }
        if (SelectedPages.Count > 0 && SelectedPages.All(index => _document!.Pages[index].IsBlank))
        {
            var paper = new ToolStripMenuItem("Paper Colour") { Padding = new Padding(4, 6, 4, 6) };
            foreach (var (name, argb) in PaperColours)
                paper.DropDownItems.Add(Menus.Item(name, () => PaintPages(Color.FromArgb(argb)), isChecked: SelectedPages.All(index => _document!.Pages[index].Background == argb)));
            paper.DropDownItems.Add(new ToolStripSeparator());
            paper.DropDownItems.Add(Menus.Item("Custom Colour…", () =>
            {
                if (ColorPickerDialog.Pick(FindForm(), Color.FromArgb(_document!.Pages[SelectedPages[0]].Background)) is { } picked) PaintPages(picked);
            }));
            menu.Items.Add(paper);
            var ruling = new ToolStripMenuItem("Ruling") { Padding = new Padding(4, 6, 4, 6) };
            foreach (var (name, style) in PaperPattern.Styles)
                ruling.DropDownItems.Add(Menus.Item(name, () => RulePages(style), isChecked: SelectedPages.All(index => _document!.Pages[index].Paper == style)));
            menu.Items.Add(ruling);
        }
        menu.Items.Add(Menus.Item("Insert Pages from a File…", () => _ = InsertFromFileAsync()));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(Menus.Item($"Extract {pages}…", () => _ = ExtractPagesAsync()));
        menu.Closed += (_, _) => BeginInvoke(menu.Dispose);
        Menus.Show(menu, strip, point);
    }

    static readonly (string Name, int Argb)[] PaperColours =
    [
        ("White", unchecked((int)0xFFFFFFFF)), ("Cream", unchecked((int)0xFFFBF6E9)), ("Light Grey", unchecked((int)0xFFF1F1F3)),
        ("Pale Blue", unchecked((int)0xFFEAF2FC)), ("Pale Green", unchecked((int)0xFFEAF6EC)), ("Black", unchecked((int)0xFF111113)),
    ];

    /// <summary>Sets the paper colour of one blank page; no colour leaves it see-through.</summary>
    void PaintPage(int page, Color color)
    {
        if (_document is null || page < 0 || page >= _document.Pages.Count || !_document.Pages[page].IsBlank) return;
        int argb = color.A == 0 ? Transparent : Color.FromArgb(255, color).ToArgb();
        if (_document.Pages[page].Background == argb) return;
        ChangePages(list => list[page].Background = argb, () => [page]);
        _canvas.Focus();
    }

    void OnSettingsSaved(object? sender, EventArgs e)
    {
        if (IsDisposed) return;
        ApplyPenSettings();
        FitToWidth();
    }

    void ApplyPenSettings()
    {
        _canvas.PenOnly = Shell.Settings.PenOnly && Shell.Settings.PenSeen;
        _styleBar.PenOnly = Shell.Settings.PenOnly;
        _styleBar.Sync();
    }

    /// <summary>Starts a notebook section at a page, or renames the one that starts there.</summary>
    void NameSection(Guid page)
    {
        NotebookSection? section = _document?.Notebook?.Sections.FirstOrDefault(item => item.PageId == page);
        if (NameDialog.Ask(FindForm(), section is null ? "New Section" : "Rename Section", "Sections show on the pages here, and as bookmarks in every PDF reader.",
            "Name", section?.Name ?? "", section is null ? "Start Section" : "Rename") is not { } name || name == section?.Name) return;
        ChangeSections(list =>
        {
            list.RemoveAll(item => item.PageId == page);
            list.Add(new NotebookSection(page, name));
        });
    }

    void ChangeSections(Action<List<NotebookSection>> change)
    {
        if (_document?.Notebook is not { } notebook) return;
        PushUndo();
        change(notebook.Sections);
        _strip.Invalidate();
        _grid.Invalidate();
        UpdateState();
    }

    /// <summary>Changes the ruling of one blank page.</summary>
    void RulePage(int page, Action<PageEntry> change)
    {
        if (_document is null || page < 0 || page >= _document.Pages.Count || !_document.Pages[page].IsBlank) return;
        ChangePages(list => change(list[page]), () => [page]);
        _canvas.Focus();
    }

    /// <summary>Rules the selected blank pages, keeping each one's spacing and line colour.</summary>
    void RulePages(PaperStyle style)
    {
        if (_document is null) return;
        var pages = SelectedPages.Where(index => _document.Pages[index].IsBlank && _document.Pages[index].Paper != style).ToList();
        if (pages.Count == 0) return;
        ChangePages(list =>
        {
            foreach (int index in pages)
            {
                PageEntry entry = list[index];
                float usual = PaperPattern.DefaultSpacing(entry.Paper);
                float scale = entry.PaperSpacing > 0 && usual > 0 ? entry.PaperSpacing / usual : 1;
                entry.Paper = style;
                entry.PaperSpacing = scale == 1 ? 0 : PaperPattern.DefaultSpacing(style) * scale;
            }
        }, () => pages);
    }

    /// <summary>Gives every blank page the colour and ruling of <paramref name="page"/>.</summary>
    void PaperToAll(int page)
    {
        if (_document is null || page < 0 || page >= _document.Pages.Count || !_document.Pages[page].IsBlank) return;
        PageEntry model = _document.Pages[page];
        var pages = Enumerable.Range(0, _document.Pages.Count).Where(index => _document.Pages[index].IsBlank && !SamePaper(_document.Pages[index], model)).ToList();
        if (pages.Count == 0) return;
        ChangePages(list => { foreach (int index in pages) CopyPaper(model, list[index]); }, () => pages);
        _canvas.Focus();
    }

    static bool SamePaper(PageEntry a, PageEntry b) =>
        (a.Background, a.Paper, a.PaperSpacing, a.PaperLines) == (b.Background, b.Paper, b.PaperSpacing, b.PaperLines);

    static void CopyPaper(PageEntry from, PageEntry to)
    {
        to.Background = from.Background;
        to.Paper = from.Paper;
        to.PaperSpacing = from.PaperSpacing;
        to.PaperLines = from.PaperLines;
    }

    /// <summary>Sets the paper colour of the selected blank pages (pages from a file keep their own).</summary>
    void PaintPages(Color color)
    {
        if (_document is null) return;
        var pages = SelectedPages.Where(index => _document.Pages[index].IsBlank).ToList();
        if (pages.Count == 0) return;
        int argb = color.A == 0 ? Transparent : Color.FromArgb(255, color).ToArgb();
        ChangePages(list => { foreach (int index in pages) list[index].Background = argb; }, () => pages);
    }

    void ShowAddPagesMenu()
    {
        var menu = Menus.Create();
        menu.ShowImageMargin = false;
        menu.Items.Add(Menus.Item("Blank Page", InsertBlankPage));
        menu.Items.Add(Menus.Item("Pages from a File…", () => _ = InsertFromFileAsync()));
        menu.Closed += (_, _) => BeginInvoke(menu.Dispose);
        Menus.Show(menu, _addPages, Menus.Below(_addPages));
    }

    // Menus -------------------------------------------------------------------------------------

    void ShowFileMenu()
    {
        var menu = Menus.Create();
        menu.Items.Add(Menus.Item("New Blank PDF…", () =>
        {
            if (NewBlankDialog.Ask(FindForm(), image: false) is { } choice) Shell.OpenBlankDocument(choice);
        }));
        menu.Items.Add(Menus.Item("New Blank Image…", () =>
        {
            if (NewBlankDialog.Ask(FindForm(), image: true) is { } choice) Shell.OpenBlankDocument(choice);
        }));
        menu.Items.Add(Menus.Item("Open…", () => { foreach (string file in Shell.PickFiles(FileKind.Pdf, multiple: true)) Shell.OpenDocument(file); }, "Ctrl+O"));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(Menus.Item("Save", () => _ = SaveAsync(), "Ctrl+S"));
        menu.Items.Add(Menus.Item("Save As…", () => _ = SaveAsAsync(), "Ctrl+Shift+S"));
        menu.Items.Add(Menus.Item("Rename…", Rename));
        menu.Items.Add(Menus.Item("History…", ShowHistory));
        var show = Menus.Item("Show in Folder", () => Native.ShowInExplorer(_path!));
        show.Enabled = _path is not null && File.Exists(_path);
        menu.Items.Add(show);
        if (!_notebook && !IsImage) menu.Items.Add(Menus.Item("Make a Notebook of This", () => _ = MakeNotebookAsync()));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(Menus.Item("Insert Blank Page", InsertBlankPage));
        menu.Items.Add(Menus.Item("Insert Pages from a File…", () => _ = InsertFromFileAsync()));
        foreach (ToolStripItem item in menu.Items) item.Enabled &= _document is not null || item.Text is "New Blank PDF…" or "New Blank Image…" or "Open…";
        menu.Closed += (_, _) => BeginInvoke(menu.Dispose);
        Menus.Show(menu, _file, Menus.Below(_file));
    }

    void ShowExportMenu()
    {
        var menu = Menus.Create();
        menu.ShowImageMargin = false;
        if (IsImage)
        {
            menu.Items.Add(Menus.Item("Export as Image…", () => _ = ExportImageAsAsync(), "Ctrl+Shift+S"));
            menu.Items.Add(Menus.Item("Export as PDF…", () => _ = ExportPdfAsync()));
        }
        else
        {
            menu.Items.Add(Menus.Item("Save As…", () => _ = SaveAsAsync(), "Ctrl+Shift+S"));
            menu.Items.Add(Menus.Item("Save a Flattened Copy…", () => _ = SaveFlattenedCopyAsync()));
            menu.Items.Add(Menus.Item("Export as Images…", () => _ = ExportImageAsAsync()));
            menu.Items.Add(Menus.Item("Extract Pages…", () => _ = ExtractPagesAsync()));
        }
        foreach (ToolStripItem item in menu.Items) item.Enabled = _document is not null && !_saving;
        menu.Closed += (_, _) => BeginInvoke(menu.Dispose);
        Menus.Show(menu, _export, Menus.Below(_export));
    }

    // Saving ------------------------------------------------------------------------------------

    string BaseName => _path is not null ? Path.GetFileNameWithoutExtension(_path)
        : _name is not null ? _name
        : _image?.Path is { } picture ? Path.GetFileNameWithoutExtension(picture) + " (edited)"
        : _image is not null ? "Untitled image" : "Untitled";

    /// <summary>
    /// A document for editing a picture: one page the picture's size (a pixel is ¾ of a point, so it exports back at
    /// its own size), with the picture on it as an object that can be moved, cropped or recoloured like any other.
    /// A blank image is a white page of the size chosen.
    /// </summary>
    static EditDocument ImageDocument(ImageStart start, string folder)
    {
        byte[]? data = start.Path is null ? null : ImageLook.Fit(File.ReadAllBytes(start.Path));
        Size pixels = start.Pixels;
        bool seeThrough = start.Background >> 24 == 0;
        if (data is not null)
            using (var picture = Image.FromStream(new MemoryStream(data)))
            {
                pixels = picture.Size;
                // A picture with see-through parts keeps them: nothing behind it, so it exports as it came in.
                seeThrough = picture is Bitmap bitmap && HasSeeThroughPixels(bitmap);
            }
        float width = Math.Max(1, pixels.Width) * 0.75f, height = Math.Max(1, pixels.Height) * 0.75f;
        EditDocument document = DocumentStore.CreateBlank(folder, width, height);
        document.Pages[0].Background = seeThrough ? Transparent : data is null ? start.Background : White;
        if (data is not null)
            document.Pages[0].Objects.Add(new PageObject { Kind = MarkKind.Image, ImageData = data, Bounds = new RectangleF(0, 0, width, height) });
        return document;
    }

    const int White = unchecked((int)0xFFFFFFFF), Transparent = 0x00FFFFFF;

    static EditDocument NewBlank(BlankChoice? blank, string folder)
    {
        if (blank is null) return DocumentStore.CreateBlank(folder);
        EditDocument document = DocumentStore.CreateBlank(folder, blank.Size.Width, blank.Size.Height);
        document.Pages[0].Background = blank.Background;
        document.Pages[0].Paper = blank.Paper;
        return document;
    }

    /// <summary>Whether any pixel of a picture is less than solid (a PNG can carry alpha and use none of it).</summary>
    static bool HasSeeThroughPixels(Bitmap picture)
    {
        if (!Image.IsAlphaPixelFormat(picture.PixelFormat)) return false;
        var area = new Rectangle(0, 0, picture.Width, picture.Height);
        System.Drawing.Imaging.BitmapData data = picture.LockBits(area, System.Drawing.Imaging.ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        try
        {
            var row = new byte[picture.Width * 4];
            for (int y = 0; y < picture.Height; y++)
            {
                System.Runtime.InteropServices.Marshal.Copy(data.Scan0 + y * data.Stride, row, 0, row.Length);
                for (int x = 3; x < row.Length; x += 4)
                    if (row[x] < 255) return true;
            }
            return false;
        }
        finally { picture.UnlockBits(data); }
    }

    const string ImageFilter = "PNG image (*.png)|*.png|JPEG image (*.jpg)|*.jpg;*.jpeg";

    /// <summary>
    /// A page of an image document drawn at its own size in pixels, objects and all. A PNG keeps what has nothing
    /// behind it see-through; a JPEG can't, so it gets white there.
    /// </summary>
    static Bitmap RenderImagePage(PageEntry entry, bool seeThrough)
    {
        int width = Math.Max(1, (int)Math.Round(entry.Width / 0.75f)), height = Math.Max(1, (int)Math.Round(entry.Height / 0.75f));
        var bitmap = new Bitmap(width, height, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        bitmap.SetResolution(96, 96);
        using Graphics g = Graphics.FromImage(bitmap);
        g.Clear(seeThrough ? Color.Transparent : Color.White);
        PagePainter.DrawPage(g, entry, null, new RectangleF(0, 0, width, height), export: true);
        return bitmap;
    }

    static void SaveImage(Bitmap bitmap, string path, bool jpeg)
    {
        if (!jpeg)
        {
            bitmap.Save(path, System.Drawing.Imaging.ImageFormat.Png);
            return;
        }
        System.Drawing.Imaging.ImageCodecInfo codec = System.Drawing.Imaging.ImageCodecInfo.GetImageEncoders().First(c => c.FormatID == System.Drawing.Imaging.ImageFormat.Jpeg.Guid);
        using var quality = new System.Drawing.Imaging.EncoderParameters(1);
        quality.Param[0] = new System.Drawing.Imaging.EncoderParameter(System.Drawing.Imaging.Encoder.Quality, 92L);
        bitmap.Save(path, codec, quality);
    }

    static bool IsImageFile(string path) => Path.GetExtension(path).ToLowerInvariant() is ".png" or ".jpg" or ".jpeg";

    /// <summary>Asks where to export the pages as pictures, then does it.</summary>
    async Task<bool> ExportImageAsAsync()
    {
        if (_document is null) return false;
        string suggested = _imageTarget ?? Path.Combine(SuggestedFolder, BaseName + ".png");
        string? target = Shell.PickSavePath(suggested, ImageFilter);
        return target is not null && await ExportImageAsync(target);
    }

    /// <summary>
    /// Exports the pages as pictures, objects and all: an image document at its own pixel size, a PDF's pages at
    /// 200 dpi. One page goes to the file named; more go to numbered files beside it.
    /// </summary>
    async Task<bool> ExportImageAsync(string target)
    {
        if (_document is null || _saving) return false;
        _canvas.CommitTextEdit();
        EditDocument snapshot = _document.Clone();
        long state = _state;
        _saving = true;
        SetBusy(true, "Exporting…");
        UpdateState();
        string temp = Path.Combine(_workFolder, $"export-{Guid.NewGuid():N}.pdf");
        try
        {
            bool jpeg = Path.GetExtension(target).ToLowerInvariant() is ".jpg" or ".jpeg";
            string PathFor(int i, int count) => count == 1 ? target
                : Path.Combine(Path.GetDirectoryName(target)!, $"{Path.GetFileNameWithoutExtension(target)}-{i + 1}{Path.GetExtension(target)}");
            var written = new List<string>();
            if (IsImage)
            {
                // Drawn here at the picture's own size rather than through a PDF, so a PNG keeps see-through parts.
                for (int i = 0; i < snapshot.Pages.Count; i++)
                {
                    PageEntry entry = snapshot.Pages[i];
                    using Bitmap picture = RenderImagePage(entry, seeThrough: !jpeg);
                    string path = PathFor(i, snapshot.Pages.Count);
                    await Task.Run(() => SaveImage(picture, path, jpeg));
                    written.Add(path);
                }
            }
            else
            {
                await Task.Run(() => DocumentStore.Save(snapshot, temp, keepEditable: false));
                using PdfPreview preview = await PdfPreview.OpenAsync(temp);
                for (int i = 0; i < preview.PageCount; i++)
                {
                    string path = PathFor(i, preview.PageCount);
                    await preview.SaveImageAsync(i, path, jpeg ? PageImageFormat.Jpeg : PageImageFormat.Png, 200);
                    written.Add(path);
                }
            }
            if (IsImage)
            {
                _imageTarget = target;
                _savedState = state;
            }
            History.Add(written, "Export as image");
            ActivityLog.Write($"Exported {Words.Count(written.Count, "image", "images")} to {target}");
            Notify(written.Count == 1 ? $"Exported {Path.GetFileName(target)}." : $"Exported {written.Count} images next to {Path.GetFileName(target)}.", target);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ToolException or System.Runtime.InteropServices.ExternalException)
        {
            ActivityLog.Error($"exporting {target}", ex);
            Notify($"Couldn’t export {Path.GetFileName(target)}: {ex.Message}");
            return false;
        }
        finally
        {
            TryDelete(temp);
            _saving = false;
            if (!IsDisposed) SetBusy(false, "");
            UpdateState();
        }
    }

    /// <summary>For an image document: saves a PDF copy and keeps editing the image.</summary>
    async Task ExportPdfAsync()
    {
        if (_document is null) return;
        _canvas.CommitTextEdit();
        string? target = Shell.PickSavePath(Path.Combine(SuggestedFolder, BaseName + ".pdf"), FileDialogs.Filter(FileKind.Pdf));
        if (target is null || !await WriteAsync(_document.Clone(), target, _inspector.KeepEditable, "Saving…")) return;
        History.Add([target], "Export as PDF");
        Notify($"Saved {Path.GetFileName(target)}.", target);
    }

    string SuggestedFolder => _path is not null ? Path.GetDirectoryName(_path)!
        : Directory.Exists(Shell.Settings.LastOpenFolder) ? Shell.Settings.LastOpenFolder
        : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);

    async Task<bool> SaveAsync()
    {
        // An edited picture saves as a picture: where it went last time, or asked the first time.
        if (IsImage) return _imageTarget is not null ? await ExportImageAsync(_imageTarget) : await ExportImageAsAsync();
        if (_path is null) return await SaveAsAsync();
        return await SaveToAsync(_path);
    }

    async Task<bool> SaveAsAsync()
    {
        if (_document is null) return false;
        if (IsImage) return await ExportImageAsAsync();
        string? target = Shell.PickSavePath(Path.Combine(SuggestedFolder, BaseName + ".pdf"), FileDialogs.Filter(FileKind.Pdf));
        return target is not null && await SaveToAsync(target);
    }

    async Task<bool> SaveToAsync(string target)
    {
        if (_document is null || _saving) return false;
        _canvas.CommitTextEdit();
        long state = _state;
        if (!await WriteAsync(_document.Clone(), target, _inspector.KeepEditable, "Saving…")) return false;
        _savedState = state;
        bool renamed = !string.Equals(_path, target, StringComparison.OrdinalIgnoreCase);
        _path = target;
        if (renamed) History.Remember(target);
        Notify($"Saved {DateTime.Now.ToString("t", CultureInfo.CurrentCulture)}.");
        UpdateState();
        return true;
    }

    async Task SaveFlattenedCopyAsync()
    {
        if (_document is null) return;
        _canvas.CommitTextEdit();
        string? target = Shell.PickSavePath(Path.Combine(SuggestedFolder, BaseName + " (flattened).pdf"), FileDialogs.Filter(FileKind.Pdf));
        if (target is null) return;
        if (await WriteAsync(_document.Clone(), target, keepEditable: false, "Saving…"))
        {
            History.Add([target], "Flattened copy");
            Notify($"Saved a flattened copy as {Path.GetFileName(target)}.", target);
        }
    }

    /// <summary>
    /// Writes a snapshot next to its work files, then puts it in place of the target in one step: copied beside the
    /// target first and renamed over it, so a crash or a full disk mid-save never leaves half a file. Quiet saves
    /// (a notebook's own) show nothing but the Save button's word.
    /// </summary>
    async Task<bool> WriteAsync(EditDocument snapshot, string target, bool keepEditable, string busyText, bool quiet = false)
    {
        _saving = true;
        if (!quiet) SetBusy(true, busyText);
        UpdateState();
        string temp = Path.Combine(_workFolder, $"save-{Guid.NewGuid():N}.pdf");
        try
        {
            var took = System.Diagnostics.Stopwatch.StartNew();
            void Write()
            {
                DocumentStore.Save(snapshot, temp, keepEditable);
                PutInPlace(temp, target);
            }
            // A save made on its own goes at low priority, so writing a big notebook never takes time from the pen.
            _writing = quiet ? RunQuietly(Write) : Task.Run(Write);
            await _writing;
            _lastSaveMs = took.ElapsedMilliseconds;
            ActivityLog.Write($"Saved {target} ({Words.Pages(snapshot.Pages.Count)}{(keepEditable ? ", kept editable" : ", flattened")})");
            return true;
        }
        catch (Exception ex)
        {
            ActivityLog.Error($"saving {target}", ex);
            string reason = Refused(ex)
                ? "Windows didn’t let Sheaf write in this folder. If Windows Security warned about ransomware protection, allow Sheaf there (Windows Security › Virus & threat protection › Ransomware protection › Allow an app), or save somewhere else."
                : ex is IOException && File.Exists(target) ? "The file is open in another app. Close it there, then save again." : ex.Message;
            Notify($"Couldn’t save {Path.GetFileName(target)}. {reason}");
            return false;
        }
        finally
        {
            TryDelete(temp);
            _saving = false;
            _writing = null;
            if (!IsDisposed)
            {
                if (!quiet) SetBusy(false, "");
                UpdateState();
            }
        }
    }

    /// <summary>
    /// Puts a copy of this PDF, as it is now, in the notebook library and opens it as a notebook: saving itself,
    /// with the pen ready. This file stays as it is.
    /// </summary>
    async Task MakeNotebookAsync()
    {
        if (_document is null) return;
        _canvas.CommitTextEdit();
        string root = NotebookLibrary.Root(Shell.Settings);
        string target = Core.Notes.Notebooks.UniquePath(root, BaseName);
        EditDocument copy = _document.Clone();
        copy.Notebook ??= new NotebookMeta();
        Directory.CreateDirectory(root);
        if (!await WriteAsync(copy, target, keepEditable: true, "Making a notebook…")) return;
        NotebookLibrary.NotifyChanged();
        Shell.OpenDocument(target);
    }

    /// <summary>Whether a save failed because writing there was refused (a protected folder, a read-only file).</summary>
    static bool Refused(Exception ex) =>
        ex is UnauthorizedAccessException || ex.InnerException is UnauthorizedAccessException || ex.HResult == unchecked((int)0x80070005);

    static Task RunQuietly(Action work)
    {
        var done = new TaskCompletionSource();
        var thread = new Thread(() =>
        {
            try
            {
                work();
                done.SetResult();
            }
            catch (Exception ex) { done.SetException(ex); }
        }) { IsBackground = true, Priority = ThreadPriority.BelowNormal, Name = "Autosave" };
        thread.Start();
        return done.Task;
    }

    /// <summary>
    /// Copies a finished file beside the target, then renames it over the target, which happens all at once. When
    /// that is refused, the copy beside it goes again rather than being left next to the file.
    /// </summary>
    static void PutInPlace(string finished, string target)
    {
        string beside = target + ".saving";
        File.Copy(finished, beside, overwrite: true);
        try
        {
            File.Move(beside, target, overwrite: true);
        }
        catch
        {
            TryDelete(beside);
            throw;
        }
    }

    /// <summary>
    /// Whether this file saves itself: notebooks unless turned off, other PDFs once turned on (the bottom bar's
    /// button), and only files that have a place on disk.
    /// </summary>
    bool Autosaves => _path is not null && !IsImage && (_notebook ? Shell.Settings.AutosaveNotebooks : Shell.Settings.AutosaveFiles);

    void ToggleAutosave()
    {
        if (_notebook) Shell.Settings.AutosaveNotebooks = !Shell.Settings.AutosaveNotebooks;
        else Shell.Settings.AutosaveFiles = !Shell.Settings.AutosaveFiles;
        Shell.SaveSettings();
        Notify(Autosaves ? (_notebook ? "Notebooks save themselves again." : "PDFs now save themselves a moment after each change.")
            : (_notebook ? "Notebooks wait for Save (Ctrl+S) now." : "PDFs wait for Save (Ctrl+S) again."));
        UpdateState();
    }

    /// <summary>The file's own save, a moment after a change: not while a stroke or a text box is still going.</summary>
    async Task AutosaveAsync()
    {
        _autosave.Stop();
        if (!Autosaves || _document is null || _path is null || !IsDirty || IsDisposed) return;
        // Handwriting about to be read, or being read, is waited for: the words are saved with the notebook, and one
        // save then takes both instead of a second one straight after.
        if (_saving || _canvas.IsInteracting || _readingNow || _reading.Enabled)
        {
            _autosave.Start();
            return;
        }
        long state = _state;
        EditDocument snapshot = _document.Clone();
        if (snapshot.Notebook is { } notebook) notebook.LastPage = _canvas.CurrentPage;
        if (!await WriteAsync(snapshot, _path, keepEditable: _notebook || _inspector.KeepEditable, "Saving…", quiet: true)) return;
        _savedState = state;
        if (_notebook) NotebookLibrary.NotifyChanged();
        if (!IsDisposed) UpdateState();
    }

    /// <summary>Saves synchronously while the tab closes.</summary>
    bool SaveBeforeClose()
    {
        string? target = _path ?? Shell.PickSavePath(Path.Combine(SuggestedFolder, BaseName + ".pdf"), FileDialogs.Filter(FileKind.Pdf));
        if (target is null || _document is null) return false;
        _canvas.CommitTextEdit();
        Cursor = Cursors.WaitCursor;
        string temp = Path.Combine(_workFolder, "close.pdf");
        try
        {
            EditDocument snapshot = _document.Clone();
            if (snapshot.Notebook is { } notebook) notebook.LastPage = _canvas.CurrentPage;
            DocumentStore.Save(snapshot, temp, _inspector.KeepEditable);
            PutInPlace(temp, target);
            if (_notebook) NotebookLibrary.NotifyChanged();
            ActivityLog.Write($"Saved {target} on close");
            return true;
        }
        catch (Exception ex) when (ex is ToolException or IOException or UnauthorizedAccessException)
        {
            ActivityLog.Error($"saving {target} on close", ex);
            AskDialog.Tell(FindForm(), $"Couldn’t Save {Path.GetFileName(target)}", ex.Message);
            return false;
        }
        finally
        {
            TryDelete(temp);
            Cursor = Cursors.Default;
        }
    }

    public override bool ConfirmClose()
    {
        if (Autosaves)
        {
            // A file that saves itself: finish the save under way, then write what came after it, without asking.
            _autosave.Stop();
            try { _writing?.Wait(TimeSpan.FromSeconds(20)); }
            catch (AggregateException) { }
            return !IsDirty || SaveBeforeClose();
        }
        if (_saving)
        {
            AskDialog.Tell(FindForm(), "Still Saving", "Sheaf is still saving this file. Wait a moment for it to finish, then close the tab.");
            return false;
        }
        if (!IsDirty) return true;
        DialogResult answer = AskDialog.Ask(FindForm(), $"Save Changes to {Title}?", "Your changes are lost if you don’t save them.", "Save", other: "Don’t Save");
        if (answer == DialogResult.No) return true;
        return answer == DialogResult.OK && SaveBeforeClose();
    }

    // Status ------------------------------------------------------------------------------------

    void SetBusy(bool busy, string text)
    {
        _busy.Running = busy;
        if (busy && text.Length > 0) _notice = text;
        else if (!busy && _notice.EndsWith('…')) _notice = "";
        UpdateStatus();
    }

    /// <summary>A short message in the status bar, with an optional file to show in Explorer on click.</summary>
    void Notify(string text, string? file = null)
    {
        _notice = text;
        _status.Tag = file;
        _status.Cursor = file is null ? Cursors.Default : Cursors.Hand;
        UpdateStatus();
    }

    void UpdateState()
    {
        bool ready = _document is not null;
        _undo.Enabled = ready && _undoStack.Count > 0 && !_saving;
        _redo.Enabled = ready && _redoStack.Count > 0 && !_saving;
        if (ready) QueueReading();
        _save.Enabled = _export.Enabled = ready && !_saving;
        // A notebook's button says where its own saving is up to; it still saves at once when pressed.
        _save.Text = _saving ? "Saving…" : Autosaves && !IsDirty ? "Saved" : "Save";
        _autosaveToggle.Visible = _path is not null && !IsImage;
        _autosaveToggle.Text = Autosaves ? "Turn Autosave Off" : "Turn Autosave On";
        if (!IsDirty) _unsavedSince = 0;
        if (Autosaves && IsDirty && !_saving && ready)
        {
            // Put off while changes keep coming, but not past 20 seconds from the first one not saved.
            long now = Environment.TickCount64;
            if (_unsavedSince == 0) _unsavedSince = now;
            if (now - _unsavedSince < AutosaveAtLeastMs || !_autosave.Enabled)
            {
                // A file that takes a while to write waits longer between saves: a pause of a few times as long as the
                // last save, so a big notebook isn't written out again at every pause of the pen.
                _autosave.Interval = (int)Math.Clamp(_lastSaveMs * 5, 5000, 15_000);
                _autosave.Stop();
                _autosave.Start();
            }
        }
        if (ready && Shell.Settings.TidyAsYouWrite && _document!.Pages.Any(page => HandwritingReader.Writing(page).Any(item => !_tidied.Contains(item.Id))))
        {
            _tidyTimer.Stop();
            _tidyTimer.Start();
        }
        _modes.Enabled = ready;
        _pagesHeading.Text = ready ? $"Pages  {_document!.Pages.Count}" : "Pages";
        UpdateStatus();
        Shell.PageChanged(this);
    }

    void UpdateStatus()
    {
        if (!_zoomBox.Box.Focused) _zoomBox.Text = $"{Math.Round(_canvas.Zoom * 100)}";
        _zoomIn.Enabled = _canvas.CanZoomIn;
        _zoomOut.Enabled = _canvas.CanZoomOut;
        if (_document is null || _document.Pages.Count == 0)
        {
            _status.Text = _notice;
            return;
        }
        int page = Math.Min(_canvas.CurrentPage, _document.Pages.Count - 1);
        SizeF size = PagePainter.DisplaySize(_document.Pages[page]);
        string paper = PaperName(size) is { } name ? $"{name} · " : "";
        var parts = new List<string> { $"Page {page + 1} of {_document.Pages.Count}", $"{paper}{size.Width:0} × {size.Height:0} pt" };
        if (IsDirty && !Autosaves) parts.Add("Unsaved changes");
        if (_notice.Length > 0) parts.Add(_notice);
        _status.Text = string.Join("  ·  ", parts);
    }

    static string? PaperName(SizeF size)
    {
        (string Name, float Width, float Height)[] papers = [("A4", 595, 842), ("Letter", 612, 792), ("Legal", 612, 1008), ("A3", 842, 1191), ("A5", 420, 595)];
        float shorter = Math.Min(size.Width, size.Height), longer = Math.Max(size.Width, size.Height);
        return papers.FirstOrDefault(paper => Math.Abs(paper.Width - shorter) < 3 && Math.Abs(paper.Height - longer) < 3).Name;
    }

    // Keyboard ----------------------------------------------------------------------------------

    bool TypingInTextBox()
    {
        Control? focused = ActiveControl;
        while (focused is ContainerControl { ActiveControl: { } inner }) focused = inner;
        return focused is TextBoxBase || _canvas.IsEditingText;
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (_document is null) return base.ProcessCmdKey(ref msg, keyData);
        bool typing = TypingInTextBox();
        switch (keyData)
        {
            case Keys.Control | Keys.S: _ = SaveAsync(); return true;
            case Keys.Control | Keys.F when _mode != DocumentMode.Pages && _loaded: OpenFind(); return true;
            case Keys.F3 when _findBar.Visible: StepFind(1); return true;
            case Keys.Shift | Keys.F3 when _findBar.Visible: StepFind(-1); return true;
            case Keys.Control | Keys.Shift | Keys.S: _ = SaveAsAsync(); return true;
            case Keys.Control | Keys.Z when !typing: Undo(); return true;
            case Keys.Control | Keys.Y or Keys.Control | Keys.Shift | Keys.Z when !typing: Redo(); return true;
        }
        if (!typing && _mode != DocumentMode.Pages && (keyData & Keys.Modifiers) == Keys.None && _rail.FindByKey(keyData) is { } tool)
        {
            ChooseTool(tool.Tool, announce: true);
            return true;
        }
        // 1 to 5: the kept pens, picking the pen tool if another is in use.
        if (!typing && _mode is DocumentMode.Edit or DocumentMode.Comment && keyData is >= Keys.D1 and <= Keys.D5 && _canvas.Selection.Count == 0)
        {
            if (_canvas.Tool != EditTool.Draw) ChooseTool(EditTool.Draw);
            _styleBar.UsePen(keyData - Keys.D1);
            ScreenReader.Say(this, $"Pen {keyData - Keys.D1 + 1}");
            return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    public override void Activated()
    {
        if (_loaded && _canvas.Visible) _canvas.Focus();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _autosave.Dispose();
            _tidyTimer.Dispose();
            _reading.Dispose();
            SettingsStore.Saved -= OnSettingsSaved;
            _renderer?.Dispose();
            _earlyRenderer?.Dispose();
            try { if (Directory.Exists(_workFolder)) Directory.Delete(_workFolder, recursive: true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { ActivityLog.Error("removing a work folder", ex); }
        }
        base.Dispose(disposing);
    }

    static void TryDelete(string path)
    {
        try { File.Delete(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
