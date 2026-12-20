using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using Sheaf.Core.Services;
using SkiaSharp;

namespace Sheaf.UI.Controls;

/// <summary>
/// A file's first page (or a picture), small, as Home's Recent cards show it: a white sheet with a hairline edge, the page drawn
/// into it from the top once the platform's PDF engine has drawn it (off the UI thread, one file at a time, kept for
/// as long as the file isn't changed). Until then, and for files that can't be drawn, the sheet stays plain.
/// </summary>
public sealed class PageThumb : Control
{
    public static readonly StyledProperty<string?> PathProperty = AvaloniaProperty.Register<PageThumb, string?>(nameof(Path));

    static readonly Dictionary<string, Task<Bitmap?>> Drawn = [];
    static readonly SemaphoreSlim OneAtATime = new(1);
    static readonly IBrush Paper = Brushes.White;

    Bitmap? _page;

    static PageThumb()
    {
        AffectsRender<PageThumb>(PathProperty);
    }

    public string? Path
    {
        get => GetValue(PathProperty);
        set => SetValue(PathProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == PathProperty) _ = LoadAsync(Path);
    }

    async Task LoadAsync(string? path)
    {
        _page = null;
        if (path is null || !File.Exists(path)) return;
        string key = path + "|" + File.GetLastWriteTimeUtc(path).Ticks;
        if (!Drawn.TryGetValue(key, out Task<Bitmap?>? task)) Drawn[key] = task = DrawAsync(path);
        Bitmap? page = await task;
        if (Path == path)
        {
            _page = page;
            InvalidateVisual();
        }
    }

    static async Task<Bitmap?> DrawAsync(string path)
    {
        await OneAtATime.WaitAsync();
        try
        {
            return await Task.Run(async () =>
            {
                // A picture (an image document) is its own thumbnail.
                if (Sheaf.Shared.Editing.ImageDocuments.IsPicture(path))
                {
                    // Made small as it is read (and turned the way its camera says), so a big photo never sits whole in memory.
                    byte[] small = Sheaf.Core.Editing.ImageLook.Fit(await File.ReadAllBytesAsync(path), 240);
                    using SKBitmap picture = Sheaf.Core.Rendering.Pictures.Decode(small);
                    return ToBitmap(picture);
                }
                using IPdfPages pages = await PlatformServices.Pdf.OpenAsync(path, null);
                if (pages.PageCount == 0) return null;
                using SKBitmap drawn = await pages.RenderAsync(0, 240, CancellationToken.None);
                return ToBitmap(drawn);
            });
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // A file that can't be drawn (a password, damage) keeps its plain sheet; nothing to tell anyone.
            return null;
        }
        finally
        {
            OneAtATime.Release();
        }
    }

    /// <summary>A Skia picture as an Avalonia bitmap (copied, so the Skia one can go).</summary>
    internal static Bitmap ToBitmap(SKBitmap source)
    {
        using SKBitmap bgra = source.ColorType == SKColorType.Bgra8888 ? source.Copy() : source.Copy(SKColorType.Bgra8888);
        var bitmap = new WriteableBitmap(new PixelSize(bgra.Width, bgra.Height), new Vector(96, 96), PixelFormats.Bgra8888, AlphaFormat.Premul);
        using ILockedFramebuffer target = bitmap.Lock();
        int rows = bgra.Height, bytes = Math.Min(bgra.RowBytes, target.RowBytes);
        byte[] line = new byte[bytes];
        for (int y = 0; y < rows; y++)
        {
            Marshal.Copy(bgra.GetPixels() + y * bgra.RowBytes, line, 0, bytes);
            Marshal.Copy(line, 0, target.Address + y * target.RowBytes, bytes);
        }
        return bitmap;
    }

    public override void Render(DrawingContext context)
    {
        var box = new Rect(Bounds.Size);
        if (box.Width <= 0 || box.Height <= 0) return;
        double radius = Math.Min(8, box.Width / 6);
        var sheet = new RoundedRect(box, radius);
        context.DrawRectangle(Paper, null, sheet);
        if (_page is { } page)
            using (context.PushClip(sheet))
            {
                double scale = box.Width / page.Size.Width;
                context.DrawImage(page, new Rect(0, 0, page.Size.Width, Math.Min(page.Size.Height, box.Height / scale)),
                    new Rect(0, 0, box.Width, Math.Min(box.Height, page.Size.Height * scale)));
            }
        if (this.TryFindResource("Line", ActualThemeVariant, out object? line) && line is IBrush edge)
            context.DrawRectangle(null, new Pen(edge, 1), sheet.Deflate(0.5, 0.5));
    }
}
