using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Sheaf.Core.Editing;
using Sheaf.Shared;
using Sheaf.Shared.Editing;
using Sheaf.UI.Controls;
using Sheaf.UI.Theme;
using Sheaf.UI.Views;

namespace Sheaf.UI.Editor;

/// <summary>
/// The dock's modes (phase 13): Edit (writing, drawing, shapes, text, pictures), Comment (highlight, underline or
/// strike through a PDF's words, notes) and Fill &amp; Sign (the form's fields, a signature, text, the date, ticks and
/// crosses). Each mode has its own tools in the dock, which change over on a spring; what each makes is an ordinary
/// page object, saved as every edit is.
/// </summary>
public partial class EditorView
{
    DocumentMode _mode = DocumentMode.Edit;
    EditTool _marking = EditTool.Highlight, _checking = EditTool.Check;

    /// <summary>The sheet that makes a signature (shared by the main view, as the equation sheet is).</summary>
    public SignatureSheet? SignatureAsk { get; set; }

    /// <summary>Highlighter and sticky-note colours (the Style panel offers the same ones).</summary>
    static readonly (string Name, int Argb)[] HighlightColours = Named(Shared.Design.Theme.HighlightColors, Shared.Design.Theme.HighlightColorNames),
        NoteColours = Named(Shared.Design.Theme.NoteColors, Shared.Design.Theme.NoteColorNames);

    static (string Name, int Argb)[] Named(System.Drawing.Color[] colours, string[] names) => [.. colours.Select((colour, i) => (names[i], colour.ToArgb()))];

    PageObject? _signature;
    bool _signatureRead;

    /// <summary>The kept signature (read from its file once, then kept here as it changes).</summary>
    PageObject? KeptSignature
    {
        get
        {
            if (!_signatureRead)
            {
                _signature = SignatureStore.Load();
                _signatureRead = true;
            }
            return _signature;
        }
    }

    void InitModes()
    {
        ModeButton.Click += (_, _) => ShowModes();
        MarkTool.Click += (_, _) =>
        {
            if (TextMarking.IsMarkTool(Canvas.Tool)) ShowMarkModes();
            else Choose(_marking);
        };
        NoteTool.Click += (_, _) =>
        {
            // Tapped again, the notes and marks of the whole document, in the Layers card's Comments tab.
            if (Canvas.Tool == EditTool.Note) ShowLayers(NoteTool, LayersTab.Comments, fromDock: true);
            else Choose(EditTool.Note);
        };
        SignatureTool.Click += (_, _) =>
        {
            if (Canvas.Tool == EditTool.Signature) ShowSignatureMenu();
            else Choose(EditTool.Signature);
        };
        DateTool.Click += (_, _) => Choose(EditTool.Date);
        CheckTool.Click += (_, _) =>
        {
            if (Canvas.Tool is EditTool.Check or EditTool.Cross) ShowMenu(CheckTool,
            [
                new("Tick", "check", Canvas.Tool == EditTool.Check, () => Choose(EditTool.Check), Keys: "X"),
                new("Cross", "cross", Canvas.Tool == EditTool.Cross, () => Choose(EditTool.Cross), Keys: "C"),
            ], up: true);
            else Choose(_checking);
        };
        FieldsButton.Click += (_, _) => ShowFieldList();
        CommentButton.Click += (_, _) =>
        {
            if (Comments.HolderOf(Canvas.Selection) is { } holder && Canvas.SelectionPage >= 0) ShowComment(Canvas.SelectionPage, holder);
        };
        Canvas.WordsOf = page => _document is { } document && page >= 0 && page < document.Pages.Count ? _finder.WordsOn(document, document.Pages[page]) : null;
        Canvas.Signature = () => KeptSignature;
        Canvas.SignatureWanted += async (_, at) =>
        {
            if (await MakeSignatureAsync() is not { } made) return;
            Canvas.Place(at.Page, at.At, Signatures.ToPlace(made));
            // Told once it is on the page, so the word sits below the bar its choosing brings.
            Tell("Signature saved on this device. Tap the page to sign again.");
        };
        Canvas.CommentAsked += (_, asked) => ShowComment(asked.Page, asked.Item);
        Canvas.FieldTapped += (_, tapped) => FillField(tapped.Page, tapped.Field, tapped.Option);
        Canvas.ViewChanged += (_, _) => PlaceFieldEditor();
        FieldEditor.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) EndFieldEditing(keep: false);
            else if (e.Key == Key.Enter && !FieldEditor.AcceptsReturn) EndFieldEditing(keep: true);
            else if (e.Key == Key.Tab) EndFieldEditing(keep: true, next: e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? -1 : 1);
            else return;
            e.Handled = true;
        };
        FieldEditor.LostFocus += (_, _) => EndFieldEditing(keep: true);
        // A form field typed into is white paper with the accent round it in every state, as the field on the page is:
        // set on its frame itself, as the theme's focused and hovered looks would else win.
        FieldEditor.TemplateApplied += (_, e) =>
        {
            if (e.NameScope.Find<Border>("PART_BorderElement") is not { } frame) return;
            frame.Background = Brushes.White;
            frame.Bind(Border.BorderBrushProperty, FieldEditor.GetResourceObservable("Accent"));
        };
        ShowModeTools();
    }

    bool _warmed;

    /// <summary>
    /// The editor's first-time costs, paid unseen while the app is idle after starting (<see cref="MainView"/> calls
    /// it once its first menu has been opened unseen).
    /// </summary>
    public void Warm()
    {
        if (_warmed || !IsEffectivelyVisible || Bounds.Width <= 0) return;
        IInputElement? focused = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement();
        // Someone typing already (a text box placed at once): the unseen menu would take the keys and end the typing.
        // Tried again in a few seconds.
        if (focused is TextBox)
        {
            DispatcherTimer.RunOnce(() => Dispatcher.UIThread.Post(Warm, DispatcherPriority.ApplicationIdle), TimeSpan.FromSeconds(5));
            return;
        }
        _warmed = true;
        // A tool button pointed at and pressed, unseen: the first press of a session's buttons held the thread 30 ms
        // (their states' looks and fades made the first time), which a document opened with the app paid at its
        // first tap, as no cover on Home had been tapped.
        if (Canvas.Parent is Panel room)
        {
            var button = new Button { Classes = { "tool" }, Content = new Icon { Shape = "draw", Width = 20, Height = 20 }, Opacity = 0, IsHitTestVisible = false, Focusable = false,
                HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
            room.Children.Add(button);
            var states = (Avalonia.Controls.IPseudoClasses)button.Classes;
            Dispatcher.UIThread.Post(() =>
            {
                states.Set(":pointerover", true);
                states.Set(":pressed", true);
                Dispatcher.UIThread.Post(() =>
                {
                    states.Set(":pressed", false);
                    states.Set(":pointerover", false);
                    DispatcherTimer.RunOnce(() => room.Children.Remove(button), TimeSpan.FromMilliseconds(400));
                }, DispatcherPriority.Background);
            }, DispatcherPriority.Background);
        }
        // A menu as the dock's are (icons, ticks, shortcuts, a divider): the first of those cost 70 ms more than the
        // plain one Home opens. Frosted as theirs are (the frost leaves out what can't be seen).
        var menu = new MenuFlyout { Placement = PlacementMode.Top, FlyoutPresenterClasses = { "glass", "unseen" } };
        foreach (object item in MenuItems([new("Edit", "draw", true, () => { }, Keys: "P"), new("-"), new("Comment", "comment", false, () => { })])) menu.Items.Add(item);
        Control? surface = null;
        menu.Opened += (_, _) =>
        {
            if ((surface = menu.Items.OfType<Control>().FirstOrDefault()?.FindAncestorOfType<MenuFlyoutPresenter>()) is not null) Frost.Add(surface);
        };
        // Then a popover with a text box typed into, as a note's comment and a form's field are (the first focus of a
        // text box sets up the keyboard's text input, 30 ms). Not on Android, where a focused box brings the keyboard up.
        var box = new TextBox { Width = 200 };
        var popover = new Flyout { Content = box, Placement = PlacementMode.Top, FlyoutPresenterClasses = { "pen", "unseen" } };
        popover.Opened += (_, _) => Dispatcher.UIThread.Post(() =>
        {
            box.Focus();
            box.Text = "Sheaf";
            box.SelectAll();
            Dispatcher.UIThread.Post(popover.Hide, DispatcherPriority.Background);
        }, DispatcherPriority.Loaded);
        popover.Closed += (_, _) => Restore();
        menu.Opened += (_, _) => Dispatcher.UIThread.Post(menu.Hide, DispatcherPriority.Background);
        menu.Closed += (_, _) =>
        {
            if (surface is not null) Frost.Remove(surface);
            if (OperatingSystem.IsAndroid() || !IsEffectivelyVisible) Restore();
            else Dispatcher.UIThread.Post(() => popover.ShowAt(Dock), DispatcherPriority.ApplicationIdle);
        };
        menu.ShowAt(Dock);
        // Meanwhile, on a worker, the page work of a first mark, note, tick and field once on a page of its own: the
        // code made ready there is ready for the screen's thread too (the first tick placed cost 40 ms, a mark 25).
        _ = Task.Run(() =>
        {
            try
            {
                var styles = new ToolStyles(Shared.Drawing.PageDrawing.TextWidth);
                var page = new PageEntry { SourcePage = -1, Width = 595, Height = 842 };
                PageWord[] words = [new("Sheaf", new System.Drawing.RectangleF(60, 60, 40, 12)), new("notes", new System.Drawing.RectangleF(104, 60, 40, 12))];
                foreach (EditTool tool in (EditTool[])[EditTool.Highlight, EditTool.Underline, EditTool.Note, EditTool.Check, EditTool.Cross, EditTool.Date])
                {
                    PageObject item = styles.Create(tool);
                    if (TextMarking.IsMarkTool(tool))
                        page.Objects.AddRange(TextMarking.Marks(item, TextMarking.LinesBetween(page, words, new(62, 64), new(140, 64))));
                    else
                    {
                        item.Offset(200, 200);
                        page.Objects.Add(item);
                    }
                    StyleChoices.Sections([item], tool, null);
                }
                using SkiaSharp.SKPicture picture = Shared.Drawing.PageDrawing.Record(page, null, fields: [new Shared.Drawing.DrawnField(FieldKind.Text, "Sheaf", new System.Drawing.RectangleF(60, 300, 200, 20), false),
                    new Shared.Drawing.DrawnField(FieldKind.CheckBox, "Yes", new System.Drawing.RectangleF(60, 340, 12, 12), false)]);
            }
            catch (Exception ex) { Shared.ActivityLog.Error("warming the editor", ex); }
        });

        void Restore()
        {
            if (focused is InputElement { IsEffectivelyVisible: true } element) element.Focus();
        }
    }

    // Modes -------------------------------------------------------------------------------------------------------

    void ShowModes() => ShowMenu(ModeButton,
    [
        new("Edit", "draw", _mode == DocumentMode.Edit, () => SetMode(DocumentMode.Edit)),
        new("Comment", "comment", _mode == DocumentMode.Comment, () => SetMode(DocumentMode.Comment)),
        new("Fill & Sign", "signature", _mode == DocumentMode.Sign, () => SetMode(DocumentMode.Sign)),
    ], up: true);

    /// <summary>
    /// Changes the dock to a mode's tools and picks its first: in Comment the text marker, in Fill &amp; Sign the pointer
    /// (a tap on a field fills it). The form's fields show tinted while filling in.
    /// </summary>
    void SetMode(DocumentMode mode)
    {
        if (mode == _mode) return;
        EndFieldEditing(keep: true);
        _mode = mode;
        Canvas.ShowFields = mode == DocumentMode.Sign;
        ModeIcon.Shape = mode switch { DocumentMode.Comment => "comment", DocumentMode.Sign => "signature", _ => "draw" };
        ModeButton.Classes.Set("chosen", mode != DocumentMode.Edit);
        ToolTip.SetTip(ModeButton, $"Mode: {EditorModes.Choices.First(choice => choice.Mode == mode).Label}");
        SwapDock(() =>
        {
            ShowModeTools();
            // Each mode's strips are its own (Fill & Sign's pointer has no lasso): made afresh.
            _builtKind = "";
            Choose(mode switch { DocumentMode.Comment => _marking, DocumentMode.Sign => EditTool.Select, _ => EditTool.Draw });
        });
        if (mode == DocumentMode.Sign && _document is not null)
        {
            int fields = _document.Fields.Count(field => !field.ReadOnly);
            Tell(fields > 0
                ? $"This PDF has {fields} {(fields == 1 ? "field" : "fields")} to fill in. Tap one, or use Fields for the list."
                : "This PDF has no form fields. Fill it in with Text, the Date and ticks.");
        }
        else if (mode == DocumentMode.Comment && _document is not null && _document.Pages.All(page => page.IsBlank))
            Tell("Notes go anywhere. Highlights follow a PDF’s words; on handwriting they mark the box you drag.");
    }

    /// <summary>Which tools the dock shows in the mode, and what gives way on a phone (pictures go into More there).</summary>
    void ShowModeTools()
    {
        bool edit = _mode == DocumentMode.Edit, comment = _mode == DocumentMode.Comment, sign = _mode == DocumentMode.Sign;
        bool phone = _room == WidthClass.Compact;
        MarkTool.IsVisible = NoteTool.IsVisible = comment;
        SignatureTool.IsVisible = DateTool.IsVisible = CheckTool.IsVisible = FieldsButton.IsVisible = sign;
        Case.IsVisible = EraserTool.IsVisible = !sign;
        // The phone's All Pens button shows by its style; in Fill & Sign there are no pens to show.
        if (sign) PensButton.IsVisible = false;
        else PensButton.ClearValue(IsVisibleProperty);
        ShapeTool.IsVisible = edit;
        TextTool.IsVisible = edit || sign;
        PictureButton.IsVisible = edit && !phone;
        ModeDivider.IsVisible = !phone;
    }

    SpringMotion? _dockSwap;

    /// <summary>
    /// The dock changes to another mode's tools: its glass eases from the old width to the new on the Settle spring
    /// while the new tools fade up, so the change reads as the same dock rearranging. With reduced motion it changes at once.
    /// </summary>
    void SwapDock(Action swap)
    {
        double from = Dock.Bounds.Width;
        _dockSwap?.Catch();
        Dock.Width = double.NaN;
        swap();
        if (Motion.Reduced || from <= 0 || !Dock.IsEffectivelyVisible)
        {
            DockTools.Opacity = 1;
            return;
        }
        DockTools.Measure(Size.Infinity);
        double to = DockTools.DesiredSize.Width + Dock.Padding.Left + Dock.Padding.Right + Dock.BorderThickness.Left + Dock.BorderThickness.Right;
        // While it narrows the new tools would stand out past its glass: clipped meanwhile (a lifted pen pokes out otherwise).
        Dock.ClipToBounds = true;
        DockTools.Opacity = 0;
        _dockSwap = new SpringMotion(Dock, Shared.Design.MotionTokens.Settle, t =>
        {
            Dock.Width = Math.Max(0, from + (to - from) * t);
            DockTools.Opacity = Math.Clamp((t - 0.1) / 0.6, 0, 1);
            if (t < 1) return;
            Dock.Width = double.NaN;
            Dock.ClipToBounds = false;
            DockTools.Opacity = 1;
        });
        _dockSwap.Target = 1;
    }

    /// <summary>The dock's buttons for the tool chosen, for the tools of Comment and Fill &amp; Sign (see Choose).</summary>
    void ChooseModeTool(EditTool tool)
    {
        if (TextMarking.IsMarkTool(tool)) _marking = tool;
        if (tool is EditTool.Check or EditTool.Cross) _checking = tool;
        MarkTool.Classes.Set("chosen", TextMarking.IsMarkTool(tool));
        MarkIcon.Shape = _marking switch { EditTool.Underline => "underline", EditTool.Strikeout => "strike", _ => "highlight" };
        NoteTool.Classes.Set("chosen", tool == EditTool.Note);
        SignatureTool.Classes.Set("chosen", tool == EditTool.Signature);
        DateTool.Classes.Set("chosen", tool == EditTool.Date);
        CheckTool.Classes.Set("chosen", tool is EditTool.Check or EditTool.Cross);
        CheckIcon.Shape = _checking == EditTool.Cross ? "cross" : "check";
    }

    void ShowMarkModes() => ShowMenu(MarkTool,
    [
        new("Highlight", "highlight", Canvas.Tool == EditTool.Highlight, () => Choose(EditTool.Highlight), Keys: "M"),
        new("Underline", "underline", Canvas.Tool == EditTool.Underline, () => Choose(EditTool.Underline), Keys: "U"),
        new("Strike Through", "strike", Canvas.Tool == EditTool.Strikeout, () => Choose(EditTool.Strikeout), Keys: "K"),
    ], up: true);

    /// <summary>The keys that pick a tool in Comment and Fill &amp; Sign (Edit's are in OnKeyDown); false when the key isn't one.</summary>
    bool ModeKey(Key key)
    {
        if (_mode == DocumentMode.Comment)
        {
            EditTool? tool = key switch
            {
                Key.V => EditTool.Select, Key.Q => EditTool.Lasso, Key.H => EditTool.Hand, Key.Z => EditTool.Zoom,
                Key.M => EditTool.Highlight, Key.U => EditTool.Underline, Key.K => EditTool.Strikeout, Key.N => EditTool.Note,
                Key.P => EditTool.Draw, Key.E => Canvas.Tool == EditTool.EraseArea ? EditTool.EraseStroke : EditTool.EraseArea,
                _ => null,
            };
            if (tool is { } picked) Choose(picked);
            else if (key is >= Key.D1 and <= Key.D5)
            {
                UsePreset(key - Key.D1);
                Choose(EditTool.Draw);
            }
            else return false;
            return true;
        }
        EditTool? signing = key switch
        {
            Key.V => EditTool.Select, Key.H => EditTool.Hand, Key.Z => EditTool.Zoom, Key.S => EditTool.Signature,
            Key.T => EditTool.Text, Key.D => EditTool.Date, Key.X => EditTool.Check, Key.C => EditTool.Cross,
            _ => null,
        };
        if (signing is not { } sign) return false;
        Choose(sign);
        return true;
    }

    /// <summary>The quick strip for Comment and Fill &amp; Sign's tools; false when the tool has none of its own here.</summary>
    bool BuildModeStrip(Avalonia.Controls.Controls items, EditTool tool)
    {
        bool named = _room != WidthClass.Compact;
        if (TextMarking.IsMarkTool(tool))
        {
            items.Add(Segment("Highlight", "highlight", tool == EditTool.Highlight, () => Choose(EditTool.Highlight), named, EditTool.Highlight));
            items.Add(Segment("Underline", "underline", tool == EditTool.Underline, () => Choose(EditTool.Underline), named, EditTool.Underline));
            items.Add(Segment("Strike", "strike", tool == EditTool.Strikeout, () => Choose(EditTool.Strikeout), named, EditTool.Strikeout));
            items.Add(Divider());
            PageObject template = tool == EditTool.Highlight ? _styles.Highlight : _styles.Markup;
            if (tool == EditTool.Highlight) AddColoursFrom(items, HighlightColours, template.StrokeColor, colour => RecolourTemplate(template, colour));
            else AddColours(items, template.StrokeColor, colour => RecolourTemplate(template, colour));
            return true;
        }
        if (tool == EditTool.Note)
        {
            AddColoursFrom(items, NoteColours, _styles.Note.StrokeColor, colour => RecolourTemplate(_styles.Note, colour));
            items.Add(Divider());
            items.Add(Segment("Comments", "comment", false, () => ShowLayers(NoteTool, LayersTab.Comments, fromDock: true), named));
            return true;
        }
        if (tool == EditTool.Signature)
        {
            bool has = KeptSignature is not null;
            items.Add(Segment(has ? "Change Signature" : "Create Signature", "signature", false, () => _ = MakeAndTellAsync(), named: true));
            if (has) items.Add(Segment("Remove", "trash", false, RemoveSignature, named));
            return true;
        }
        if (tool is EditTool.Date or EditTool.Check or EditTool.Cross)
        {
            if (tool is EditTool.Check or EditTool.Cross)
            {
                items.Add(Segment("Tick", "check", tool == EditTool.Check, () => Choose(EditTool.Check), named, EditTool.Check));
                items.Add(Segment("Cross", "cross", tool == EditTool.Cross, () => Choose(EditTool.Cross), named, EditTool.Cross));
                items.Add(Divider());
            }
            // Dates, ticks and crosses are written in the text's colour, as one filling in a form writes with one pen.
            AddColours(items, _styles.Text.StrokeColor, colour => RecolourTemplate(_styles.Text, colour));
            return true;
        }
        return false;
    }

    /// <summary>A tool's colour picked in the strip: what is chosen of its kind takes it too, as for shapes.</summary>
    void RecolourTemplate(PageObject template, int colour)
    {
        if (Canvas.Selection.Count > 0 && Canvas.Selection.All(item => ToolStyles.FamilyOf(item.Kind) == ToolStyles.FamilyOf(template.Kind))) RestyleSelection(item => item.StrokeColor = colour);
        template.StrokeColor = colour;
        _builtKind = "";
        BuildQuickStrip();
    }

    void AddColoursFrom(Avalonia.Controls.Controls items, (string Name, int Argb)[] colours, int current, Action<int> pick)
    {
        int room = _room != WidthClass.Compact ? int.MaxValue : Bounds.Width > 0 && Bounds.Width < 400 ? 4 : 5;
        foreach (var (name, argb) in colours.Take(room))
        {
            var swatch = new Button { Classes = { "swatch" }, Background = new SolidColorBrush(Palettes.ToColor(argb)) };
            swatch.Classes.Set("chosen", (argb & 0xFFFFFF) == (current & 0xFFFFFF));
            ToolTip.SetTip(swatch, name);
            Avalonia.Automation.AutomationProperties.SetName(swatch, name);
            swatch.Click += (_, _) => pick(argb);
            items.Add(swatch);
        }
    }

    // Comments ----------------------------------------------------------------------------------------------------

    Border? _commentAnchor;

    /// <summary>
    /// A note's or a mark's comment, written in a frosted popover beside it. It is kept when the popover closes (one undo
    /// step); Delete takes the note or the mark away.
    /// </summary>
    /// <summary>
    /// The comment popover's parts, kept between openings: making its text box and buttons afresh held the screen's
    /// thread about 13 ms at every note tapped. What it writes to is set at each opening.
    /// </summary>
    sealed class CommentPopover
    {
        public required Flyout Flyout { get; init; }
        public required StackPanel Content { get; init; }
        public required TextBlock Heading { get; init; }
        public required TextBox Box { get; init; }
        public required Button Delete { get; init; }
        public required Button Done { get; init; }
        public (EditDocument Document, int Page, List<PageObject> Objects, PageObject Holder)? Target;
        public bool Deleted;
    }

    CommentPopover? _comment;

    CommentPopover MakeCommentPopover()
    {
        var box = new TextBox { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 88, MaxHeight = 200, VerticalContentAlignment = VerticalAlignment.Top };
        var delete = new Button { Classes = { "quiet" } };
        var done = new Button { Content = "Done", Classes = { "primary" }, MinWidth = 80 };
        var buttons = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), Children = { delete, done } };
        Grid.SetColumn(done, 2);
        var heading = new TextBlock { Classes = { "caps" } };
        var content = new StackPanel { Spacing = 10, Children = { heading, box, buttons } };
        var flyout = new Flyout { Content = content, FlyoutPresenterClasses = { "pen" } };
        var popover = new CommentPopover { Flyout = flyout, Content = content, Heading = heading, Box = box, Delete = delete, Done = done };
        Rise(flyout, () => content.FindAncestorOfType<FlyoutPresenter>(), fromBottom: false);
        delete.Click += (_, _) =>
        {
            popover.Deleted = true;
            flyout.Hide();
            if (popover.Target is not var (document, page, objects, holder) || _document != document || !objects.Contains(holder)) return;
            _versions.Push(document, page);
            objects.RemoveAll(other => ReferenceEquals(other, holder) || holder.Group is { } g && other.Group == g);
            Canvas.ClearSelection();
            Canvas.PageChanged(page);
            AfterModeEdit();
        };
        done.Click += (_, _) => flyout.Hide();
        box.KeyDown += (_, e) =>
        {
            // Ctrl+Enter keeps it, as in a chat box; Esc keeps what was written too (nothing is lost by a key).
            if (e.Key == Key.Escape || e.Key == Key.Enter && e.KeyModifiers.HasFlag(KeyModifiers.Control))
            {
                flyout.Hide();
                e.Handled = true;
            }
        };
        flyout.Closed += (_, _) =>
        {
            var target = popover.Target;
            popover.Target = null;
            if (popover.Deleted || target is not var (document, page, objects, holder) || _document != document || !objects.Contains(holder)) return;
            string text = (box.Text ?? "").Replace("\r\n", "\n").TrimEnd();
            if (text == holder.Comment) return;
            _versions.Push(document, page);
            Comments.SetComment(objects, holder, text);
            Canvas.PageChanged(page);
            AfterModeEdit();
        };
        return popover;
    }

    void ShowComment(int page, PageObject item)
    {
        if (_document is null || page < 0 || page >= _document.Pages.Count || Canvas.Parent is not Panel room) return;
        EditDocument document = _document;
        List<PageObject> objects = document.Pages[page].Objects;
        PageObject holder = item.Group is { } group ? objects.FirstOrDefault(other => other.Group == group && other.Comment.Length > 0) ?? item : item;
        bool note = holder.Kind == MarkKind.Note;
        bool touch = _room == WidthClass.Compact || OperatingSystem.IsAndroid();
        // The kept popover, unless it is still open (or still sinking away) for another: then one of its own.
        CommentPopover popover = _comment is { Target: null, Flyout.IsOpen: false } kept ? kept : MakeCommentPopover();
        _comment ??= popover;
        popover.Target = (document, page, objects, holder);
        popover.Deleted = false;
        popover.Content.Width = _room == WidthClass.Compact ? Math.Max(240, Bounds.Width - 24 - 34) : 300;
        popover.Heading.Text = $"{(note ? "NOTE" : ToolStyles.Describe(holder).ToUpperInvariant())} · PAGE {page + 1}";
        TextBox box = popover.Box;
        box.Text = holder.Comment;
        box.PlaceholderText = note ? "Write a note" : "Add a comment";
        Avalonia.Automation.AutomationProperties.SetName(box, note ? "Note" : "Comment");
        popover.Delete.Content = note ? "Delete Note" : "Delete";
        popover.Delete.MinHeight = popover.Done.MinHeight = touch ? 44 : 32;
        // On a phone, as wide as the screen less a margin and in its middle; wider, beside the note or mark.
        bool phone = _room == WidthClass.Compact;
        Flyout flyout = popover.Flyout;
        flyout.Placement = phone ? PlacementMode.Bottom : PlacementMode.BottomEdgeAlignedLeft;
        if (_commentAnchor is null)
        {
            _commentAnchor = new Border { Width = 1, Height = 1, IsHitTestVisible = false, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
            room.Children.Add(_commentAnchor);
        }
        Canvas.Reveal(page, holder.Bounds);
        Border anchor = _commentAnchor;
        // Placed once the page has scrolled to it and the anchor is laid out there (a flyout at an anchor moved in the same pass opens at its old place).
        Dispatcher.UIThread.Post(() =>
        {
            Rect at = Canvas.OnScreen(page, holder.Bounds);
            Point place = Canvas.TranslatePoint(new Point(phone ? Canvas.Bounds.Width / 2 : at.Left, at.Bottom + 6), room) ?? default;
            anchor.Margin = new Thickness(Math.Max(0, place.X), Math.Max(0, place.Y), 0, 0);
            Dispatcher.UIThread.Post(() =>
            {
                flyout.ShowAt(anchor);
                Dispatcher.UIThread.Post(() =>
                {
                    box.Focus();
                    box.CaretIndex = box.Text?.Length ?? 0;
                }, DispatcherPriority.Loaded);
            }, DispatcherPriority.Loaded);
        }, DispatcherPriority.Loaded);
    }

    /// <summary>After a change made outside the canvas (a comment, a field, a signature): undo, saving and the lists catch up.</summary>
    void AfterModeEdit()
    {
        UpdateState();
        SyncStyle();
        _layers?.Refresh();
        _fieldList?.Sync();
    }

    // Signatures ----------------------------------------------------------------------------------------------------

    /// <summary>Asks for a new signature and keeps it on this device (written on a worker); null when put aside.</summary>
    async Task<PageObject?> MakeSignatureAsync()
    {
        if (SignatureAsk is null) return null;
        PageObject? made = await SignatureAsk.AskAsync();
        if (made is null) return null;
        _signature = made;
        _signatureRead = true;
        await Task.Run(() => SignatureStore.Save(made));
        if (Canvas.Tool != EditTool.Signature && _mode == DocumentMode.Sign) Choose(EditTool.Signature);
        _builtKind = "";
        BuildQuickStrip();
        _fieldList?.ShowSignature(made);
        return made;
    }

    async Task MakeAndTellAsync()
    {
        if (await MakeSignatureAsync() is not null) Tell("Signature saved on this device. Tap the page to sign.");
    }

    void RemoveSignature()
    {
        SignatureStore.Remove();
        _signature = null;
        _signatureRead = true;
        Tell("Signature removed from this device. Signatures already on pages stay.");
        _builtKind = "";
        BuildQuickStrip();
        _fieldList?.ShowSignature(null);
    }

    void ShowSignatureMenu() => ShowMenu(SignatureTool,
    [
        new(KeptSignature is null ? "Create Signature…" : "Change Signature…", "signature", false, () => _ = MakeAndTellAsync()),
        new("Remove Signature", "trash", false, RemoveSignature, Off: KeptSignature is null),
    ], up: true);

    // The form's fields ---------------------------------------------------------------------------------------------

    /// <summary>
    /// A field tapped on the page: a check box ticks or unticks, a text field is typed into where it is (the Date tool
    /// puts today's date in it), an option button is chosen, a choice offers its options there.
    /// </summary>
    void FillField(int page, FormField field, string? option = null)
    {
        if (_document is null) return;
        string value = FormFilling.ValueOf(_document, field);
        switch (field.Kind)
        {
            case FieldKind.CheckBox:
                SetField(field, FormFilling.Toggled(value));
                break;
            case FieldKind.Radio when option is not null:
                SetField(field, option);
                break;
            case FieldKind.Choice or FieldKind.Radio:
                List<MenuChoice> options = [new("None", null, value.Length == 0, () => SetField(field, ""))];
                options.AddRange(field.Options.Where(option => option.Length > 0).Select(option => new MenuChoice(option, null, option == value, () => SetField(field, option))));
                Rect at = Canvas.OnScreen(page, FormFilling.BoxOf(_document.Pages[page], field));
                OpenMenuAt(Canvas, at.BottomLeft, options);
                break;
            default:
                if (Canvas.Tool == EditTool.Date) SetField(field, DateTime.Today.ToString("d", System.Globalization.CultureInfo.CurrentCulture));
                else EditField(page, field);
                break;
        }
    }

    /// <summary>Puts a value in a field as one undo step; the page draws it, the Fields list shows it.</summary>
    void SetField(FormField field, string value)
    {
        if (_document is null || FormFilling.ValueOf(_document, field) == value) return;
        // The step shares every page (a field's value isn't on a page) and keeps its own copy of the values.
        _versions.PushPageList(_document);
        _document.FieldValues[field.Name] = value;
        Canvas.FieldChanged(field);
        AfterModeEdit();
    }

    (int Page, FormField Field)? _fieldEditing;

    /// <summary>Types into a text field where it is on the page: a field over it in the field's own size, at the page's zoom.</summary>
    void EditField(int page, FormField field)
    {
        if (_document is null) return;
        EndFieldEditing(keep: true);
        HideTextEditor();
        _fieldEditing = (page, field);
        Canvas.FocusedField = field;
        FieldEditor.AcceptsReturn = field.Multiline;
        FieldEditor.VerticalContentAlignment = field.Multiline ? VerticalAlignment.Top : VerticalAlignment.Center;
        FieldEditor.TextWrapping = field.Multiline ? TextWrapping.Wrap : TextWrapping.NoWrap;
        FieldEditor.Text = FormFilling.ValueOf(_document, field);
        Avalonia.Automation.AutomationProperties.SetName(FieldEditor, field.Label);
        FieldEditor.IsVisible = true;
        Canvas.Reveal(page, FormFilling.BoxOf(_document.Pages[page], field));
        PlaceFieldEditor();
        Dispatcher.UIThread.Post(() =>
        {
            FieldEditor.Focus();
            FieldEditor.SelectAll();
        }, DispatcherPriority.Loaded);
    }

    /// <summary>The field typed into stays over its field as the page scrolls and zooms.</summary>
    void PlaceFieldEditor()
    {
        if (_fieldEditing is not { } editing || _document is null || editing.Page >= _document.Pages.Count) return;
        Rect box = Canvas.OnScreen(editing.Page, FormFilling.BoxOf(_document.Pages[editing.Page], editing.Field));
        double zoom = box.Width / Math.Max(1, editing.Field.Bounds.Width);
        FieldEditor.FontSize = Math.Max(8, (editing.Field.Multiline ? 10 : Math.Clamp(editing.Field.Bounds.Height * 0.62, 6, 12)) * zoom);
        FieldEditor.Width = Math.Max(60, box.Width);
        FieldEditor.Height = Math.Max(editing.Field.Multiline ? 48 : 28, box.Height);
        Avalonia.Controls.Canvas.SetLeft(FieldEditor, box.X);
        Avalonia.Controls.Canvas.SetTop(FieldEditor, box.Y + (box.Height - FieldEditor.Height) / 2);
    }

    /// <summary>The typing in a field ends: kept (Enter, Tab, a tap elsewhere) or put back (Esc); Tab goes on to the next field.</summary>
    void EndFieldEditing(bool keep, int next = 0)
    {
        if (_fieldEditing is not { } editing) return;
        _fieldEditing = null;
        string text = FieldEditor.Text ?? "";
        FieldEditor.IsVisible = false;
        Canvas.FocusedField = null;
        if (keep) SetField(editing.Field, text);
        if (next != 0 && _document is not null)
        {
            List<FormField> order = [.. FormFilling.InOrder(_document.Fields).Where(field => !field.ReadOnly && Canvas.PageOf(field) >= 0)];
            int at = order.IndexOf(editing.Field);
            if (at >= 0 && order.Count > 1 && order[(at + next + order.Count) % order.Count] is { Kind: FieldKind.Text } after)
            {
                EditField(Canvas.PageOf(after), after);
                return;
            }
        }
        Canvas.Focus();
    }

    FieldList? _fieldList;

    /// <summary>Every field of the form in a popover rising from the dock, with the signature at its top.</summary>
    void ShowFieldList()
    {
        if (_document is null) return;
        EndFieldEditing(keep: true);
        bool touch = _room == WidthClass.Compact || OperatingSystem.IsAndroid();
        var list = new FieldList(() => _document, touch, Math.Min(380, PenRoom().Width), KeptSignature);
        list.ValueChanged += (_, change) => SetField(change.Field, change.Value);
        list.FieldFocused += (_, field) =>
        {
            Canvas.FocusedField = field;
            if (field is not null && Canvas.PageOf(field) is int page and >= 0 && _document is not null)
                Canvas.Reveal(page, FormFilling.BoxOf(_document.Pages[page], field));
        };
        list.SignatureRemoved += (_, _) => RemoveSignature();
        Flyout flyout = PenFlyout(list, FieldsButton);
        // The sheet comes up over the page: the list goes first (a popover stays above any sheet).
        list.SignatureAsked += async (_, _) =>
        {
            flyout.Hide();
            await MakeAndTellAsync();
        };
        flyout.Closed += (_, _) =>
        {
            list.Finish();
            if (_fieldList == list) _fieldList = null;
            Canvas.FocusedField = null;
            FieldsButton.Classes.Set("chosen", false);
        };
        _fieldList = list;
        FieldsButton.Classes.Set("chosen", true);
        flyout.ShowAt(FieldsButton);
    }
}
