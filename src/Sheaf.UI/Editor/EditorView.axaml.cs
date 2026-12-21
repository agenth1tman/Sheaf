using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Media;
using Avalonia.Threading;
using Sheaf.Core;
using Sheaf.Core.Editing;
using Sheaf.Shared.Drawing;
using Sheaf.Shared.Editing;
using Sheaf.Shared.Ink;
using Sheaf.UI.Controls;
using Sheaf.UI.Theme;
using Sheaf.UI.Views;

namespace Sheaf.UI.Editor;

/// <summary>
/// A document open for writing: a notebook from the library, which saves itself a moment after each change, or
/// any PDF. Undo, redo and saving come from <see cref="Sheaf.Shared"/>, the same as the Windows app's.
/// </summary>
public partial class EditorView : UserControl
{
    readonly string _workFolder = AppPaths.NewWorkFolder();
    readonly EditHistory _versions = new();
    readonly AutosaveSchedule _autosaveSchedule = new();
    // Put off at every change (a stroke is two): rest timers, as a timer stopped and started each time costs on Android.
    readonly RestTimer _autosave;
    readonly ToolStyles _styles = new(PageDrawing.TextWidth);
    List<PenPreset> _presets = PenPresets.Load();
    int _preset;
    EditDocument? _document;
    PageImages? _images;
    string? _path;
    bool _notebook, _saving;
    Task? _writing;

    public EditorView()
    {
        InitializeComponent();
        Canvas.ViewChanged += (_, _) => ShowPageScroll();
        PageScrollY.ValueChanged += (_, e) => { if (!_showingScroll) Canvas.ScrollTo(Canvas.OffsetX, e.NewValue); };
        PageScrollX.ValueChanged += (_, e) => { if (!_showingScroll) Canvas.ScrollTo(e.NewValue, Canvas.OffsetY); };
        Canvas.ToolStyles = _styles;
        PenSheet.Closed += (_, _) =>
        {
            _penSettings = null;
            Canvas.Focus();
        };
        // A phone's pen sheet is made ready a moment after the editor shows, while nothing else is going on.
        Loaded += (_, _) => KeepPenSheetSoon();
        Canvas.Ink = Ink;
        Strip.Follow(Canvas);
        Canvas.PenOnly = App.Settings.PenOnly;
        Canvas.PenSeen = App.Settings.PenSeen;
        Canvas.BeforeChange += (_, page) =>
        {
            if (_document is not null) _versions.Push(_document, page);
            _styleSession.End();
            // Undo is there from now on, while a new text box is still being typed into too (it stayed greyed until
            // the typing ended, so the box couldn't be undone with the button).
            UpdateState();
        };
        Canvas.NothingChanged += (_, _) => _versions.Drop();
        Canvas.NextSheetAsked += (_, _) => TakeNextSheet();
        Canvas.Changed += (_, _) =>
        {
            UpdateState();
            SyncStyle();
            _layers?.Refresh();
        };
        Canvas.ZoomChanged += (_, _) => ShowZoom();
        Canvas.PenUsed += (_, _) =>
        {
            App.Settings.PenSeen = true;
            App.SaveSettings();
        };
        // Two fingers tapped together undo, three redo, as in notebook apps.
        Canvas.UndoRequested += (_, _) => Undo();
        Canvas.RedoRequested += (_, _) => Redo();
        _autosave = new RestTimer(TimeSpan.FromSeconds(3), () => _ = AutosaveAsync());
        _penKeeping = new RestTimer(TimeSpan.FromMilliseconds(250), KeepPensNow);
        _reading = new RestTimer(TimeSpan.FromSeconds(4), () => _ = ReadHandwritingAsync());
        _tidying = new RestTimer(TimeSpan.FromMilliseconds(1200), () => _ = TidyAsYouWriteAsync());
        _styleRest = new RestTimer(TimeSpan.FromMilliseconds(150), StyleRested);

        BackButton.Click += async (_, _) => await CloseAsync();
        DocBar.SizeChanged += (_, e) => { if (e.WidthChanged) FitDocBar(); };
        LetPanelsResize();
        Canvas.EraserSize = Math.Clamp(App.Settings.EraserSize, 2, 96);
        LetStripPillDrag();
        Frost.Attach(Canvas, TitlePill, PagePill, ToolsPill, StripPanel, StyleDock, QuickStrip, Dock, SelectionBar, FindBar, Notice);
        // The page keeps clear of the floating cards: room for whichever show, at their width.
        StripPanel.SizeChanged += (_, _) => KeepPageClear();
        StyleDock.SizeChanged += (_, _) => KeepPageClear();
        StripPanel.PropertyChanged += (_, e) => { if (e.Property == IsVisibleProperty) KeepPageClear(); };
        StyleDock.PropertyChanged += (_, e) => { if (e.Property == IsVisibleProperty) KeepPageClear(); };
        Dock.SizeChanged += (_, _) => KeepPageClear();
        DocBar.SizeChanged += (_, _) => KeepPageClear();
        Canvas.SizeChanged += (_, _) => KeepPageClear();
        UndoButton.Click += (_, _) => Undo();
        RedoButton.Click += (_, _) => Redo();
        // On Android a tap on Undo while typing took the focus, the keyboard went away, and the tap was lost with it:
        // it only finished the typing. Not taking the focus, the tap undoes (Undo finishes the typing first).
        UndoButton.Focusable = RedoButton.Focusable = !OperatingSystem.IsAndroid();
        SaveButton.Click += async (_, _) => await SaveAsync(quiet: false);
        // A tool's first tap picks it (its quick options show above the dock); a second tap opens all its options.
        SelectTool.Click += (_, _) =>
        {
            if (IsSelecting(Canvas.Tool) || MovesView(Canvas.Tool)) ShowSelectModes();
            else Choose(_selecting);
        };
        EraserTool.Click += (_, _) =>
        {
            if (Canvas.Tool is EditTool.EraseArea or EditTool.EraseStroke) ShowEraserModes();
            else Choose(_erasing);
        };
        TextTool.Click += (_, _) =>
        {
            if (Canvas.Tool == EditTool.Text) ShowStyle(!StyleOpen);
            else Choose(EditTool.Text);
        };
        ShapeTool.Click += (_, _) => ShowShapes();
        // Image is an action, not a tool: one tap opens its menu.
        PictureButton.Click += (_, _) => ShowActions(PictureButton,
        [
            ("Picture From a File…", "image", false, () => _ = InsertPicturesAsync()),
            ("Paste Picture", "copy", false, () => _ = PasteAsync()),
        ], up: true);
        Case.Picked += (_, slot) =>
        {
            UsePreset(slot);
            Choose(EditTool.Draw);
        };
        Case.EditRequested += (_, slot) => ShowPenSettings(slot);
        Case.Moved += (_, move) => MovePen(move.From, move.To);
        PagesButton.Click += (_, _) => ShowStrip(!_stripOpen);
        // The strip starts open: its button shows so from the first frame, as Style's does (it was only set when toggled).
        PagesButton.Classes.Set("chosen", _stripOpen);
        AddPageButton.Click += (_, _) => ShowAddPage();
        ZoomButton.Click += (_, _) => ShowZoomMenu();
        MoreButton.Click += (_, _) => ShowMore();
        LayersButton.Click += (_, _) => ShowLayers(LayersButton, _mode == DocumentMode.Comment ? LayersTab.Comments : LayersTab.Layers);
        PensButton.Click += (_, _) => ShowAllPens();
        DragDrop.SetAllowDrop(Canvas, true);
        DragDrop.AddDragOverHandler(Canvas, (_, e) =>
            e.DragEffects = _document is not null && e.DataTransfer.TryGetFiles()?.Any(IsPicture) == true ? DragDropEffects.Copy : DragDropEffects.None);
        DragDrop.AddDropHandler(Canvas, async (_, e) =>
        {
            if (_document is null || e.DataTransfer.TryGetFiles() is not { } items) return;
            await PlacePicturesAsync(items.Where(IsPicture).Cast<Avalonia.Platform.Storage.IStorageFile>());
        });
        Canvas.EditTextRequested += (_, item) => ShowTextEditor(item);
        TextEditor.TextChanged += (_, _) => TypeText();
        // The field shows each stretch of the box in its own style (Editor/RichTextPresenter).
        TextEditor.TemplateApplied += (_, e) =>
        {
            _rich = e.NameScope.Find<RichTextPresenter>("PART_TextPresenter");
            if (_rich is null) return;
            _rich.FontOf = FamilyOf;
            _rich.Item = _typing;
        };
        // Moving the caret or choosing other text: the panel shows the style there, and a style picked for typing is let go.
        TextEditor.PropertyChanged += (_, e) =>
        {
            if (_typing is null || (e.Property != TextBox.SelectionStartProperty && e.Property != TextBox.SelectionEndProperty)) return;
            if (!_typingNow) _typingStyle = null;
            SyncStyle();
        };
        TextEditor.LostFocus += (_, _) =>
        {
            // Styling the text from the panel keeps it open for typing, as More does (pressed, it takes the keyboard
            // before its menu opens): on a phone its Style is where Symbol and Equation are.
            if (!FocusInStylePanel() && !_inserting && !_menuWhileTyping && !MoreButton.IsPointerOver
                && TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() != MoreButton) HideTextEditor();
        };
        // The page pressed while the box is open but the keyboard is elsewhere (in the Style panel, after styling the
        // text from it): the typing ends, as it would have had the box still had the keyboard.
        Canvas.AddHandler(PointerPressedEvent, (_, _) => { if (_typing is not null && !TextEditor.IsFocused) HideTextEditor(); },
            Avalonia.Interactivity.RoutingStrategies.Tunnel, handledEventsToo: true);
        TextEditor.KeyDown += (_, e) =>
        {
            // Ctrl+B, I and U style the chosen words (or what is typed next), as in other apps.
            if (e.KeyModifiers.HasFlag(KeyModifiers.Control) && _typing is { } typing && e.Key is Key.B or Key.I or Key.U)
            {
                PageObject look = TypingLook(typing);
                StyleTyping(typing, e.Key switch
                {
                    Key.B => item => StyleChoices.SetBold(item, !look.Bold),
                    Key.I => item => StyleChoices.SetItalic(item, !look.Italic),
                    _ => item => StyleChoices.SetUnderline(item, !StyleChoices.IsUnderlined(look)),
                });
                SyncStyle();
                e.Handled = true;
                return;
            }
            if (ScriptKey(e))
            {
                e.Handled = true;
                return;
            }
            if (e.Key != Key.Escape) return;
            e.Handled = true;
            // The symbols go first; the typing stays.
            if (_symbolsOpen is not null) _symbolsOpen.Hide();
            else HideTextEditor();
        };
        DuplicateButton.Click += (_, _) => Canvas.DuplicateSelection();
        CopyButton.Click += async (_, _) => await CopyAsync();
        CutButton.Click += async (_, _) =>
        {
            await CopyAsync();
            Canvas.DeleteSelection();
        };
        DeleteButton.Click += (_, _) => Canvas.DeleteSelection();
        TurnLeftButton.Click += (_, _) => Canvas.RotateSelection(-90);
        TurnRightButton.Click += (_, _) => Canvas.RotateSelection(90);
        ArrangeButton.Click += (_, _) => ShowMenu(ArrangeButton, [.. OrderChoices(), new("-"), new("Align", "align-left-edge", Sub: AlignChoices()), new("-"), .. GroupChoices()]);
        Canvas.ContextAsked += (_, at) => ShowContextMenu(at);
        Canvas.ContextFingerLifted += (_, _) => RefocusContextMenu();
        Canvas.SelectionChanged += (_, _) =>
        {
            // A button of the bar pressed last keeps the keys until the bar hides; then the page takes them back (undo
            // after Tidy Handwriting, say, let the choice go and left the keys with nothing, so Ctrl+Z worked once).
            bool barHadKeys = SelectionBar.IsVisible && TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is Avalonia.Visual focused
                && Avalonia.VisualTree.VisualExtensions.IsVisualAncestorOf(SelectionBar, focused);
            SelectionBar.IsVisible = Canvas.Selection.Count > 0 && !FindBar.IsVisible;
            if (barHadKeys && !SelectionBar.IsVisible) Canvas.Focus();
            TidyButton.IsVisible = ChoiceHasWriting;
            CommentButton.IsVisible = Comments.HolderOf(Canvas.Selection) is not null;
            SyncStyle();
            _layers?.Refresh();
        };
        StyleButton.Click += (_, _) => ShowStyle(!StyleOpen);
        StyleBox.CloseRequested += (_, _) => ShowStyle(false);
        // A sheet goes away; docked, the panel stays and the page has the keys again.
        StyleBox.Escaped += (_, _) =>
        {
            if (_room == WidthClass.Compact) ShowStyle(false);
            else Canvas.Focus();
        };
        StyleBox.Edited += (_, edit) => ApplyStyle(edit);
        StyleBox.CropRequested += async (_, _) => await CropPictureAsync();
        TextLook.Changed += OnTextLookChanged;
        // The button opens the bar and, tapped again, closes it; Ctrl+F only ever opens it (and puts the cursor in it).
        FindButton.Click += (_, _) => { if (FindBar.IsVisible) CloseFind(); else OpenFind(); };
        FindClose.Click += (_, _) => CloseFind();
        FindNext.Click += (_, _) => StepFind(+1);
        FindPrevious.Click += (_, _) => StepFind(-1);
        _findDelay.Tick += async (_, _) =>
        {
            _findDelay.Stop();
            await FindAsync();
        };
        FindBox.TextChanged += (_, _) =>
        {
            _findDelay.Stop();
            _findDelay.Start();
        };
        FindBox.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) StepFind(e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? -1 : +1);
            else if (e.Key == Key.Escape) CloseFind();
            else return;
            e.Handled = true;
        };
        Canvas.Scrolled += (_, _) => ShowPage();
        InitNotebook();
        InitText();
        InitModes();
        Shared.Ink.OwnBrushes.Load();
        UsePreset(0);
        Choose(EditTool.Draw);
        UpdateState();
    }

    /// <summary>The document closed; Home shows again.</summary>
    public event EventHandler? Closed;

    public string? FilePath => _path ?? _picture;

    bool _narrow;

    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        PlaceStyle();
        // Narrower than a phone, the strip shows a colour fewer (AddColours).
        bool narrow = e.NewSize.Width < 400;
        if (narrow == _narrow) return;
        _narrow = narrow;
        BuildQuickStrip();
    }

    /// <summary>Frosted glass behind something of the window's floating over the page (the window buttons' pill).</summary>
    public void FrostBehind(Control surface) => Frost.Add(surface);

    /// <summary>Whether the pages in view show their own pictures yet (they are made on a worker when first seen).</summary>
    public bool PagesReady => Canvas.PagesInViewReady;

    /// <summary>The pages in view now show their own pictures.</summary>
    public event EventHandler? PagesMade
    {
        add => Canvas.PicturesMade += value;
        remove => Canvas.PicturesMade -= value;
    }

    public void Fit(WidthClass width)
    {
        bool changed = width != _room;
        _room = width;
        foreach (WidthClass each in Enum.GetValues<WidthClass>()) Classes.Set(each.ToString().ToLowerInvariant(), each == width);
        Crop.Fit(width);
        // On a phone the sheet would cover the page, so it waits to be asked for; wider, the panel is as it was left.
        if (changed && width == WidthClass.Compact) _sheetOpen = false;
        if (changed) PenSheet.Close();
        if (width == WidthClass.Compact) KeepPenSheetSoon();
        // The page strip opens by itself only where there is room beside the page; the Pages button opens it anywhere.
        if (changed) ShowStrip(width == WidthClass.Expanded, byHand: false);
        Case.Folded = width == WidthClass.Compact;
        ShowModeTools();
        // The strip's modes are named or not by the width, so it is built afresh rather than kept.
        if (changed) _builtKind = "";
        // Fitted again to the same width (opening a document in an editor made ahead), the strip is as it was: building
        // it took 14 to 18 ms at the start of the opening flight.
        if (changed || QuickItems.Children.Count == 0) BuildQuickStrip();
        PlaceStyle();
        FitDocBar();
    }

    // Opening ----------------------------------------------------------------------------------------------

    public async Task OpenAsync(string path)
    {
        // A PNG or JPEG opens as an image document (EditorView.Images).
        if (ImageDocuments.IsPicture(path))
        {
            await OpenImageAsync(path);
            return;
        }
        _isImage = false;
        _untitledPdf = false;
        _pdfFile = null;
        _path = path;
        _notebook = NotebookLibrary.Contains(App.Settings, path);
        TitleText.Text = Path.GetFileNameWithoutExtension(path);
        FitDocBar();
        Message.Text = "Opening…";
        Message.IsVisible = true;
        try
        {
            string folder = _workFolder;
            // Read on a worker, with the pages whose words were saved with them and still match what is there now
            // (working that out took 30 ms on the UI thread for a dense notebook, in the middle of the opening flight).
            // Which strokes count as tidied and were read is noted there too (20 ms on the UI thread for a dense notebook).
            var (document, handwriting) = await Task.Run(() =>
            {
                EditDocument opened = DocumentStore.Open(path, folder, null);
                var work = new HandwritingWork();
                work.MarkTidied(opened);
                foreach (PageEntry entry in opened.Pages)
                    if (entry.HandwritingSignature.Length > 0 && entry.HandwritingSignature == Core.Notes.HandwritingReader.Signature(entry)) work.NoteRead(entry);
                return (opened, work);
            });
            _document = document;
            _images = new PageImages(source => _document!.Sources[source]);
            Canvas.Load(document, _images);
            Canvas.ShowNextSheet = _notebook;
            _handwriting = handwriting;
            _finder.ReadAhead(document);
            if (document.Notebook is { } notebook && notebook.LastPage > 0) Dispatcher.UIThread.Post(() => Canvas.GoToPage(notebook.LastPage), DispatcherPriority.Background);
            Message.IsVisible = false;
            History.Remember(path);
            ActivityLog.Write($"Opened {path} ({Words.Pages(document.Pages.Count)}) in the Avalonia app");
            Canvas.Focus();
        }
        catch (PasswordException)
        {
            Message.Text = "This PDF is locked with a password. Opening locked PDFs comes in a later version of this app.";
        }
        catch (Exception ex)
        {
            ActivityLog.Error($"opening {path}", ex);
            Message.Text = ex is ToolException or IOException ? ex.Message : "Sheaf couldn’t open this file. It may be damaged, or not a PDF.";
        }
        UpdateState();
        ShowZoom();
    }

    // Tools (the dock, its menus and the pen case are in EditorView.Dock) ------------------------------------

    void Rule(int page, PaperStyle style)
    {
        if (_document is null) return;
        _versions.Push(_document, page);
        PageOperations.Rule(_document.Pages[page], style);
        Canvas.PageChanged(page);
        UpdateState();
    }

    void RuleEvery(int page)
    {
        if (_document is null) return;
        PageEntry model = _document.Pages[page];
        List<int> ruled = [.. Enumerable.Range(0, _document.Pages.Count).Where(i => _document.Pages[i].IsBlank && i != page)];
        // Only the pages ruled are copied for undo; the step shares the rest.
        _versions.Push(_document, ruled);
        foreach (int i in ruled)
        {
            PageOperations.CopyPaper(model, _document.Pages[i]);
            Canvas.PageChanged(i);
        }
        UpdateState();
    }

    // Typing in text boxes ---------------------------------------------------------------------------------

    PageObject? _typing;

    void ShowTextEditor(PageObject item)
    {
        _typing = item;
        _typedText = item.Text;
        _typingStyle = null;
        if (_rich is not null) _rich.Item = item;
        var (box, _) = Canvas.ScreenBox(item);
        LookLikeText(item);
        TextEditor.Text = item.Text;
        TextEditor.Width = Math.Max(80, box.Width);
        TextEditor.MinHeight = Math.Max(24, box.Height);
        Avalonia.Controls.Canvas.SetLeft(TextEditor, box.X);
        Avalonia.Controls.Canvas.SetTop(TextEditor, box.Y);
        TextEditor.IsVisible = true;
        TextEditor.Focus();
        TextEditor.CaretIndex = TextEditor.Text?.Length ?? 0;
        SyncStyle();
    }

    /// <summary>The field typed into takes the text box's look, so what is typed looks like what the page will show.</summary>
    void LookLikeText(PageObject item)
    {
        var (_, scale) = Canvas.ScreenBox(item);
        TextEditor.FontSize = Math.Max(6, item.FontSize * scale);
        var ink = new SolidColorBrush(Palettes.ToColor(item.StrokeColor | unchecked((int)0xFF000000)));
        TextEditor.Foreground = ink;
        // The field sits on the paper, not on the app's chrome: in the dark theme its own caret and selected text are
        // light and vanish on a white page. The caret and selection take the text's colour; the selection is a wash
        // of the accent, light enough on paper for the text under it to read.
        TextEditor.CaretBrush = ink;
        TextEditor.SelectionForegroundBrush = ink;
        TextEditor.SelectionBrush = new SolidColorBrush(Color.FromArgb(0x55, 0xD5, 0xB2, 0x75));
        TextEditor.FontFamily = FamilyOf(item.FontFamily);
        TextEditor.FontWeight = item.Bold ? FontWeight.Bold : FontWeight.Normal;
        TextEditor.FontStyle = item.Italic ? FontStyle.Italic : FontStyle.Normal;
        TextEditor.TextAlignment = item.Align switch
        {
            Core.Editing.TextAlign.Center => TextAlignment.Center,
            Core.Editing.TextAlign.Right => TextAlignment.Right,
            Core.Editing.TextAlign.Justify => TextAlignment.Justify,
            _ => TextAlignment.Left,
        };
    }

    /// <summary>A box's font as the app has it: the PDF's Geist names are the bundled Geist.</summary>
    static FontFamily FamilyOf(string family) => family switch
    {
        Core.Fonts.EmbeddedFonts.PdfFamily => new FontFamily("avares://Sheaf.UI/Assets/Fonts#Sheaf Geist"),
        Core.Fonts.EmbeddedFonts.PdfMonoFamily => new FontFamily("avares://Sheaf.UI/Assets/Fonts#Sheaf Geist Mono"),
        _ => new FontFamily(family),
    };

    RichTextPresenter? _rich;
    // The text as last typed, to tell what an edit changed; a style picked for what is typed next (bold with nothing
    // chosen); and whether a change of caret comes from typing itself.
    string _typedText = "";
    TextSpan? _typingStyle;
    bool _typingNow;

    /// <summary>
    /// What was typed, deleted or pasted, found by comparing the text before and after (the part between what they
    /// share at the start and the end): the box's stretches of style follow it, and new text takes the style of the
    /// text it follows, or the one picked for typing.
    /// </summary>
    void TypeText()
    {
        if (_typing is null) return;
        string now = TextEditor.Text ?? "", was = _typedText;
        if (now == was) return;
        int start = 0;
        while (start < was.Length && start < now.Length && was[start] == now[start]) start++;
        int end = 0;
        while (end < was.Length - start && end < now.Length - start && was[was.Length - 1 - end] == now[now.Length - 1 - end]) end++;
        _typingNow = true;
        TextStyling.Replace(_typing, start, was.Length - start - end, now.Substring(start, now.Length - start - end), _typingStyle);
        _typingNow = false;
        _typedText = now;
        _rich?.Restyle();
        Canvas.TextChanged(_typing);
    }

    /// <summary>
    /// A change from the panel or a shortcut while typing: bold, italic, underline or a colour go to the chosen words
    /// only (or, with nothing chosen, to what is typed next); anything else (font, size, alignment, fill) to the whole
    /// box. Which it is, is found by trying the change on a copy.
    /// </summary>
    void StyleTyping(PageObject typing, Action<PageObject> change)
    {
        PageObject tried = typing.Clone();
        change(tried);
        if (StyleChange(typing, tried) is not { } restyle)
        {
            change(typing);
            return;
        }
        int start = Math.Min(TextEditor.SelectionStart, TextEditor.SelectionEnd), end = Math.Max(TextEditor.SelectionStart, TextEditor.SelectionEnd);
        if (end > start) TextStyling.Restyle(typing, start, end, restyle);
        else
        {
            TextSpan style = (_typingStyle ?? TextStyling.StyleAt(typing, TextEditor.CaretIndex)) with { };
            restyle(style);
            _typingStyle = style;
        }
        _rich?.Restyle();
    }

    /// <summary>
    /// Whether a change made a word style (bold, italic, underline, colour) all one way that it wasn't all before: the
    /// change to make to each chosen stretch; null for a change of the whole box.
    /// </summary>
    static Action<TextSpan>? StyleChange(PageObject before, PageObject after)
    {
        List<TextSpan> was = before.Text.Length > 0 ? TextStyling.Stretches(before) : [TextStyling.Plain(before)];
        List<TextSpan> now = after.Text.Length > 0 ? TextStyling.Stretches(after) : [TextStyling.Plain(after)];
        Action<TextSpan>? restyle = null;
        void Look<T>(Func<TextSpan, T> get, Action<TextSpan, T> set)
        {
            T value = get(now[0]);
            if (now.All(span => Equals(get(span), value)) && was.Any(span => !Equals(get(span), value))) restyle += span => set(span, value);
        }
        Look(span => span.Bold, (span, value) => span.Bold = value);
        Look(span => span.Italic, (span, value) => span.Italic = value);
        Look(span => span.Underline, (span, value) => span.Underline = value);
        Look(span => span.Color, (span, value) => span.Color = value);
        return restyle;
    }

    static PageObject Tried(PageObject item, Action<PageObject> change)
    {
        PageObject copy = item.Clone();
        change(copy);
        return copy;
    }

    /// <summary>The box as the Style panel should show it while typing: in the style of the chosen words, or of the caret.</summary>
    PageObject TypingLook(PageObject typing)
    {
        PageObject look = typing.Clone();
        int start = Math.Min(TextEditor.SelectionStart, TextEditor.SelectionEnd), end = Math.Max(TextEditor.SelectionStart, TextEditor.SelectionEnd);
        bool chosen = end > start && _typingStyle is null;
        TextSpan here = _typingStyle ?? TextStyling.StyleAt(typing, chosen ? start + 1 : TextEditor.CaretIndex);
        look.Bold = chosen ? TextStyling.All(typing, start, end, span => span.Bold) : here.Bold;
        look.Italic = chosen ? TextStyling.All(typing, start, end, span => span.Italic) : here.Italic;
        look.StrokeColor = here.Color;
        bool underlined = chosen ? TextStyling.All(typing, start, end, span => span.Underline) : here.Underline;
        TextScript script = !chosen ? here.Script
            : TextStyling.All(typing, start, end, span => span.Script == TextScript.Super) ? TextScript.Super
            : TextStyling.All(typing, start, end, span => span.Script == TextScript.Sub) ? TextScript.Sub
            : TextScript.Normal;
        look.Spans = underlined || script != TextScript.Normal ? [TextStyling.Plain(look, look.Text.Length) with { Underline = underlined, Script = script }] : [];
        return look;
    }

    void HideTextEditor()
    {
        if (_typing is null) return;
        // The page has the keys back, unless a button took them: a tap on Undo or a pen while typing ended the typing
        // and, the button losing the keys to the page, lost its own press (on Android, where touch moves the keys as it
        // lifts, the tap did nothing else).
        IInputElement? focused = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement();
        bool keysElsewhere = focused is not null && focused != TextEditor && focused != Canvas;
        _typing = null;
        _inserting = false;
        _symbolsOpen?.Hide();
        if (_rich is not null) _rich.Item = null;
        TextEditor.IsVisible = false;
        Canvas.FinishEditingText(removeIfEmpty: true);
        UpdateState();
        SyncStyle();
        if (!keysElsewhere) Canvas.Focus();
    }

    bool _showingScroll;

    /// <summary>The page scroll bars follow the canvas: shown only when there is more than fits.</summary>
    void ShowPageScroll()
    {
        _showingScroll = true;
        Place(PageScrollY, Canvas.ContentHeight, Canvas.Bounds.Height, Canvas.OffsetY);
        Place(PageScrollX, Canvas.ContentWidth, Canvas.Bounds.Width, Canvas.OffsetX);
        _showingScroll = false;

        static void Place(Avalonia.Controls.Primitives.ScrollBar bar, double content, double view, double at)
        {
            double most = Math.Max(0, content - view);
            bar.IsVisible = most > 0.5;
            bar.Maximum = most;
            bar.ViewportSize = view;
            bar.SmallChange = 48;
            bar.LargeChange = view * 0.9;
            bar.Value = Math.Clamp(at, 0, most);
        }
    }

    readonly RestTimer _penKeeping;

    /// <summary>
    /// A slider drag changes the pen up to once a frame: the pen in hand changes at once, but saving the pens and
    /// redrawing their buttons wait until the slider rests, so the drag stays smooth.
    /// </summary>
    void KeepPensSoon() => _penKeeping.Touch();

    /// <summary>
    /// Changes what is chosen, as one undo step; changes with the same <paramref name="session"/> (one drag of a
    /// slider) close together join one step.
    /// </summary>
    /// <param name="live">A slider is being dragged: the panel catches up when it rests (see StyleRestSoon).</param>
    void RestyleSelection(Action<PageObject> change, object? session = null, bool live = false)
    {
        if (_document is null || Canvas.Selection.Count == 0) return;
        // Only the chosen objects' page is copied for undo: copying a dense notebook whole held up the first step of
        // every slider drag.
        if (session is null || _styleSession.Starts(session, Environment.TickCount64)) _versions.Push(_document, Canvas.SelectionPage);
        if (session is null) _styleSession.End();
        foreach (PageObject item in Canvas.Selection)
        {
            change(item);
            if (item.Kind == Core.Editing.MarkKind.Text) Canvas.TextChanged(item);
        }
        Canvas.PageChanged(Canvas.SelectionPage);
        UpdateState();
        if (!live) SyncStyle();
    }

    void ChangeWidth(int step)
    {
        if (Canvas.Selection.Count > 0)
        {
            // Text gets bigger or smaller; lines, shapes and drawings thicker or thinner.
            RestyleSelection(item =>
            {
                if (item.Kind == Core.Editing.MarkKind.Text) item.FontSize = Math.Clamp(item.FontSize * (step > 0 ? 1.15f : 1 / 1.15f), 4, 400);
                else item.StrokeWidth = StyleChoices.Step(item.StrokeWidth, step, StyleChoices.Widths);
            });
            return;
        }
        float next = StyleChoices.Step(_presets[_preset].Width, step, StyleChoices.Widths);
        ChangePreset(preset => preset with { Width = next });
    }

    // The Style panel ---------------------------------------------------------------------------------------

    readonly UndoSession _styleSession = new();
    WidthClass _room = WidthClass.Expanded;
    StyleSections? _sections;
    // Open beside the page until closed; as a sheet on a phone only when asked for.
    bool _docked = true, _sheetOpen;

    const double NarrowestStrip = 96, WidestStrip = 320, WidestStyle = 520;

    double UsualStyleWidth => Math.Round(264 + 72 * (TextLook.Scale - 1));

    double StyleWidth() => App.Settings.StylePanelWidth > 0 ? Math.Clamp(App.Settings.StylePanelWidth, UsualStyleWidth, WidestStyle) : UsualStyleWidth;

    /// <summary>The page strip and the Style panel are made wider or narrower by dragging their inner edge; the width is kept.</summary>
    void LetPanelsResize()
    {
        Strip.Width = App.Settings.StripWidth > 0 ? Math.Clamp(App.Settings.StripWidth, NarrowestStrip, WidestStrip) : Strip.Width;
        double start = 0;
        StripGrip.Dragged += (_, dx) =>
        {
            if (start == 0) start = Strip.Width;
            Strip.Width = Math.Clamp(start + dx, NarrowestStrip, WidestStrip);
        };
        StripGrip.Released += (_, _) =>
        {
            start = 0;
            App.Settings.StripWidth = Strip.Width;
            App.SaveSettings();
        };
        StyleGrip.Dragged += (_, dx) =>
        {
            if (start == 0) start = StyleDock.Bounds.Width;
            // Its edge is on the left: dragged left, it grows.
            StyleDock.Width = Math.Clamp(start - dx, UsualStyleWidth, WidestStyle);
        };
        StyleGrip.Released += (_, _) =>
        {
            start = 0;
            App.Settings.StylePanelWidth = StyleDock.Width;
            App.SaveSettings();
        };
    }

    /// <summary>The canvas's room for the cards: beside the strip and a docked Style panel, and above the dock.</summary>
    void KeepPageClear()
    {
        bool card = _room != WidthClass.Compact;
        // A panel sliding in or out takes as much room as it has come in, so the page eases across with it on the
        // same spring, and turns round with it.
        double Room(Control panel, bool open, double size) =>
            panel.IsVisible && _slid.TryGetValue(panel, out double t) ? size * (1 - t) : open ? size : 0;
        // A hidden strip has no width: the width it had when shown stands in, so it isn't brought back to a room it won't fit.
        if (StripPanel.IsVisible && StripPanel.Bounds.Width > 0) _stripWidth = StripPanel.Bounds.Width;
        double stripSize = _stripWidth + StripPanel.Margin.Left, styleSize = StyleDock.Bounds.Width + StyleDock.Margin.Right;
        // The page keeps clear of a panel only while that leaves it room to be read and written on (a tablet held
        // upright, a narrow window). The Style panel, being used, comes first: the strip steps aside for it, and only a
        // Style panel with no room even alone floats over the page, as a drawer does.
        // Decided from where the panels are going, not where they are mid-slide, so the page never jumps half way.
        double width = Canvas.Bounds.Width;
        bool clearStyle = card && StyleOpen && width - styleSize >= MinPageRoom;
        bool stripFits = width - stripSize - (clearStyle ? styleSize : 0) >= MinPageRoom;
        if (width > 0 && _stripOpen && !stripFits && !_stripByHand)
        {
            // No room for the strip beside the page: it steps aside, to come back when there is.
            _stripStepped = true;
            Avalonia.Threading.Dispatcher.UIThread.Post(() => { if (_stripStepped && _stripOpen) ShowStrip(false, byHand: false); });
        }
        else if (!_stripOpen && _stripStepped && stripFits && _room == WidthClass.Expanded)
        {
            _stripStepped = false;
            Avalonia.Threading.Dispatcher.UIThread.Post(() => { if (!_stripOpen) ShowStrip(true, byHand: false); });
        }
        bool clearStrip = _stripOpen && stripFits;
        double left = clearStrip || (!_stripOpen && _slid.ContainsKey(StripPanel) && _stripClear) ? Room(StripPanel, _stripOpen, stripSize) : 0;
        double right = clearStyle || (!StyleOpen && card && _slid.ContainsKey(StyleDock) && _styleClear) ? Room(StyleDock, StyleOpen, styleSize) : 0;
        if (_stripOpen) _stripClear = clearStrip;
        if (StyleOpen) _styleClear = clearStyle;
        double bottom = Dock.Bounds.Height + Dock.Margin.Bottom;
        // The first page starts below the top bar's pills, as the cards do.
        Canvas.Insets = new Avalonia.Thickness(left, DocBar.Bounds.Height, right, bottom);
    }

    /// <summary>The least width the page keeps beside the side panels before they float over it instead.</summary>
    const double MinPageRoom = 480;

    // Whether each panel kept the page clear when it last opened: a panel sliding away eases the page back only if
    // the page had made room for it.
    bool _stripClear = true, _styleClear = true;
    double _stripWidth = 240;

    /// <summary>Whether the Style panel is open, or opening (it may still be sliding either way).</summary>
    bool StyleOpen => _room == WidthClass.Compact ? _sheetOpen : _docked;

    readonly Dictionary<Control, (SpringMotion Slide, bool Shown)> _reveals = [];

    // How far each side panel is out (0 in place, 1 out at its edge) while it slides: the page keeps clear of it.
    readonly Dictionary<Control, double> _slid = [];

    /// <summary>
    /// On a phone the Style sheet comes up over the dock and its strip, but all the bars' glass is drawn in one layer
    /// under every bar, so the dock's buttons showed through the sheet's glass: they fade as the sheet rises (t is 0
    /// with the sheet up) and come back as it goes down. Elsewhere the panel never covers them.
    /// </summary>
    void CoverDock(double t)
    {
        double shown = _room == WidthClass.Compact ? Math.Clamp(t, 0, 1) : 1;
        if (Dock.Opacity == shown) return;
        Dock.Opacity = QuickStrip.Opacity = shown;
        Dock.IsHitTestVisible = QuickStrip.IsHitTestVisible = shown > 0.5;
    }

    /// <summary>
    /// Shows or hides a side panel with motion: it slides in from its edge (<paramref name="from"/>, where it rests when
    /// hidden) fading in, and settles on the Settle spring; hidden, it slides back out and only then goes. It can be
    /// turned round mid-way. With reduced motion it only fades. Before the editor is on screen it is simply shown or not.
    /// </summary>
    void Reveal(Control panel, bool show, Avalonia.Vector from)
    {
        if (_reveals.TryGetValue(panel, out var reveal) && reveal.Shown == show) return;
        if (reveal.Slide is null && panel.IsVisible == show) return;
        if (!IsLoaded || TopLevel.GetTopLevel(this) is null)
        {
            panel.IsVisible = show;
            return;
        }
        if (Motion.Reduced)
        {
            _slid.Remove(panel);
            panel.Transitions = [new Avalonia.Animation.DoubleTransition { Property = OpacityProperty, Duration = Shared.Design.MotionTokens.ReducedFade }];
            panel.RenderTransform = null;
            if (panel == StyleDock) CoverDock(show ? 0 : 1);
            if (show)
            {
                panel.Opacity = 0;
                panel.IsVisible = true;
                panel.Opacity = 1;
            }
            else
            {
                panel.Opacity = 0;
                DispatcherTimer.RunOnce(() => { if (_reveals.TryGetValue(panel, out var now) && !now.Shown) panel.IsVisible = false; }, Shared.Design.MotionTokens.ReducedFade);
            }
            _reveals[panel] = (reveal.Slide!, show);
            return;
        }
        panel.Transitions = null;
        // t is 0 in place and 1 out at its edge.
        SpringMotion slide = reveal.Slide ?? new SpringMotion(panel, Shared.Design.MotionTokens.Settle, t =>
        {
            panel.RenderTransform = new TranslateTransform(from.X * t, from.Y * t);
            panel.Opacity = Math.Clamp(1 - t * 1.2, 0, 1);
            _slid[panel] = t;
            if (panel == StyleDock) CoverDock(t);
            if (t >= 0.995 && _reveals.TryGetValue(panel, out var now) && !now.Shown) panel.IsVisible = false;
            KeepPageClear();
        }, panel.IsVisible ? 0 : 1);
        _reveals[panel] = (slide, show);
        // Where it starts from, before the spring's first frame, so the page doesn't jump to where it ends.
        if (!_slid.ContainsKey(panel)) _slid[panel] = panel.IsVisible ? 0 : 1;
        if (show && !panel.IsVisible)
        {
            slide.Jump(1);
            _slid[panel] = 1;
            panel.IsVisible = true;
        }
        slide.Target = show ? 0 : 1;
    }

    void ShowStyle(bool open)
    {
        if (_room == WidthClass.Compact) _sheetOpen = open;
        else _docked = open;
        PlaceStyle();
        // Closed while typing, the typing carries on (on a phone the keyboard comes back); else the page has the keys.
        if (!open && _typing is not null) TextEditor.Focus();
        else if (!open) Canvas.Focus();
    }

    void PlaceStyle()
    {
        bool compact = _room == WidthClass.Compact;
        // In from its side on a wider screen, up from the bottom as a phone's sheet.
        double across = StyleDock.Bounds.Width > 0 ? StyleDock.Bounds.Width : double.IsNaN(StyleDock.Width) ? 300 : StyleDock.Width;
        double up = StyleDock.Bounds.Height > 0 ? StyleDock.Bounds.Height : 320;
        Reveal(StyleDock, StyleOpen, compact ? new Avalonia.Vector(0, up + 24) : new Avalonia.Vector(across + 24, 0));
        KeepPageClear();
        // Docked, it grows a little with large text, so its labels and lists still fit; or it is as wide as it was dragged.
        StyleDock.Width = compact ? double.NaN : StyleWidth();
        // A phone's sheet comes up over the dock and its strip, as sheets cover a toolbar; under them, they hid its
        // lower settings (Width and Opacity for the pen).
        StyleDock.ZIndex = compact ? 1 : 0;
        if (!compact || !StyleOpen) CoverDock(compact && _slid.TryGetValue(StyleDock, out double slid) ? slid : 1);
        // A sheet takes at most a little over half the height, so the page still shows above it; the card on a wider
        // screen at most the height there is below the top bar, less its margins.
        StyleDock.MaxHeight = Bounds.Height <= 0 ? double.PositiveInfinity
            : compact ? Math.Max(200, Bounds.Height * 0.55) : Math.Max(200, Bounds.Height - DocBar.Bounds.Height - 32);
        StyleButton.Classes.Set("chosen", StyleOpen);
        SyncStyle();
    }

    void OnTextLookChanged(object? sender, EventArgs e)
    {
        PlaceStyle();
        // Larger text makes the top bar's buttons wider; they are fitted again once laid out at the new size.
        Dispatcher.UIThread.Post(FitDocBar, DispatcherPriority.Loaded);
    }

    /// <summary>Shows in the panel what it would change now: the text being typed, the selection, or the tool.</summary>
    void SyncStyle()
    {
        if (!StyleOpen) return;
        IReadOnlyList<PageObject> selection = Canvas.Selection;
        PenKind toolPen = _styles.TemplateOf(ToolStyles.FamilyOf(Canvas.Tool))?.Pen ?? PenKind.Pen;
        _sections = StyleChoices.Sections(selection, Canvas.Tool, _typing, toolPen);
        StyleBox.Show(_sections, StyleChoices.SourceOf(selection, Canvas.Tool, _typing is { } typing ? TypingLook(typing) : null, _styles));
        StyleBox.CanInsert = CanInsertText;
    }

    /// <summary>
    /// A change from the panel goes to the tool's style, so the next object matches, and to what it is styling: the
    /// text being typed, the chosen objects, or the pen in use (kept in its slot).
    /// </summary>
    void ApplyStyle(StyleEdit edit)
    {
        if (_sections is not { } sections) return;
        IReadOnlyList<PageObject> selection = Canvas.Selection;
        bool toSelection = _typing is null && StyleChoices.AppliesToSelection(selection, sections.Family);
        bool live = edit.Session is not null;
        int? colourBefore = _styles.TemplateOf(sections.Family)?.StrokeColor;
        // Drawings chosen on the page don't change the pen: the pen keeps its slot's colour and width. A word styled
        // while typing doesn't change how the next new box starts either.
        bool wordStyle = _typing is { } typed && StyleChange(typed, Tried(typed, edit.Change)) is not null;
        if (!(toSelection && sections.Family == StyleFamily.Ink) && !wordStyle && _styles.TemplateOf(sections.Family) is { } template) edit.Change(template);
        if (_typing is { } typing)
        {
            // Part of the typing's own undo step.
            StyleTyping(typing, edit.Change);
            Canvas.TextChanged(typing);
            LookLikeText(typing);
            UpdateState();
            if (edit.Session is null) Dispatcher.UIThread.Post(() => { if (_typing == typing) TextEditor.Focus(); });
        }
        else if (toSelection) RestyleSelection(edit.Change, edit.Session, live);
        else if (sections.Family == StyleFamily.Ink && Canvas.Tool == EditTool.Draw)
        {
            // Into the kept pen, as its own settings do: the width into the width in use of its three, and another kind
            // of pen chosen here takes that kind's brush (the kind alone would leave the pen drawing with its old brush).
            PageObject ink = _styles.Ink;
            PenPreset pen = _presets[_preset];
            if (ink.Pen != KeptPens.BrushOf(pen).Kind) pen = KeptPens.WithBrush(pen, BrushSet.ForKind(ink.Pen));
            pen = KeptPens.WithWidth(pen, ink.StrokeWidth) with { Color = ink.StrokeColor, Opacity = ink.Opacity };
            if (live) ChangePenInHand(pen);
            else ChangePreset(_ => pen);
        }
        if (live) StyleRestSoon();
        else
        {
            SyncStyle();
            // The strip's colours show the tool's colour too (a shape's, the text's for a tick, a highlighter's): the
            // one picked here is lit there as well. The pen's strip follows its kept pen already.
            if (Canvas.Tool != EditTool.Draw && QuickStrip.IsVisible && _styles.TemplateOf(sections.Family)?.StrokeColor != colourBefore)
            {
                _builtKind = "";
                BuildQuickStrip();
            }
        }
    }

    // A slider dragged (or − and + pressed in quick succession) changes the style up to once a frame. Rebuilding the
    // strip, the pen case and the panel each time took 6 to 27 ms a step (measured), so the drag lagged: only what it
    // changes changes then, and the rest catches up once it rests.
    readonly RestTimer _styleRest;

    void StyleRestSoon() => _styleRest.Touch();

    void StyleRested()
    {
        _styleRest.Stop();
        if (_penSettings is not null || (Canvas.Selection.Count == 0 && _typing is null && Canvas.Tool == EditTool.Draw))
        {
            UsePreset(_preset);
            _penSettings?.Show(_presets[_preset]);
        }
        else SyncStyle();
    }

    /// <summary>Whether what has the keyboard now is in the Style panel, or in a list it opened.</summary>
    // The quick strip counts as the panel's: its Style button and colours style the text too. (On a phone, pressing
    // Style in the strip while typing ended the typing before the sheet could open, so chosen words couldn't be styled.)
    bool FocusInStylePanel() =>
        TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is Avalonia.Visual focused
        && new Control[] { StyleDock, QuickStrip }.Any(panel => Avalonia.VisualTree.VisualExtensions.IsVisualAncestorOf(panel, focused)
            || (focused is Avalonia.LogicalTree.ILogical logical && Avalonia.LogicalTree.LogicalExtensions.IsLogicalAncestorOf(panel, logical)));

    /// <summary>
    /// Crops the chosen picture: what is kept stays where it was on the page, at the same size. One undo step, and
    /// the picture's bytes are new, so undo has the whole picture back.
    /// </summary>
    async Task CropPictureAsync()
    {
        if (_document is null || Canvas.Selection is not [{ Kind: Core.Editing.MarkKind.Image, ImageData: { } data } picture]) return;
        if (await Crop.AskAsync(data) is not { } part || !Canvas.Selection.Contains(picture)) return;
        byte[] cropped = await Task.Run(() => ImageLook.Crop(data, part));
        if (!Canvas.Selection.Contains(picture) || picture.ImageData != data) return;
        RestyleSelection(item =>
        {
            Gdi.RectangleF bounds = item.Bounds;
            item.ImageData = cropped;
            item.Bounds = StyleChoices.Cropped(bounds, part);
        });
        Canvas.Focus();
    }

    // Editing ---------------------------------------------------------------------------------------------

    // Typing into a box is finished first: undo swaps the document, and the box being typed into would be left
    // behind in the old one, its typing field still showing it and taking edits nothing kept. (An empty new box goes,
    // with its step, so undo then takes the step before.)
    void Undo()
    {
        HideTextEditor();
        if (_document is not null && _versions.Undo(_document) is { } earlier) Restore(earlier);
    }

    void Redo()
    {
        HideTextEditor();
        if (_document is not null && _versions.Redo(_document) is { } later) Restore(later);
    }

    void Restore(EditDocument document)
    {
        EditDocument? was = _document;
        _document = document;
        _styleSession.End();
        Canvas.Reload(document);
        // A field's value is drawn on its page, but an undo step for a field shares the pages: those pages draw again.
        if (was is not null)
            foreach (FormField field in document.Fields.Where(field => FormFilling.ValueOf(was, field) != FormFilling.ValueOf(document, field)))
                Canvas.FieldChanged(field);
        _fieldList?.Sync();
        UpdateState();
        SyncStyle();
        ShowPage();
    }

    // Copy and paste ---------------------------------------------------------------------------------------

    /// <summary>The mark a copy of page objects puts on the system's clipboard, so a paste can tell it is still the latest copy.</summary>
    static readonly DataFormat<string> StampFormat = DataFormat.CreateStringApplicationFormat(ObjectClipboard.Mark);

    IClipboard? Clipboard => TopLevel.GetTopLevel(this)?.Clipboard;

    /// <summary>Copies what is chosen, and marks the system's clipboard so a later paste knows nothing newer was copied.</summary>
    async Task CopyAsync()
    {
        if (Canvas.Selection.Count == 0) return;
        Canvas.CopySelection();
        try
        {
            if (Clipboard is { } clipboard) await clipboard.SetValueAsync(StampFormat, ObjectClipboard.Stamp);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Another app is holding the clipboard: the copy still pastes inside Sheaf.
            ActivityLog.Error("marking the clipboard", ex);
        }
    }

    async Task CutAsync()
    {
        await CopyAsync();
        Canvas.DeleteSelection();
    }

    /// <summary>
    /// Pastes what was copied last: page objects copied in Sheaf, or else a picture or picture files copied in another
    /// app, onto the page in view.
    /// </summary>
    async Task PasteAsync()
    {
        if (_document is null) return;
        try
        {
            if (Clipboard is { } clipboard && !ObjectClipboard.IsOurs(await clipboard.TryGetValueAsync(StampFormat)))
            {
                if (await clipboard.TryGetBitmapAsync() is { } bitmap)
                {
                    using (bitmap)
                    {
                        using var png = new MemoryStream();
                        bitmap.Save(png, new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
                        Choose(EditTool.Select);
                        Canvas.AddPictures([png.ToArray()]);
                    }
                    return;
                }
                if (await clipboard.TryGetFilesAsync() is { } items && items.Where(IsPicture).ToList() is { Count: > 0 } pictures)
                {
                    await PlacePicturesAsync(pictures.Cast<Avalonia.Platform.Storage.IStorageFile>());
                    return;
                }
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            ActivityLog.Error("reading the clipboard", ex);
        }
        Canvas.Paste();
    }

    /// <summary>Asks for pictures and puts them on the page in view, chosen, so they can be moved and sized at once.</summary>
    async Task InsertPicturesAsync()
    {
        if (_document is null || TopLevel.GetTopLevel(this)?.StorageProvider is not { CanOpen: true } storage) return;
        var files = await storage.OpenFilePickerAsync(new Avalonia.Platform.Storage.FilePickerOpenOptions
        {
            Title = "Insert Picture",
            AllowMultiple = true,
            FileTypeFilter =
            [
                new Avalonia.Platform.Storage.FilePickerFileType("Pictures")
                {
                    Patterns = ["*.png", "*.jpg", "*.jpeg", "*.gif", "*.bmp", "*.webp"],
                    MimeTypes = ["image/png", "image/jpeg", "image/gif", "image/bmp", "image/webp"],
                },
            ],
        });
        await PlacePicturesAsync(files);
    }

    static readonly string[] PictureEndings = [".png", ".jpg", ".jpeg", ".gif", ".bmp", ".webp"];

    static bool IsPicture(Avalonia.Platform.Storage.IStorageItem item) =>
        item is Avalonia.Platform.Storage.IStorageFile && PictureEndings.Contains(Path.GetExtension(item.Name), StringComparer.OrdinalIgnoreCase);

    /// <summary>Reads picked or dropped picture files and puts them on the page in view, chosen.</summary>
    async Task PlacePicturesAsync(IEnumerable<Avalonia.Platform.Storage.IStorageFile> files)
    {
        var pictures = new List<byte[]>();
        foreach (var file in files)
        {
            try
            {
                await using Stream stream = await file.OpenReadAsync();
                using var bytes = new MemoryStream();
                await stream.CopyToAsync(bytes);
                pictures.Add(bytes.ToArray());
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                ActivityLog.Error($"reading the picture {file.Name}", ex);
            }
        }
        if (pictures.Count == 0) return;
        Choose(EditTool.Select);
        Canvas.AddPictures(pictures);
    }

    /// <summary>A page after the last one, like it: the notebook's next sheet. The view moves to it.</summary>
    void AddPage()
    {
        if (_document is null || _document.Pages.Count == 0) return;
        _versions.PushPageList(_document);
        _document.Pages.Add(PageOperations.NextSheet(_document.Pages[^1]));
        Canvas.PagesChanged(pagesChanged: false);
        Canvas.TurnToPage(_document.Pages.Count - 1);
        UpdateState();
    }

    /// <summary>
    /// The next sheet below the last page was tapped or written on: it becomes a page, like the last, where it is
    /// (the view doesn't move), and whatever the press began goes on it.
    /// </summary>
    void TakeNextSheet()
    {
        if (_document is null || _document.Pages.Count == 0) return;
        _versions.PushPageList(_document);
        _document.Pages.Add(PageOperations.NextSheet(_document.Pages[^1]));
        Canvas.PageAppended();
        UpdateState();
        ShowPage();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled) return;
        // The symbols open with the keys elsewhere (a phone's keyboard put away): Esc and Android's Back close them first.
        if (e.Key == Key.Escape && _symbolsOpen is not null)
        {
            _symbolsOpen.Hide();
            e.Handled = true;
            return;
        }
        bool control = e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.KeyModifiers.HasFlag(KeyModifiers.Meta);
        if (control)
        {
            switch (e.Key)
            {
                case Key.Z when e.KeyModifiers.HasFlag(KeyModifiers.Shift): Redo(); break;
                case Key.Z: Undo(); break;
                case Key.Y: Redo(); break;
                case Key.S: _ = SaveAsync(quiet: false); break;
                case Key.F: OpenFind(); break;
                case Key.D0 or Key.NumPad0: Canvas.FitWidth(); break;
                case Key.C: _ = CopyAsync(); break;
                case Key.X: _ = CutAsync(); break;
                case Key.V: _ = PasteAsync(); break;
                case Key.D: Canvas.DuplicateSelection(); break;
                case Key.OemPlus or Key.Add: Canvas.ZoomTo(Canvas.Zoom * 1.25); break;
                case Key.OemMinus or Key.Subtract: Canvas.ZoomTo(Canvas.Zoom / 1.25); break;
                // Arranging, with the keys drawing apps use: Ctrl+G groups, with Shift ungroups; Ctrl+] and Ctrl+[
                // bring forward and send backward, with Shift all the way.
                case Key.G when e.KeyModifiers.HasFlag(KeyModifiers.Shift): Canvas.UngroupSelection(); break;
                case Key.G: Canvas.GroupSelection(); break;
                case Key.OemCloseBrackets when e.KeyModifiers.HasFlag(KeyModifiers.Shift): Canvas.BringToEnd(front: true); break;
                case Key.OemCloseBrackets: Canvas.BringStep(forward: true); break;
                case Key.OemOpenBrackets when e.KeyModifiers.HasFlag(KeyModifiers.Shift): Canvas.BringToEnd(front: false); break;
                case Key.OemOpenBrackets: Canvas.BringStep(forward: false); break;
                default: return;
            }
            e.Handled = true;
            return;
        }
        // Letters typed into a text box or the find box are text, not tools (a keyboard sends them as keys first).
        if (e.Source is TextBox) return;
        if (_mode != DocumentMode.Edit)
        {
            if (ModeKey(e.Key)) e.Handled = true;
            return;
        }
        switch (e.Key)
        {
            case Key.V: Choose(EditTool.Select); break;
            case Key.Q: Choose(EditTool.Lasso); break;
            case Key.H: Choose(EditTool.Hand); break;
            case Key.Z: Choose(EditTool.Zoom); break;
            case Key.P: Choose(EditTool.Draw); break;
            case Key.E: Choose(Canvas.Tool == EditTool.EraseArea ? EditTool.EraseStroke : EditTool.EraseArea); break;
            case Key.T: Choose(EditTool.Text); break;
            case Key.R: Choose(EditTool.Rectangle); break;
            case Key.O: Choose(EditTool.Ellipse); break;
            case Key.Y: Choose(EditTool.Triangle); break;
            case Key.L: Choose(EditTool.Line); break;
            case Key.A: Choose(EditTool.Arrow); break;
            case Key.C: Choose(EditTool.Curve); break;
            case Key.B: Choose(EditTool.PenPath); break;
            case Key.D: Choose(EditTool.VertexSelect); break;
            case >= Key.D1 and <= Key.D5:
                UsePreset(e.Key - Key.D1);
                Choose(EditTool.Draw);
                break;
            default: return;
        }
        e.Handled = true;
    }

    // Saving -----------------------------------------------------------------------------------------------

    /// <summary>Whether this file saves itself: notebooks unless turned off, other PDFs once turned on.</summary>
    bool Autosaves => _path is not null && (_notebook ? App.Settings.AutosaveNotebooks : App.Settings.AutosaveFiles);

    void UpdateState()
    {
        bool ready = _document is not null && !_closed;
        UndoButton.IsEnabled = ready && _versions.CanUndo && !_saving;
        RedoButton.IsEnabled = ready && _versions.CanRedo && !_saving;
        SaveButton.IsEnabled = ready && !_saving;
        SaveButton.Content = _saving ? "Saving…" : (Autosaves || (_isImage && _imageFile is not null) || (_pdfFile is not null && !_untitledPdf)) && !_versions.IsDirty ? "Saved" : "Save";
        if (ready && Core.Notes.HandwritingReader.Available) _reading.Touch();
        if (ready && App.Settings.TidyAsYouWrite && _handwriting.HasUntidied(_document!)) _tidying.Touch();
        if (_autosaveSchedule.Delay(_versions.IsDirty, Autosaves && !_saving && ready, _autosave.IsWaiting, Environment.TickCount64) is { } delay)
            _autosave.Touch(TimeSpan.FromMilliseconds(delay));
    }

    void ShowZoom()
    {
        ZoomText.Text = $"{Math.Round(Canvas.Zoom * 100)} %";
        ShowPage();
    }

    void ShowPage() => PageText.Text = PageLabel();

    // Handwriting ---------------------------------------------------------------------------------------------

    // Made afresh, on the worker reading it, for each document opened.
    HandwritingWork _handwriting = new();
    readonly RestTimer _reading, _tidying;
    bool _readingNow;

    /// <summary>
    /// Reads the handwriting of pages whose writing changed (on Windows, which has a recogniser), so it can be found;
    /// a notebook saves the words with it, so other apps can search them too.
    /// </summary>
    async Task ReadHandwritingAsync()
    {
        if (_readingNow || _document is not { } document) return;
        if (Canvas.IsInteracting)
        {
            _reading.Touch();
            return;
        }
        _readingNow = true;
        bool changed;
        try { changed = await _handwriting.ReadAsync(document, () => _document == document && _images is not null); }
        finally { _readingNow = false; }
        if (!changed) return;
        if (FindBar.IsVisible) await FindAsync();
        if (_notebook)
        {
            _versions.MarkChanged();
            UpdateState();
        }
    }

    /// <summary>
    /// Tidying as you write: a moment after the pen lifts, what was written since is lined up with what's already on
    /// its line. Its own undo step, so undo gives the writing back as it was.
    /// </summary>
    /// <remarks>
    /// The lining up is worked out on a worker from copies of the page's writing, and put on the page only if the
    /// pen hasn't come back meanwhile: worked out here, a full page held the screen for 50 to 140 ms just as the next
    /// word was being written.
    /// </remarks>
    async Task TidyAsYouWriteAsync()
    {
        if (_tidyingNow || !App.Settings.TidyAsYouWrite || _document is not { } document) return;
        if (Canvas.IsInteracting)
        {
            _tidying.Touch();
            return;
        }
        List<HandwritingWork.TidyPlan> plans = [.. _handwriting.UntidiedPages(document).Select(_handwriting.StartTidy).OfType<HandwritingWork.TidyPlan>()];
        if (plans.Count == 0) return;
        HandwritingWork handwriting = _handwriting;
        _tidyingNow = true;
        try { await Task.Run(() => plans.ForEach(plan => plan.Work())); }
        catch (Exception ex)
        {
            ActivityLog.Error("tidying handwriting", ex);
            return;
        }
        finally { _tidyingNow = false; }
        if (_closed || _document != document || _handwriting != handwriting) return;
        // Written on again meanwhile (or the strokes moved, rubbed out or undone): once the pen next rests.
        List<HandwritingWork.TidyPlan> fit = [.. plans.Where(plan => document.Pages.Contains(plan.Of) && HandwritingWork.StillFits(plan))];
        if (Canvas.IsInteracting || fit.Count < plans.Count) _tidying.Touch();
        if (Canvas.IsInteracting || fit.Count == 0) return;
        // Only the pages tidied are copied for undo (copying a whole dense notebook took about 40 ms).
        _versions.Push(document, [.. fit.Select(plan => document.Pages.IndexOf(plan.Of))]);
        foreach (HandwritingWork.TidyPlan plan in fit)
        {
            handwriting.FinishTidy(plan);
            Canvas.PageChanged(document.Pages.IndexOf(plan.Of));
        }
        UpdateState();
    }

    bool _tidyingNow;

    // Finding ----------------------------------------------------------------------------------------------

    readonly DocumentFinder _finder = new();
    readonly DispatcherTimer _findDelay = new() { Interval = TimeSpan.FromMilliseconds(250) };
    List<FoundPlace> _found = [];
    int _foundAt = -1, _findRun;

    void OpenFind()
    {
        FindBar.IsVisible = true;
        FindButton.Classes.Set("chosen", true);
        Dispatcher.UIThread.Post(() =>
        {
            FindBox.Focus();
            FindBox.SelectAll();
        }, DispatcherPriority.Loaded);
    }

    void CloseFind()
    {
        FindBar.IsVisible = false;
        FindButton.Classes.Set("chosen", false);
        _found = [];
        _foundAt = -1;
        Canvas.ShowFound(_found, -1, reveal: false);
        Canvas.Focus();
    }

    async Task FindAsync()
    {
        if (_document is not { } document) return;
        int run = ++_findRun;
        List<FoundPlace> found = await _finder.FindAsync(document, FindBox.Text ?? "");
        if (run != _findRun || _document != document) return;
        _found = found;
        _foundAt = found.Count == 0 ? -1 : Math.Max(0, found.FindIndex(place => place.Page >= Canvas.CurrentPage));
        ShowFound(reveal: true);
    }

    void StepFind(int step)
    {
        if (_found.Count == 0) return;
        _foundAt = (_foundAt + step + _found.Count) % _found.Count;
        ShowFound(reveal: true);
    }

    void ShowFound(bool reveal)
    {
        string query = (FindBox.Text ?? "").Trim();
        FindCount.Text = query.Length == 0 ? "" : _found.Count == 0 ? "No matches" : $"{_foundAt + 1} of {_found.Count}";
        Canvas.ShowFound(_found, _foundAt, reveal);
    }

    // Pages ------------------------------------------------------------------------------------------------

    /// <summary>
    /// Changes the list of pages as one undo step, then shows <paramref name="show"/>. <paramref name="turned"/> when
    /// pages themselves change (turned), so their pictures are made again; added, moved or removed pages keep theirs.
    /// </summary>
    void ChangePages(Action<List<PageEntry>> change, int show, bool turned = false)
    {
        if (_document is null) return;
        // Turning changes the pages themselves, so they are copied; the rest changes only which pages there are, and where.
        if (turned) _versions.Push(_document);
        else _versions.PushPageList(_document);
        change(_document.Pages);
        Canvas.PagesChanged(turned);
        Canvas.TurnToPage(Math.Clamp(show, 0, _document.Pages.Count - 1));
        UpdateState();
        ShowPage();
    }

    async Task AutosaveAsync()
    {
        _autosave.Stop();
        if (_closed || !Autosaves || !_versions.IsDirty) return;
        await SaveAsync(quiet: true);
    }

    async Task<bool> SaveAsync(bool quiet)
    {
        // An image saves as a picture, asking where the first time; it never saves by itself.
        if (_isImage) return !quiet && await SaveImageAsync(ask: false);
        // A new PDF never saves by itself before it has a place; asked, the first save picks one.
        if (SavesAsNewPdf) return !quiet && await SaveNewPdfAsync();
        if (_document is null || _path is null || _saving) return false;
        long state = _versions.State;
        EditDocument snapshot = _document.Clone();
        if (snapshot.Notebook is { } notebook) notebook.LastPage = Canvas.CurrentPage;
        _saving = true;
        UpdateState();
        try
        {
            Task<long> writing = DocumentSaving.WriteAsync(snapshot, _path, keepEditable: true, _workFolder, quiet);
            _writing = writing;
            _autosaveSchedule.LastSaveMs = await writing;
            _versions.SavedState = state;
            // A file picked from another app's storage gets the save too.
            await OpenedFiles.WriteBackAsync(_path);
            if (_notebook) NotebookLibrary.NotifyChanged();
            return true;
        }
        catch (Exception ex)
        {
            ActivityLog.Error($"saving {_path}", ex);
            Message.Text = $"Couldn’t save {Path.GetFileName(_path)}. {(DocumentSaving.Refused(ex) ? "Sheaf wasn’t allowed to write there." : ex.Message)}";
            Message.IsVisible = true;
            return false;
        }
        finally
        {
            _saving = false;
            _writing = null;
            UpdateState();
        }
    }

    /// <summary>
    /// Back (Android's Back button or gesture): puts away what is open over the page first, the text being typed or
    /// the find bar. False when there's nothing to put away, and Back should leave the document.
    /// </summary>
    public bool PutAwayOne()
    {
        if (Crop.IsOpen) Crop.Cancel();
        // A phone's pen sheet: from the brushes or Brush Studio back to the pen, from the pen back to the page.
        else if (PenSheet.IsOpen)
        {
            if (PenSheet.Showing == _penWrap) PenSheet.Close();
            else ShowPenSettings(_preset, use: false);
        }
        else if (_fieldEditing is not null) EndFieldEditing(keep: true);
        else if (_symbolsOpen is not null) _symbolsOpen.Hide();
        else if (_typing is not null) HideTextEditor();
        else if (_room == WidthClass.Compact && StyleOpen) ShowStyle(false);
        else if (FindBar.IsVisible) CloseFind();
        else return false;
        return true;
    }

    /// <summary>Saves what isn't saved yet, lets go of the file and goes back to Home.</summary>
    public async Task CloseAsync()
    {
        KeepPensNow();
        _autosave.Stop();
        // Nothing reaches the page while it saves and flies back into its cover: a tap there (aiming at Home) drew a
        // dot after the last save, and its autosave then failed every few seconds, the work folder gone.
        IsHitTestVisible = false;
        if (_writing is not null) await _writing;
        if (!await SettleImageAsync() || !await SettleNewPdfAsync())
        {
            IsHitTestVisible = true;
            return;
        }
        if (_document is not null && _versions.IsDirty && _path is not null && !await SaveAsync(quiet: false))
        {
            IsHitTestVisible = true;
            return;
        }
        Shutdown();
        Closed?.Invoke(this, EventArgs.Empty);
    }

    // Set once closed: nothing is read, tidied or saved any more.
    bool _closed;

    /// <summary>Saves at once, for an app going into the background (Android may end it there without warning).</summary>
    public async Task SaveNowAsync()
    {
        KeepPensNow();
        _autosave.Stop();
        if (_writing is not null) await _writing;
        if (_document is not null && _versions.IsDirty) await SaveAsync(quiet: false);
    }

    void Shutdown()
    {
        _closed = true;
        TextLook.Changed -= OnTextLookChanged;
        _reading.Stop();
        _tidying.Stop();
        _autosave.Stop();
        _images?.Dispose();
        _images = null;
        try { if (Directory.Exists(_workFolder)) Directory.Delete(_workFolder, recursive: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
