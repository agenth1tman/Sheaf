using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using Sheaf.UI.Controls;
using Sheaf.UI.Editor;
using Sheaf.UI.Theme;

namespace Sheaf.UI.Views;

/// <summary>
/// Home's library work: adding PDFs as notebooks (picked, or dropped from another app), choosing several notebooks to
/// move or delete together, and carrying a notebook onto a shelf: a mouse drag on its cover, or a hold then a move with
/// a finger. The cover lifts and follows the pointer, a shelf under it leans out to take it, and let go there it
/// shrinks into the shelf; let go anywhere else it flies back to its place.
/// </summary>
public partial class HomeView
{
    void InitLibrary()
    {
        AddPdfButton.Click += async (_, _) => await PickPdfsToAddAsync();
        ShowAllButton.Click += (_, _) => Show(Showing.AllNotebooks);
        SelectButton.Click += (_, _) => Choose(!_choosing);
        ChoiceDone.Click += (_, _) => Choose(false);
        ChoiceMove.Click += (_, _) => ShowMoveChosen();
        ChoiceDelete.Click += async (_, _) => await DeleteChosenAsync();
        // PDFs dropped on Home from another app become notebooks on the shelf in view.
        DragDrop.SetAllowDrop(this, true);
        DragDrop.AddDragOverHandler(this, (_, e) => e.DragEffects = DroppedPdfs(e).Any() ? DragDropEffects.Copy : DragDropEffects.None);
        DragDrop.AddDropHandler(this, async (_, e) =>
        {
            var paths = new List<string>();
            foreach (IStorageFile file in DroppedPdfs(e)) paths.Add(await OpenedFiles.PathOfAsync(file));
            AddPdfs(paths);
        });
        AddHandler(PointerPressedEvent, CarryPressed, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(PointerMovedEvent, CarryMoved, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(PointerReleasedEvent, CarryReleased, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(PointerCaptureLostEvent, (_, e) => { if (_carry is { } carry && carry.Pointer == e.Pointer.Id) LetGo(null); }, RoutingStrategies.Bubble, handledEventsToo: true);
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape && _choosing)
            {
                Choose(false);
                e.Handled = true;
            }
        };
    }

    /// <summary>The folder of the shelf in view, where new notebooks go: the library's top unless a shelf is open.</summary>
    string ShelfInView => _showing == Showing.Shelf && _shelf is not null ? _shelf : NotebookLibrary.Root(App.Settings);

    /// <summary>
    /// Android's Back on Home: lets go of what is chosen, clears a search, or goes back from a shelf or a list to Home;
    /// false when Home is as it starts, and Back should leave the app.
    /// </summary>
    public bool PutAwayOne()
    {
        if (_choosing) Choose(false);
        else if (!string.IsNullOrEmpty(Search.Text)) Search.Text = "";
        else if (_showing != Showing.Home) GoUp();
        else return false;
        return true;
    }

    // Adding PDFs ------------------------------------------------------------------------------------------------

    static IEnumerable<IStorageFile> DroppedPdfs(DragEventArgs e) =>
        e.DataTransfer.TryGetFiles()?.OfType<IStorageFile>().Where(file => file.Name.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase)) ?? [];

    async Task PickPdfsToAddAsync()
    {
        if (TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage) return;
        var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Add a PDF as a Notebook",
            AllowMultiple = true,
            FileTypeFilter = [new FilePickerFileType("PDF") { Patterns = ["*.pdf"], MimeTypes = ["application/pdf"] }],
        });
        var paths = new List<string>();
        foreach (IStorageFile file in files) paths.Add(await OpenedFiles.PathOfAsync(file));
        AddPdfs(paths);
    }

    /// <summary>Makes notebooks of PDFs: copies on the shelf in view, the PDFs left as they are. One alone opens, ready to write in.</summary>
    void AddPdfs(IReadOnlyList<string> paths)
    {
        if (paths.Count == 0) return;
        string? last = null;
        string folder = ShelfInView;
        Try("adding PDFs as notebooks", () => { foreach (string path in paths) last = NotebookLibrary.Import(path, folder); });
        if (paths.Count == 1 && last is not null && File.Exists(last))
        {
            OpenedFrom = null;
            OpenRequested?.Invoke(this, last);
        }
    }

    // Choosing several ---------------------------------------------------------------------------------------------

    bool _choosing;
    readonly HashSet<string> _chosen = new(StringComparer.OrdinalIgnoreCase);
    KeyModifiers _pressKeys;

    /// <summary>Starts or stops choosing several notebooks: a tap then chooses rather than opens.</summary>
    void Choose(bool on)
    {
        _choosing = on;
        if (!on) _chosen.Clear();
        ShowChoice();
    }

    /// <summary>A notebook chosen or let go; true when the tap chose (and so doesn't open).</summary>
    bool ChooseTile(LibraryItem item)
    {
        // Ctrl or Shift and a click choose as in Explorer, without asking to choose first.
        if (!_choosing && (_pressKeys.HasFlag(KeyModifiers.Control) || _pressKeys.HasFlag(KeyModifiers.Shift) || _pressKeys.HasFlag(KeyModifiers.Meta)))
            _choosing = true;
        if (!_choosing || item.Kind != LibraryItem.Kinds.Notebook) return false;
        if (!_chosen.Add(item.Path)) _chosen.Remove(item.Path);
        ShowChoice();
        return true;
    }

    /// <summary>Marks the chosen covers and shows what can be done with them.</summary>
    void ShowChoice()
    {
        _chosen.RemoveWhere(path => !File.Exists(path));
        foreach (Button tile in Notebooks.GetVisualDescendants().OfType<Button>())
        {
            if (tile.Tag is not LibraryItem item) continue;
            bool notebook = item.Kind == LibraryItem.Kinds.Notebook;
            tile.Classes.Set("choosing", _choosing && notebook);
            tile.Classes.Set("chosen", _choosing && notebook && _chosen.Contains(item.Path));
        }
        ChoiceBar.IsVisible = _choosing;
        ActionPill.IsVisible = _width == WidthClass.Compact && !_choosing;
        ChoiceCount.Text = _chosen.Count == 0 ? "TAP TO CHOOSE" : $"{_chosen.Count} CHOSEN";
        ChoiceMove.IsEnabled = ChoiceDelete.IsEnabled = _chosen.Count > 0;
        SelectButton.Classes.Set("on", _choosing);
    }

    void ShowMoveChosen()
    {
        if (_chosen.Count == 0) return;
        string root = NotebookLibrary.Root(App.Settings);
        List<string> chosen = [.. _chosen];
        void MoveAll(string folder) => Try("moving notebooks", () => { foreach (string path in chosen) NotebookLibrary.Move(path, folder); });
        List<MenuChoice> items = [];
        foreach (string folder in NotebookLibrary.Folders(root))
            items.Add(new(LibraryShelf.FolderName(root, folder), PathsEqual(folder, root) ? "home" : "folder", false, () => { MoveAll(folder); Choose(false); }));
        items.Add(new("-"));
        items.Add(new("New Shelf…", "plus", false, async () =>
        {
            if (Prompt is null || await Prompt.AskAsync("New Shelf", "The chosen notebooks go onto it.", "Make Shelf", "") is not { } name || string.IsNullOrWhiteSpace(name)) return;
            string? made = null;
            Try("making a shelf", () => made = NotebookLibrary.NewShelf(root, name.Trim()));
            if (made is not null) MoveAll(made);
            Choose(false);
        }));
        if (SlideMenu.InUse)
        {
            SlideMenu.Popover(items, PlacementMode.Top, -8, Math.Max(220, Bounds.Width - 38), Math.Max(200, Bounds.Height - 24)).ShowAt(ChoiceMove);
            return;
        }
        var menu = new MenuFlyout { Placement = PlacementMode.Top };
        foreach (object item in EditorView.MenuItems(items)) menu.Items.Add(item);
        menu.ShowAt(ChoiceMove);
    }

    async Task DeleteChosenAsync()
    {
        if (Prompt is null || _chosen.Count == 0) return;
        List<string> chosen = [.. _chosen];
        string title = chosen.Count == 1 ? $"Delete {Path.GetFileNameWithoutExtension(chosen[0])}?" : $"Delete {chosen.Count} Notebooks?";
        string detail = $"{(chosen.Count == 1 ? "The notebook goes" : "They go")} to {PlatformFiles.Current.BinName}, from where {(chosen.Count == 1 ? "it" : "they")} can be put back.";
        if (!await Prompt.ConfirmAsync(title, detail, "Delete", danger: true)) return;
        Try("deleting notebooks", () => { foreach (string path in chosen) NotebookLibrary.Recycle(path); });
        Choose(false);
    }

    // Carrying a notebook onto a shelf ----------------------------------------------------------------------------

    /// <summary>A press on a cover that may become a carry: which tile, which pointer, where, and whether it is under way.</summary>
    sealed class Carry
    {
        public required Button Tile;
        public required LibraryItem Item;
        public required long Pointer;
        public required PointerType Device;
        public required Point Pressed;
        public Point Grab;
        public Size Size;
        public bool Lifted, Held;
        public NotebookCover? Picture;
        public (Control Target, string Folder)? Over;
        public Point At;
        public double Tilt, LastX, LastTime;
    }

    Carry? _carry;
    PopupFlyoutBase? _tileMenu;

    void CarryPressed(object? sender, PointerPressedEventArgs e)
    {
        _pressKeys = e.KeyModifiers;
        if (_carry is { Lifted: true }) return;
        _carry = null;
        if (_choosing || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed && e.Pointer.Type == PointerType.Mouse) return;
        if ((e.Source as Visual)?.FindAncestorOfType<Button>(includeSelf: true) is not { Tag: LibraryItem { Kind: LibraryItem.Kinds.Notebook } item } tile) return;
        if (!Notebooks.IsVisualAncestorOf(tile)) return;
        _carry = new Carry { Tile = tile, Item = item, Pointer = e.Pointer.Id, Device = e.Pointer.Type, Pressed = e.GetPosition(this) };
    }

    void CarryMoved(object? sender, PointerEventArgs e)
    {
        if (_carry is not { } carry || carry.Pointer != e.Pointer.Id) return;
        Point at = e.GetPosition(this);
        double moved = Math.Abs(at.X - carry.Pressed.X) + Math.Abs(at.Y - carry.Pressed.Y);
        if (!carry.Lifted)
        {
            // The mouse carries by dragging; a finger or pen only after holding the cover (its menu opened), else it scrolls.
            if (carry.Device == PointerType.Mouse ? moved > 6 : carry.Held && moved > 10) Lift(carry, e);
            else if (carry.Device != PointerType.Mouse && !carry.Held && moved > 10) _carry = null;
            return;
        }
        Follow(carry, at, e.Timestamp / 1000.0);
        e.Handled = true;
    }

    void CarryReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_carry is not { } carry || carry.Pointer != e.Pointer.Id) return;
        if (!carry.Lifted)
        {
            _carry = null;
            return;
        }
        // The cover's own click (the lift of the drag) mustn't open the notebook.
        _swallowClick = true;
        e.Handled = true;
        LetGo(carry.Over);
    }

    /// <summary>The cover held long with a finger: its menu opened; moved on from there, the menu goes and the cover is carried.</summary>
    void NoteHeldTile(object? sender)
    {
        if (_carry is { } carry && ReferenceEquals(carry.Tile, sender) && carry.Device != PointerType.Mouse) carry.Held = true;
    }

    void Lift(Carry carry, PointerEventArgs e)
    {
        if (carry.Tile.GetVisualDescendants().OfType<NotebookCover>().FirstOrDefault() is not { } board || board.TranslatePoint(default, this) is not { } corner) return;
        _tileMenu?.Hide();
        _tileMenu = null;
        carry.Lifted = true;
        carry.Size = board.Bounds.Size;
        carry.Grab = carry.Pressed - corner;
        carry.LastX = carry.Pressed.X;
        carry.LastTime = e.Timestamp / 1000.0;
        // Pointer capture stays with the cover's button: moves reach Home through the tunnel above.
        var picture = new NotebookCover { Cover = carry.Item.Cover, Title = carry.Item.Title, Width = carry.Size.Width, Height = carry.Size.Height, IsHitTestVisible = false };
        DragLayer.Children.Add(picture);
        carry.Picture = picture;
        carry.Tile.Opacity = 0.25;
        ShowDropBar(carry);
        Haptics.Tick();
        _lift = new SpringMotion(this, MotionTokens.Snappy, value =>
        {
            _liftScale = value;
            Place(carry);
        }, 1);
        _lift.Target = Motion.Reduced ? 1 : 1.07;
        Follow(carry, e.GetPosition(this), e.Timestamp / 1000.0);
    }

    SpringMotion? _lift, _flight;
    double _liftScale = 1;

    void Follow(Carry carry, Point at, double time)
    {
        carry.At = at;
        // A little lean with the hand's sideways speed, as a card carried leans; eased so it never jitters.
        double speed = time > carry.LastTime ? (at.X - carry.LastX) / (time - carry.LastTime) : 0;
        carry.LastX = at.X;
        carry.LastTime = time;
        double lean = Motion.Reduced ? 0 : Math.Clamp(speed * 0.006, -7, 7);
        carry.Tilt += (lean - carry.Tilt) * 0.25;
        var over = TargetUnder(carry, at);
        if (over?.Target != carry.Over?.Target)
        {
            carry.Over?.Target.Classes.Set("droptarget", false);
            over?.Target.Classes.Set("droptarget", true);
            if (over is not null) Haptics.Tick();
            carry.Over = over;
        }
        Place(carry);
        ScrollNear(at);
    }

    /// <summary>Puts the carried cover under the pointer, grown and leaning.</summary>
    void Place(Carry carry, double shrink = 1, Point? centre = null, double fade = 1)
    {
        if (carry.Picture is not { } picture) return;
        Point middle = centre ?? new Point(carry.At.X - carry.Grab.X + carry.Size.Width / 2, carry.At.Y - carry.Grab.Y + carry.Size.Height / 2);
        double scale = _liftScale * shrink;
        picture.RenderTransformOrigin = RelativePoint.TopLeft;
        picture.RenderTransform = new MatrixTransform(
            Matrix.CreateTranslation(-carry.Size.Width / 2, -carry.Size.Height / 2) * Matrix.CreateScale(scale, scale)
            * Matrix.CreateRotation(carry.Tilt * Math.PI / 180) * Matrix.CreateTranslation(middle.X, middle.Y));
        picture.Opacity = fade;
    }

    /// <summary>
    /// Where a carried notebook can go, under the pointer: a shelf's spines on the ledge, a shelf in the sidebar, or
    /// (for a notebook on a shelf) Home, the sidebar's Notebooks and the way back, all meaning no shelf.
    /// </summary>
    (Control Target, string Folder)? TargetUnder(Carry carry, Point at)
    {
        string root = NotebookLibrary.Root(App.Settings), here = Path.GetDirectoryName(carry.Item.Path) ?? root;
        // The bar of places first: it floats over the tiles.
        IEnumerable<(Control, string)> targets = DropBar.IsVisible
            ? DropTargets.Children.OfType<Button>().Where(pill => pill.Tag is string).Select(pill => ((Control)pill, (string)pill.Tag!))
            : [];
        targets = targets.Concat(Notebooks.GetVisualDescendants().OfType<Button>()
            .Where(tile => tile.Tag is LibraryItem { Kind: LibraryItem.Kinds.Shelf } && tile.Bounds.Width > 0)
            .Select(tile => ((Control)tile, ((LibraryItem)tile.Tag!).Path)));
        if (Sidebar.IsVisible)
            targets = targets.Concat(ShelfList.GetVisualDescendants().OfType<Button>().Where(row => row.Tag is LibraryItem).Select(row => ((Control)row, ((LibraryItem)row.Tag!).Path)));
        if (!PathsEqual(here, root))
        {
            targets = targets.Append((ShelfBack, Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(here)) ?? root));
            if (Sidebar.IsVisible) targets = targets.Append((NavHome, root)).Append((NavNotebooks, root));
        }
        foreach (var (target, folder) in targets)
        {
            if (!target.IsEffectivelyVisible || PathsEqual(folder, here) || target.TranslatePoint(default, this) is not { } corner) continue;
            if (new Rect(corner, target.Bounds.Size).Inflate(6).Contains(at)) return (target, folder);
        }
        return null;
    }

    // The bar of places that rises while a cover is carried: out of the shelf or folder it is in, and onto any shelf,
    // wherever the page is scrolled and on a phone too (where there is no sidebar, and the way back was only a link).

    const int ShelvesInBar = 8;
    SpringMotion? _dropBarMotion;
    readonly TranslateTransform _dropBarMove = new();

    void ShowDropBar(Carry carry)
    {
        string root = NotebookLibrary.Root(App.Settings), here = Path.GetDirectoryName(carry.Item.Path) ?? root;
        string up = PathsEqual(here, root) ? root : Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(here)) ?? root;
        DropTargets.Children.Clear();
        if (!PathsEqual(here, root))
        {
            if (PathsEqual(up, root)) DropTargets.Children.Add(DropPill("Off the Shelf", "home", root));
            else
            {
                DropTargets.Children.Add(DropPill("Out to " + Path.GetFileName(up), "chevron-left", up));
                DropTargets.Children.Add(DropPill("Off the Shelf", "home", root));
            }
        }
        foreach (string shelf in NotebookLibrary.Shelves(root).Where(shelf => !PathsEqual(shelf, here) && !PathsEqual(shelf, up)).Take(ShelvesInBar))
            DropTargets.Children.Add(DropPill(Path.GetFileName(shelf), "folder", shelf));
        if (DropTargets.Children.Count == 0) return;
        DropBar.MaxWidth = Math.Max(200, Bounds.Width - 32);
        DropBar.RenderTransform = _dropBarMove;
        DropBar.IsVisible = true;
        ActionPill.IsVisible = false;
        _dropBarMotion ??= new SpringMotion(this, MotionTokens.Settle, value =>
        {
            DropBar.Opacity = Math.Clamp(value, 0, 1);
            _dropBarMove.Y = (1 - value) * 36;
            if (value <= 0.001 && _carry is null) DropBar.IsVisible = false;
        }, 0);
        if (Motion.Reduced) _dropBarMotion.Jump(1);
        else _dropBarMotion.Target = 1;
    }

    void HideDropBar()
    {
        if (!DropBar.IsVisible) return;
        ActionPill.IsVisible = _width == WidthClass.Compact && !_choosing;
        if (_dropBarMotion is null || Motion.Reduced)
        {
            _dropBarMotion?.Jump(0);
            DropBar.IsVisible = false;
            return;
        }
        _dropBarMotion.Target = 0;
    }

    static Button DropPill(string text, string icon, string folder) => new()
    {
        Classes = { "glass", "drop" },
        Tag = folder,
        MinHeight = 44,
        Padding = new Thickness(16, 0),
        Content = new StackPanel
        {
            Orientation = Avalonia.Layout.Orientation.Horizontal,
            Spacing = 7,
            Children =
            {
                new Icon { Shape = icon, Width = 16, Height = 16 },
                new TextBlock { Text = text, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center, MaxWidth = 180, TextTrimming = TextTrimming.CharacterEllipsis },
            },
        },
        [Avalonia.Automation.AutomationProperties.NameProperty] = text,
    };

    FrameLoop? _scrolling;

    /// <summary>Carried near the top or bottom of the list, it scrolls that way, faster nearer the edge.</summary>
    void ScrollNear(Point at)
    {
        if (_scrolling is { IsRunning: true }) return;
        _scrolling = Motion.Run(this, seconds =>
        {
            if (_carry is not { Lifted: true } carry || Scroll.TranslatePoint(default, this) is not { } top) return false;
            double y = carry.At.Y - top.Y, height = Scroll.Bounds.Height, edge = 70;
            double speed = y < edge ? -(edge - y) / edge : y > height - edge ? (y - (height - edge)) / edge : 0;
            if (speed == 0) return true;
            double was = Scroll.Offset.Y;
            Scroll.Offset = new Vector(0, Math.Clamp(was + Math.Clamp(speed, -1, 1) * 700 * seconds, 0, Math.Max(0, Scroll.Extent.Height - Scroll.Viewport.Height)));
            if (Scroll.Offset.Y != was) Follow(carry, carry.At, carry.LastTime);
            return true;
        });
    }

    /// <summary>
    /// The carried cover let go: over a shelf it shrinks into it and the notebook moves there; anywhere else it flies
    /// back to its place.
    /// </summary>
    void LetGo((Control Target, string Folder)? over)
    {
        if (_carry is not { } carry) return;
        _carry = null;
        _scrolling?.Stop();
        _lift?.Catch();
        carry.Over?.Target.Classes.Set("droptarget", false);
        HideDropBar();
        if (!carry.Lifted || carry.Picture is null) return;
        Point from = new(carry.At.X - carry.Grab.X + carry.Size.Width / 2, carry.At.Y - carry.Grab.Y + carry.Size.Height / 2);
        double tilt = carry.Tilt, grown = _liftScale;
        bool moving = over is not null;
        // Into the middle of the shelf it goes onto, or back to where its cover stands.
        Point to = (moving
            ? over!.Value.Target.TranslatePoint(new Point(over.Value.Target.Bounds.Width / 2, over.Value.Target.Bounds.Height / 2), this)
            : carry.Tile.GetVisualDescendants().OfType<NotebookCover>().FirstOrDefault()?.TranslatePoint(new Point(carry.Size.Width / 2, carry.Size.Height / 2), this)) ?? from;
        bool finished = false;
        void Finish()
        {
            if (finished) return;
            finished = true;
            DragLayer.Children.Remove(carry.Picture);
            carry.Tile.Opacity = 1;
            if (moving) Try("moving a notebook", () => NotebookLibrary.Move(carry.Item.Path, over!.Value.Folder));
        }
        if (Motion.Reduced)
        {
            Finish();
            return;
        }
        _flight?.Catch();
        _flight = new SpringMotion(this, moving ? MotionTokens.Snappy : MotionTokens.Settle, t =>
        {
            _liftScale = grown + (1 - grown) * t;
            carry.Tilt = tilt * (1 - t);
            var middle = new Point(from.X + (to.X - from.X) * t, from.Y + (to.Y - from.Y) * t);
            Place(carry, moving ? 1 - 0.8 * t : 1, middle, moving ? 1 - t * t : 1);
            if (t >= 0.995) Finish();
        }, 0);
        _flight.Target = 1;
    }
}
