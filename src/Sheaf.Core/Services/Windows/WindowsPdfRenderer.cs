using System.Drawing;
using System.Runtime.InteropServices;
using Sheaf.Core.Pdf;
using Sheaf.Core.Rendering;
using SkiaSharp;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;
using WinPdf = Windows.Data.Pdf;

namespace Sheaf.Core.Services;

/// <summary>Draws pages with the PDF engine built into Windows (Windows.Data.Pdf), so Sheaf ships no renderer of its own.</summary>
public sealed class WindowsPdfRenderer : IPdfRenderer
{
    const int WrongPasswordHResult = unchecked((int)0x8007052B);

    public async Task<IPdfPages> OpenAsync(string path, string? password)
    {
        string name = Path.GetFileName(path);
        FileStream file;
        try
        {
            file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw PdfFiles.Describe(ex, name);
        }

        try
        {
            IRandomAccessStream stream = file.AsRandomAccessStream();
            WinPdf.PdfDocument document = password is null
                ? await WinPdf.PdfDocument.LoadFromStreamAsync(stream).AsTask().ConfigureAwait(false)
                : await WinPdf.PdfDocument.LoadFromStreamAsync(stream, password).AsTask().ConfigureAwait(false);
            return new Pages(name, file, document);
        }
        catch (Exception ex)
        {
            await file.DisposeAsync();
            throw ex.HResult == WrongPasswordHResult
                ? PdfFiles.PasswordProblem(name, password, ex)
                : new ToolException($"“{name}” can’t be read. It may be damaged or not a PDF.", ex);
        }
    }

    sealed class Pages(string name, FileStream file, WinPdf.PdfDocument document) : IPdfPages
    {
        const float DipsPerPoint = 96f / 72f;

        public int PageCount => (int)document.PageCount;

        public SizeF PageSize(int index)
        {
            using WinPdf.PdfPage page = document.GetPage((uint)index);
            return new SizeF((float)page.Size.Width / DipsPerPoint, (float)page.Size.Height / DipsPerPoint);
        }

        public async Task<SKBitmap> RenderAsync(int index, int widthPixels, CancellationToken cancel)
        {
            using var output = new InMemoryRandomAccessStream();
            try
            {
                using WinPdf.PdfPage page = document.GetPage((uint)index);
                await page.RenderToStreamAsync(output, new WinPdf.PdfPageRenderOptions
                {
                    DestinationWidth = (uint)Math.Max(1, widthPixels),
                    BitmapEncoderId = BitmapEncoder.BmpEncoderId,
                }).AsTask(cancel).ConfigureAwait(false);
                output.Seek(0);
            }
            catch (COMException ex)
            {
                throw new ToolException($"Page {index + 1} of “{name}” can’t be drawn.", ex);
            }

            using Stream stream = output.AsStreamForRead();
            using var bytes = new MemoryStream();
            await stream.CopyToAsync(bytes, cancel).ConfigureAwait(false);
            return Pictures.Decode(bytes.ToArray());
        }

        public void Dispose() => file.Dispose();
    }
}
