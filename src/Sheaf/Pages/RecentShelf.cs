using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using Sheaf.Platform;
using Sheaf.Ui;
using Sheaf.Ui.Controls;

namespace Sheaf.Pages;

/// <summary>
/// Recently used files: their first page, name and when they were last used, in a row, a grid or a list. Each has
/// a remove button on hover (Delete does the same).
/// </summary>
internal sealed class RecentShelf : TileShelf<HistoryEntry>
{
    public const int PageWidth = 104;
    const int TileWidth = 150, ThumbHeight = 156, TextHeight = 54;
    // Each file's first page at the size it is shown, scaled once in high quality rather than on every paint.
    readonly Dictionary<(string Path, Size Size), Bitmap> _scaled = [];

    public RecentShelf()
    {
        AccessibleName = "Recent files";
        RecentThumbnails.Arrived += OnThumbnailArrived;
    }

    void OnThumbnailArrived(object? sender, string path)
    {
        if (!IsDisposed) ThumbnailArrived(path);
    }

    /// <summary>A tile's remove button (or Delete) was pressed: take the file off the Recent list.</summary>
    public event EventHandler<HistoryEntry>? RemoveRequested;

    /// <summary>A file's first page has been drawn: its tile shows it.</summary>
    void ThumbnailArrived(string path)
    {
        foreach (var key in _scaled.Keys.Where(key => string.Equals(key.Path, path, StringComparison.OrdinalIgnoreCase)).ToList())
        {
            _scaled[key].Dispose();
            _scaled.Remove(key);
        }
        // Just that file's tile is drawn again.
        for (int i = 0; i < Items.Count; i++)
            if (string.Equals(Items[i].Path, path, StringComparison.OrdinalIgnoreCase)) Invalidate(Tile(i));
    }

    protected override Size TileSize => new(Px(TileWidth), Px(ThumbHeight) + Px(TextHeight));

    protected override string NameOf(HistoryEntry item) => Path.GetFileName(item.Path);

    protected override string SpokenName(HistoryEntry item) => $"{NameOf(item)}, {Meta(item)}. Delete removes it from Recent.";

    public static string Meta(HistoryEntry entry) => $"{entry.Tool} · {When(entry.Made)}";

    static string When(DateTime made)
    {
        var culture = CultureInfo.CurrentCulture;
        if (made.Date == DateTime.Today) return "Today, " + made.ToString("HH:mm", culture);
        if (made.Date == DateTime.Today.AddDays(-1)) return "Yesterday";
        return made.ToString("d MMM", culture);
    }

    // The remove button: in a tile's top right corner, or at the end of a line of the list.
    Rectangle RemoveBounds(Rectangle tile) => View == ShelfView.List
        ? new Rectangle(tile.Right - Px(40), tile.Y + (tile.Height - Px(28)) / 2, Px(28), Px(28))
        : new Rectangle(tile.Right - Px(30), tile.Y + Px(6), Px(24), Px(24));

    protected override bool Clicked(HistoryEntry item, Point at, Rectangle tile)
    {
        if (!RemoveBounds(tile).Contains(at)) return false;
        RemoveRequested?.Invoke(this, item);
        return true;
    }

    /// <summary>
    /// A file's first page <paramref name="width"/> wide, or null until it has been drawn (asked for now: only files
    /// whose tiles are on screen are drawn). Drawn at a tile's size, it is used as it is; a list's smaller one is
    /// scaled from it once.
    /// </summary>
    Bitmap? Scaled(HistoryEntry entry, int width)
    {
        Bitmap? image = RecentThumbnails.Of(entry.Path);
        if (image is null)
        {
            RecentThumbnails.Want(entry.Path, Px(PageWidth));
            return null;
        }
        if (image.Width == 0) return null;
        if (image.Width == width) return image;
        var size = new Size(width, Math.Max(1, image.Height * width / image.Width));
        if (_scaled.TryGetValue((entry.Path, size), out Bitmap? scaled)) return scaled;
        scaled = new Bitmap(size.Width, size.Height, PixelFormat.Format32bppPArgb);
        using (Graphics g = Graphics.FromImage(scaled))
        {
            g.InterpolationMode = InterpolationMode.HighQualityBilinear;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.DrawImage(image, new Rectangle(Point.Empty, size));
        }
        return _scaled[(entry.Path, size)] = scaled;
    }

    protected override void PaintTile(Graphics g, HistoryEntry item, Rectangle tile, TileState state, Color back)
    {
        Palette p = Theme.Current;
        int radius = Px(Theme.RadiusLarge), thumbHeight = Px(ThumbHeight);
        var frame = new Rectangle(tile.X, tile.Y, tile.Width, thumbHeight);
        Draw.Box(g, frame, radius, p.Canvas, state.Hot ? p.Line2 : p.Line);
        int pageWidth = Px(PageWidth), pageHeight = Px(140);
        var page = new Rectangle(frame.X + (frame.Width - pageWidth) / 2, frame.Bottom - pageHeight, pageWidth, pageHeight);
        GraphicsState saved = g.Save();
        g.SetClip(Rectangle.Inflate(frame, -1, -1));
        if (Scaled(item, pageWidth) is { } picture)
            g.DrawImageUnscaled(picture, page.X, frame.Bottom - Math.Min(pageHeight, picture.Height));
        else if (Directory.Exists(item.Path))
        {
            int icon = Px(40);
            Icons.Draw(g, "folder", new Rectangle(frame.X + (frame.Width - icon) / 2, frame.Y + (frame.Height - icon) / 2, icon, icon), p.Text3);
        }
        else g.FillRectangle(Brushes.White, page);
        g.Restore(saved);
        if (state.Selected) Draw.FocusRing(g, frame, radius, Px(3));
        else if (state.Focused) Draw.FocusRing(g, frame, radius, Px(2));
        if (state.Hot) PaintRemove(g, RemoveBounds(tile), state.Pointer);
        int textTop = frame.Bottom + Px(10);
        Draw.Text(g, NameOf(item), AppFonts.BodyMedium, new Rectangle(tile.X + 2, textTop, tile.Width - 4, AppFonts.BodyMedium.Height + 2), p.Text, back);
        Draw.Text(g, Meta(item), AppFonts.Small, new Rectangle(tile.X + 2, textTop + AppFonts.BodyMedium.Height + Px(4), tile.Width - 4, AppFonts.Small.Height + 2), p.Text3, back);
    }

    /// <summary>A line of the list: a small first page, the name, its folder, what made it and when.</summary>
    protected override void PaintListRow(Graphics g, HistoryEntry item, Rectangle row, TileState state, Color back)
    {
        Palette p = Theme.Current;
        Rectangle band = Rectangle.Inflate(row, 0, -Px(2));
        Color fill = state.Selected ? p.AccentSoft : state.Hot ? p.Hover : back;
        if (fill != back) Draw.Box(g, band, Px(Theme.RadiusLarge), fill);
        fill = Over(fill, back);
        if (state.Focused) Draw.FocusRing(g, band, Px(Theme.RadiusLarge), Px(2));
        var mark = new Rectangle(band.X + Px(12), band.Y + (band.Height - Px(36)) / 2, Px(28), Px(36));
        if (Scaled(item, mark.Width) is { } picture)
        {
            GraphicsState saved = g.Save();
            g.SetClip(mark);
            g.DrawImageUnscaled(picture, mark.X, mark.Y);
            g.Restore(saved);
            using var edge = new Pen(p.Line);
            g.DrawRectangle(edge, mark.X, mark.Y, mark.Width - 1, mark.Height - 1);
        }
        else
        {
            int icon = Px(22);
            Icons.Draw(g, Directory.Exists(item.Path) ? "folder" : "file", new Rectangle(mark.X + (mark.Width - icon) / 2, mark.Y + (mark.Height - icon) / 2, icon, icon), p.Text2);
        }
        int left = mark.Right + Px(14), right = band.Right - Px(52), width = Math.Max(0, right - left);
        int name = width * 45 / 100, folder = width * 33 / 100;
        Draw.Text(g, NameOf(item), AppFonts.BodyMedium, new Rectangle(left, band.Y, name - Px(12), band.Height), p.Text, fill);
        Draw.Text(g, Path.GetDirectoryName(item.Path) ?? "", AppFonts.Small, new Rectangle(left + name, band.Y, folder - Px(12), band.Height), p.Text3, fill,
            Draw.Line | TextFormatFlags.PathEllipsis);
        Draw.Text(g, Meta(item), AppFonts.Small, new Rectangle(left + name + folder, band.Y, width - name - folder, band.Height), p.Text3, fill,
            Draw.Line | TextFormatFlags.Right);
        if (state.Hot) PaintRemove(g, RemoveBounds(row), state.Pointer);
    }

    void PaintRemove(Graphics g, Rectangle remove, Point? pointer)
    {
        Palette p = Theme.Current;
        bool over = pointer is { } at && remove.Contains(at);
        Draw.Box(g, remove, remove.Width / 2f, over ? p.Active : Color.FromArgb(220, p.Raised), p.Line2);
        int glyph = Px(12);
        Icons.Draw(g, "close", new Rectangle(remove.X + (remove.Width - glyph) / 2, remove.Y + (remove.Height - glyph) / 2, glyph, glyph), p.Text, 2.2f);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            RecentThumbnails.Arrived -= OnThumbnailArrived;
            foreach (Bitmap bitmap in _scaled.Values) bitmap.Dispose();
            _scaled.Clear();
        }
        base.Dispose(disposing);
    }
}

/// <summary>
/// The first pages of recent PDFs, each drawn once in the background, when its tile first comes on screen, and shared
/// by every view of them. Only what shows is drawn: drawing every recent file at once kept Windows' PDF engine busy
/// when a file was opened.
/// </summary>
internal static class RecentThumbnails
{
    static readonly Dictionary<string, Bitmap?> Pictures = new(StringComparer.OrdinalIgnoreCase);
    // Files whose tiles came on screen without a picture, the latest last: drawn latest first.
    static readonly List<string> Wanted = [];
    static int _width;
    static bool _loading;

    /// <summary>A file's first page has been drawn.</summary>
    public static event EventHandler<string>? Arrived;

    public static Bitmap? Of(string path) => Pictures.GetValueOrDefault(path);

    /// <summary>A file's tile is on screen without its first page: it is drawn soon, <paramref name="width"/> pixels wide.</summary>
    public static void Want(string path, int width)
    {
        if (Pictures.ContainsKey(path) || Wanted.Contains(path, StringComparer.OrdinalIgnoreCase)) return;
        Wanted.Add(path);
        _width = Math.Max(_width, width);
        _ = LoadAsync();
    }

    /// <summary>
    /// Draws the pages asked for, one at a time off the UI thread and only once the window has nothing else to do:
    /// rendering while it opens would compete with it for the processor.
    /// </summary>
    static async Task LoadAsync()
    {
        if (_loading) return;
        _loading = true;
        try
        {
            await WhenIdle();
            while (Wanted.Count > 0)
            {
                string path = Wanted[^1];
                Wanted.RemoveAt(Wanted.Count - 1);
                if (Pictures.ContainsKey(path)) continue;
                Pictures[path] = null;
                if (Core.IO.FileKinds.Of(path) != Core.IO.FileKind.Pdf || !File.Exists(path)) continue;
                int width = _width;
                try
                {
                    // The first PDF opened also loads Windows' PDF engine, which would hold up the window.
                    Pictures[path] = await Task.Run(async () =>
                    {
                        using var preview = await Core.Rendering.PdfPreview.OpenAsync(path);
                        return await preview.RenderGdiAsync(0, width);
                    });
                    Arrived?.Invoke(null, path);
                }
                catch (Core.ToolException) { }
            }
        }
        finally { _loading = false; }
    }

    /// <summary>Completes the next time the app has no messages waiting, such as input or painting.</summary>
    static Task WhenIdle()
    {
        var idle = new TaskCompletionSource();
        void OnIdle(object? sender, EventArgs e)
        {
            Application.Idle -= OnIdle;
            idle.TrySetResult();
        }
        Application.Idle += OnIdle;
        return idle.Task;
    }
}
