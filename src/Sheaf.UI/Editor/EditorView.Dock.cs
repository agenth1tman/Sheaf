using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using Sheaf.Core.Editing;
using Sheaf.Shared;
using Sheaf.Shared.Editing;
using Sheaf.Shared.Ink;
using Sheaf.UI.Controls;
using Sheaf.UI.Theme;
using Sheaf.UI.Views;

namespace Sheaf.UI.Editor;

/// <summary>
/// An item of a menu: its name, icon, tick, what it does or the menu it opens, its shortcut, and whether it can't be
/// used here (<paramref name="Off"/>: shown greyed, so the menu keeps its shape). "-" is a line.
/// </summary>
sealed record MenuChoice(string Name, string? Icon = null, bool Chosen = false, Action? Act = null, IReadOnlyList<MenuChoice>? Sub = null, string? Keys = null, bool Off = false);

/// <summary>
/// The dock, its quick-options strip, the top bar's menus and the pen case (phase 9l, the layout chosen from the
/// mock-ups): the dock holds only the hand's tools, and a tool's first tap picks it while a second opens all its
/// options; actions open their menu at once; menus close with Esc, the same button, or a tap elsewhere, which only
/// closes them.
/// </summary>
public partial class EditorView
{
    EditTool _shape = EditTool.Rectangle, _selecting = EditTool.Lasso, _erasing = EditTool.EraseArea;
    bool _stripOpen = true, _stripByHand, _stripStepped;

    static bool IsSelecting(EditTool tool) => tool is EditTool.Select or EditTool.Lasso or EditTool.VertexSelect;

    /// <summary>The tools that move the view rather than the page's contents (Hand and Zoom), which share the select tool's button.</summary>
    static bool MovesView(EditTool tool) => tool is EditTool.Hand or EditTool.Zoom;

    void Choose(EditTool tool)
    {
        if (TextEditor.IsVisible) HideTextEditor();
        Canvas.Tool = tool;
        if (InShapes(tool)) _shape = tool;
        if (IsSelecting(tool)) _selecting = tool;
        if (tool is EditTool.EraseArea or EditTool.EraseStroke) _erasing = tool;
        if (!IsSelecting(tool)) Canvas.ClearSelection();
        TextTool.Classes.Set("chosen", tool == EditTool.Text);
        ShapeTool.Classes.Set("chosen", InShapes(tool));
        ShapeIcon.Shape = ShapeIconOf(_shape);
        SelectTool.Classes.Set("chosen", IsSelecting(tool) || MovesView(tool));
        SelectIcon.Shape = (MovesView(tool) ? tool : _selecting) switch
        {
            EditTool.Select => "select",
            EditTool.VertexSelect => "vertex-select",
            EditTool.Hand => "hand",
            EditTool.Zoom => "zoom-in",
            _ => "lasso",
        };
        EraserTool.Classes.Set("chosen", tool is EditTool.EraseArea or EditTool.EraseStroke);
        EraserIcon.Shape = _erasing == EditTool.EraseStroke ? "eraser-stroke" : "eraser";
        ChooseModeTool(tool);
        ShowCase();
        BuildQuickStrip();
        SyncStyle();
    }

    string _stripKind = "";

    /// <summary>
    /// Slides the strip's pill to the chosen option, once the strip is laid out: between options of the same tool it
    /// slides; a strip rebuilt for another tool shows it in place.
    /// </summary>
    void PlacePills() => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
    {
        string kind = StripKindOf(Canvas.Tool);
        Control? option = QuickItems.Children.FirstOrDefault(c => c.Classes.Contains("segment") && c.Classes.Contains("chosen"));
        StripPill.MoveTo(option, slide: kind == _stripKind);
        _stripKind = kind;
    }, Avalonia.Threading.DispatcherPriority.Loaded);

    Button? _pillFrom;
    Point _pillPress;
    double _pillGrab, _pillSpeed, _pillLastX;
    ulong _pillLastTime;
    bool _pillDragging;
    // The finger held still while dragging: the pill's stretch draws back in.
    RestTimer? _pillRest;

    /// <summary>The strip's options that are one choice among several (a tool's modes), in order along the strip.</summary>
    List<(Button Button, Rect Rect)> Choices() => _stripKind is not ("select" or "eraser" or "mark" or "check") ? [] :
        [.. QuickItems.Children.OfType<Button>().Where(b => b.Classes.Contains("segment"))
            .Select(b => (b, StripPill.RectOf(b))).Where(c => c.Item2 is not null).Select(c => (c.b, c.Item2!.Value)).OrderBy(c => c.Item2.X)];

    /// <summary>
    /// The strip's pill can be taken hold of and dragged along a tool's modes, as on iOS: it sits under the finger
    /// (not chasing it on a spring, which made it feel heavy), its width easing between the options it passes, and let
    /// go it is thrown on to the nearest one with the finger's speed, which is then chosen. A tap still chooses as
    /// before. The pressed button keeps its own press; let go over another, it doesn't click.
    /// </summary>
    void LetStripPillDrag()
    {
        _pillRest = new RestTimer(TimeSpan.FromMilliseconds(70), () =>
        {
            _pillSpeed = 0;
            StripPill.Rest();
        });
        QuickItems.AddHandler(PointerPressedEvent, (_, e) =>
        {
            _pillFrom = null;
            if ((e.Source as Visual)?.FindAncestorOfType<Button>(includeSelf: true) is not { } pressed || !pressed.Classes.Contains("chosen")
                || Choices() is not { Count: > 1 } choices || !choices.Any(c => c.Button == pressed)) return;
            _pillFrom = pressed;
            _pillPress = e.GetPosition(StripPill);
            (_pillLastX, _pillLastTime, _pillSpeed) = (_pillPress.X, e.Timestamp, 0);
            _pillGrab = _pillPress.X - choices.First(c => c.Button == pressed).Rect.Center.X;
            _pillDragging = false;
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel, handledEventsToo: true);
        QuickItems.AddHandler(PointerMovedEvent, (_, e) =>
        {
            if (_pillFrom is null) return;
            Point at = e.GetPosition(StripPill);
            // The finger's speed along the strip, smoothed a little over the last moves.
            double seconds = Math.Max(0.001, (e.Timestamp - _pillLastTime) / 1000.0);
            _pillSpeed += ((at.X - _pillLastX) / seconds - _pillSpeed) * 0.5;
            (_pillLastX, _pillLastTime) = (at.X, e.Timestamp);
            if (!_pillDragging)
            {
                if (Math.Abs(at.X - _pillPress.X) < 3) return;
                _pillDragging = true;
                QuickStrip.Classes.Add("dragging");
                StripPill.Hold();
            }
            if (Along(at.X - _pillGrab) is { } rect) StripPill.DragTo(rect, _pillSpeed);
            LightUnder(at.X - _pillGrab);
            _pillRest.Touch();
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel, handledEventsToo: true);
        QuickItems.AddHandler(PointerReleasedEvent, (_, e) =>
        {
            Button? from = _pillFrom;
            _pillFrom = null;
            if (from is null || !_pillDragging) return;
            _pillDragging = false;
            QuickStrip.Classes.Remove("dragging");
            LightUnder(0);
            double x = e.GetPosition(StripPill).X - _pillGrab;
            // A flick carries it on: where it would come to rest decides the choice, not only where the finger lifted.
            _pillRest.Stop();
            double lands = x + _pillSpeed * 0.08;
            Button? to = Choices().OrderBy(c => Math.Abs(c.Rect.Center.X - lands)).Select(c => c.Button).FirstOrDefault();
            StripPill.Let(to, _pillSpeed);
            if (to is not null && to != from) to.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel, handledEventsToo: true);
    }

    /// <summary>
    /// The pill's place with its middle at x: between two options, its width eases from one's to the other's. Past the
    /// first or last option it gives a little and then resists, like rubber, rather than stopping dead.
    /// </summary>
    Rect? Along(double x)
    {
        List<(Button Button, Rect Rect)> choices = Choices();
        if (choices.Count == 0) return null;
        double first = choices[0].Rect.Center.X, last = choices[^1].Rect.Center.X;
        static double Rubber(double over) => Math.Sign(over) * 16 * (1 - Math.Exp(-Math.Abs(over) / 36));
        double at = x < first ? first + Rubber(x - first) : x > last ? last + Rubber(x - last) : x;
        x = Math.Clamp(x, first, last);
        for (int i = 0; i + 1 < choices.Count; i++)
        {
            Rect a = choices[i].Rect, b = choices[i + 1].Rect;
            if (x > b.Center.X) continue;
            double t = (x - a.Center.X) / Math.Max(1, b.Center.X - a.Center.X), width = a.Width + (b.Width - a.Width) * t;
            return new Rect(at - width / 2, a.Y, width, a.Height);
        }
        Rect end = choices[^1].Rect;
        return new Rect(at - end.Width / 2, end.Y, end.Width, end.Height);
    }

    /// <summary>While the pill is dragged, the option under it lights up, as the one it will land on.</summary>
    void LightUnder(double x)
    {
        Button? under = Choices().OrderBy(c => Math.Abs(c.Rect.Center.X - x)).Select(c => c.Button).FirstOrDefault();
        foreach (Button segment in QuickItems.Children.OfType<Button>()) segment.Classes.Set("passing", segment == under && _pillDragging);
    }

    static readonly (EditTool Tool, string Name, string? Keys)[] Shapes =
    [
        (EditTool.Rectangle, "Rectangle", "R"), (EditTool.Ellipse, "Ellipse", "O"), (EditTool.Triangle, "Triangle", "Y"),
        (EditTool.Star, "Star", null), (EditTool.Heart, "Heart", null), (EditTool.SemiCircle, "Semicircle", null),
        (EditTool.Pie, "Pie", null), (EditTool.Parallelogram, "Parallelogram", null),
        (EditTool.Line, "Line", "L"), (EditTool.Arrow, "Arrow", "A"), (EditTool.Curve, "Curve", "C"), (EditTool.PenPath, "Path Pen", "B"),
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

    // Menus ---------------------------------------------------------------------------------------------------

    /// <summary>A menu under a button in the top bar, or above one in the dock (<paramref name="up"/>); each item does its job and the menu closes.</summary>
    void ShowActions(Control under, IEnumerable<(string Name, string? Icon, bool Chosen, Action Act)> items, bool up = false) =>
        ShowMenu(under, [.. items.Select(i => new MenuChoice(i.Name, i.Icon, i.Chosen, i.Act))], up);

    PopupFlyoutBase ShowMenu(Control under, IReadOnlyList<MenuChoice> items, bool up = false)
    {
        PlacementMode placement = up ? PlacementMode.Top : PlacementMode.BottomEdgeAlignedRight;
        double offset = up ? AboveStrip(under) : 0;
        if (SlideMenu.InUse) return ShowSlideMenu(under, items, placement, offset, up);
        var menu = new MenuFlyout { Placement = placement, VerticalOffset = offset };
        foreach (object item in MenuItems(items)) menu.Items.Add(item);
        // Opens as the popovers do, rising from the dock or dropping from the top bar.
        Rise(menu, () => menu.Items.OfType<Control>().FirstOrDefault()?.FindAncestorOfType<MenuFlyoutPresenter>(), fromBottom: up);
        menu.ShowAt(under);
        return menu;
    }

    /// <summary>
    /// On touch screens a menu is a popover whose submenus slide in place (<see cref="SlideMenu"/>). Esc and Android's
    /// Back go back a level before they close it.
    /// </summary>
    Flyout ShowSlideMenu(Control under, IReadOnlyList<MenuChoice> items, PlacementMode placement, double offset, bool up)
    {
        // No wider than the screen, less the popover's padding and a margin each side.
        Flyout flyout = SlideMenu.Popover(items, placement, offset, Math.Max(220, Bounds.Width - 24 - 14), Math.Max(200, Bounds.Height - 24));
        Rise(flyout, () => (flyout.Content as Control)?.FindAncestorOfType<FlyoutPresenter>(), fromBottom: up);
        flyout.ShowAt(under);
        return flyout;
    }

    /// <summary>A menu's choices as Windows-style menu items (submenus beside, ticks, shortcuts shown); Home uses them too.</summary>
    internal static IEnumerable<object> MenuItems(IReadOnlyList<MenuChoice> items)
    {
        foreach (MenuChoice choice in items)
        {
            if (choice.Name == "-")
            {
                yield return new Separator();
                continue;
            }
            var item = new MenuItem
            {
                Header = choice.Name,
                Icon = choice.Icon is null ? null : new Icon { Shape = choice.Icon, Width = 16, Height = 16, Foreground = Brushes.Gray },
                ToggleType = choice.Sub is null ? MenuItemToggleType.Radio : MenuItemToggleType.None,
                IsChecked = choice.Chosen,
                InputGesture = choice.Keys is null ? null : KeyGesture.Parse(choice.Keys),
                IsEnabled = !choice.Off,
            };
            if (choice.Sub is { } sub) foreach (object child in MenuItems(sub)) item.Items.Add(child);
            else if (choice.Act is { } act) item.Click += (_, _) => act();
            yield return item;
        }
    }

    /// <summary>
    /// How far above the dock its menus open: clear of the quick-options strip when it shows, so they never cover it.
    /// Measured from the button the menu opens from, which may sit lower than the dock's top edge.</summary>
    double AboveStrip(Control under)
    {
        double top = under.TranslatePoint(default, Dock) is { } at ? at.Y : 0;
        return QuickStrip.IsVisible ? -(top + Dock.Bounds.Top - QuickStrip.Bounds.Top + 8) : -(top + 8);
    }

    void ShowSelectModes() => ShowMenu(SelectTool,
    [
        new("Pointer", "select", Canvas.Tool == EditTool.Select, () => Choose(EditTool.Select), Keys: "V"),
        new("Lasso", "lasso", Canvas.Tool == EditTool.Lasso, () => Choose(EditTool.Lasso), Keys: "Q"),
        new("Points of a Path", "vertex-select", Canvas.Tool == EditTool.VertexSelect, () => Choose(EditTool.VertexSelect), Keys: "D"),
        new("-"),
        new("Hand (Move the Page)", "hand", Canvas.Tool == EditTool.Hand, () => Choose(EditTool.Hand), Keys: "H"),
        new("Zoom", "zoom-in", Canvas.Tool == EditTool.Zoom, () => Choose(EditTool.Zoom), Keys: "Z"),
    ], up: true);

    void ShowEraserModes() => ShowMenu(EraserTool,
    [
        new("Precise", "eraser", Canvas.Tool == EditTool.EraseArea, () => Choose(EditTool.EraseArea)),
        new("Whole Strokes", "eraser-stroke", Canvas.Tool == EditTool.EraseStroke, () => Choose(EditTool.EraseStroke)),
    ], up: true);

    void ShowShapes()
    {
        // The shape used last is picked at once; tapped again, the button offers them all.
        if (!InShapes(Canvas.Tool))
        {
            Choose(_shape);
            return;
        }
        // The ruler, protractor and compass are here too: what the dock holds is only the hand's tools.
        ShowMenu(ShapeTool, [.. Shapes.Select(s => new MenuChoice(s.Name, ShapeIconOf(s.Tool), s.Tool == _shape, () => Choose(s.Tool), Keys: s.Keys)),
            new("-"), .. InstrumentChoices().SkipLast(1)], up: true);
    }

    void ShowAddPage()
    {
        if (_document is null) return;
        int page = Canvas.CurrentPage;
        ShowMenu(AddPageButton,
        [
            new("Blank Page After This One", "file-plus", false, () => ChangePages(list => list.Insert(page + 1, PageOperations.NextSheet(list[page])), page + 1)),
            new("Blank Page at the End", "file-plus", false, AddPage),
            new("Duplicate This Page", "duplicate", false, () => ChangePages(list => PageOperations.Duplicate(list, [page]), page + 1)),
            new("-"),
            new("Paper", "pages", Sub: PaperChoices()),
        ]);
    }

    void ShowZoomMenu() => ShowMenu(ZoomButton, ZoomChoices());

    LayersPanel? _layers;

    /// <summary>
    /// The Layers and History card, dropping from the top bar as its other popovers do (from More when the bar has no
    /// room for its button). Like a drawing app's layers popover it closes when the page is touched.
    /// </summary>
    void ShowLayers(Control under, LayersTab tab = LayersTab.Layers, bool fromDock = false)
    {
        if (_document is null) return;
        bool touch = _room == WidthClass.Compact || OperatingSystem.IsAndroid();
        // The popover's padding and edge are 34 across; on a phone it takes the screen's width less a margin each side.
        double width = _room == WidthClass.Compact ? Math.Max(240, Bounds.Width - 24 - 34) : 300;
        // From the dock (the Comments list in Comment mode) it rises above it, as the pen's popovers do.
        double room = fromDock ? PenRoom().Height : Bounds.Height - 140;
        var panel = new LayersPanel(Canvas, () => _document is null ? null : (_versions, _document), touch, width, room, tab);
        var flyout = new Flyout
        {
            Content = panel,
            Placement = fromDock ? PlacementMode.Top : PlacementMode.BottomEdgeAlignedRight,
            VerticalOffset = fromDock ? AboveStrip(under) : 0,
            FlyoutPresenterClasses = { "pen" },
        };
        Rise(flyout, () => panel.FindAncestorOfType<FlyoutPresenter>(), fromBottom: fromDock);
        panel.StepChosen += (_, step) => GoToStep(step);
        panel.CommentChosen += (_, row) =>
        {
            flyout.Hide();
            ShowComment(row.Page, row.Item);
        };
        panel.Escaped += (_, _) => flyout.Hide();
        flyout.Closed += (_, _) => { if (_layers == panel) _layers = null; };
        _layers = panel;
        LayersButton.Classes.Set("chosen", true);
        flyout.Closed += (_, _) => LayersButton.Classes.Set("chosen", false);
        flyout.ShowAt(under);
    }

    /// <summary>Goes back or forward to a step of the History list, as many undos or redos as it takes.</summary>
    void GoToStep(int step)
    {
        HideTextEditor();
        if (_document is not null && _versions.GoTo(_document, step) is { } version) Restore(version);
    }

    // The page's own menu: right-click, or a finger held on the page ------------------------------------------

    Border? _menuAnchor;
    PopupFlyoutBase? _contextMenu;

    /// <summary>
    /// The finger that opened the context menu by holding lifted, and touch gave the page the focus as it lifted: the
    /// open menu takes it back (once the lift is done with), so Esc and Android's Back close it.
    /// </summary>
    void RefocusContextMenu() => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
    {
        if (_contextMenu is not { IsOpen: true } menu) return;
        Control? content = menu is Flyout flyout ? flyout.Content as Control : (menu as MenuFlyout)?.Items.OfType<Control>().FirstOrDefault();
        if (content is null) return;
        content.GetVisualDescendants().Prepend(content).OfType<InputElement>().FirstOrDefault(e => e.Focusable && e.IsEffectivelyVisible)?.Focus();
    }, Avalonia.Threading.DispatcherPriority.Input);

    /// <summary>
    /// The context menu at a point on the page: for what is chosen (the canvas chose what was under the pointer), or
    /// for the page when nothing is. It opens at the pointer, as Windows' menus do; on a touch screen it is the sliding
    /// menu, as the editor's other menus are there.
    /// </summary>
    void ShowContextMenu(Point at)
    {
        if (_document is null) return;
        int page = Canvas.CurrentPage;
        bool locked = Canvas.SelectionLocked;
        List<MenuChoice> items = Canvas.Selection.Count > 0
            ?
            [
                .. PointChoices(),
                new("Cut", "cut", false, () => _ = CutAsync(), Keys: "Ctrl+X", Off: locked),
                new("Copy", "copy", false, () => _ = CopyAsync(), Keys: "Ctrl+C"),
                new("Paste", null, false, () => _ = PasteAsync(), Keys: "Ctrl+V"),
                new("Duplicate", "duplicate", false, Canvas.DuplicateSelection, Keys: "Ctrl+D"),
                new("-"),
                new("Turn Left", "rotate-left", false, () => Canvas.RotateSelection(-90), Off: locked),
                new("Turn Right", "rotate", false, () => Canvas.RotateSelection(90), Off: locked),
                new("Arrange", "bring-front", Sub: OrderChoices()),
                new("Align", "align-left-edge", Sub: AlignChoices()),
                .. GroupChoices(),
                new("-"),
                .. (ChoiceHasWriting ? [new MenuChoice("Tidy Handwriting", "tidy", false, () => _ = TidySelectionAsync(), Off: locked)] : Array.Empty<MenuChoice>()),
                .. (Canvas.Selection is [{ Kind: Core.Editing.MarkKind.Text }]
                    ?
                    [
                        new MenuChoice("Insert Symbol…", "symbol", false, () =>
                        {
                            // Once the box is open for typing and laid out, the symbols rise from it.
                            if (TypingForInsert()) Avalonia.Threading.Dispatcher.UIThread.Post(() => ShowSymbols(TextEditor, below: true), Avalonia.Threading.DispatcherPriority.Loaded);
                        }, Off: locked),
                        new MenuChoice("Insert Equation…", "equation", false, () => _ = AskEquationAsync(), Off: locked),
                    ]
                    : Array.Empty<MenuChoice>()),
                .. (Comments.HolderOf(Canvas.Selection) is { } commented
                    ? [new MenuChoice(commented.Kind == Core.Editing.MarkKind.Note ? "Edit Note…" : "Comment…", "comment", false, () => ShowComment(Canvas.SelectionPage, commented))]
                    : Array.Empty<MenuChoice>()),
                new("Style", "paint", false, () => ShowStyle(true)),
                new("Delete", "trash", false, Canvas.DeleteSelection, Keys: "Delete", Off: locked),
            ]
            :
            [
                new("Paste", null, false, () => _ = PasteAsync(), Keys: "Ctrl+V"),
                new("-"),
                new("Blank Page After This One", "file-plus", false, () => ChangePages(list => list.Insert(page + 1, PageOperations.NextSheet(list[page])), page + 1)),
                new("Duplicate This Page", "duplicate", false, () => ChangePages(list => PageOperations.Duplicate(list, [page]), page + 1)),
                new("Paper", "pages", Sub: PaperChoices()),
                new("-"),
                .. InstrumentChoices(),
                new("Fit Width", null, false, Canvas.FitWidth, Keys: "Ctrl+D0"),
            ];
        OpenMenuAt(Canvas, at, items);
    }

    /// <summary>
    /// A menu at a point of a control (the pointer, or where a finger held): below and to the right of it, or above it
    /// near the bottom; the sliding menu on touch screens.
    /// </summary>
    void OpenMenuAt(Control over, Point at, List<MenuChoice> items)
    {
        if (Canvas.Parent is not Panel room) return;
        if (_menuAnchor is null)
        {
            _menuAnchor = new Border { Width = 1, Height = 1, IsHitTestVisible = false, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
            room.Children.Add(_menuAnchor);
        }
        Point place = over.TranslatePoint(at, room) ?? at;
        _menuAnchor.Margin = new Thickness(place.X, place.Y, 0, 0);
        // Below and to the right of the pointer, or above it when near the bottom (Avalonia keeps it on screen).
        bool up = place.Y > room.Bounds.Height * 0.6;
        PlacementMode placement = up ? PlacementMode.TopEdgeAlignedLeft : PlacementMode.BottomEdgeAlignedLeft;
        Border anchor = _menuAnchor;
        // Opened once the anchor has been laid out where the pointer was; opened at once it would still be at its old place.
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            if (SlideMenu.InUse)
            {
                _contextMenu = ShowSlideMenu(anchor, items, placement, 0, up);
                return;
            }
            var menu = new MenuFlyout { Placement = placement };
            foreach (object item in MenuItems(items)) menu.Items.Add(item);
            Rise(menu, () => menu.Items.OfType<Control>().FirstOrDefault()?.FindAncestorOfType<MenuFlyoutPresenter>(), fromBottom: up);
            menu.ShowAt(anchor);
            _contextMenu = menu;
        }, Avalonia.Threading.DispatcherPriority.Loaded);
    }

    // Arranging what is chosen --------------------------------------------------------------------------------------

    /// <summary>Its place in the page's stack: to the top or bottom, or one place up or down.</summary>
    List<MenuChoice> OrderChoices() =>
    [
        new("Bring to Front", "bring-front", false, () => Canvas.BringToEnd(front: true), Keys: "Ctrl+Shift+OemCloseBrackets", Off: !Canvas.CanOrder(forward: true)),
        new("Bring Forward", "bring-forward", false, () => Canvas.BringStep(forward: true), Keys: "Ctrl+OemCloseBrackets", Off: !Canvas.CanOrder(forward: true)),
        new("Send Backward", "send-backward", false, () => Canvas.BringStep(forward: false), Keys: "Ctrl+OemOpenBrackets", Off: !Canvas.CanOrder(forward: false)),
        new("Send to Back", "send-back", false, () => Canvas.BringToEnd(front: false), Keys: "Ctrl+Shift+OemOpenBrackets", Off: !Canvas.CanOrder(forward: false)),
    ];

    /// <summary>Lining up (one object against its page, several against each other) and spacing three or more evenly.</summary>
    List<MenuChoice> AlignChoices()
    {
        bool off = !Canvas.CanAlign, few = !Canvas.CanDistribute;
        return
        [
            new("Left", "align-left-edge", false, () => Canvas.Align(AlignEdge.Left), Off: off),
            new("Centre", "align-h-centre", false, () => Canvas.Align(AlignEdge.Centre), Off: off),
            new("Right", "align-right-edge", false, () => Canvas.Align(AlignEdge.Right), Off: off),
            new("-"),
            new("Top", "align-top-edge", false, () => Canvas.Align(AlignEdge.Top), Off: off),
            new("Middle", "align-v-middle", false, () => Canvas.Align(AlignEdge.Middle), Off: off),
            new("Bottom", "align-bottom-edge", false, () => Canvas.Align(AlignEdge.Bottom), Off: off),
            new("-"),
            new("Space Evenly Across", "distribute-h", false, () => Canvas.Distribute(across: true), Off: few),
            new("Space Evenly Down", "distribute-v", false, () => Canvas.Distribute(across: false), Off: few),
        ];
    }

    /// <summary>Group or Ungroup, Lock or Unlock, and Hide, for what is chosen.</summary>
    List<MenuChoice> GroupChoices()
    {
        bool locked = Canvas.SelectionLocked;
        return
        [
            Canvas.CanUngroup
                ? new("Ungroup", "ungroup", false, Canvas.UngroupSelection, Keys: "Ctrl+Shift+G")
                : new("Group", "group", false, Canvas.GroupSelection, Keys: "Ctrl+G", Off: !Canvas.CanGroup),
            new(locked ? "Unlock" : "Lock", locked ? "unlock" : "lock", false, () => Canvas.LockSelection(!locked)),
            new("Hide", "eye-off", false, Canvas.HideSelection),
        ];
    }

    /// <summary>
    /// Vertex Select's own items, first in the menu when its points are showing: take out the points picked, put one
    /// where the menu was asked for on the outline, make points smooth or corners, close or open the path.
    /// </summary>
    List<MenuChoice> PointChoices()
    {
        if (Canvas.PointMenu() is not { } points) return [];
        var items = new List<MenuChoice>();
        if (points.Picked > 0) items.Add(new(points.Picked == 1 ? "Delete Point" : "Delete Points", "trash", false, Canvas.DeletePickedPoints, Keys: "Delete"));
        if (points.CanAddHere) items.Add(new("Add Point Here", "plus", false, Canvas.AddPointHere));
        if (points.Picked > 0 && points.HasHandles)
        {
            items.Add(new("Make Smooth", "curve", false, () => Canvas.SetPickedSmooth(true)));
            items.Add(new("Make Corner", "vertex-select", false, () => Canvas.SetPickedSmooth(false)));
        }
        if (points.HasHandles)
            items.Add(new(!points.Closed ? "Close Path" : points.Picked == 1 ? "Open Path at This Point" : "Open Path", "pen-path", false, () => Canvas.SetPathClosed(!points.Closed)));
        if (items.Count > 0) items.Add(new("-"));
        return items;
    }

    List<MenuChoice> ZoomChoices()
    {
        double zoom = Math.Round(Canvas.Zoom * 100);
        var items = new List<MenuChoice> { new("Fit Width", null, false, Canvas.FitWidth, Keys: "Ctrl+D0") };
        foreach (int percent in new[] { 50, 100, 150, 200 })
            items.Add(new($"{percent} %", null, zoom == percent, () => Canvas.ZoomTo(percent / 100.0)));
        items.Add(new("-"));
        items.Add(new("Zoom In", "plus", false, () => Canvas.ZoomTo(Canvas.Zoom * 1.25), Keys: "Ctrl+OemPlus"));
        items.Add(new("Zoom Out", "minus", false, () => Canvas.ZoomTo(Canvas.Zoom / 1.25), Keys: "Ctrl+OemMinus"));
        return items;
    }

    /// <summary>
    /// The top bar's buttons that give way, first to last, when the bar is too narrow for them beside the title and
    /// Windows' own buttons (a narrow window, large text): each one's job is then in More. Back, More and Save stay.
    /// </summary>
    Button[] SpareTools => [PagesButton, AddPageButton, LayersButton, StyleButton, ZoomButton, FindButton, RedoButton, UndoButton];

    /// <summary>Shows as many of the top bar's buttons as fit, so none ever runs under the window's own buttons.</summary>
    void FitDocBar()
    {
        if (DocBar.Bounds.Width <= 0) return;
        foreach (Button tool in SpareTools) tool.Classes.Set("spare", false);
        DocDivider.Classes.Set("spare", false);
        PagePill.Classes.Set("spare", false);
        SaveButton.MinWidth = 72;
        // The bar's width left of the window's buttons; the title pill keeps Back and the start of the title.
        BackButton.Measure(Size.Infinity);
        TitleText.MaxWidth = double.PositiveInfinity;
        TitleText.Measure(Size.Infinity);
        double across = DocBar.Bounds.Width - DocBar.Padding.Left - DocBar.Padding.Right;
        double titleFixed = TitlePill.Padding.Left + TitlePill.Padding.Right + TitlePill.Margin.Right + BackButton.DesiredSize.Width
            + TitleText.Margin.Left + TitleText.Margin.Right;
        double title = TitleText.DesiredSize.Width;
        double toolsFixed = ToolsPill.Padding.Left + ToolsPill.Padding.Right;
        double Needed()
        {
            DocTools.Measure(Size.Infinity);
            return DocTools.DesiredSize.Width + toolsFixed;
        }
        // The page's pill shows only where everything else fits whole beside it.
        PagePill.Measure(Size.Infinity);
        double page = PagePill.IsVisible ? PagePill.DesiredSize.Width + PagePill.Margin.Right : 0;
        if (across - titleFixed - title - Needed() < page) PagePill.Classes.Set("spare", true);
        double room = across - titleFixed - Math.Min(title, 48);
        foreach (Button tool in SpareTools)
        {
            if (Needed() <= room) break;
            if (!tool.IsVisible) continue;
            tool.Classes.Set("spare", true);
            // With undo and redo both gone the line between them and the rest has nothing to part.
            if (!UndoButton.IsVisible && !RedoButton.IsVisible) DocDivider.Classes.Set("spare", true);
        }
        // Nothing left to give way (a window at its narrowest): Save is only as wide as its word.
        if (Needed() > room) SaveButton.MinWidth = 0;
        // The title is trimmed to what is left beside the tools (and the page, when it shows).
        TitleText.MaxWidth = Math.Max(0, across - titleFixed - Needed() - (PagePill.IsVisible ? page : 0));
    }

    void ShowMore()
    {
        if (_document is null) return;
        int page = Canvas.CurrentPage, count = _document.Pages.Count;
        // What the top bar has no room for (on a phone it keeps only what is used most) is here.
        List<MenuChoice> spare = [];
        if (!PagesButton.IsVisible) spare.Add(new(_stripOpen ? "Hide Pages" : "Show Pages", "pages", false, () => ShowStrip(!_stripOpen)));
        if (!UndoButton.IsVisible) spare.Add(new("Undo", "undo", false, Undo, Keys: "Ctrl+Z"));
        if (!RedoButton.IsVisible) spare.Add(new("Redo", "redo", false, Redo, Keys: "Ctrl+Y"));
        if (!FindButton.IsVisible) spare.Add(new("Find", "search", FindBar.IsVisible, () => { if (FindBar.IsVisible) CloseFind(); else OpenFind(); }, Keys: "Ctrl+F"));
        if (!AddPageButton.IsVisible)
            spare.Add(new("Add Page", "file-plus", Sub:
            [
                new("Blank Page After This One", "file-plus", false, () => ChangePages(list => list.Insert(page + 1, PageOperations.NextSheet(list[page])), page + 1)),
                new("Blank Page at the End", "file-plus", false, AddPage),
                new("Duplicate This Page", "duplicate", false, () => ChangePages(list => PageOperations.Duplicate(list, [page]), page + 1)),
            ]));
        if (!ZoomButton.IsVisible) spare.Add(new("Zoom", "search", Sub: ZoomChoices()));
        if (!StyleButton.IsVisible) spare.Add(new("Style", "paint", StyleOpen, () => ShowStyle(!StyleOpen)));
        if (!LayersButton.IsVisible) spare.Add(new("Layers and History", "layers", false, () => ShowLayers(MoreButton, _mode == DocumentMode.Comment ? LayersTab.Comments : LayersTab.Layers)));
        // On a phone the dock has no room for Image: it is here.
        if (!PictureButton.IsVisible && _mode == DocumentMode.Edit)
            spare.Add(new("Insert Picture", "image", Sub: [new("Picture From a File…", "image", false, () => _ = InsertPicturesAsync()), new("Paste Picture", "copy", false, () => _ = PasteAsync())]));
        if (spare.Count > 0) spare.Add(new("-"));
        // A text box being typed into stays open while the menu is: its Style (on a phone, where Symbol and Equation
        // are) is for the box. Closed with nothing else taking the keyboard, the box has it back.
        _menuWhileTyping = _typing is not null;
        PopupFlyoutBase menu = ShowMenu(MoreButton,
        [
            .. spare,
            new("This Page", "pages", Sub:
            [
                new("Paste on This Page", "copy", false, () => _ = PasteAsync()),
                new("Move Up", "up", false, () => { if (page > 0) ChangePages(list => PageOperations.Move(list, [page], page - 1), page - 1); }),
                new("Move Down", "down", false, () => { if (page < count - 1) ChangePages(list => PageOperations.Move(list, [page], page + 2), page + 1); }),
                new("Turn Clockwise", "rotate", false, () => ChangePages(list => PageOperations.Rotate(list, [page], 90), page, turned: true)),
                new("Delete This Page", "trash", false, () => { if (count > 1) ChangePages(list => PageOperations.Remove(list, [page]), Math.Min(page, count - 2)); }),
            ]),
            new("Paper", "pages", Sub: PaperChoices()),
            new("Ruler and Compass", "ruler", Sub: [.. InstrumentChoices().SkipLast(1)]),
            new("-"),
            new("Export", "download", Sub: ExportChoices()),
            .. (!PagesButton.IsVisible ? Array.Empty<MenuChoice>() : [new("-"), new(_stripOpen ? "Hide Pages" : "Show Pages", "pages", false, () => ShowStrip(!_stripOpen))]),
        ]);
        if (_menuWhileTyping) menu.Closed += (_, _) => Avalonia.Threading.Dispatcher.UIThread.Post(AfterMenuWhileTyping, Avalonia.Threading.DispatcherPriority.Loaded);
    }

    bool _menuWhileTyping;

    /// <summary>
    /// The menu opened while typing has closed: the box keeps the keyboard unless what was chosen took it (the find
    /// box) or opened the Style panel (whose Symbol and Equation work on the box, as from the strip's Style).
    /// </summary>
    void AfterMenuWhileTyping()
    {
        _menuWhileTyping = false;
        if (_typing is null || TextEditor.IsFocused || FocusInStylePanel()) return;
        IInputElement? focused = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement();
        if (focused is null || focused == MoreButton || focused is MenuItem || (focused as Visual)?.FindAncestorOfType<FlyoutPresenter>() is not null)
        {
            if (!StyleOpen) TextEditor.Focus();
        }
        else HideTextEditor();
    }

    /// <summary>The ruling of the page in view (or <paramref name="at"/>), for a blank page; or of every blank page at once.</summary>
    List<MenuChoice> PaperChoices(int? at = null)
    {
        if (_document is null) return [];
        int page = at ?? Canvas.CurrentPage;
        if (page < 0 || page >= _document.Pages.Count) return [];
        PageEntry entry = _document.Pages[page];
        if (!entry.IsBlank) return [new("Pages from a PDF keep their own look")];
        var items = PaperPattern.Styles.Select(style => new MenuChoice(style.Name, null, style.Style == entry.Paper, () => Rule(page, style.Style))).ToList();
        items.Add(new("-"));
        items.Add(new("Like This Page on Every Page", null, false, () => RuleEvery(page)));
        return items;
    }

    /// <summary>
    /// Opens or closes the page strip on the left. <paramref name="byHand"/> when the person asked: a strip opened by
    /// hand stays even where it has to float over the page; one the editor opened steps aside when the window is too
    /// narrow for it beside the page, and comes back when there is room again.
    /// </summary>
    void ShowStrip(bool open, bool byHand = true)
    {
        if (byHand)
        {
            _stripByHand = open;
            _stripStepped = false;
        }
        _stripOpen = open;
        double across = StripPanel.Bounds.Width > 0 ? StripPanel.Bounds.Width : Strip.Width;
        Reveal(StripPanel, open, new Vector(-(across + 24), 0));
        KeepPageClear();
        PagesButton.Classes.Set("chosen", open);
    }

    // The pen case ---------------------------------------------------------------------------------------------

    void ShowCase() => Case.Show([.. _presets.Select(p => (PenArt.ArtOf(KeptPens.BrushOf(p)), Palettes.ToColor(p.Color)))], _preset, Canvas.Tool == EditTool.Draw);

    /// <summary>Picks one of the kept pens: its brush, colour, width, opacity and feel become the pen's.</summary>
    void UsePreset(int slot)
    {
        _preset = Math.Clamp(slot, 0, _presets.Count - 1);
        PenPreset preset = _presets[_preset];
        KeptPens.Apply(_styles.Ink, preset);
        Canvas.PenFeel = KeptPens.FeelOf(preset);
        Choose(Canvas.Tool);
        PenSettings.Warm(preset, TopLevel.GetTopLevel(this)?.RenderScaling ?? 1);
    }

    void KeepPensNow()
    {
        if (!_penKeeping.IsWaiting) return;
        _penKeeping.Stop();
        PenPresets.Save(_presets);
        UsePreset(_preset);
    }

    /// <summary>Changes the pen in use and keeps it in its place, for next time too.</summary>
    void ChangePreset(Func<PenPreset, PenPreset> change)
    {
        _presets[_preset] = change(_presets[_preset]);
        // Saved once the change rests (a slider drag changes the pen every frame).
        KeepPensSoon();
        UsePreset(_preset);
        if (Canvas.Tool != EditTool.Draw) Choose(EditTool.Draw);
        _penSettings?.Show(_presets[_preset]);
    }

    /// <summary>
    /// The pen in use changed by a slider being dragged: it writes with the change at once, and is saved and its
    /// buttons redrawn once the slider rests (KeepPensSoon, StyleRested).
    /// </summary>
    void ChangePenInHand(PenPreset pen)
    {
        _presets[_preset] = pen;
        KeepPensSoon();
        KeptPens.Apply(_styles.Ink, pen);
        Canvas.PenFeel = KeptPens.FeelOf(pen);
    }

    /// <summary>A pen dragged to another place in the case; the chosen pen stays chosen wherever it went.</summary>
    void MovePen(int from, int to)
    {
        PenPreset chosen = _presets[_preset], moved = _presets[from];
        _presets.RemoveAt(from);
        _presets.Insert(to, moved);
        PenPresets.Save(_presets);
        UsePreset(_presets.IndexOf(chosen));
    }

    /// <summary>On a phone, the whole case in a popover above the dock: pick, edit or move a pen there.</summary>
    void ShowAllPens()
    {
        var all = new PenCase { Height = 74 };
        var flyout = PenFlyout(all, PensButton);
        void Refresh() => all.Show([.. _presets.Select(p => (PenArt.ArtOf(KeptPens.BrushOf(p)), Palettes.ToColor(p.Color)))], _preset, Canvas.Tool == EditTool.Draw);
        all.Picked += (_, slot) =>
        {
            UsePreset(slot);
            Choose(EditTool.Draw);
            flyout.Hide();
        };
        all.EditRequested += (_, slot) =>
        {
            flyout.Hide();
            ShowPenSettings(slot);
        };
        all.Moved += (_, move) =>
        {
            MovePen(move.From, move.To);
            Refresh();
        };
        Refresh();
        flyout.ShowAt(PensButton);
    }

    PenSettings? _penSettings;

    /// <summary>
    /// A popover above the pen case (the pen's settings, the library, Brush Studio): it rises out of the dock and
    /// settles, growing from its bottom edge as if lifted from the pens, on the same spring as sheets and panels.
    /// With reduced motion it only fades in.
    /// </summary>
    Flyout PenFlyout(Control content, Control under, bool scrolls = true)
    {
        // On a phone it is a sheet over the dock and its strip, from the screen's foot to under the top bar: above
        // the strip it had barely half the screen, and its last settings were cut off.
        bool sheet = _room == WidthClass.Compact && under == Dock;
        // No taller than the room above the strip (a phone, a small window, large text): it scrolls instead of
        // covering the strip and the dock, its bar showing only while scrolled or pointed at. Brush Studio fits
        // itself to the room and scrolls its own settings, so it isn't wrapped.
        Control body = !scrolls ? content : new ScrollViewer
        {
            Content = content,
            MaxHeight = PenRoom().Height,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            AllowAutoHide = true,
        };
        var flyout = new Flyout
        {
            Content = body, Placement = PlacementMode.Top, FlyoutPresenterClasses = { "pen" },
            VerticalOffset = sheet ? Dock.Bounds.Height + Dock.Margin.Bottom - 8 : AboveStrip(under),
        };
        if (sheet) flyout.FlyoutPresenterClasses.Add("sheet");
        Rise(flyout, () => content.FindAncestorOfType<FlyoutPresenter>(), fromBottom: true);
        return flyout;
    }

    /// <summary>
    /// The room inside a popover above the pen case: the editor's width up to the popover's widest (900, in
    /// Styles.axaml), and from under the top bar to above the strip (it covered the top bar on a phone).
    /// </summary>
    Size PenRoom()
    {
        const double inside = 16 * 2 + 2, widest = 900; // the popover's padding and edge
        double top = Case.TranslatePoint(default, this) is { } at ? at.Y : Bounds.Height;
        // A phone's sheet: the screen's width less a small margin, and all the height under the top bar.
        if (_room == WidthClass.Compact) return DockSheet.RoomIn(Canvas.Bounds.Size, DocBar.Bounds.Height);
        return new Size(Math.Max(200, Math.Min(widest, Bounds.Width - 24) - inside),
            // A phone on its side has little more than this above the strip: the popover scrolls rather than run
            // down over the strip and the dock.
            Math.Max(120, top + AboveStrip(Case) - 8 - inside - DocBar.Bounds.Height));
    }

    /// <summary>
    /// A popover's opening and closing (<see cref="PopoverMotion"/>): it rises from its bottom edge above the dock (or
    /// drops from its top edge under the top bar) and settles, and sinks back the way it came. Frosted while open: the
    /// page shows through it blurred, as through the bars (FrostLayer).
    /// </summary>
    void Rise(PopupFlyoutBase flyout, Func<Control?> surfaceOf, bool fromBottom)
    {
        if (flyout is Flyout popover) popover.FlyoutPresenterClasses.Add("glass");
        else if (flyout is MenuFlyout menu) menu.FlyoutPresenterClasses.Add("glass");
        PopoverMotion.Attach(flyout, surfaceOf, fromBottom, Frost.Add, Frost.Remove);
    }

    /// <summary>The chosen pen's settings, in place above it in the case.</summary>
    /// <param name="use">Whether the pen is taken in hand first (not when only coming back to it from its brushes).</param>
    void ShowPenSettings(int slot, bool use = true)
    {
        if (use || slot != _preset) UsePreset(slot);
        PenSettings settings = PenPanel();
        if (_room == WidthClass.Compact)
        {
            // On a phone a sheet of the editor's own, which keeps the panel styled and laid out between openings.
            PenSheet.TopClear = DocBar.Bounds.Height;
            settings.Fit(PenRoom().Width, phone: true);
            settings.Show(_presets[_preset]);
            _penSettings = settings;
            PenSheet.Show(PenWrap(settings));
            // The brushes are made ready behind it for More Brushes, once it has risen.
            if (_library is null)
                Avalonia.Threading.DispatcherTimer.RunOnce(() => Avalonia.Threading.Dispatcher.UIThread.Post(KeepLibrary, Avalonia.Threading.DispatcherPriority.ApplicationIdle), TimeSpan.FromMilliseconds(700));
            return;
        }
        // Opened again while the last popover still sinks away: it gives the panel up.
        if (settings.Parent is ScrollViewer held) held.Content = null;
        settings.Fit(PenRoom().Width, _room == WidthClass.Compact);
        settings.Show(_presets[_preset]);
        var flyout = PenFlyout(settings, PenAnchor);
        flyout.Closed += (_, _) =>
        {
            _penSettings = null;
            if (_penFlyout == flyout) _penFlyout = null;
            // Let the panel go from this popover, so the next one can hold it.
            if (flyout.Content is ScrollViewer wrap) wrap.Content = null;
            flyout.Content = null;
        };
        _penSettings = settings;
        _penFlyout = flyout;
        flyout.ShowAt(PenAnchor);
    }

    // The pen's settings as a phone's sheet keeps them: in a scroller of their own.
    ScrollViewer? _penWrap;

    ScrollViewer PenWrap(PenSettings settings)
    {
        if (_penWrap is null)
        {
            _penWrap = new ScrollViewer { HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled, AllowAutoHide = true };
            // Solid, as the sheet is: the brushes are made ready under it while it shows.
            _penWrap.Bind(ScrollViewer.BackgroundProperty, this.GetResourceObservable("GlassSheet"));
        }
        if (!ReferenceEquals(_penWrap.Content, settings))
        {
            if (settings.Parent is ScrollViewer held) held.Content = null;
            _penWrap.Content = settings;
        }
        return _penWrap;
    }

    /// <summary>
    /// On a phone, puts the pen's settings into their sheet ahead of the first tap (styled, templated, laid out, the
    /// pen's preview drawn), at a quiet moment after the editor shows: the first opening then costs what any other does.
    /// </summary>
    /// <remarks>In three steps with room for input between them: all at once it held the screen a quarter of a second.</remarks>
    void KeepPenSheet() => KeepPenSheet(0);

    void KeepPenSheet(int step)
    {
        if (_room != WidthClass.Compact || _closed || Canvas.Bounds.Width <= 0 || PenSheet.IsOpen || _presets.Count == 0) return;
        void Next(int then, double seconds = 0)
        {
            void Post() => Avalonia.Threading.Dispatcher.UIThread.Post(() => KeepPenSheet(then), Avalonia.Threading.DispatcherPriority.ApplicationIdle);
            if (seconds > 0) Avalonia.Threading.DispatcherTimer.RunOnce(Post, TimeSpan.FromSeconds(seconds));
            else Post();
        }
        if (Canvas.IsInteracting)
        {
            Next(step, 2);
            return;
        }
        PenSettings settings = PenPanel();
        if (settings.Parent is ScrollViewer held && held != _penWrap) return;
        if (step == 0)
        {
            // The panel as it is made (its sliders and headings), under the page.
            if (_penWrap is { Parent: not null }) return;
            settings.Fit(PenRoom().Width, phone: true);
            PenSheet.TopClear = DocBar.Bounds.Height;
            PenSheet.Keep(PenWrap(settings));
            Next(1);
        }
        else if (step == 1)
        {
            // Then the pen's own parts: its kinds, widths and colours.
            settings.Show(_presets[Math.Clamp(_preset, 0, _presets.Count - 1)]);
            Next(2, 0.3);
        }
        else PenSheet.Rest();
    }

    /// <summary>The pen's sheet is made ready a moment from now (the editor has just shown, or a document just opened in it).</summary>
    void KeepPenSheetSoon() =>
        Avalonia.Threading.DispatcherTimer.RunOnce(() => Avalonia.Threading.Dispatcher.UIThread.Post(KeepPenSheet, Avalonia.Threading.DispatcherPriority.ApplicationIdle), TimeSpan.FromMilliseconds(1500));

    /// <summary>One panel, made the first time and kept: made afresh at every opening, its controls were built and
    /// templated again in the frame the popover appeared, which held its rise up.</summary>
    PenSettings PenPanel()
    {
        if (_penPanel is null)
        {
            var made = new PenSettings();
            made.Changed += (_, change) => ChangePreset(change);
            made.Sliding += (_, change) =>
            {
                ChangePenInHand(change(_presets[_preset]));
                StyleRestSoon();
            };
            made.LibraryRequested += (_, _) =>
            {
                _penFlyout?.Hide();
                ShowLibrary();
            };
            made.StudioRequested += (_, _) =>
            {
                _penFlyout?.Hide();
                ShowStudio();
            };
            made.CloseRequested += (_, _) =>
            {
                _penFlyout?.Hide();
                PenSheet.Close();
            };
            _penPanel = made;
        }
        return _penPanel;
    }

    PenSettings? _penPanel;
    Flyout? _penFlyout;

    /// <summary>
    /// What the pen's popovers rise from: the pen case, or on a phone the whole dock, so a popover nearly as wide as
    /// the screen stands in its middle rather than pushed against one side.
    /// </summary>
    Control PenAnchor => _room == WidthClass.Compact ? Dock : Case;

    /// <summary>The brush library: picking a brush puts it in the chosen pen's place.</summary>
    void ShowLibrary()
    {
        bool phone = _room == WidthClass.Compact;
        if (phone)
        {
            // In the pen's sheet, kept there between openings as the pen's settings are.
            KeepLibrary();
            if (_library is null) return;
            _penSettings = null;
            PenSheet.TopClear = DocBar.Bounds.Height;
            PenSheet.Show(_library);
            return;
        }
        var library = new BrushLibrary(KeptPens.BrushOf(_presets[_preset]).Id, [.. _presets.Select(p => KeptPens.BrushOf(p).Id)], PenRoom(), phone);
        // A phone's library keeps its heading and sets in place and scrolls its brushes itself.
        var flyout = PenFlyout(library, PenAnchor, scrolls: !phone);
        library.BackRequested += (_, _) =>
        {
            flyout.Hide();
            ShowPenSettings(_preset);
        };
        library.Picked += (_, brush) =>
        {
            flyout.Hide();
            ChangePreset(pen => KeptPens.WithBrush(pen, brush));
        };
        flyout.ShowAt(PenAnchor);
    }

    /// <summary>
    /// Brush Studio for the chosen pen's brush. Done keeps the brush as one's own (a built-in one becomes one's own copy)
    /// and puts it in the pen's place; Delete takes one's own brush away, and pens that held it go back to the brush it
    /// came from.
    /// </summary>
    void ShowStudio()
    {
        PenPreset pen = _presets[_preset];
        var studio = new BrushStudio(KeptPens.BrushOf(pen), pen.Color, PenRoom());
        // On a phone in the pen's sheet (made for this brush, so not kept there); elsewhere a popover.
        bool phone = _room == WidthClass.Compact;
        Flyout? flyout = phone ? null : PenFlyout(studio, PenAnchor, scrolls: false);
        void Hide()
        {
            flyout?.Hide();
            if (phone) PenSheet.Close();
        }
        studio.Closed += (_, _) => Hide();
        studio.Finished += (_, brush) =>
        {
            Hide();
            List<OwnBrush> own = [.. OwnBrushes.Load().Where(b => b.Id != brush.Id), brush];
            OwnBrushes.Save(own);
            ChangePreset(p => KeptPens.WithBrush(p, brush.ToInfo()));
        };
        studio.Deleted += (_, id) =>
        {
            Hide();
            OwnBrush? gone = OwnBrushes.Load().FirstOrDefault(b => b.Id == id);
            OwnBrushes.Save([.. OwnBrushes.Load().Where(b => b.Id != id)]);
            BrushInfo back = BrushSet.BuiltIn(gone?.BasedOn) ?? BrushSet.ForKind(_presets[_preset].Kind);
            for (int i = 0; i < _presets.Count; i++)
                if (_presets[i].Brush == id) _presets[i] = KeptPens.WithBrush(_presets[i], back);
            PenPresets.Save(_presets);
            UsePreset(_preset);
        };
        if (flyout is not null) flyout.ShowAt(PenAnchor);
        else
        {
            _penSettings = null;
            PenSheet.TopClear = DocBar.Bounds.Height;
            PenSheet.Show(studio, keep: false);
        }
    }

    // A phone's brushes, kept in the pen's sheet, and the room they were made for.
    BrushLibrary? _library;
    Size _libraryRoom;

    /// <summary>Makes a phone's brushes (or marks the ones kept for the pen in hand) and keeps them in the pen's sheet.</summary>
    void KeepLibrary()
    {
        if (_room != WidthClass.Compact || _closed || Canvas.Bounds.Width <= 0 || _presets.Count == 0) return;
        Size room = PenRoom();
        string current = KeptPens.BrushOf(_presets[_preset]).Id;
        string[] kept = [.. _presets.Select(p => KeptPens.BrushOf(p).Id)];
        if (_library is not null && _libraryRoom == room)
        {
            // Not under the finger: only while something else shows.
            if (PenSheet.Showing != _library) _library.Show(current, kept);
            return;
        }
        if (_library is not null) PenSheet.Drop(_library);
        var library = new BrushLibrary(current, kept, room, phone: true);
        library.BackRequested += (_, _) => ShowPenSettings(_preset, use: false);
        library.Picked += (_, brush) =>
        {
            PenSheet.Close();
            ChangePreset(pen => KeptPens.WithBrush(pen, brush));
        };
        (_library, _libraryRoom) = (library, room);
        // Made ready under the pen's settings (or under the page), its rows a few at a time; then hidden.
        library.Made += (_, _) => Avalonia.Threading.DispatcherTimer.RunOnce(PenSheet.Rest, TimeSpan.FromMilliseconds(200));
        PenSheet.Keep(library);
    }

    // The quick-options strip ----------------------------------------------------------------------------------

    (PenPreset? Pen, WidthClass Room, bool Narrow) _builtPen;

    /// <summary>The tool's quick options above the dock: what is changed all the time.</summary>
    void BuildQuickStrip()
    {
        Avalonia.Controls.Controls items = QuickItems.Children;
        EditTool tool = Canvas.Tool;
        // Another of the same tool's modes: the strip stays as it is and only the choice moves, so the pill slides and
        // the labels fade across rather than the strip being made afresh under it.
        string kind = StripKindOf(tool);
        if (kind == _builtKind && kind is "select" or "eraser" or "mark" or "check" && items.Count > 0)
        {
            foreach (Button segment in items.OfType<Button>().Where(b => b.Tag is EditTool))
                segment.Classes.Set("chosen", (EditTool)segment.Tag! == tool);
            ShowEraserSizes();
            PlacePills();
            return;
        }
        // The same pen's strip again (its settings opened, the case tapped) is left as it is: made afresh, it took
        // about 11 ms of the settings' opening.
        (PenPreset? Pen, WidthClass Room, bool Narrow) penStrip = tool == EditTool.Draw && _presets.Count > 0 ? (_presets[_preset], _room, Bounds.Width > 0 && Bounds.Width < 400) : default;
        if (tool == EditTool.Draw && kind == _builtKind && items.Count > 0 && _builtPen == penStrip) return;
        _builtPen = penStrip;
        _builtKind = kind;
        items.Clear();
        if (BuildModeStrip(items, tool)) { }
        else if (tool == EditTool.Draw && _presets.Count > 0)
        {
            PenPreset pen = _presets[_preset];
            float[] widths = KeptPens.WidthsOf(pen);
            for (int i = 0; i < 3; i++)
            {
                int choice = i;
                double size = new[] { 4.0, 7, 11 }[i];
                Button dot = Dot(new Avalonia.Controls.Shapes.Ellipse { Width = size, Height = size, Fill = new SolidColorBrush(Palettes.ToColor(pen.Color)) },
                    $"Width {i + 1}: {widths[i]:0.##} pt", KeptPens.ChoiceOf(pen) == i);
                // Tapped again, the chosen width opens the pen's settings, where it can be set.
                dot.Click += (_, _) =>
                {
                    if (KeptPens.ChoiceOf(_presets[_preset]) == choice) ShowPenSettings(_preset);
                    else ChangePreset(p => KeptPens.WithWidthChoice(p, choice));
                };
                items.Add(dot);
            }
            items.Add(Divider());
            AddColours(items, pen.Color, colour => ChangePreset(p => p with { Color = colour }));
            // On a phone the strip keeps five colours (the pen's own among them); the rest are in its settings.
            Button more = Dot(new Icon { Shape = "plus", Width = 14, Height = 14, Foreground = Brushes.Gray }, "More Colours", false);
            more.Click += (_, _) => ShowPenSettings(_preset);
            items.Add(more);
        }
        else if (IsSelecting(tool) || MovesView(tool))
        {
            // Five modes don't fit a phone's width with their names: there they show as icons, named in their tips.
            bool named = _room != WidthClass.Compact;
            items.Add(Segment("Pointer", "select", tool == EditTool.Select, () => Choose(EditTool.Select), named, EditTool.Select));
            // Filling in a form needs only the pointer and moving the view; the lasso and points are for drawings.
            if (_mode != DocumentMode.Sign)
            {
                items.Add(Segment("Lasso", "lasso", tool == EditTool.Lasso, () => Choose(EditTool.Lasso), named, EditTool.Lasso));
                items.Add(Segment("Points", "vertex-select", tool == EditTool.VertexSelect, () => Choose(EditTool.VertexSelect), named, EditTool.VertexSelect));
            }
            items.Add(Segment("Hand", "hand", tool == EditTool.Hand, () => Choose(EditTool.Hand), named, EditTool.Hand));
            items.Add(Segment("Zoom", "zoom-in", tool == EditTool.Zoom, () => Choose(EditTool.Zoom), named, EditTool.Zoom));
        }
        else if (tool is EditTool.EraseArea or EditTool.EraseStroke)
        {
            items.Add(Segment("Precise", "eraser", tool == EditTool.EraseArea, () => Choose(EditTool.EraseArea), mode: EditTool.EraseArea));
            items.Add(Segment("Whole Strokes", "eraser-stroke", tool == EditTool.EraseStroke, () => Choose(EditTool.EraseStroke), mode: EditTool.EraseStroke));
            // The precise eraser's size: three, as a pen's widths, each drawn as the ring the eraser rubs with.
            items.Add(_eraserSizes = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 });
            _eraserSizes.Children.Add(Divider());
            foreach (float size in EraserSizes)
            {
                double ring = 6 + 14 * (size - EraserSizes[0]) / (EraserSizes[^1] - EraserSizes[0]);
                Button dot = Dot(new Avalonia.Controls.Shapes.Ellipse { Width = ring, Height = ring, Stroke = Brushes.Gray, StrokeThickness = 1.5 },
                    $"Eraser Size: {size:0} pt", false);
                dot.Tag = size;
                dot.Click += (_, _) => UseEraserSize(size);
                _eraserSizes.Children.Add(dot);
            }
            ShowEraserSizes();
        }
        else if (InShapes(tool) || tool == EditTool.Text)
        {
            if (InShapes(tool))
            {
                // On a phone the shape shows as its icon only, so the strip's colours and Style fit beside it.
                Button pick = Segment(Shapes.First(s => s.Tool == _shape).Name, ShapeIconOf(_shape), false, () => ShowMenu(QuickItems.Children[0],
                    [.. Shapes.Select(s => new MenuChoice(s.Name, ShapeIconOf(s.Tool), s.Tool == _shape, () => Choose(s.Tool), Keys: s.Keys))], up: true),
                    named: _room != WidthClass.Compact);
                items.Add(pick);
                items.Add(Divider());
            }
            PageObject? template = _styles.TemplateOf(ToolStyles.FamilyOf(tool));
            if (template is not null)
                AddColours(items, template.StrokeColor, colour =>
                {
                    if (Canvas.Selection.Count > 0) RestyleSelection(item => item.StrokeColor = colour);
                    template.StrokeColor = colour;
                    BuildQuickStrip();
                });
            items.Add(Divider());
            items.Add(Segment("Style", "paint", StyleOpen, () => ShowStyle(!StyleOpen)));
        }
        QuickStrip.IsVisible = items.Count > 0;
        PlacePills();
    }

    void AddColours(Avalonia.Controls.Controls items, int current, Action<int> pick)
    {
        string[] names = Shared.Design.Theme.InkColorNames;
        // On a phone the strip keeps five colours, four in a window narrower than a phone.
        int shown = 0, room = _room != WidthClass.Compact ? int.MaxValue : Bounds.Width > 0 && Bounds.Width < 400 ? 4 : 5;
        int currentAt = Array.FindIndex(Shared.Design.Theme.InkColors, c => (c.ToArgb() & 0xFFFFFF) == (current & 0xFFFFFF));
        for (int i = 0; i < Shared.Design.Theme.InkColors.Length; i++)
        {
            // Room for the last one is kept for the pen's own colour when it comes later in the list.
            if (shown >= room || (shown == room - 1 && currentAt > i)) continue;
            shown++;
            Gdi.Color colour = Shared.Design.Theme.InkColors[i];
            int argb = colour.ToArgb();
            var swatch = new Button { Classes = { "swatch" }, Background = new SolidColorBrush(Palettes.ToColor(colour)) };
            swatch.Classes.Set("chosen", (argb & 0xFFFFFF) == (current & 0xFFFFFF));
            ToolTip.SetTip(swatch, names[i]);
            Avalonia.Automation.AutomationProperties.SetName(swatch, names[i]);
            swatch.Click += (_, _) => pick(argb);
            items.Add(swatch);
        }
    }

    static Button Dot(Control content, string name, bool chosen)
    {
        var dot = new Button { Classes = { "dot" }, Content = content };
        dot.Classes.Set("chosen", chosen);
        ToolTip.SetTip(dot, name);
        Avalonia.Automation.AutomationProperties.SetName(dot, name);
        return dot;
    }

    static Button Segment(string name, string icon, bool chosen, Action act, bool named = true, EditTool? mode = null)
    {
        var button = new Button
        {
            Classes = { "segment" },
            // A tool's mode, for moving the choice without making the strip afresh.
            Tag = mode,
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                Children =
                {
                    new Icon { Shape = icon, Width = 16, Height = 16, Foreground = Brushes.Gray },
                    new TextBlock { Text = name, VerticalAlignment = VerticalAlignment.Center, IsVisible = named },
                },
            },
        };
        if (!named) ToolTip.SetTip(button, name);
        button.Classes.Set("chosen", chosen);
        Avalonia.Automation.AutomationProperties.SetName(button, name);
        button.Click += (_, _) => act();
        return button;
    }

    string _builtKind = "";
    StackPanel? _eraserSizes;

    /// <summary>The precise eraser's three sizes across, in points.</summary>
    static readonly float[] EraserSizes = [8, 16, 32];

    /// <summary>What the strip holds for a tool, so another mode of the same tool keeps it.</summary>
    static string StripKindOf(EditTool tool) => tool switch
    {
        EditTool.Draw => "pen",
        EditTool.EraseArea or EditTool.EraseStroke => "eraser",
        EditTool.Text => "text",
        var t when IsSelecting(t) || MovesView(t) => "select",
        var t when TextMarking.IsMarkTool(t) => "mark",
        EditTool.Check or EditTool.Cross => "check",
        EditTool.Note => "note",
        EditTool.Signature => "signature",
        EditTool.Date => "date",
        _ => "shape",
    };

    /// <summary>
    /// The sizes are for the precise eraser: with the stroke eraser (which takes whole strokes) they fade and can't be
    /// pressed, but keep their place, so the strip doesn't change width and move its options under the pointer.
    /// </summary>
    void ShowEraserSizes()
    {
        if (_eraserSizes is null) return;
        bool precise = Canvas.Tool == EditTool.EraseArea;
        _eraserSizes.Opacity = precise ? 1 : 0.35;
        _eraserSizes.IsHitTestVisible = precise;
        foreach (Button dot in _eraserSizes.Children.OfType<Button>())
            dot.Classes.Set("chosen", dot.Tag is float size && Math.Abs(size - Canvas.EraserSize) < 0.5f);
    }

    /// <summary>The precise eraser rubs this wide from now on, and next time too.</summary>
    void UseEraserSize(float size)
    {
        Canvas.EraserSize = size;
        App.Settings.EraserSize = size;
        App.SaveSettings();
        ShowEraserSizes();
    }

    static Border Divider() => new() { Width = 1, Height = 22, Margin = new Thickness(4, 0), Background = Brushes.Gray, Opacity = 0.3 };
}
