using System.Drawing.Drawing2D;
using Sheaf.Ui;
using Sheaf.Ui.Controls;

namespace Sheaf.Pages;

/// <summary>How a shelf of tiles is laid out: one row that slides sideways, a grid as tall as it takes, or a list.</summary>
internal enum ShelfView { Row, Grid, List }

/// <summary>How a tile is drawn: under the pointer, with the keyboard, chosen, and where in it the pointer is.</summary>
internal readonly record struct TileState(int Index, bool Hot, bool Focused, bool Selected, Point? Pointer);

/// <summary>
/// Tiles drawn in one control: in a row that slides sideways when dragged, flicked or paged, wrapped into a grid, or
/// as a list with details. A click opens a tile and the right button asks for its menu; with
/// <see cref="MultiSelect"/>, a click chooses instead (Ctrl and Shift add, as in File Explorer) and a double click
/// opens.
/// </summary>
internal abstract class TileShelf<T> : Control, IItemHost where T : class
{
    protected const int GapX = 20, GapY = 18, ListRowHeight = 52;
    IReadOnlyList<T> _all = [];
    string _filter = "";
    ShelfView _view = ShelfView.Grid;
    int _hover = -1, _focus, _anchor;
    Point? _pointer;
    readonly HashSet<T> _selected = [];

    // The row's sideways scroll: where it is and where it glides to.
    float _offset, _target;
    FrameLoop? _glide;

    // In the grid and the list: how many rows show until more are asked for.
    int _collapsedRows;
    bool _expanded;

    // Tiles coming in (a tab of them opening, the view changing): each a moment after the one before it, rising a
    // little into place as it fades in. Milliseconds since they started, or none while nothing is coming in.
    const double EnterMs = 260, StaggerMs = 24, MostStaggerMs = 300;
    FrameLoop? _entrance;
    double? _enteredMs;
    bool _enterOnShow;
    // The tiles that come in: those on screen when it starts (the rest are simply there), each drawn once as a picture
    // that is then moved and faded, rather than drawn again, text and all, on every frame.
    int _enterFirst, _enterLast = -1;
    readonly Dictionary<int, Bitmap> _enterPictures = [];

    // A box dragged across the tiles (with MultiSelect) chooses what it touches; Ctrl keeps what was chosen before.
    Rectangle? _band;
    HashSet<T> _bandKept = [];
    System.Windows.Forms.Timer? _bandScroll;

    // A press: on which tile, where, and what it became once the pointer moved.
    enum Press { None, Waiting, Sliding, Carrying, Banding }
    Press _press;
    int _pressIndex = -1;
    Point _pressAt;
    float _pressOffset;
    // Recent positions of a slide, for how fast it was going when let go.
    readonly Queue<(long Ticks, int X)> _trail = new();

    protected TileShelf()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
        TabStop = true;
        AccessibleRole = AccessibleRole.List;
        Theme.Changed += OnThemeChanged;
    }

    /// <summary>A tile was clicked (or double-clicked, with <see cref="MultiSelect"/>) or chosen with Enter.</summary>
    public event EventHandler<T>? Opened;

    public event EventHandler<(T Item, Point At)>? MenuRequested;

    /// <summary>Delete was pressed: the chosen tiles (or the one with the keyboard) should go.</summary>
    public event EventHandler<IReadOnlyList<T>>? DeleteRequested;

    public event EventHandler? SelectionChanged;

    /// <summary>The row slid to show other tiles, or the tiles changed: for a "7–12 of 20" beside it.</summary>
    public event EventHandler? PositionChanged;

    /// <summary>Clicks choose tiles, Ctrl and Shift choose several, and a double click opens.</summary>
    public bool MultiSelect { get; set; }

    public ShelfView View
    {
        get => _view;
        set
        {
            if (_view == value) return;
            _view = value;
            StopGlide();
            _offset = _target = 0;
            FitHeight();
            BringIn();
            Invalidate();
            PositionChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>Brings the tiles in one after another, rising a little into place as they fade in.</summary>
    public void BringIn()
    {
        _entrance?.Stop();
        _enteredMs = null;
        DropEnterPictures();
        if (!Motion.Enabled)
        {
            Invalidate();
            return;
        }
        Rectangle visible = VisibleArea;
        _enterFirst = 0;
        _enterLast = -1;
        for (int i = 0; i < Shown; i++)
        {
            if (!Tile(i).IntersectsWith(visible)) continue;
            if (_enterLast < 0) _enterFirst = i;
            _enterLast = i;
        }
        if (_enterLast < 0)
        {
            Invalidate();
            return;
        }
        _enteredMs = 0;
        _entrance = Motion.Loop(seconds =>
        {
            if (IsDisposed || _enteredMs is not { } ms) return false;
            // Only the tiles still coming in are drawn again, not the whole shelf.
            Rectangle moving = Rectangle.Empty;
            for (int i = _enterFirst; i <= _enterLast && i < Shown; i++)
                if (Entered(i) < 1) moving = moving.IsEmpty ? Tile(i) : Rectangle.Union(moving, Tile(i));
            _enteredMs = ms + seconds * 1000;
            if (!moving.IsEmpty) Invalidate(Rectangle.Inflate(moving, Px(2), Px(16)));
            if (_enteredMs < MostStaggerMs + EnterMs) return true;
            _enteredMs = null;
            DropEnterPictures();
            Invalidate();
            return false;
        });
    }

    void DropEnterPictures()
    {
        foreach (Bitmap picture in _enterPictures.Values) picture.Dispose();
        _enterPictures.Clear();
    }

    /// <summary>A tile coming in, drawn once as it looks at rest.</summary>
    Bitmap EnterPicture(int index, Rectangle tile, TileState state, Color back)
    {
        if (_enterPictures.TryGetValue(index, out Bitmap? picture)) return picture;
        picture = new Bitmap(Math.Max(1, tile.Width), Math.Max(1, tile.Height), System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
        using (Graphics g = Graphics.FromImage(picture))
        {
            g.Clear(back);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TranslateTransform(-tile.X, -tile.Y);
            if (_view == ShelfView.List) PaintListRow(g, Items[index], tile, state, back);
            else PaintTile(g, Items[index], tile, state, back);
        }
        return _enterPictures[index] = picture;
    }

    /// <summary>The part of the shelf on screen, inside every parent's view: a long list on a scrolling page shows only some of it.</summary>
    protected Rectangle VisibleArea
    {
        get
        {
            Rectangle area = ClientRectangle;
            if (!IsHandleCreated) return area;
            for (Control? up = Parent; up is not null; up = up.Parent)
                area.Intersect(RectangleToClient(up.RectangleToScreen(up.ClientRectangle)));
            return area;
        }
    }

    /// <summary>Brings the tiles in (<see cref="BringIn"/>) when the shelf is first drawn, so they never show before it.</summary>
    public void BringInWhenShown() => _enterOnShow = true;

    /// <summary>How far in a tile is, from 0 (not yet showing) to 1 (in place).</summary>
    double Entered(int index) => _enteredMs is not { } ms || index < _enterFirst || index > _enterLast ? 1
        : Motion.Ease(Easing.Out, Math.Clamp((ms - Math.Min((index - _enterFirst) * StaggerMs, MostStaggerMs)) / EnterMs, 0, 1));

    /// <summary>In the grid and the list, how many rows show until <see cref="Expanded"/> (0 for all of them); the row shows all.</summary>
    public int CollapsedRows
    {
        get => _collapsedRows;
        set
        {
            _collapsedRows = value;
            FitHeight();
            Invalidate();
            PositionChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>Every tile shows, past <see cref="CollapsedRows"/>.</summary>
    public bool Expanded
    {
        get => _expanded;
        set
        {
            if (_expanded == value) return;
            _expanded = value;
            FitHeight();
            Invalidate();
            PositionChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>How many tiles the collapsed grid or list leaves out (whether or not it is <see cref="Expanded"/> now).</summary>
    public int MoreCount => Items.Count - ShownWhen(expanded: false);

    /// <summary>How many tiles show: all of them, or the first rows' worth when collapsed.</summary>
    protected int Shown => ShownWhen(_expanded);

    int ShownWhen(bool expanded) => _view == ShelfView.Row || expanded || _collapsedRows <= 0
        ? Items.Count : Math.Min(Items.Count, _collapsedRows * (_view == ShelfView.Grid ? Columns : 1));

    protected IReadOnlyList<T> Items { get; private set; } = [];

    public IReadOnlyList<T> Selection => [.. Items.Where(_selected.Contains)];

    /// <summary>How many tiles match the filter.</summary>
    public int MatchCount => Items.Count(Counts);

    /// <summary>Whether a tile counts as a match (a "new notebook" tile doesn't).</summary>
    protected virtual bool Counts(T item) => true;

    protected abstract string NameOf(T item);

    protected virtual bool Matches(T item, string query) => NameOf(item).Contains(query, StringComparison.CurrentCultureIgnoreCase);

    /// <summary>Whether a tile stays while a filter is typed (one that isn't a match can still be shown, like a way out).</summary>
    protected virtual bool ShownWhileFiltering(T item, string query) => Matches(item, query);

    /// <summary>The tile's size in pixels, without the gaps between tiles.</summary>
    protected abstract Size TileSize { get; }

    protected abstract void PaintTile(Graphics g, T item, Rectangle tile, TileState state, Color back);

    protected abstract void PaintListRow(Graphics g, T item, Rectangle row, TileState state, Color back);

    public void SetItems(IReadOnlyList<T> items)
    {
        _all = items;
        Apply();
    }

    /// <summary>Shows only the tiles whose name has <paramref name="query"/> in it.</summary>
    public void Filter(string query)
    {
        _filter = query.Trim();
        Apply();
    }

    void Apply()
    {
        Items = [.. _all.Where(item => _filter.Length == 0 || ShownWhileFiltering(item, _filter))];
        _selected.IntersectWith(Items);
        _focus = Math.Clamp(_focus, 0, Math.Max(0, Items.Count - 1));
        _hover = -1;
        _offset = _target = Math.Clamp(_target, 0, MaxOffset);
        FitHeight();
        Invalidate();
        PositionChanged?.Invoke(this, EventArgs.Empty);
    }

    public void SelectAll()
    {
        if (!MultiSelect) return;
        _selected.UnionWith(Items);
        Invalidate();
        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    public void ClearSelection()
    {
        if (_selected.Count == 0) return;
        _selected.Clear();
        Invalidate();
        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    // Layout ------------------------------------------------------------------------------------

    protected int Px(int logical) => LogicalToDeviceUnits(logical);

    int PitchX => TileSize.Width + Px(GapX);

    int Columns => Math.Max(1, (ClientSize.Width + Px(GapX)) / PitchX);

    /// <summary>How far the row can slide: until its last tile is at the right edge.</summary>
    float MaxOffset => _view == ShelfView.Row ? Math.Max(0, Items.Count * PitchX - Px(GapX) - ClientSize.Width) : 0;

    /// <summary>Where a tile is drawn, in the control's client coordinates.</summary>
    protected Rectangle Tile(int index) => _view switch
    {
        ShelfView.Row => new Rectangle((int)MathF.Round(index * PitchX - _offset), 0, TileSize.Width, TileSize.Height),
        ShelfView.List => new Rectangle(0, index * Px(ListRowHeight), ClientSize.Width, Px(ListRowHeight)),
        _ => new Rectangle(index % Columns * PitchX, index / Columns * (TileSize.Height + Px(GapY)), TileSize.Width, TileSize.Height),
    };

    protected void FitHeight()
    {
        int height = _view switch
        {
            ShelfView.Row => Items.Count == 0 ? 0 : TileSize.Height,
            ShelfView.List => Shown * Px(ListRowHeight),
            _ => Shown == 0 ? 0 : (Shown + Columns - 1) / Columns * (TileSize.Height + Px(GapY)) - Px(GapY),
        };
        if (Height != height) Height = height;
    }

    protected override void OnSizeChanged(EventArgs e)
    {
        base.OnSizeChanged(e);
        FitHeight();
        float clamped = Math.Clamp(_target, 0, MaxOffset);
        if (clamped != _target) _offset = _target = clamped;
        PositionChanged?.Invoke(this, EventArgs.Empty);
    }

    protected override void OnDpiChangedAfterParent(EventArgs e)
    {
        base.OnDpiChangedAfterParent(e);
        FitHeight();
    }

    protected int IndexAt(Point point)
    {
        for (int i = 0; i < Shown; i++)
            if (Tile(i).Contains(point)) return i;
        return -1;
    }

    // The row's position ------------------------------------------------------------------------

    /// <summary>The first tile the row shows once it settles, and how many fit in view.</summary>
    public int FirstShown => _view == ShelfView.Row ? Math.Clamp((int)MathF.Round(_target / PitchX), 0, Math.Max(0, Items.Count - 1)) : 0;

    public int ShownCount => _view == ShelfView.Row ? Math.Max(1, (ClientSize.Width + Px(GapX)) / PitchX) : Items.Count;

    public int Count => Items.Count;

    public bool CanPage(int direction) => _view == ShelfView.Row && (direction < 0 ? _target > 0.5f : _target < MaxOffset - 0.5f);

    /// <summary>Slides the row a screenful of tiles one way.</summary>
    public void Page(int direction) => GlideTo(Snapped(_target + direction * ShownCount * PitchX));

    float Snapped(float offset) => Math.Clamp(MathF.Round(Math.Clamp(offset, 0, MaxOffset) / PitchX) * PitchX, 0, MaxOffset);

    void GlideTo(float target)
    {
        target = Math.Clamp(target, 0, MaxOffset);
        bool moved = Math.Abs(target - _target) > 0.5f;
        _target = target;
        if (moved) PositionChanged?.Invoke(this, EventArgs.Empty);
        if (!Motion.Enabled)
        {
            _offset = _target;
            Invalidate();
            return;
        }
        if (_glide is { IsRunning: true }) return;
        _glide = Motion.Loop(seconds =>
        {
            if (IsDisposed) return false;
            // Quick to start and gentle to stop; a fling starts it from the speed the hand had.
            _offset += (_target - _offset) * (float)(1 - Math.Exp(-seconds / 0.075));
            if (Math.Abs(_target - _offset) < 0.5f) _offset = _target;
            Invalidate();
            return _offset != _target;
        });
    }

    void StopGlide()
    {
        _glide?.Stop();
        _glide = null;
    }

    /// <summary>Brings a tile fully into the row's view.</summary>
    void Reveal(int index)
    {
        if (_view != ShelfView.Row || index < 0) return;
        float left = index * PitchX, right = left + TileSize.Width;
        if (left < _target) GlideTo(left);
        else if (right > _target + ClientSize.Width) GlideTo(Snapped(right - ClientSize.Width + PitchX - 1));
    }

    // The pointer -------------------------------------------------------------------------------

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        // Followed from the press until the release, not from the buttons' state.
        if (_press != Press.None)
        {
            DragMoved(e.Location);
            return;
        }
        int over = IndexAt(e.Location);
        Point? before = _pointer;
        _pointer = e.Location;
        if (over != _hover)
        {
            if (_hover >= 0) Invalidate(Tile(_hover));
            _hover = over;
            Cursor = over >= 0 ? Cursors.Hand : Cursors.Default;
            if (over >= 0) Invalidate(Tile(over));
        }
        // Parts of a tile can light up on their own (a remove button), so the tile under the pointer is drawn again.
        else if (over >= 0 && before != _pointer) Invalidate(Tile(over));
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        _pointer = null;
        if (_hover >= 0) Invalidate(Tile(_hover));
        _hover = -1;
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        Focus();
        int index = IndexAt(e.Location);
        if (e.Button != MouseButtons.Left) return;
        StopGlide();
        _target = _offset;
        _press = Press.Waiting;
        _pressIndex = index;
        _pressAt = e.Location;
        _pressOffset = _offset;
        _trail.Clear();
        _trail.Enqueue((Environment.TickCount64, e.X));
        if (index >= 0) _focus = index;
        Invalidate();
    }

    void DragMoved(Point at)
    {
        if (_press == Press.Waiting)
        {
            int dx = Math.Abs(at.X - _pressAt.X), dy = Math.Abs(at.Y - _pressAt.Y);
            if (dx <= SystemInformation.DragSize.Width && dy <= SystemInformation.DragSize.Height) return;
            if (_view == ShelfView.Row && dx >= dy && Items.Count > ShownCount) _press = Press.Sliding;
            else if (MultiSelect && _view != ShelfView.Row)
            {
                _press = Press.Banding;
                _bandKept = ModifierKeys.HasFlag(Keys.Control) ? [.. _selected] : [];
                _bandScroll ??= new System.Windows.Forms.Timer { Interval = 30 };
                _bandScroll.Tick -= OnBandScroll;
                _bandScroll.Tick += OnBandScroll;
                _bandScroll.Start();
            }
            else if (_pressIndex >= 0 && _view != ShelfView.Row && StartCarrying(Items[_pressIndex], at)) _press = Press.Carrying;
            else return;
            Capture = true;
        }
        if (_press == Press.Sliding)
        {
            // Past either end the row gives a little and springs back when let go.
            float raw = _pressOffset - (at.X - _pressAt.X), max = MaxOffset;
            _offset = _target = raw < 0 ? raw * 0.35f : raw > max ? max + (raw - max) * 0.35f : raw;
            _trail.Enqueue((Environment.TickCount64, at.X));
            while (_trail.Count > 6) _trail.Dequeue();
            Cursor = Cursors.SizeWE;
            Invalidate();
        }
        else if (_press == Press.Carrying) Carry(at);
        else if (_press == Press.Banding) Band(at);
    }

    /// <summary>Chooses the tiles a box from the press to <paramref name="at"/> touches, and scrolls the page when the box reaches past it.</summary>
    void Band(Point at)
    {
        var band = Rectangle.FromLTRB(Math.Min(_pressAt.X, at.X), Math.Min(_pressAt.Y, at.Y), Math.Max(_pressAt.X, at.X), Math.Max(_pressAt.Y, at.Y));
        _band = band;
        var chosen = new HashSet<T>(_bandKept);
        for (int i = 0; i < Shown; i++)
            if (Tile(i).IntersectsWith(band)) chosen.Add(Items[i]);
        if (!chosen.SetEquals(_selected))
        {
            _selected.Clear();
            _selected.UnionWith(chosen);
            SelectionChanged?.Invoke(this, EventArgs.Empty);
        }
        Invalidate();
    }

    // While the box reaches past the top or bottom of the page, the page scrolls on, even with the pointer still.
    void OnBandScroll(object? sender, EventArgs e)
    {
        if (_press != Press.Banding || Parent is null) return;
        ScrollableControl? page = null;
        for (Control? up = Parent; up is not null; up = up.Parent)
            if (up is ScrollableControl { AutoScroll: true } scrolling) { page = scrolling; break; }
        if (page is null) return;
        Point pointer = page.PointToClient(MousePosition);
        int step = pointer.Y < 0 ? pointer.Y : pointer.Y > page.ClientSize.Height ? pointer.Y - page.ClientSize.Height : 0;
        if (step == 0) return;
        step = Math.Clamp(step / 2, -Px(40), Px(40));
        page.AutoScrollPosition = new Point(-page.AutoScrollPosition.X, Math.Max(0, -page.AutoScrollPosition.Y + step));
        Band(PointToClient(MousePosition));
    }

    void EndBand()
    {
        _bandScroll?.Stop();
        _band = null;
        Invalidate();
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        Press press = _press;
        _press = Press.None;
        Capture = false;
        if (press == Press.Sliding)
        {
            // The speed of the last few moves carries the row on, to the nearest tile.
            var (ticks, x) = _trail.Peek();
            float seconds = Math.Max(0.016f, (Environment.TickCount64 - ticks) / 1000f), speed = (x - e.X) / seconds;
            GlideTo(Snapped(_offset + Math.Clamp(speed, -6000, 6000) * 0.18f));
            Cursor = Cursors.Default;
            PositionChanged?.Invoke(this, EventArgs.Empty);
            return;
        }
        if (press == Press.Banding)
        {
            EndBand();
            return;
        }
        if (press == Press.Carrying)
        {
            if (_pressIndex >= 0 && _pressIndex < Items.Count) Drop(Items[_pressIndex], e.Location);
            _pressIndex = -1;
            return;
        }
        int index = IndexAt(e.Location);
        if (e.Button == MouseButtons.Right)
        {
            if (index < 0) return;
            if (MultiSelect && !_selected.Contains(Items[index])) Choose(index, ModifierKeys);
            if (HasActions(Items[index])) MenuRequested?.Invoke(this, (Items[index], e.Location));
            return;
        }
        if (press == Press.Waiting && index < 0 && MultiSelect && !ModifierKeys.HasFlag(Keys.Control)) ClearSelection();
        if (press != Press.Waiting || index < 0 || index != _pressIndex) return;
        T item = Items[index];
        if (Clicked(item, e.Location, Tile(index))) return;
        if (MultiSelect) Choose(index, ModifierKeys);
        else Opened?.Invoke(this, item);
    }

    protected override void OnMouseDoubleClick(MouseEventArgs e)
    {
        base.OnMouseDoubleClick(e);
        if (!MultiSelect || e.Button != MouseButtons.Left || IndexAt(e.Location) is not (>= 0 and var index)) return;
        Opened?.Invoke(this, Items[index]);
    }

    protected override void WndProc(ref Message m)
    {
        const int WM_MOUSEHWHEEL = 0x020E;
        // A touchpad's sideways swipe (or a tilted wheel) slides the row.
        if (m.Msg == WM_MOUSEHWHEEL && _view == ShelfView.Row)
        {
            int delta = (short)((m.WParam.ToInt64() >> 16) & 0xFFFF);
            StopGlide();
            _offset = _target = Math.Clamp(_target + delta * PitchX / 240f, 0, MaxOffset);
            Invalidate();
            PositionChanged?.Invoke(this, EventArgs.Empty);
            m.Result = (IntPtr)1;
            return;
        }
        base.WndProc(ref m);
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        // Shift with the wheel slides the row; the wheel alone scrolls the page it is on.
        if (_view == ShelfView.Row && ModifierKeys == Keys.Shift)
        {
            if (e is HandledMouseEventArgs handled) handled.Handled = true;
            GlideTo(Snapped(_target - Math.Sign(e.Delta) * PitchX));
            return;
        }
        base.OnMouseWheel(e);
    }

    void Choose(int index, Keys modifiers)
    {
        T item = Items[index];
        if (modifiers.HasFlag(Keys.Shift))
        {
            if (!modifiers.HasFlag(Keys.Control)) _selected.Clear();
            for (int i = Math.Min(_anchor, index); i <= Math.Max(_anchor, index) && i < Items.Count; i++) _selected.Add(Items[i]);
        }
        else if (modifiers.HasFlag(Keys.Control))
        {
            if (!_selected.Remove(item)) _selected.Add(item);
            _anchor = index;
        }
        else
        {
            _selected.Clear();
            _selected.Add(item);
            _anchor = index;
        }
        _focus = index;
        Invalidate();
        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>A click inside a tile that does something of its own (a remove button); true when it did.</summary>
    protected virtual bool Clicked(T item, Point at, Rectangle tile) => false;

    /// <summary>Whether a tile has a menu and can be deleted (a "new notebook" tile hasn't).</summary>
    protected virtual bool HasActions(T item) => true;

    /// <summary>Whether pressing on a tile and moving carries it (in the grid and the list); see <see cref="Carry"/>.</summary>
    protected virtual bool StartCarrying(T item, Point at) => false;

    protected virtual void Carry(Point at) { }

    protected virtual void Drop(T item, Point at) { }

    /// <summary>Lets go of anything carried, without dropping it.</summary>
    protected virtual void CancelCarrying() { }

    protected bool IsCarrying(int index) => _press == Press.Carrying && index == _pressIndex;

    protected override void OnLostFocus(EventArgs e)
    {
        base.OnLostFocus(e);
        // Another window took over mid-drag, so the release won't come here.
        if (_press == Press.Carrying) CancelCarrying();
        if (_press == Press.Sliding) GlideTo(Snapped(_offset));
        if (_press == Press.Banding) EndBand();
        _press = Press.None;
        Invalidate();
    }

    // Keys --------------------------------------------------------------------------------------

    protected override bool IsInputKey(Keys keyData) =>
        (keyData & Keys.KeyCode) is Keys.Left or Keys.Right or Keys.Up or Keys.Down || base.IsInputKey(keyData);

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (Shown == 0) return;
        int across = _view == ShelfView.List ? 0 : 1, down = _view switch { ShelfView.Grid => Columns, ShelfView.List => 1, _ => 0 };
        int next = e.KeyCode switch
        {
            Keys.Left when across > 0 => _focus - 1,
            Keys.Right when across > 0 => _focus + 1,
            Keys.Up when down > 0 => _focus - down,
            Keys.Down when down > 0 => _focus + down,
            Keys.Home => 0,
            Keys.End => Shown - 1,
            _ => -2,
        };
        _focus = Math.Min(_focus, Shown - 1);
        T current = Items[_focus];
        if (next != -2)
        {
            _focus = Math.Clamp(next, 0, Shown - 1);
            if (MultiSelect) Choose(_focus, e.Modifiers);
            Reveal(_focus);
            Invalidate();
            ItemHostAccessible.ItemFocused(this, _focus);
        }
        else if (e.KeyCode == Keys.A && e.Control && MultiSelect) SelectAll();
        else if (e.KeyCode is Keys.Enter or Keys.Space)
        {
            if (MultiSelect && _selected.Count > 0) foreach (T item in Selection) Opened?.Invoke(this, item);
            else Opened?.Invoke(this, current);
        }
        else if (e.KeyCode == Keys.Delete)
        {
            IReadOnlyList<T> going = MultiSelect && _selected.Count > 0 ? Selection : [current];
            if (going.Any(HasActions)) DeleteRequested?.Invoke(this, [.. going.Where(HasActions)]);
        }
        else if ((e.KeyCode == Keys.Apps || e.KeyCode == Keys.F10 && e.Shift) && HasActions(current))
        {
            Rectangle tile = Tile(_focus);
            MenuRequested?.Invoke(this, (current, new Point(tile.X + tile.Width / 2, tile.Y + tile.Height / 3)));
        }
        else return;
        e.Handled = true;
    }

    protected override void OnGotFocus(EventArgs e)
    {
        base.OnGotFocus(e);
        Invalidate();
        ItemHostAccessible.ItemFocused(this, _focus);
    }

    // Painting ----------------------------------------------------------------------------------

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        Color back = Draw.BackgroundOf(this);
        g.Clear(back);
        if (_enterOnShow)
        {
            _enterOnShow = false;
            BringIn();
        }
        if (PaintInstead(g, back)) return;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        // Only what is on screen: a long list on a scrolling page draws (and asks for pictures of) its visible part.
        Rectangle visible = Rectangle.Intersect(e.ClipRectangle, VisibleArea);
        for (int i = 0; i < Shown; i++)
        {
            Rectangle tile = Tile(i);
            if (!tile.IntersectsWith(visible)) continue;
            var state = new TileState(i, i == _hover && _press != Press.Sliding, Focused && ShowFocusCues && i == _focus, _selected.Contains(Items[i]),
                i == _hover ? _pointer : null);
            double entered = Entered(i);
            if (entered <= 0) continue;
            if (entered >= 1)
            {
                if (_view == ShelfView.List) PaintListRow(g, Items[i], tile, state, back);
                else PaintTile(g, Items[i], tile, state, back);
                continue;
            }
            // Coming in: its picture, rising a little into place, with the background laid over it to fade it in
            // (as alpha would, far more cheaply).
            int rise = (int)Math.Round((1 - entered) * Px(14));
            g.DrawImageUnscaled(EnterPicture(i, tile, state, back), tile.X, tile.Y + rise);
            using var veil = new SolidBrush(Color.FromArgb((int)Math.Round(255 * (1 - entered)), back));
            g.FillRectangle(veil, tile.X, tile.Y + rise, tile.Width, tile.Height);
        }
        if (_view == ShelfView.Row) PaintRowEdges(g, back);
        PaintOver(g, back);
        if (_band is { } band)
        {
            Palette p = Theme.Current;
            using var fill = new SolidBrush(Color.FromArgb(36, p.Accent));
            using var edge = new Pen(p.Accent);
            g.FillRectangle(fill, band);
            g.DrawRectangle(edge, band.X, band.Y, band.Width - 1, band.Height - 1);
        }
    }

    /// <summary>
    /// Soft edges where a tile runs on past the view, so the row reads as more to slide to. Each grows with how far
    /// past the edge the tiles reach (a tile sliding out, more to come), so it eases in and out as the row moves
    /// rather than switching on and off; a whole tile at the left edge has none.
    /// </summary>
    void PaintRowEdges(Graphics g, Color back)
    {
        int width = Px(28);
        float left = MathF.Floor(_offset / PitchX) * PitchX - _offset;
        float cut = left + TileSize.Width > 0 ? -left : 0;
        PaintEdge(g, back, new Rectangle(0, 0, width, Height), Math.Clamp(cut / width, 0, 1), fromLeft: true);
        PaintEdge(g, back, new Rectangle(ClientSize.Width - width, 0, width, Height), Math.Clamp((MaxOffset - _offset) / width, 0, 1), fromLeft: false);
    }

    static void PaintEdge(Graphics g, Color back, Rectangle edge, float strength, bool fromLeft)
    {
        if (strength <= 0.01f) return;
        Color solid = Color.FromArgb((int)Math.Round(255 * strength), back), clear = Color.FromArgb(0, back);
        // Drawn a pixel wider than the brush, which leaves a hairline of its far colour along the start otherwise.
        using var brush = new LinearGradientBrush(new Rectangle(edge.X - 1, 0, edge.Width + 2, edge.Height), fromLeft ? solid : clear, fromLeft ? clear : solid, LinearGradientMode.Horizontal);
        g.FillRectangle(brush, edge);
    }

    /// <summary>
    /// The colour a see-through fill makes over the background: what text drawn on it is told is behind it, as
    /// Windows' text drawing can't blend with a see-through colour and leaves a box of its own round the letters.
    /// </summary>
    protected static Color Over(Color fill, Color back) => fill.A == 255 ? fill : Color.FromArgb(
        (fill.R * fill.A + back.R * (255 - fill.A)) / 255, (fill.G * fill.A + back.G * (255 - fill.A)) / 255, (fill.B * fill.A + back.B * (255 - fill.A)) / 255);

    /// <summary>Draws something else in the tiles' place (an animation); true when it did.</summary>
    protected virtual bool PaintInstead(Graphics g, Color back) => false;

    /// <summary>Drawn over the tiles: something being carried, files dragged over.</summary>
    protected virtual void PaintOver(Graphics g, Color back) { }

    void OnThemeChanged(object? sender, EventArgs e) => Invalidate();

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            Theme.Changed -= OnThemeChanged;
            StopGlide();
            _entrance?.Stop();
            DropEnterPictures();
            _bandScroll?.Dispose();
        }
        base.Dispose(disposing);
    }

    // Screen readers ---------------------------------------------------------------------------

    protected override AccessibleObject CreateAccessibilityInstance() => new ItemHostAccessible(this, this, AccessibleRole.ListItem);

    int IItemHost.ItemCount => Shown;

    string IItemHost.ItemName(int index) => SpokenName(Items[index]);

    protected virtual string SpokenName(T item) => NameOf(item);

    Rectangle IItemHost.ItemBounds(int index) => Tile(index);

    bool IItemHost.IsItemSelected(int index) => MultiSelect ? _selected.Contains(Items[index]) : index == _focus;

    int IItemHost.FocusedItem => Items.Count == 0 ? -1 : _focus;

    void IItemHost.ActivateItem(int index) => Opened?.Invoke(this, Items[index]);
}

/// <summary>A few icon buttons side by side that choose how a shelf is laid out: in a row, a grid or a list.</summary>
internal sealed class ViewSwitch : FlowLayoutPanel
{
    readonly List<(ShelfView View, AppButton Button)> _buttons = [];
    ShelfView _value;

    /// <param name="subject">What the shelf holds, for screen readers: "Recent Files", "Notebooks".</param>
    public ViewSwitch(string subject, params ShelfView[] views)
    {
        FlowDirection = FlowDirection.LeftToRight;
        WrapContents = false;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Margin = Padding.Empty;
        Padding = Padding.Empty;
        AccessibleRole = AccessibleRole.Grouping;
        AccessibleName = $"{subject} View";
        foreach (ShelfView view in views)
        {
            var (icon, name) = view switch
            {
                ShelfView.Row => ("view-row", "Row"),
                ShelfView.Grid => ("pages", "Grid"),
                _ => ("view-list", "List"),
            };
            var button = new AppButton("", ButtonKind.Quiet, icon) { LogicalHeight = 28, AccessibleName = $"{subject} as a {name}", Margin = new Padding(0, 0, 2, 0) };
            Tips.Shared.SetToolTip(button, $"{name} view");
            button.Click += (_, _) => Value = view;
            _buttons.Add((view, button));
            Controls.Add(button);
        }
        Value = views[0];
    }

    public event EventHandler? Changed;

    public ShelfView Value
    {
        get => _value;
        set
        {
            // A view this switch doesn't offer (a list chosen elsewhere) shows as its first one.
            if (_buttons.All(pair => pair.View != value)) value = _buttons[0].View;
            bool changed = _value != value;
            _value = value;
            foreach (var (view, button) in _buttons) button.Selected = view == value;
            if (changed) Changed?.Invoke(this, EventArgs.Empty);
        }
    }
}
