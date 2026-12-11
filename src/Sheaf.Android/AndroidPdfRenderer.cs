using Android.Graphics;
using Android.OS;
using Sheaf.Core;
using Sheaf.Core.Scanning;
using Sheaf.Core.Services;
using SkiaSharp;
using AndroidPdf = Android.Graphics.Pdf.PdfRenderer;

namespace Sheaf.Android;

/// <summary>Draws PDF pages with the renderer built into Android (android.graphics.pdf), so the app ships none of its own.</summary>
public sealed class AndroidPdfRenderer : IPdfRenderer
{
    public Task<IPdfPages> OpenAsync(string path, string? password)
    {
        string name = System.IO.Path.GetFileName(path);
        // Android's renderer can't open a PDF that needs a password.
        if (password is not null) throw new PasswordException($"“{name}” is locked with a password. Locked PDFs can’t be opened on Android yet.");
        ParcelFileDescriptor? descriptor = null;
        try
        {
            descriptor = ParcelFileDescriptor.Open(new Java.IO.File(path), ParcelFileMode.ReadOnly)
                ?? throw new ToolException($"“{name}” can’t be read.");
            return Task.FromResult<IPdfPages>(new Pages(descriptor, new AndroidPdf(descriptor)));
        }
        catch (Java.Lang.SecurityException ex)
        {
            descriptor?.Close();
            throw new PasswordException($"“{name}” is locked with a password. Locked PDFs can’t be opened on Android yet.", ex);
        }
        catch (Java.IO.IOException ex)
        {
            descriptor?.Close();
            throw new ToolException($"“{name}” can’t be read. It may be damaged or not a PDF.", ex);
        }
    }

    /// <remarks>
    /// Android's renderer allows one open page at a time, isn't thread-safe, and throws if it is closed while a page is
    /// open, so every call takes the same lock: page sizes asked for on the UI thread, renders on a worker, and closing.
    /// </remarks>
    sealed class Pages(ParcelFileDescriptor descriptor, AndroidPdf renderer) : IPdfPages
    {
        readonly Lock _lock = new();
        bool _closed;

        public int PageCount { get; } = renderer.PageCount;

        public System.Drawing.SizeF PageSize(int index)
        {
            lock (_lock)
            {
                ObjectDisposedException.ThrowIf(_closed, this);
                return WithPage(index, page => new System.Drawing.SizeF(page.Width, page.Height));
            }
        }

        /// <summary>
        /// Opens a page, uses it and closes it. Disposing the .NET wrapper only lets go of the reference: the page stays
        /// open until Java collects it, and the renderer refuses the next page (and closing) until then.
        /// </summary>
        T WithPage<T>(int index, Func<AndroidPdf.Page, T> use)
        {
            AndroidPdf.Page page = renderer.OpenPage(index);
            try
            {
                return use(page);
            }
            finally
            {
                page.Close();
                page.Dispose();
            }
        }

        public Task<SKBitmap> RenderAsync(int index, int widthPixels, CancellationToken cancel)
        {
            lock (_lock) return Task.FromResult(Render(index, widthPixels, cancel));
        }

        SKBitmap Render(int index, int widthPixels, CancellationToken cancel)
        {
            cancel.ThrowIfCancellationRequested();
            ObjectDisposedException.ThrowIf(_closed, this);
            return WithPage(index, page => Render(page, widthPixels));
        }

        static SKBitmap Render(AndroidPdf.Page page, int widthPixels)
        {
            int width = Math.Max(1, widthPixels), height = Math.Max(1, (int)Math.Round(width * page.Height / (double)Math.Max(1, page.Width)));
            using Bitmap bitmap = Bitmap.CreateBitmap(width, height, Bitmap.Config.Argb8888!)!;
            // The renderer draws on what is there: pages are white paper unless they paint their own.
            bitmap.EraseColor(Color.White.ToArgb());
            page.Render(bitmap, null, null, global::Android.Graphics.Pdf.PdfRenderMode.ForDisplay);
            var pixels = new int[width * height];
            bitmap.GetPixels(pixels, 0, width, 0, 0, width, height);
            return new Pixels(width, height, pixels).ToSkia();
        }

        public void Dispose()
        {
            lock (_lock)
            {
                if (_closed) return;
                _closed = true;
                renderer.Close();
                descriptor.Close();
            }
        }
    }
}
