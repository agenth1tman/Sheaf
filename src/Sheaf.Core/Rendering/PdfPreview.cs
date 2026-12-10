using System.Drawing;
using Sheaf.Core.Services;
using SkiaSharp;

namespace Sheaf.Core.Rendering;

public enum PageImageFormat { Jpeg, Png }

/// <summary>
/// An open PDF whose pages can be drawn, with the platform's own PDF engine (<see cref="PlatformServices.Pdf"/>).
/// One instance keeps the file open; renders are serialized because the engines draw one page at a time anyway.
/// </summary>
public sealed class PdfPreview : IDisposable
{
    readonly IPdfPages _pages;
    readonly SemaphoreSlim _gate = new(1, 1);
    bool _closed;

    PdfPreview(string path, IPdfPages pages)
    {
        Path = path;
        _pages = pages;
    }

    public string Path { get; }

    public int PageCount => _pages.PageCount;

    public static async Task<PdfPreview> OpenAsync(string path, string? password = null) =>
        new(path, await PlatformServices.Pdf.OpenAsync(path, password).ConfigureAwait(false));

    /// <summary>Page size in points as it is displayed, with the page's own rotation applied.</summary>
    public SizeF GetPageSize(int index)
    {
        ObjectDisposedException.ThrowIf(_closed, this);
        return _pages.PageSize(index);
    }

    public IReadOnlyList<SizeF> GetPageSizes() => [.. Enumerable.Range(0, PageCount).Select(GetPageSize)];

    public async Task<SKBitmap> RenderAsync(int index, int widthPixels, CancellationToken cancel = default)
    {
        await _gate.WaitAsync(cancel).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_closed, this);
            return await _pages.RenderAsync(index, widthPixels, cancel).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task SaveImageAsync(int index, string path, PageImageFormat format, int dpi, CancellationToken cancel = default)
    {
        SizeF points = GetPageSize(index);
        using SKBitmap page = await RenderAsync(index, (int)Math.Max(1, Math.Round(points.Width / 72f * dpi)), cancel).ConfigureAwait(false);
        byte[] image = format == PageImageFormat.Png ? Pictures.Png(page) : Pictures.Jpeg(page, 90);
        await File.WriteAllBytesAsync(path, image, cancel).ConfigureAwait(false);
    }

    /// <summary>
    /// Lets go of the file once the page being drawn (if any) is done, so it can be saved over. Drawing after that
    /// throws <see cref="ObjectDisposedException"/>.
    /// </summary>
    public async Task CloseWhenIdleAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_closed) return;
            _closed = true;
            _pages.Dispose();
        }
        finally
        {
            _gate.Release();
        }
    }

    public void Dispose()
    {
        _gate.Dispose();
        if (!_closed) _pages.Dispose();
        _closed = true;
    }
}
