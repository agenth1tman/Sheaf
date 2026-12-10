using Sheaf.Core;
using Sheaf.Core.Editing;
using Sheaf.Core.Rendering;
using SkiaSharp;

namespace Sheaf.UI.Editor;

/// <summary>
/// The pages of a document's source files as the platform's PDF engine draws them, at about the width they show,
/// drawn off the UI thread and kept a while. Blank pages need none.
/// </summary>
public sealed class PageImages(Func<int, string> sourcePath) : IDisposable
{
    const int Kept = 16;
    // Widths go up in steps, so a little zooming doesn't draw the page again.
    const int Step = 160;

    readonly Dictionary<int, Task<PdfPreview>> _previews = [];
    readonly LinkedList<((int Source, int Page, int Width) Key, SKImage Image)> _images = [];
    readonly HashSet<(int, int, int)> _drawing = [];
    bool _disposed;

    /// <summary>A page finished drawing; whatever shows it draws again. Raised on the UI thread.</summary>
    public event EventHandler? Ready;

    /// <summary>
    /// The page at <paramref name="width"/> pixels or the nearest one kept while that draws (null when there is none
    /// yet). Asking starts the drawing.
    /// </summary>
    public SKImage? Get(PageEntry entry, int width)
    {
        if (entry.IsBlank || _disposed) return null;
        int wanted = Math.Max(Step, (width + Step - 1) / Step * Step);
        var key = (entry.Source, entry.SourcePage, wanted);
        SKImage? best = null;
        foreach (var (kept, image) in _images)
        {
            if (kept.Source != entry.Source || kept.Page != entry.SourcePage) continue;
            if (kept.Width == wanted) return image;
            if (best is null || Math.Abs(image.Width - wanted) < Math.Abs(best.Width - wanted)) best = image;
        }
        if (_drawing.Add(key)) _ = DrawAsync(key);
        return best;
    }

    async Task DrawAsync((int Source, int Page, int Width) key)
    {
        try
        {
            PdfPreview preview = await Preview(key.Source);
            using SKBitmap bitmap = await Task.Run(() => preview.RenderAsync(key.Page, key.Width));
            if (_disposed) return;
            _images.AddFirst((key, SKImage.FromBitmap(bitmap)));
            while (_images.Count > Kept)
            {
                _images.Last!.Value.Image.Dispose();
                _images.RemoveLast();
            }
            Ready?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex) when (ex is ToolException or ObjectDisposedException or IOException)
        {
            ActivityLog.Error($"drawing page {key.Page + 1}", ex);
        }
        finally
        {
            _drawing.Remove(key);
        }
    }

    Task<PdfPreview> Preview(int source)
    {
        if (!_previews.TryGetValue(source, out Task<PdfPreview>? preview))
            _previews[source] = preview = PdfPreview.OpenAsync(sourcePath(source));
        return preview;
    }

    public void Dispose()
    {
        _disposed = true;
        foreach (Task<PdfPreview> preview in _previews.Values)
            if (preview.IsCompletedSuccessfully) preview.Result.Dispose();
        foreach (var (_, image) in _images) image.Dispose();
        _images.Clear();
    }
}
