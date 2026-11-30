using System.Drawing.Drawing2D;
using System.Globalization;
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
/// The notebooks: shelves, then notebooks as covers in their colour, then a tile for a new one, in a row, a grid or a
/// list. In the grid and the list a notebook can be dragged onto a shelf, and PDFs dropped on it become notebooks.
/// </summary>
internal sealed class NotebookShelf : TileShelf<ShelfItem>
{
    const int TileWidth = 120, CoverHeight = 156, TextHeight = 46;
    // Dragging a notebook onto a shelf: where the pointer is, the shelf under it, and a picture of the notebook.
    int _dropTarget = -1;
    Point _dragAt;
    Bitmap? _dragPicture;
    bool _filesOver;
    // While a shelf opens or closes: pictures of the tiles moving between where they were and where they go.
    readonly List<Actor> _actors = [];
    FrameLoop? _loop;
    double _elapsed;

    sealed record Actor(Bitmap Picture, RectangleF From, RectangleF To, float FadeFrom, float FadeTo, double Delay, double Length);

    public NotebookShelf()
    {
        AllowDrop = true;
        AccessibleName = "Notebooks";
    }

    /// <summary>A notebook was dragged onto a shelf (or onto the way out of one).</summary>
    public event EventHandler<(ShelfItem Notebook, ShelfItem Shelf)>? MoveRequested;

    /// <summary>PDFs were dropped here from Explorer or another app, to be made notebooks of.</summary>
    public event EventHandler<string[]>? FilesDropped;

    protected override Size TileSize => new(Px(TileWidth), Px(CoverHeight) + Px(TextHeight));

    protected override string NameOf(ShelfItem item) => item.Title;

    protected override bool Counts(ShelfItem item) => item.Kind is not (ShelfItem.Kinds.New or ShelfItem.Kinds.Up);

    protected override bool ShownWhileFiltering(ShelfItem item, string query) => Counts(item) && Matches(item, query);

    protected override bool HasActions(ShelfItem item) => Counts(item);

    /// <summary>
    /// Shows new tiles. Opening a shelf (<paramref name="shelf"/>), its notebooks come out of its tile; closing one,
    /// they go back into it, and the library's tiles come in around it.
    /// </summary>
    public void SetItems(IReadOnlyList<ShelfItem> items, ShelfMove move = ShelfMove.None, string? shelf = null)
    {
        StopActors();
        var before = Items.Take(Shown).Select((item, i) => (Item: item, Box: (RectangleF)Tile(i))).ToList();
        int oldHeight = Height;
        base.SetItems(items);
        if (move == ShelfMove.None || !Motion.Enabled || !IsHandleCreated || !Visible || Width <= 0) return;
        Color back = Draw.BackgroundOf(this);
        if (move == ShelfMove.Open && before.FirstOrDefault(old => old.Item.Kind == ShelfItem.Kinds.Shelf && old.Item.Path == shelf) is { Item: not null } opened)
        {
            // The library's other tiles fade; the shelf's notebooks come out of its tile and spread to their places.
            foreach (var (item, box) in before.Where(old => old.Item != opened.Item))
                _actors.Add(new Actor(Picture(item, back), box, box, 1, 0, 0, 140));
            RectangleF from = Shrunk(opened.Box, 0.55f);
            for (int i = 0; i < Shown; i++)
                _actors.Add(new Actor(Picture(Items[i], back), from, Tile(i), 0, 1, 60 + i * 28, 320));
        }
        else if (move == ShelfMove.Close && Items.ToList().FindIndex(item => item.Kind == ShelfItem.Kinds.Shelf && item.Path == shelf) is int index and >= 0)
        {
            // The shelf's notebooks slide back into its tile, last first; then the library's tiles come back around it.
            RectangleF into = Shrunk(Tile(index), 0.55f);
            for (int i = 0; i < before.Count; i++)
                _actors.Add(new Actor(Picture(before[i].Item, back), before[i].Box, into, 1, 0, (before.Count - 1 - i) * 22, 260));
            double settle = before.Count * 22 + 180;
            for (int i = 0; i < Shown; i++)
                _actors.Add(new Actor(Picture(Items[i], back), Tile(i), Tile(i), 0, 1, i == index ? 0 : settle, i == index ? 120 : 200));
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

    /// <summary>
    /// A tile (or, in the list, a line of it) drawn once, to be moved and faded as a picture while the shelf opens or
    /// closes; carried to a shelf, always a tile.
    /// </summary>
    Bitmap Picture(ShelfItem item, Color back, bool tile = false)
    {
        bool line = View == ShelfView.List && !tile;
        Size size = line ? new Size(Math.Max(1, ClientSize.Width), Px(ListRowHeight)) : TileSize;
        var picture = new Bitmap(size.Width, size.Height, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
        using Graphics g = Graphics.FromImage(picture);
        g.Clear(back);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var state = new TileState(-1, false, false, false, null);
        if (line) PaintListRow(g, item, new Rectangle(Point.Empty, size), state, back);
        else PaintTile(g, item, new Rectangle(Point.Empty, size), state, back);
        return picture;
    }

    // Carrying a notebook to a shelf -----------------------------------------------------------------

    protected override bool StartCarrying(ShelfItem item, Point at)
    {
        if (item.Kind != ShelfItem.Kinds.Notebook) return false;
        _dragPicture = Picture(item, Draw.BackgroundOf(this), tile: true);
        Carry(at);
        return true;
    }

    protected override void Carry(Point at)
    {
        _dragAt = at;
        int under = IndexAt(at);
        _dropTarget = under >= 0 && Items[under].Kind is ShelfItem.Kinds.Shelf or ShelfItem.Kinds.Up ? under : -1;
        Cursor = _dropTarget >= 0 ? Cursors.Hand : Cursors.No;
        Invalidate();
    }

    protected override void Drop(ShelfItem item, Point at)
    {
        int target = _dropTarget;
        CancelCarrying();
        if (target >= 0 && target < Items.Count) MoveRequested?.Invoke(this, (item, Items[target]));
    }

    protected override void CancelCarrying()
    {
        _dropTarget = -1;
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

    // Painting ----------------------------------------------------------------------------------

    protected override bool PaintInstead(Graphics g, Color back)
    {
        if (_actors.Count == 0) return false;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        foreach (Actor actor in _actors)
        {
            double t = Math.Clamp((_elapsed - actor.Delay) / actor.Length, 0, 1);
            // Eased out: quick to leave, settling gently into place.
            float k = (float)(1 - Math.Pow(1 - t, 3));
            float alpha = actor.FadeFrom + (actor.FadeTo - actor.FadeFrom) * k;
            if (alpha <= 0.01f) continue;
            var box = new RectangleF(actor.From.X + (actor.To.X - actor.From.X) * k, actor.From.Y + (actor.To.Y - actor.From.Y) * k,
                actor.From.Width + (actor.To.Width - actor.From.Width) * k, actor.From.Height + (actor.To.Height - actor.From.Height) * k);
            DrawFaded(g, actor.Picture, box, alpha, back);
        }
        return true;
    }

    protected override void PaintOver(Graphics g, Color back)
    {
        Palette p = Theme.Current;
        if (_dropTarget >= 0)
        {
            Rectangle target = Tile(_dropTarget);
            Draw.FocusRing(g, View == ShelfView.List ? target : new Rectangle(target.X, target.Y, target.Width, Px(CoverHeight)), Px(Theme.RadiusLarge), Px(3));
        }
        if (_dragPicture is { } picture)
        {
            // The notebook under the pointer, a little smaller and see-through, as if lifted off the shelf.
            var box = new RectangleF(_dragAt.X - picture.Width * 0.4f, _dragAt.Y - picture.Height * 0.3f, picture.Width * 0.8f, picture.Height * 0.8f);
            DrawFaded(g, picture, box, 0.85f, null);
        }
        if (_filesOver)
        {
            using var edge = new Pen(p.Accent, Px(2)) { DashStyle = DashStyle.Dash };
            using var path = Draw.RoundRect(new RectangleF(Px(1), Px(1), Width - Px(2), Height - Px(2)), Px(Theme.RadiusLarge));
            g.DrawPath(edge, path);
        }
    }

    /// <summary>
    /// A picture of a tile at <paramref name="box"/>, faded. Over a plain background the background is laid over it
    /// instead of drawing it see-through, which is many times quicker; a picture carried over other tiles is see-through.
    /// </summary>
    static void DrawFaded(Graphics g, Bitmap picture, RectangleF box, float alpha, Color? back)
    {
        alpha = Math.Clamp(alpha, 0, 1);
        Rectangle at = Rectangle.Round(box);
        if (back is not { } plain)
        {
            using var look = new System.Drawing.Imaging.ImageAttributes();
            look.SetColorMatrix(new System.Drawing.Imaging.ColorMatrix { Matrix33 = alpha });
            g.InterpolationMode = InterpolationMode.Bilinear;
            g.DrawImage(picture, at, 0, 0, picture.Width, picture.Height, GraphicsUnit.Pixel, look);
            return;
        }
        if (at.Size == picture.Size) g.DrawImageUnscaled(picture, at.Location);
        else
        {
            g.InterpolationMode = InterpolationMode.Bilinear;
            g.PixelOffsetMode = PixelOffsetMode.Half;
            g.DrawImage(picture, at, 0, 0, picture.Width, picture.Height, GraphicsUnit.Pixel);
        }
        if (alpha >= 0.995f) return;
        using var veil = new SolidBrush(Color.FromArgb((int)Math.Round(255 * (1 - alpha)), plain));
        g.FillRectangle(veil, at);
    }

    /// <summary>A tile: its cover (or shelf, or new-notebook outline), then its name and what's in it.</summary>
    protected override void PaintTile(Graphics g, ShelfItem item, Rectangle tile, TileState state, Color back)
    {
        Palette p = Theme.Current;
        var cover = new Rectangle(tile.X, tile.Y, tile.Width, Px(CoverHeight));
        int index = state.Index;
        bool target = index >= 0 && index == _dropTarget;
        // The notebook being carried leaves a faint place behind it.
        if (index >= 0 && IsCarrying(index))
        {
            using var place = new Pen(p.Line2, Px(1)) { DashStyle = DashStyle.Dash };
            using var path = Draw.RoundRect(new RectangleF(cover.X + 0.5f, cover.Y + 0.5f, cover.Width - 1, cover.Height - 1), Px(Theme.RadiusLarge));
            g.DrawPath(place, path);
            return;
        }
        // (A picture of a tile has no index, -1, as has no drop target: not the same thing.)
        bool hot = state.Hot || target;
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
        if (state.Selected) Draw.FocusRing(g, cover, Px(Theme.RadiusLarge), Px(3));
        else if (state.Focused) Draw.FocusRing(g, cover, Px(Theme.RadiusLarge), Px(2));
        int top = cover.Bottom + Px(8);
        Draw.Text(g, item.Title, AppFonts.BodyMedium, new Rectangle(tile.X, top, tile.Width, AppFonts.BodyMedium.Height + 2), p.Text, back);
        Draw.Text(g, Meta(item), AppFonts.Small, new Rectangle(tile.X, top + AppFonts.BodyMedium.Height + Px(3), tile.Width, AppFonts.Small.Height + 2), p.Text3, back);
    }

    /// <summary>A line of the list: a small cover (or folder), the name, and what's in it and when it changed.</summary>
    protected override void PaintListRow(Graphics g, ShelfItem item, Rectangle row, TileState state, Color back)
    {
        Palette p = Theme.Current;
        bool hot = state.Hot || state.Index >= 0 && state.Index == _dropTarget;
        Rectangle band = Rectangle.Inflate(row, 0, -Px(2));
        Color fill = state.Selected ? p.AccentSoft : hot ? p.Hover : back;
        if (fill != back) Draw.Box(g, band, Px(Theme.RadiusLarge), fill);
        fill = Over(fill, back);
        if (state.Focused) Draw.FocusRing(g, band, Px(Theme.RadiusLarge), Px(2));
        var mark = new Rectangle(band.X + Px(12), band.Y + (band.Height - Px(34)) / 2, Px(26), Px(34));
        switch (item.Kind)
        {
            case ShelfItem.Kinds.Notebook:
            {
                Color colour = Color.FromArgb(255, Color.FromArgb(item.Cover));
                Draw.Box(g, mark, Px(4), colour);
                using var spine = new SolidBrush(Darker(colour));
                g.FillRectangle(spine, mark.X, mark.Y + Px(1), Px(4), mark.Height - Px(2));
                break;
            }
            default:
            {
                int icon = Px(22);
                string name = item.Kind switch { ShelfItem.Kinds.Up => "chevron-left", ShelfItem.Kinds.Shelf => "folder", _ => "plus" };
                Icons.Draw(g, name, new Rectangle(mark.X + (mark.Width - icon) / 2, mark.Y + (mark.Height - icon) / 2, icon, icon), p.Text2);
                break;
            }
        }
        int left = mark.Right + Px(14), width = band.Right - left - Px(12);
        Color under = fill;
        string meta = Meta(item);
        int metaWidth = Math.Min(width / 2, Draw.Measure(meta, AppFonts.Small).Width + Px(4));
        Draw.Text(g, item.Kind == ShelfItem.Kinds.Up ? "All Notebooks" : item.Title, AppFonts.BodyMedium,
            new Rectangle(left, band.Y, width - metaWidth - Px(16), band.Height), p.Text, under);
        Draw.Text(g, meta, AppFonts.Small, new Rectangle(band.Right - Px(12) - metaWidth, band.Y, metaWidth, band.Height), p.Text3, under,
            Draw.Line | TextFormatFlags.Right);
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

    // The size worked out for each title and label, as measuring it in each size takes a while for a shelf of them.
    static readonly Dictionary<(string Title, Size Room), Font> LabelFits = [];

    /// <summary>The largest type in which the title fits the label: its longest word on one line, and all of it in the height.</summary>
    static Font LabelFont(string title, Size room)
    {
        if (LabelFits.TryGetValue((title, room), out Font? fitted)) return fitted;
        return LabelFits[(title, room)] = FitLabel(title, room);
    }

    static Font FitLabel(string title, Size room)
    {
        string longest = title.Split(' ', StringSplitOptions.RemoveEmptyEntries).MaxBy(word => word.Length) ?? title;
        static Font Sized(float size)
        {
            if (!LabelFonts.TryGetValue(size, out Font? font)) LabelFonts[size] = font = new Font(AppFonts.SmallMedium.FontFamily, size, AppFonts.SmallMedium.Style);
            return font;
        }
        Size Needed(Font font) => TextRenderer.MeasureText(title, font, new Size(room.Width, int.MaxValue), TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
        bool Fits(Font font) => Draw.Measure(longest, font).Width <= room.Width && Needed(font).Height <= room.Height;
        Font largest = Sized(9f);
        if (Fits(largest)) return largest;
        // Type shrinks in step with its size, so the size that fits is worked out from the largest one's measure and
        // only checked from there down, rather than every size being made and measured in turn.
        float wide = Draw.Measure(longest, largest).Width, tall = Needed(largest).Height;
        float guess = 9f * Math.Min(room.Width / Math.Max(1f, wide), MathF.Sqrt(room.Height / Math.Max(1f, tall)));
        for (float size = Math.Clamp(MathF.Floor(guess * 2) / 2, 6.5f, 8.5f); size >= 6.5f; size -= 0.5f)
            if (Fits(Sized(size))) return Sized(size);
        return Sized(6.5f);
    }

    static Color Darker(Color color) => Color.FromArgb(color.A, (int)(color.R * 0.72), (int)(color.G * 0.72), (int)(color.B * 0.72));

    static Color Lighter(Color color) => Color.FromArgb(color.A, color.R + (255 - color.R) / 8, color.G + (255 - color.G) / 8, color.B + (255 - color.B) / 8);

    public static string Meta(ShelfItem item) => item.Kind switch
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

    protected override string SpokenName(ShelfItem item) => item.Kind switch
    {
        ShelfItem.Kinds.Notebook => $"{item.Title}, notebook, {Meta(item)}",
        ShelfItem.Kinds.Shelf => $"{item.Title}, shelf, {Meta(item)}",
        ShelfItem.Kinds.Up => "All Notebooks, out of this shelf",
        _ => "New Notebook",
    };

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            StopActors();
            _dragPicture?.Dispose();
        }
        base.Dispose(disposing);
    }
}
