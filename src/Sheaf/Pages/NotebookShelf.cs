using System.Drawing.Drawing2D;
using System.Globalization;
using Sheaf.Core.Notes;
using Sheaf.Ui;
using Sheaf.Ui.Controls;

namespace Sheaf.Pages;

/// <summary>A tile in the notebook library: a shelf, a notebook, or the tile that makes a new notebook.</summary>
internal sealed record ShelfItem(ShelfItem.Kinds Kind, string Path, string Title, int Cover = 0, int Pages = 0, DateTime Modified = default, int Count = 0)
{
    /// <summary>Up is the tile inside a shelf that leads back out of it (and takes notebooks dropped on it out too).</summary>
    public enum Kinds { Shelf, Notebook, New, Up }
}

/// <summary>How the tiles change: as they are, out of a shelf being opened, or back into one being closed.</summary>
internal enum ShelfMove { None, Open, Close }

/// <summary>
/// The notebooks on Home: shelves, then notebooks as covers in their colour, then a tile for a new one. Drawn in
/// one control and wrapped to the width, as many rows as it takes.
/// </summary>
internal sealed class NotebookShelf : Control, IItemHost
{
    const int TileWidth = 120, CoverHeight = 156, TextHeight = 46, GapX = 20, GapY = 18;
    IReadOnlyList<ShelfItem> _all = [];
    List<ShelfItem> _items = [];
    string _filter = "";
    int _hover = -1, _focus;
    // Dragging a notebook onto a shelf: the tile pressed, where, and the shelf under the pointer.
    int _pressIndex = -1, _dropTarget = -1;
    Point _press, _dragAt;
    bool _dragging, _filesOver;
    Bitmap? _dragPicture;
    // While a shelf opens or closes: pictures of the tiles moving between where they were and where they go.
    readonly List<Actor> _actors = [];
    FrameLoop? _loop;
    double _elapsed;

    sealed record Actor(Bitmap Picture, RectangleF From, RectangleF To, float FadeFrom, float FadeTo, double Delay, double Length);

    public NotebookShelf()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
        TabStop = true;
        AllowDrop = true;
        AccessibleName = "Notebooks";
        AccessibleRole = AccessibleRole.List;
        Theme.Changed += OnThemeChanged;
    }

    /// <summary>A notebook, shelf or the new-notebook tile was clicked or chosen with Enter.</summary>
    public event EventHandler<ShelfItem>? Opened;

    public event EventHandler<(ShelfItem Item, Point At)>? MenuRequested;

    public event EventHandler<ShelfItem>? DeleteRequested;

    /// <summary>A notebook was dragged onto a shelf (or onto the way out of one).</summary>
    public event EventHandler<(ShelfItem Notebook, ShelfItem Shelf)>? MoveRequested;

    /// <summary>PDFs were dropped here from Explorer or another app, to be made notebooks of.</summary>
    public event EventHandler<string[]>? FilesDropped;

    /// <summary>
    /// Shows new tiles. Opening a shelf (<paramref name="shelf"/>), its notebooks come out of its tile; closing one,
    /// they go back into it, and the library's tiles come in around it.
    /// </summary>
    public void SetItems(IReadOnlyList<ShelfItem> items, ShelfMove move = ShelfMove.None, string? shelf = null)
    {
        StopActors();
        var before = _items.Select((item, i) => (Item: item, Box: (RectangleF)Tile(i))).ToList();
        int oldHeight = Height;
        _all = items;
        Apply();
        if (move == ShelfMove.None || !Motion.Enabled || !IsHandleCreated || !Visible || Width <= 0) return;
        Color back = Draw.BackgroundOf(this);
        if (move == ShelfMove.Open && before.FirstOrDefault(old => old.Item.Kind == ShelfItem.Kinds.Shelf && old.Item.Path == shelf) is { Item: not null } opened)
        {
            // The library's other tiles fade; the shelf's notebooks come out of its tile and spread to their places.
            foreach (var (item, box) in before.Where(old => old.Item != opened.Item))
                _actors.Add(new Actor(Picture(item, back), box, box, 1, 0, 0, 140));
            RectangleF from = Shrunk(opened.Box, 0.55f);
            for (int i = 0; i < _items.Count; i++)
                _actors.Add(new Actor(Picture(_items[i], back), from, Tile(i), 0, 1, 60 + i * 28, 320));
        }
        else if (move == ShelfMove.Close && _items.FindIndex(item => item.Kind == ShelfItem.Kinds.Shelf && item.Path == shelf) is int index and >= 0)
        {
            // The shelf's notebooks slide back into its tile, last first; then the library's tiles come back around it.
            RectangleF into = Shrunk(Tile(index), 0.55f);
            for (int i = 0; i < before.Count; i++)
                _actors.Add(new Actor(Picture(before[i].Item, back), before[i].Box, into, 1, 0, (before.Count - 1 - i) * 22, 260));
            double settle = before.Count * 22 + 180;
            for (int i = 0; i < _items.Count; i++)
                _actors.Add(new Actor(Picture(_items[i], back), Tile(i), Tile(i), 0, 1, i == index ? 0 : settle, i == index ? 120 : 200));
        }
        if (_actors.Count == 0) return;
        if (oldHeight > Height) Height = oldHeight;
        _elapsed = 0;
        _loop = Motion.Loop(seconds =>
        {
            if (IsDisposed) return false;
            _elapsed += seconds * 1000;
            Invalidate();
            if (_actors.Any(actor => _elapsed < actor.Delay + actor.Length)) return true;
            StopActors();
            return false;
        });
    }

    static RectangleF Shrunk(RectangleF box, float scale) =>
        new(box.X + box.Width * (1 - scale) / 2, box.Y + box.Height * (1 - scale) / 4, box.Width * scale, box.Height * scale);

    void StopActors()
    {
        _loop?.Stop();
        _loop = null;
        foreach (Actor actor in _actors) actor.Picture.Dispose();
        bool was = _actors.Count > 0;
        _actors.Clear();
        if (!was) return;
        FitHeight();
        Invalidate();
    }

    /// <summary>A tile drawn once, to be moved and faded as a picture while the shelf opens or closes.</summary>
    Bitmap Picture(ShelfItem item, Color back)
    {
        var picture = new Bitmap(Px(TileWidth), TileHeight, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
        using Graphics g = Graphics.FromImage(picture);
        g.Clear(back);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        PaintTile(g, item, new Rectangle(0, 0, picture.Width, picture.Height), hot: false, focused: false, back);
        return picture;
    }

    /// <summary>Shows only what has <paramref name="query"/> in its name (the new-notebook tile goes while filtering).</summary>
    public void Filter(string query)
    {
        _filter = query.Trim();
        Apply();
    }

    /// <summary>How many tiles match the filter, the new-notebook tile left out.</summary>
    public int MatchCount => _items.Count(item => item.Kind is not (ShelfItem.Kinds.New or ShelfItem.Kinds.Up));

    void Apply()
    {
        _items = [.. _all.Where(item => _filter.Length == 0 ? true : item.Kind is not (ShelfItem.Kinds.New or ShelfItem.Kinds.Up) && item.Title.Contains(_filter, StringComparison.CurrentCultureIgnoreCase))];
        _focus = Math.Clamp(_focus, 0, Math.Max(0, _items.Count - 1));
        _hover = -1;
        FitHeight();
        Invalidate();
    }

    int Px(int logical) => LogicalToDeviceUnits(logical);

    int TileHeight => Px(CoverHeight) + Px(TextHeight);

    int Columns => Math.Max(1, (ClientSize.Width + Px(GapX)) / (Px(TileWidth) + Px(GapX)));

    Rectangle Tile(int index) => new(index % Columns * (Px(TileWidth) + Px(GapX)), index / Columns * (TileHeight + Px(GapY)), Px(TileWidth), TileHeight);

    void FitHeight()
    {
        int rows = (_items.Count + Columns - 1) / Columns;
        int height = rows == 0 ? 0 : rows * TileHeight + (rows - 1) * Px(GapY);
        if (Height != height) Height = height;
    }

    protected override void OnSizeChanged(EventArgs e)
    {
        base.OnSizeChanged(e);
        FitHeight();
    }

    protected override void OnDpiChangedAfterParent(EventArgs e)
    {
        base.OnDpiChangedAfterParent(e);
        FitHeight();
    }

    int IndexAt(Point point) => Enumerable.Range(0, _items.Count).FirstOrDefault(i => Tile(i).Contains(point), -1);

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        // From a press on a notebook until it's let go (followed here rather than from the buttons' state).
        if (_pressIndex >= 0)
        {
            if (!_dragging && (Math.Abs(e.X - _press.X) > SystemInformation.DragSize.Width || Math.Abs(e.Y - _press.Y) > SystemInformation.DragSize.Height))
            {
                _dragging = true;
                _dragPicture = Picture(_items[_pressIndex], Draw.BackgroundOf(this));
            }
            if (_dragging)
            {
                _dragAt = e.Location;
                int under = IndexAt(e.Location);
                _dropTarget = under >= 0 && _items[under].Kind is ShelfItem.Kinds.Shelf or ShelfItem.Kinds.Up ? under : -1;
                Cursor = _dropTarget >= 0 ? Cursors.Hand : Cursors.No;
                Invalidate();
                return;
            }
        }
        int over = IndexAt(e.Location);
        if (over == _hover) return;
        _hover = over;
        Cursor = over >= 0 ? Cursors.Hand : Cursors.Default;
        Invalidate();
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        _hover = -1;
        Invalidate();
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        int index = IndexAt(e.Location);
        if (index < 0) return;
        if (e.Button == MouseButtons.Left && _items[index].Kind == ShelfItem.Kinds.Notebook)
        {
            _pressIndex = index;
            _press = e.Location;
        }
        _focus = index;
        Focus();
        Invalidate();
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (_dragging)
        {
            int target = _dropTarget, dragged = _pressIndex;
            EndDrag();
            if (target >= 0 && dragged >= 0 && dragged < _items.Count) MoveRequested?.Invoke(this, (_items[dragged], _items[target]));
            return;
        }
        _pressIndex = -1;
        int index = IndexAt(e.Location);
        if (index < 0) return;
        if (e.Button == MouseButtons.Left) Opened?.Invoke(this, _items[index]);
        else if (e.Button == MouseButtons.Right && _items[index].Kind is not (ShelfItem.Kinds.New or ShelfItem.Kinds.Up)) MenuRequested?.Invoke(this, (_items[index], e.Location));
    }

    protected override void OnLostFocus(EventArgs e)
    {
        base.OnLostFocus(e);
        // Another window took over mid-drag, so the release won't come here.
        if (_dragging) EndDrag();
        _pressIndex = -1;
        Invalidate();
    }

    void EndDrag()
    {
        _dragging = false;
        _pressIndex = _dropTarget = -1;
        _dragPicture?.Dispose();
        _dragPicture = null;
        Cursor = Cursors.Default;
        Invalidate();
    }

    // PDFs dropped from outside ---------------------------------------------------------------------

    static string[] DroppedPdfs(DragEventArgs e) =>
        e.Data?.GetData(DataFormats.FileDrop) is string[] paths ? [.. paths.Where(path => path.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase) && File.Exists(path))] : [];

    protected override void OnDragEnter(DragEventArgs e)
    {
        base.OnDragEnter(e);
        e.Effect = DroppedPdfs(e).Length > 0 ? DragDropEffects.Copy : DragDropEffects.None;
        _filesOver = e.Effect == DragDropEffects.Copy;
        Invalidate();
    }

    protected override void OnDragLeave(EventArgs e)
    {
        base.OnDragLeave(e);
        _filesOver = false;
        Invalidate();
    }

    protected override void OnDragDrop(DragEventArgs e)
    {
        base.OnDragDrop(e);
        _filesOver = false;
        Invalidate();
        if (DroppedPdfs(e) is { Length: > 0 } pdfs) FilesDropped?.Invoke(this, pdfs);
    }

    protected override bool IsInputKey(Keys keyData) =>
        (keyData & Keys.KeyCode) is Keys.Left or Keys.Right or Keys.Up or Keys.Down || base.IsInputKey(keyData);

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (_items.Count == 0) return;
        int next = e.KeyCode switch
        {
            Keys.Left => _focus - 1,
            Keys.Right => _focus + 1,
            Keys.Up => _focus - Columns,
            Keys.Down => _focus + Columns,
            Keys.Home => 0,
            Keys.End => _items.Count - 1,
            _ => -2,
        };
        ShelfItem current = _items[_focus];
        if (next != -2)
        {
            _focus = Math.Clamp(next, 0, _items.Count - 1);
            Invalidate();
            ItemHostAccessible.ItemFocused(this, _focus);
        }
        else if (e.KeyCode is Keys.Enter or Keys.Space) Opened?.Invoke(this, current);
        else if (e.KeyCode == Keys.Delete && current.Kind is not (ShelfItem.Kinds.New or ShelfItem.Kinds.Up)) DeleteRequested?.Invoke(this, current);
        else if ((e.KeyCode == Keys.Apps || e.KeyCode == Keys.F10 && e.Shift) && current.Kind is not (ShelfItem.Kinds.New or ShelfItem.Kinds.Up))
        {
            Rectangle tile = Tile(_focus);
            MenuRequested?.Invoke(this, (current, new Point(tile.X + tile.Width / 2, tile.Y + Px(CoverHeight) / 2)));
        }
        else return;
        e.Handled = true;
    }

    protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); ItemHostAccessible.ItemFocused(this, _focus); }


    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        Palette p = Theme.Current;
        Color back = Draw.BackgroundOf(this);
        g.Clear(back);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        if (_actors.Count > 0)
        {
            PaintActors(g);
            return;
        }
        for (int i = 0; i < _items.Count; i++)
        {
            Rectangle tile = Tile(i);
            if (!tile.IntersectsWith(e.ClipRectangle)) continue;
            // The notebook being dragged leaves a faint place behind it.
            if (_dragging && i == _pressIndex)
            {
                using var place = new Pen(p.Line2, Px(1)) { DashStyle = DashStyle.Dash };
                using var path = Draw.RoundRect(new RectangleF(tile.X + 0.5f, tile.Y + 0.5f, tile.Width - 1, Px(CoverHeight) - 1), Px(Theme.RadiusLarge));
                g.DrawPath(place, path);
                continue;
            }
            PaintTile(g, _items[i], tile, hot: i == _hover || i == _dropTarget, focused: Focused && ShowFocusCues && i == _focus, back);
            if (i == _dropTarget)
                Draw.FocusRing(g, new Rectangle(tile.X, tile.Y, tile.Width, Px(CoverHeight)), Px(Theme.RadiusLarge), Px(3));
        }
        if (_dragging && _dragPicture is { } picture)
        {
            // The notebook under the pointer, a little smaller and see-through, as if lifted off the shelf.
            var box = new RectangleF(_dragAt.X - picture.Width * 0.4f, _dragAt.Y - picture.Height * 0.3f, picture.Width * 0.8f, picture.Height * 0.8f);
            DrawFaded(g, picture, box, 0.85f);
        }
        if (_filesOver)
        {
            using var edge = new Pen(p.Accent, Px(2)) { DashStyle = DashStyle.Dash };
            using var path = Draw.RoundRect(new RectangleF(Px(1), Px(1), Width - Px(2), Height - Px(2)), Px(Theme.RadiusLarge));
            g.DrawPath(edge, path);
        }
    }

    void PaintActors(Graphics g)
    {
        foreach (Actor actor in _actors)
        {
            double t = Math.Clamp((_elapsed - actor.Delay) / actor.Length, 0, 1);
            // Eased out: quick to leave, settling gently into place.
            float k = (float)(1 - Math.Pow(1 - t, 3));
            float alpha = actor.FadeFrom + (actor.FadeTo - actor.FadeFrom) * k;
            if (alpha <= 0.01f) continue;
            var box = new RectangleF(actor.From.X + (actor.To.X - actor.From.X) * k, actor.From.Y + (actor.To.Y - actor.From.Y) * k,
                actor.From.Width + (actor.To.Width - actor.From.Width) * k, actor.From.Height + (actor.To.Height - actor.From.Height) * k);
            DrawFaded(g, actor.Picture, box, alpha);
        }
    }

    static void DrawFaded(Graphics g, Bitmap picture, RectangleF box, float alpha)
    {
        using var look = new System.Drawing.Imaging.ImageAttributes();
        look.SetColorMatrix(new System.Drawing.Imaging.ColorMatrix { Matrix33 = Math.Clamp(alpha, 0, 1) });
        g.InterpolationMode = InterpolationMode.HighQualityBilinear;
        g.DrawImage(picture, Rectangle.Round(box), 0, 0, picture.Width, picture.Height, GraphicsUnit.Pixel, look);
    }

    /// <summary>A tile: its cover (or shelf, or new-notebook outline), then its name and what's in it.</summary>
    void PaintTile(Graphics g, ShelfItem item, Rectangle tile, bool hot, bool focused, Color back)
    {
        Palette p = Theme.Current;
        var cover = new Rectangle(tile.X, tile.Y, tile.Width, Px(CoverHeight));
        switch (item.Kind)
        {
            case ShelfItem.Kinds.Notebook: PaintCover(g, cover, item, hot); break;
            case ShelfItem.Kinds.Shelf or ShelfItem.Kinds.Up:
            {
                Draw.Box(g, cover, Px(Theme.RadiusLarge), hot ? p.Hover : p.Raised, hot ? p.Line2 : p.Line);
                int icon = Px(40);
                Icons.Draw(g, item.Kind == ShelfItem.Kinds.Up ? "chevron-left" : "folder", new Rectangle(cover.X + (cover.Width - icon) / 2, cover.Y + (cover.Height - icon) / 2, icon, icon), p.Text2);
                break;
            }
            default:
            {
                using (var dashed = new Pen(hot ? p.Text3 : p.Line2, Px(1)) { DashStyle = DashStyle.Dash })
                using (var path = Draw.RoundRect(new RectangleF(cover.X + 0.5f, cover.Y + 0.5f, cover.Width - 1, cover.Height - 1), Px(Theme.RadiusLarge)))
                    g.DrawPath(dashed, path);
                int icon = Px(28);
                Icons.Draw(g, "plus", new Rectangle(cover.X + (cover.Width - icon) / 2, cover.Y + (cover.Height - icon) / 2, icon, icon), hot ? p.Text : p.Text2);
                break;
            }
        }
        if (focused) Draw.FocusRing(g, cover, Px(Theme.RadiusLarge), Px(2));
        int top = cover.Bottom + Px(8);
        Draw.Text(g, item.Title, AppFonts.BodyMedium, new Rectangle(tile.X, top, tile.Width, AppFonts.BodyMedium.Height + 2), p.Text, back);
        Draw.Text(g, Meta(item), AppFonts.Small, new Rectangle(tile.X, top + AppFonts.BodyMedium.Height + Px(3), tile.Width, AppFonts.Small.Height + 2), p.Text3, back);
    }

    /// <summary>A notebook's cover: its colour, a darker spine, and a paper label with the title.</summary>
    void PaintCover(Graphics g, Rectangle cover, ShelfItem item, bool hot)
    {
        Color colour = Color.FromArgb(255, Color.FromArgb(item.Cover));
        int radius = Px(Theme.RadiusLarge);
        Draw.Box(g, cover, radius, hot ? Lighter(colour) : colour);
        GraphicsState state = g.Save();
        using (var clip = Draw.RoundRect(cover, radius)) g.SetClip(clip);
        using (var spine = new SolidBrush(Darker(colour))) g.FillRectangle(spine, cover.X, cover.Y, Px(12), cover.Height);
        using (var band = new SolidBrush(Color.FromArgb(70, 0, 0, 0))) g.FillRectangle(band, cover.Right - Px(10), cover.Y, Px(4), cover.Height);
        g.Restore(state);
        var label = new Rectangle(cover.X + Px(19), cover.Y + Px(24), cover.Width - Px(34), Px(54));
        Color paper = Color.FromArgb(250, 248, 242);
        Draw.Box(g, label, Px(4), paper);
        Rectangle text = Rectangle.Inflate(label, -Px(4), -Px(4));
        const TextFormatFlags flags = TextFormatFlags.WordBreak | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.VerticalCenter | TextFormatFlags.HorizontalCenter;
        Draw.Text(g, item.Title, LabelFont(item.Title, text.Size), text, Color.FromArgb(40, 40, 44), paper, flags);
    }

    // Label type in sizes from 9 pt down to 6.5 pt, made once each.
    static readonly Dictionary<float, Font> LabelFonts = [];

    /// <summary>The largest type in which the title fits the label: its longest word on one line, and all of it in the height.</summary>
    static Font LabelFont(string title, Size room)
    {
        string longest = title.Split(' ', StringSplitOptions.RemoveEmptyEntries).MaxBy(word => word.Length) ?? title;
        Font font = AppFonts.SmallMedium;
        for (float size = 9f; size >= 6.5f; size -= 0.5f)
        {
            if (!LabelFonts.TryGetValue(size, out font!)) LabelFonts[size] = font = new Font(AppFonts.SmallMedium.FontFamily, size, AppFonts.SmallMedium.Style);
            Size needed = TextRenderer.MeasureText(title, font, new Size(room.Width, int.MaxValue), TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
            if (Draw.Measure(longest, font).Width <= room.Width && needed.Height <= room.Height) break;
        }
        return font;
    }

    static Color Darker(Color color) => Color.FromArgb(color.A, (int)(color.R * 0.72), (int)(color.G * 0.72), (int)(color.B * 0.72));

    static Color Lighter(Color color) => Color.FromArgb(color.A, color.R + (255 - color.R) / 8, color.G + (255 - color.G) / 8, color.B + (255 - color.B) / 8);

    static string Meta(ShelfItem item) => item.Kind switch
    {
        ShelfItem.Kinds.Notebook => $"{Core.Words.Pages(item.Pages)} · {When(item.Modified)}",
        ShelfItem.Kinds.Shelf => Core.Words.Count(item.Count, "notebook", "notebooks"),
        ShelfItem.Kinds.Up => "Drop here to take out",
        _ => "Lined, grid or plain",
    };

    static string When(DateTime made)
    {
        var culture = CultureInfo.CurrentCulture;
        if (made.Date == DateTime.Today) return made.ToString("HH:mm", culture);
        if (made.Date == DateTime.Today.AddDays(-1)) return "Yesterday";
        return made.ToString("d MMM", culture);
    }

    void OnThemeChanged(object? sender, EventArgs e) => Invalidate();

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            Theme.Changed -= OnThemeChanged;
            StopActors();
            _dragPicture?.Dispose();
        }
        base.Dispose(disposing);
    }

    // Screen readers ---------------------------------------------------------------------------

    protected override AccessibleObject CreateAccessibilityInstance() => new ItemHostAccessible(this, this, AccessibleRole.ListItem);

    int IItemHost.ItemCount => _items.Count;

    string IItemHost.ItemName(int index)
    {
        ShelfItem item = _items[index];
        return item.Kind switch
        {
            ShelfItem.Kinds.Notebook => $"{item.Title}, notebook, {Meta(item)}",
            ShelfItem.Kinds.Shelf => $"{item.Title}, shelf, {Meta(item)}",
            ShelfItem.Kinds.Up => "All Notebooks, out of this shelf",
            _ => "New Notebook",
        };
    }

    Rectangle IItemHost.ItemBounds(int index) => Tile(index);

    bool IItemHost.IsItemSelected(int index) => index == _focus;

    int IItemHost.FocusedItem => _items.Count == 0 ? -1 : _focus;

    void IItemHost.ActivateItem(int index) => Opened?.Invoke(this, _items[index]);
}
