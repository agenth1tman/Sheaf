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
    readonly DispatcherTimer _autosave = new() { Interval = TimeSpan.FromSeconds(3) };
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
        Canvas.ToolStyles = _styles;
        Strip.Follow(Canvas);
        Canvas.PenOnly = App.Settings.PenOnly;
        Canvas.PenSeen = App.Settings.PenSeen;
        Canvas.BeforeChange += (_, _) =>
        {
            if (_document is not null) _versions.Push(_document);
            _styleSession.End();
        };
        Canvas.NothingChanged += (_, _) => _versions.Drop();
        Canvas.Changed += (_, _) =>
        {
            UpdateState();
            SyncStyle();
        };
        Canvas.ZoomChanged += (_, _) => ShowZoom();
        Canvas.PenUsed += (_, _) =>
        {
            App.Settings.PenSeen = true;
            App.SaveSettings();
        };
        _autosave.Tick += async (_, _) => await AutosaveAsync();
        _reading.Tick += async (_, _) => await ReadHandwritingAsync();
        _tidying.Tick += (_, _) => TidyAsYouWrite();

        BackButton.Click += async (_, _) => await CloseAsync();
        UndoButton.Click += (_, _) => Undo();
        RedoButton.Click += (_, _) => Redo();
        SaveButton.Click += async (_, _) => await SaveAsync(quiet: false);
        // Pressed again, Select becomes the lasso, then Vertex Select, then Select again.
        SelectTool.Click += (_, _) => Choose(Canvas.Tool switch
        {
            EditTool.Select => EditTool.Lasso,
            EditTool.Lasso => EditTool.VertexSelect,
            _ => EditTool.Select,
        });
        HandTool.Click += (_, _) => Choose(EditTool.Hand);
        PenTool.Click += (_, _) => Choose(EditTool.Draw);
        EraserTool.Click += (_, _) => Choose(Canvas.Tool == EditTool.EraseArea ? EditTool.EraseStroke : EditTool.EraseArea);
        TextTool.Click += (_, _) => Choose(EditTool.Text);
        ShapeTool.Click += (_, _) => ShowShapes();
        PictureButton.Click += async (_, _) => await InsertPicturesAsync();
        DragDrop.SetAllowDrop(Canvas, true);
        DragDrop.AddDragOverHandler(Canvas, (_, e) =>
            e.DragEffects = _document is not null && e.DataTransfer.TryGetFiles()?.Any(IsPicture) == true ? DragDropEffects.Copy : DragDropEffects.None);
        DragDrop.AddDropHandler(Canvas, async (_, e) =>
        {
            if (_document is null || e.DataTransfer.TryGetFiles() is not { } items) return;
            await PlacePicturesAsync(items.Where(IsPicture).Cast<Avalonia.Platform.Storage.IStorageFile>());
        });
        PenKindButton.Click += (_, _) => ShowPenKinds();
        PaperButton.Click += (_, _) => ShowPapers();
        Canvas.EditTextRequested += (_, item) => ShowTextEditor(item);
        TextEditor.TextChanged += (_, _) => TypeText();
        TextEditor.LostFocus += (_, _) =>
        {
            // Styling the text from the panel keeps it open for typing.
            if (!FocusInStylePanel()) HideTextEditor();
        };
        TextEditor.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            e.Handled = true;
            HideTextEditor();
        };
        ThinnerButton.Click += (_, _) => ChangeWidth(-1);
        ThickerButton.Click += (_, _) => ChangeWidth(+1);
        AddPageButton.Click += (_, _) => AddPage();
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
        Canvas.SelectionChanged += (_, _) =>
        {
            SelectionBar.IsVisible = Canvas.Selection.Count > 0 && !FindBar.IsVisible;
            SyncStyle();
        };
        StyleButton.Click += (_, _) => ShowStyle(!StyleDock.IsVisible);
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
        FindButton.Click += (_, _) => OpenFind();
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
        PageButton.Click += (_, _) => ShowPageMenu();
        Canvas.Scrolled += (_, _) => ShowPage();
        ZoomOutButton.Click += (_, _) => Canvas.ZoomTo(Canvas.Zoom / 1.25);
        ZoomInButton.Click += (_, _) => Canvas.ZoomTo(Canvas.Zoom * 1.25);
        FitButton.Click += (_, _) => Canvas.FitWidth();
        BuildPens();
        BuildSwatches();
        UsePreset(0);
        Choose(EditTool.Draw);
        UpdateState();
    }

    /// <summary>The document closed; Home shows again.</summary>
    public event EventHandler? Closed;

    public string? FilePath => _path;

    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        Classes.Set("tight", e.NewSize.Width < 1400);
        PlaceStyle();
    }

    public void Fit(WidthClass width)
    {
        bool changed = width != _room;
        _room = width;
        foreach (WidthClass each in Enum.GetValues<WidthClass>()) Classes.Set(each.ToString().ToLowerInvariant(), each == width);
        Crop.Fit(width);
        // On a phone the sheet would cover the page, so it waits to be asked for; wider, the panel is as it was left.
        if (changed && width == WidthClass.Compact) _sheetOpen = false;
        PlaceStyle();
    }

    // Opening ----------------------------------------------------------------------------------------------

    public async Task OpenAsync(string path)
    {
        _path = path;
        _notebook = NotebookLibrary.Contains(App.Settings, path);
        TitleText.Text = Path.GetFileNameWithoutExtension(path);
        Message.Text = "Opening…";
        Message.IsVisible = true;
        try
        {
            string folder = _workFolder;
            EditDocument document = await Task.Run(() => DocumentStore.Open(path, folder, null));
            _document = document;
            _images = new PageImages(source => _document!.Sources[source]);
            Canvas.Load(document, _images);
            _handwriting.MarkTidied(document);
            // Pages whose words were saved with them: what they were read from is what's there now.
            foreach (PageEntry entry in document.Pages.Where(entry => entry.HandwritingSignature.Length > 0 && entry.HandwritingSignature == Core.Notes.HandwritingReader.Signature(entry)))
                _handwriting.NoteRead(entry);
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

    // Tools ------------------------------------------------------------------------------------------------

    EditTool _shape = EditTool.Rectangle;

    void Choose(EditTool tool)
    {
        if (TextEditor.IsVisible) HideTextEditor();
        Canvas.Tool = tool;
        if (InShapes(tool)) _shape = tool;
        TextTool.Classes.Set("chosen", tool == EditTool.Text);
        ShapeTool.Classes.Set("chosen", InShapes(tool));
        ShapeIcon.Shape = ShapeIconOf(_shape);
        if (tool is not (EditTool.Select or EditTool.Lasso or EditTool.VertexSelect)) Canvas.ClearSelection();
        SelectTool.Classes.Set("chosen", tool is EditTool.Select or EditTool.Lasso or EditTool.VertexSelect);
        SelectIcon.Shape = tool switch { EditTool.Lasso => "lasso", EditTool.VertexSelect => "vertex-select", _ => "select" };
        ToolTip.SetTip(SelectTool, tool switch
        {
            EditTool.Lasso => "Lasso (Q): press again for Vertex Select",
            EditTool.VertexSelect => "Vertex Select (D): moves the points of a shape or line; press again for Select",
            _ => "Select (V): press again for the lasso",
        });
        HandTool.Classes.Set("chosen", tool == EditTool.Hand);
        PenTool.Classes.Set("chosen", tool == EditTool.Draw);
        EraserTool.Classes.Set("chosen", tool is EditTool.EraseArea or EditTool.EraseStroke);
        EraserIcon.Shape = tool == EditTool.EraseStroke ? "eraser-stroke" : "eraser";
        ToolTip.SetTip(EraserTool, tool == EditTool.EraseStroke ? "Stroke Eraser: takes whole strokes away" : "Eraser (E): press again for the stroke eraser");
        foreach (Button pen in Pens.Children.OfType<Button>()) pen.Classes.Set("chosen", tool == EditTool.Draw && (int)pen.Tag! == _preset);
        SyncStyle();
    }

    static readonly (EditTool Tool, string Name)[] Shapes =
    [
        (EditTool.Rectangle, "Rectangle (R)"), (EditTool.Ellipse, "Ellipse (O)"), (EditTool.Triangle, "Triangle (Y)"),
        (EditTool.SemiCircle, "Semicircle"), (EditTool.Pie, "Pie"), (EditTool.Parallelogram, "Parallelogram"),
        (EditTool.Star, "Star"), (EditTool.Heart, "Heart"),
        (EditTool.Line, "Line (L)"), (EditTool.Arrow, "Arrow (A)"), (EditTool.Curve, "Curve (C)"), (EditTool.PenPath, "Path Pen (B)"),
    ];

    /// <summary>The tools the Shapes button holds: the shapes, lines and curves, and the Path Pen.</summary>
    static bool InShapes(EditTool tool) => PageCanvas.IsShapeTool(tool) || tool == EditTool.PenPath;

    static string ShapeIconOf(EditTool tool) => tool switch
    {
        EditTool.Ellipse => "ellipse",
        EditTool.Triangle => "triangle",
        EditTool.SemiCircle => "semicircle",
        EditTool.Pie => "pie",
        EditTool.Parallelogram => "parallelogram",
        EditTool.Star => "star",
        EditTool.Heart => "heart",
        EditTool.Line => "line",
        EditTool.Arrow => "arrow",
        EditTool.Curve => "curve",
        EditTool.PenPath => "pen-path",
        _ => "rect",
    };

    /// <summary>A menu under a button; each item does its job and the menu closes.</summary>
    static void ShowMenu(Control under, IEnumerable<(string Name, string? Icon, bool Chosen, Action Act)> items)
    {
        var menu = new MenuFlyout { Placement = PlacementMode.BottomEdgeAlignedLeft };
        foreach (var (name, icon, chosen, act) in items)
        {
            var item = new MenuItem
            {
                Header = name,
                Icon = icon is null ? null : new Icon { Shape = icon, Width = 16, Height = 16, Foreground = Brushes.Gray },
                ToggleType = MenuItemToggleType.Radio,
                IsChecked = chosen,
            };
            item.Click += (_, _) => act();
            menu.Items.Add(item);
        }
        menu.ShowAt(under);
    }

    void ShowShapes()
    {
        // The shape used last is chosen at once; the menu offers the others.
        if (!InShapes(Canvas.Tool))
        {
            Choose(_shape);
            return;
        }
        ShowMenu(ShapeTool, Shapes.Select(shape => (shape.Name, (string?)ShapeIconOf(shape.Tool), shape.Tool == _shape, (Action)(() => Choose(shape.Tool)))));
    }

    void ShowPenKinds() =>
        ShowMenu(PenKindButton, PenKinds.All.Select(kind => (kind.Name, (string?)null, kind.Pen == _presets[_preset].Kind,
            (Action)(() => ChangePreset(preset => preset with { Kind = kind.Pen })))));

    /// <summary>The ruling of the page in view, for a blank page; or of every blank page at once.</summary>
    void ShowPapers()
    {
        if (_document is null) return;
        int page = Canvas.CurrentPage;
        if (page < 0 || page >= _document.Pages.Count) return;
        PageEntry entry = _document.Pages[page];
        if (!entry.IsBlank)
        {
            ShowMenu(PaperButton, [("Pages from a PDF keep their own look", null, false, () => { })]);
            return;
        }
        var items = PaperPattern.Styles.Select(style => (style.Name, (string?)null, style.Style == entry.Paper, (Action)(() => Rule(page, style.Style)))).ToList();
        items.Add(("Like This Page on Every Page", null, false, () => RuleEvery(page)));
        ShowMenu(PaperButton, items);
    }

    void Rule(int page, PaperStyle style)
    {
        if (_document is null) return;
        _versions.Push(_document);
        PageOperations.Rule(_document.Pages[page], style);
        Canvas.PageChanged(page);
        UpdateState();
    }

    void RuleEvery(int page)
    {
        if (_document is null) return;
        PageEntry model = _document.Pages[page];
        _versions.Push(_document);
        for (int i = 0; i < _document.Pages.Count; i++)
            if (_document.Pages[i].IsBlank && i != page)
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
        TextEditor.Foreground = new SolidColorBrush(Palettes.ToColor(item.StrokeColor | unchecked((int)0xFF000000)));
        TextEditor.FontFamily = item.FontFamily switch
        {
            Core.Fonts.EmbeddedFonts.PdfFamily => new FontFamily("avares://Sheaf.UI/Assets/Fonts#Sheaf Geist"),
            Core.Fonts.EmbeddedFonts.PdfMonoFamily => new FontFamily("avares://Sheaf.UI/Assets/Fonts#Sheaf Geist Mono"),
            var family => new FontFamily(family),
        };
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

    void TypeText()
    {
        if (_typing is null) return;
        _typing.Text = TextEditor.Text ?? "";
        Canvas.TextChanged(_typing);
    }

    void HideTextEditor()
    {
        if (_typing is null) return;
        _typing = null;
        TextEditor.IsVisible = false;
        Canvas.FinishEditingText(removeIfEmpty: true);
        UpdateState();
        SyncStyle();
        Canvas.Focus();
    }

    void BuildPens()
    {
        Pens.Children.Clear();
        for (int i = 0; i < _presets.Count; i++)
        {
            int slot = i;
            PenPreset preset = _presets[i];
            var button = new Button
            {
                Classes = { "tool" },
                Tag = i,
                Content = new Avalonia.Controls.Shapes.Ellipse
                {
                    Width = Math.Clamp(preset.Width * 2 + 6, 8, 18),
                    Height = Math.Clamp(preset.Width * 2 + 6, 8, 18),
                    Fill = new SolidColorBrush(Palettes.ToColor(preset.Color)) { Opacity = Math.Max(0.4, preset.Opacity) },
                    // A thin ring, so a black pen shows on the dark bar and a white one on the light.
                    [!Avalonia.Controls.Shapes.Shape.StrokeProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("Line2"),
                    StrokeThickness = 1,
                },
            };
            string name = $"{(preset.Kind == PenKind.Highlighter ? "Highlighter" : "Pen")} {i + 1} ({i + 1})";
            ToolTip.SetTip(button, name);
            Avalonia.Automation.AutomationProperties.SetName(button, name);
            button.Click += (_, _) =>
            {
                UsePreset(slot);
                Choose(EditTool.Draw);
            };
            Pens.Children.Add(button);
        }
    }

    void BuildSwatches()
    {
        string[] names = Shared.Design.Theme.InkColorNames;
        for (int i = 0; i < Shared.Design.Theme.InkColors.Length; i++)
        {
            Gdi.Color colour = Shared.Design.Theme.InkColors[i];
            var swatch = new Button
            {
                Classes = { "swatch" },
                Tag = colour.ToArgb(),
                Background = new SolidColorBrush(Palettes.ToColor(colour)),
            };
            ToolTip.SetTip(swatch, names[i]);
            Avalonia.Automation.AutomationProperties.SetName(swatch, names[i]);
            swatch.Click += (_, _) =>
            {
                // With something chosen, the colour is for it; otherwise for the pen.
                if (Canvas.Selection.Count > 0) RestyleSelection(item => item.StrokeColor = (int)swatch.Tag!);
                else ChangePreset(preset => preset with { Color = (int)swatch.Tag! });
            };
            Swatches.Children.Add(swatch);
        }
    }

    /// <summary>Picks one of the five pens: its kind, colour, width and opacity become the pen's.</summary>
    void UsePreset(int slot)
    {
        _preset = Math.Clamp(slot, 0, _presets.Count - 1);
        PenPreset preset = _presets[_preset];
        PageObject ink = _styles.Ink;
        ink.Pen = preset.Kind;
        ink.StrokeColor = preset.Color;
        ink.StrokeWidth = preset.Width;
        ink.Opacity = preset.Opacity;
        WidthText.Text = $"{preset.Width:0.#} pt";
        PenKindText.Text = PenKinds.NameOf(preset.Kind);
        foreach (Button swatch in Swatches.Children.OfType<Button>())
            swatch.Classes.Set("chosen", ((int)swatch.Tag! & 0xFFFFFF) == (preset.Color & 0xFFFFFF));
        Choose(Canvas.Tool);
    }

    /// <summary>Changes the pen in use and keeps it in its slot, for next time too.</summary>
    void ChangePreset(Func<PenPreset, PenPreset> change)
    {
        _presets[_preset] = change(_presets[_preset]);
        PenPresets.Save(_presets);
        BuildPens();
        UsePreset(_preset);
        Choose(EditTool.Draw);
    }

    /// <summary>
    /// Changes what is chosen, as one undo step; changes with the same <paramref name="session"/> (one drag of a
    /// slider) close together join one step.
    /// </summary>
    void RestyleSelection(Action<PageObject> change, object? session = null)
    {
        if (_document is null || Canvas.Selection.Count == 0) return;
        if (session is null || _styleSession.Starts(session, Environment.TickCount64)) _versions.Push(_document);
        if (session is null) _styleSession.End();
        foreach (PageObject item in Canvas.Selection)
        {
            change(item);
            if (item.Kind == Core.Editing.MarkKind.Text) Canvas.TextChanged(item);
        }
        Canvas.PageChanged(Canvas.SelectionPage);
        UpdateState();
        SyncStyle();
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

    void ShowStyle(bool open)
    {
        if (_room == WidthClass.Compact) _sheetOpen = open;
        else _docked = open;
        PlaceStyle();
        if (!open) Canvas.Focus();
    }

    void PlaceStyle()
    {
        bool compact = _room == WidthClass.Compact;
        StyleDock.IsVisible = compact ? _sheetOpen : _docked;
        // Docked, it grows a little with large text, so its labels and lists still fit.
        StyleDock.Width = compact ? double.NaN : Math.Round(264 + 72 * (TextLook.Scale - 1));
        // A sheet takes at most a little over half the height, so the page still shows above it.
        StyleDock.MaxHeight = compact && Bounds.Height > 0 ? Math.Max(200, Bounds.Height * 0.55) : double.PositiveInfinity;
        StyleButton.Classes.Set("chosen", StyleDock.IsVisible);
        SyncStyle();
    }

    void OnTextLookChanged(object? sender, EventArgs e) => PlaceStyle();

    /// <summary>Shows in the panel what it would change now: the text being typed, the selection, or the tool.</summary>
    void SyncStyle()
    {
        if (!StyleDock.IsVisible) return;
        IReadOnlyList<PageObject> selection = Canvas.Selection;
        PenKind toolPen = _styles.TemplateOf(ToolStyles.FamilyOf(Canvas.Tool))?.Pen ?? PenKind.Pen;
        _sections = StyleChoices.Sections(selection, Canvas.Tool, _typing, toolPen);
        StyleBox.Show(_sections, StyleChoices.SourceOf(selection, Canvas.Tool, _typing, _styles));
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
        // Drawings chosen on the page don't change the pen: the pen keeps its slot's colour and width.
        if (!(toSelection && sections.Family == StyleFamily.Ink) && _styles.TemplateOf(sections.Family) is { } template) edit.Change(template);
        if (_typing is { } typing)
        {
            // Part of the typing's own undo step.
            edit.Change(typing);
            Canvas.TextChanged(typing);
            LookLikeText(typing);
            UpdateState();
            if (edit.Session is null) Dispatcher.UIThread.Post(() => { if (_typing == typing) TextEditor.Focus(); });
        }
        else if (toSelection) RestyleSelection(edit.Change, edit.Session);
        else if (sections.Family == StyleFamily.Ink && Canvas.Tool == EditTool.Draw)
        {
            PageObject ink = _styles.Ink;
            _presets[_preset] = _presets[_preset] with { Color = ink.StrokeColor, Width = ink.StrokeWidth, Opacity = ink.Opacity, Kind = ink.Pen };
            PenPresets.Save(_presets);
            BuildPens();
            UsePreset(_preset);
        }
        SyncStyle();
    }

    /// <summary>Whether what has the keyboard now is in the Style panel, or in a list it opened.</summary>
    bool FocusInStylePanel() =>
        TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is Avalonia.Visual focused
        && (Avalonia.VisualTree.VisualExtensions.IsVisualAncestorOf(StyleDock, focused)
            || (focused is Avalonia.LogicalTree.ILogical logical && Avalonia.LogicalTree.LogicalExtensions.IsLogicalAncestorOf(StyleDock, logical)));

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

    void Undo()
    {
        if (_document is not null && _versions.Undo(_document) is { } earlier) Restore(earlier);
    }

    void Redo()
    {
        if (_document is not null && _versions.Redo(_document) is { } later) Restore(later);
    }

    void Restore(EditDocument document)
    {
        _document = document;
        _styleSession.End();
        Canvas.Reload(document);
        UpdateState();
        SyncStyle();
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
        _versions.Push(_document);
        _document.Pages.Add(PageOperations.NextSheet(_document.Pages[^1]));
        Canvas.PagesChanged();
        Canvas.GoToPage(_document.Pages.Count - 1);
        UpdateState();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled) return;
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
                default: return;
            }
            e.Handled = true;
            return;
        }
        // Letters typed into a text box or the find box are text, not tools (a keyboard sends them as keys first).
        if (e.Source is TextBox) return;
        switch (e.Key)
        {
            case Key.V: Choose(EditTool.Select); break;
            case Key.Q: Choose(EditTool.Lasso); break;
            case Key.H: Choose(EditTool.Hand); break;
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
        bool ready = _document is not null;
        UndoButton.IsEnabled = ready && _versions.CanUndo && !_saving;
        RedoButton.IsEnabled = ready && _versions.CanRedo && !_saving;
        SaveButton.IsEnabled = ready && !_saving;
        SaveButton.Content = _saving ? "Saving…" : Autosaves && !_versions.IsDirty ? "Saved" : "Save";
        if (ready && Core.Notes.HandwritingReader.Available)
        {
            _reading.Stop();
            _reading.Start();
        }
        if (ready && App.Settings.TidyAsYouWrite && _handwriting.HasUntidied(_document!))
        {
            _tidying.Stop();
            _tidying.Start();
        }
        if (_autosaveSchedule.Delay(_versions.IsDirty, Autosaves && !_saving && ready, _autosave.IsEnabled, Environment.TickCount64) is { } delay)
        {
            _autosave.Interval = TimeSpan.FromMilliseconds(delay);
            _autosave.Stop();
            _autosave.Start();
        }
    }

    void ShowZoom()
    {
        ZoomText.Text = $"{Math.Round(Canvas.Zoom * 100)} %";
        ShowPage();
    }

    void ShowPage() => PageText.Text = _document is null ? "" : $"Page {Canvas.CurrentPage + 1} of {_document.Pages.Count}";

    // Handwriting ---------------------------------------------------------------------------------------------

    readonly HandwritingWork _handwriting = new();
    readonly DispatcherTimer _reading = new() { Interval = TimeSpan.FromSeconds(4) };
    readonly DispatcherTimer _tidying = new() { Interval = TimeSpan.FromMilliseconds(1200) };
    bool _readingNow;

    /// <summary>
    /// Reads the handwriting of pages whose writing changed (on Windows, which has a recogniser), so it can be found;
    /// a notebook saves the words with it, so other apps can search them too.
    /// </summary>
    async Task ReadHandwritingAsync()
    {
        _reading.Stop();
        if (_readingNow || _document is not { } document) return;
        if (Canvas.IsInteracting)
        {
            _reading.Start();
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
    void TidyAsYouWrite()
    {
        _tidying.Stop();
        if (!App.Settings.TidyAsYouWrite || _document is not { } document) return;
        if (Canvas.IsInteracting)
        {
            _tidying.Start();
            return;
        }
        var pages = _handwriting.UntidiedPages(document);
        if (pages.Count == 0) return;
        _versions.Push(document);
        _handwriting.TidyFresh(pages);
        foreach (PageEntry page in pages) Canvas.PageChanged(document.Pages.IndexOf(page));
        UpdateState();
    }

    // Finding ----------------------------------------------------------------------------------------------

    readonly DocumentFinder _finder = new();
    readonly DispatcherTimer _findDelay = new() { Interval = TimeSpan.FromMilliseconds(250) };
    List<FoundPlace> _found = [];
    int _foundAt = -1, _findRun;

    void OpenFind()
    {
        FindBar.IsVisible = true;
        Dispatcher.UIThread.Post(() =>
        {
            FindBox.Focus();
            FindBox.SelectAll();
        }, DispatcherPriority.Loaded);
    }

    void CloseFind()
    {
        FindBar.IsVisible = false;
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

    void ShowPageMenu()
    {
        if (_document is null) return;
        int page = Canvas.CurrentPage, count = _document.Pages.Count;
        ShowMenu(PageButton,
        [
            ("Paste on This Page", "copy", false, () => _ = PasteAsync()),
            ("Add a Page After This One", "file-plus", false, () => ChangePages(list => list.Insert(page + 1, PageOperations.NextSheet(list[page])), page + 1)),
            ("Duplicate This Page", "duplicate", false, () => ChangePages(list => PageOperations.Duplicate(list, [page]), page + 1)),
            ("Move Up", "up", false, () => { if (page > 0) ChangePages(list => PageOperations.Move(list, [page], page - 1), page - 1); }),
            ("Move Down", "down", false, () => { if (page < count - 1) ChangePages(list => PageOperations.Move(list, [page], page + 2), page + 1); }),
            ("Turn Clockwise", "rotate", false, () => ChangePages(list => PageOperations.Rotate(list, [page], 90), page)),
            ("Delete This Page", "trash", false, () => { if (count > 1) ChangePages(list => PageOperations.Remove(list, [page]), Math.Min(page, count - 2)); }),
        ]);
    }

    /// <summary>Changes the list of pages as one undo step, then shows <paramref name="show"/>.</summary>
    void ChangePages(Action<List<PageEntry>> change, int show)
    {
        if (_document is null) return;
        _versions.Push(_document);
        change(_document.Pages);
        Canvas.PagesChanged();
        Canvas.GoToPage(Math.Clamp(show, 0, _document.Pages.Count - 1));
        UpdateState();
        ShowPage();
    }

    async Task AutosaveAsync()
    {
        _autosave.Stop();
        if (!Autosaves || !_versions.IsDirty) return;
        await SaveAsync(quiet: true);
    }

    async Task<bool> SaveAsync(bool quiet)
    {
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
        else if (_typing is not null) HideTextEditor();
        else if (_room == WidthClass.Compact && StyleDock.IsVisible) ShowStyle(false);
        else if (FindBar.IsVisible) CloseFind();
        else return false;
        return true;
    }

    /// <summary>Saves what isn't saved yet, lets go of the file and goes back to Home.</summary>
    public async Task CloseAsync()
    {
        _autosave.Stop();
        if (_writing is not null) await _writing;
        if (_document is not null && _versions.IsDirty && _path is not null && !await SaveAsync(quiet: false)) return;
        Shutdown();
        Closed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Saves at once, for an app going into the background (Android may end it there without warning).</summary>
    public async Task SaveNowAsync()
    {
        _autosave.Stop();
        if (_writing is not null) await _writing;
        if (_document is not null && _versions.IsDirty) await SaveAsync(quiet: false);
    }

    void Shutdown()
    {
        TextLook.Changed -= OnTextLookChanged;
        _reading.Stop();
        _tidying.Stop();
        _images?.Dispose();
        _images = null;
        try { if (Directory.Exists(_workFolder)) Directory.Delete(_workFolder, recursive: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
