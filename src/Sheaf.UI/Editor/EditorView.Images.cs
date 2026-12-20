using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Sheaf.Core;
using Sheaf.Core.Editing;
using Sheaf.Shared.Editing;
using Sheaf.UI.Theme;

namespace Sheaf.UI.Editor;

/// <summary>
/// Pictures as documents, and pages out as pictures: a PNG or JPEG opened to draw on, or a blank image; saving it as a
/// picture (never over the one it came from without asking: the first save asks where), as a PDF; and any document's
/// pages exported as PNGs or JPEGs.
/// </summary>
public partial class EditorView
{
    static readonly FilePickerFileType PngType = new("PNG picture") { Patterns = ["*.png"], MimeTypes = ["image/png"] };
    static readonly FilePickerFileType JpegType = new("JPEG picture") { Patterns = ["*.jpg", "*.jpeg"], MimeTypes = ["image/jpeg"] };
    static readonly FilePickerFileType PdfType = new("PDF") { Patterns = ["*.pdf"], MimeTypes = ["application/pdf"] };

    // An image document: the picture it came from (none for a blank one), what its saves are called, and where they
    // go once asked (the picture file picked, which a save writes again).
    bool _isImage;
    string? _picture;
    string _imageName = "Untitled image";
    IStorageFile? _imageFile;

    /// <summary>Whether the document open is a picture (or a blank image) rather than a PDF.</summary>
    public bool IsImage => _isImage;

    /// <summary>
    /// Opens a picture to draw on (or, with no <paramref name="picture"/>, a blank image of <paramref name="blank"/>'s
    /// size and background): one page the picture's size, the picture on it as an object.
    /// </summary>
    public async Task OpenImageAsync(string? picture, (int Width, int Height, int Background)? blank = null)
    {
        _path = null;
        _notebook = false;
        _isImage = true;
        _picture = picture;
        _imageFile = null;
        _imageName = picture is null ? "Untitled image" : Path.GetFileNameWithoutExtension(picture) + " (edited)";
        TitleText.Text = picture is null ? "Untitled image" : Path.GetFileNameWithoutExtension(picture);
        FitDocBar();
        Message.Text = "Opening…";
        Message.IsVisible = true;
        try
        {
            string folder = _workFolder;
            var size = blank ?? (1920, 1080, ImageDocuments.White);
            EditDocument document = await Task.Run(async () => picture is null
                ? ImageDocuments.Blank(size.Width, size.Height, size.Background, folder)
                : ImageDocuments.FromPicture(await File.ReadAllBytesAsync(picture), folder));
            _document = document;
            _images = new PageImages(source => _document!.Sources[source]);
            Canvas.Load(document, _images);
            Canvas.ShowNextSheet = false;
            _handwriting = new HandwritingWork();
            _finder.ReadAhead(document);
            Message.IsVisible = false;
            if (picture is not null) History.Remember(picture);
            ActivityLog.Write(picture is null
                ? $"Started a blank image of {size.Width} × {size.Height} pixels in the Avalonia app"
                : $"Opened the picture {picture} in the Avalonia app");
            Canvas.Focus();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ToolException)
        {
            ActivityLog.Error($"opening {picture ?? "a blank image"}", ex);
            Message.Text = ex is ToolException ? ex.Message : $"Sheaf couldn’t open this picture. {ex.Message}";
        }
        UpdateState();
        ShowZoom();
    }

    /// <summary>The Export menu: an image as PNG, JPEG or PDF; a PDF's pages as PNGs or JPEGs.</summary>
    List<MenuChoice> ExportChoices() => _isImage
        ?
        [
            new("Save as PNG…", "image", false, () => _ = SaveImageAsync(ask: true, jpeg: false)),
            new("Save as JPEG…", "image", false, () => _ = SaveImageAsync(ask: true, jpeg: true)),
            new("Export as PDF…", "file", false, () => _ = ExportPdfAsync()),
        ]
        :
        [
            new("Export Pages as PNG…", "image", false, () => _ = ExportPagesAsync(jpeg: false)),
            new("Export Pages as JPEG…", "image", false, () => _ = ExportPagesAsync(jpeg: true)),
        ];

    /// <summary>
    /// Saves an image document as a picture: where it was saved last, or (the first time, or when <paramref name="ask"/>)
    /// where the person picks; PNG keeps see-through parts, JPEG puts white behind them. More than one page goes out as
    /// numbered pictures in a folder.
    /// </summary>
    async Task<bool> SaveImageAsync(bool ask, bool? jpeg = null)
    {
        if (_document is null || _saving || _picking || TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage) return false;
        if (_document.Pages.Count > 1) return await ExportPagesAsync(jpeg ?? false);
        IStorageFile? file = ask ? null : _imageFile;
        if (file is null)
        {
            bool asJpeg = jpeg ?? (_picture is not null && ImageDocuments.IsJpeg(_picture));
            // One picker at a time (see SaveNewPdfAsync).
            _picking = true;
            try
            {
                file = await Pickers.SaveFileAsync(storage, new FilePickerSaveOptions
                {
                    Title = asJpeg ? "Save as JPEG" : "Save as PNG",
                    SuggestedFileName = _imageName + (asJpeg ? ".jpg" : ".png"),
                    DefaultExtension = asJpeg ? "jpg" : "png",
                    FileTypeChoices = asJpeg ? [JpegType, PngType] : [PngType, JpegType],
                    ShowOverwritePrompt = true,
                });
            }
            finally { _picking = false; }
            if (file is null) return false;
        }
        HideTextEditor();
        bool toJpeg = ImageDocuments.IsJpeg(file.Name);
        long state = _versions.State;
        PageEntry page = _document.Clone().Pages[0];
        _saving = true;
        UpdateState();
        try
        {
            // Drawn, encoded and written on a worker (writing a big picture took about 8 ms on the UI thread).
            await Task.Run(() => WriteAsync(file, ImageDocuments.Export(page, toJpeg)));
            _imageFile = file;
            _imageName = Path.GetFileNameWithoutExtension(file.Name);
            TitleText.Text = _imageName;
            FitDocBar();
            _versions.SavedState = state;
            if (file.TryGetLocalPath() is { } local) History.Remember(local);
            ActivityLog.Write($"Saved the image as {file.Name}");
            Tell($"Saved {file.Name}.");
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or NotSupportedException)
        {
            ActivityLog.Error($"saving the image as {file.Name}", ex);
            Tell($"Couldn’t save {file.Name}. {ex.Message}");
            return false;
        }
        finally
        {
            _saving = false;
            UpdateState();
        }
    }

    /// <summary>Saves an image document as a PDF too (kept editable in Sheaf), and goes on editing the image.</summary>
    async Task ExportPdfAsync()
    {
        if (_document is null || _saving || TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage) return;
        IStorageFile? file = await Pickers.SaveFileAsync(storage, new FilePickerSaveOptions
        {
            Title = "Export as PDF",
            SuggestedFileName = _imageName + ".pdf",
            DefaultExtension = "pdf",
            FileTypeChoices = [PdfType],
            ShowOverwritePrompt = true,
        });
        if (file is null) return;
        HideTextEditor();
        EditDocument snapshot = _document.Clone();
        string temp = Path.Combine(_workFolder, $"export-{Guid.NewGuid():N}.pdf");
        _saving = true;
        UpdateState();
        try
        {
            await Task.Run(async () =>
            {
                DocumentStore.Save(snapshot, temp, keepEditable: true);
                await WriteAsync(file, await File.ReadAllBytesAsync(temp));
            });
            if (file.TryGetLocalPath() is { } local) History.Remember(local);
            ActivityLog.Write($"Exported the image as the PDF {file.Name}");
            Tell($"Saved {file.Name}.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or NotSupportedException or ToolException)
        {
            ActivityLog.Error($"exporting {file.Name}", ex);
            Tell($"Couldn’t save {file.Name}. {ex.Message}");
        }
        finally
        {
            DocumentSaving.TryDelete(temp);
            _saving = false;
            UpdateState();
        }
    }

    /// <summary>
    /// Exports every page as a picture: an image document's pages at their own size, a PDF's at 200 dpi as any reader
    /// would show it (flattened). One page goes to the file picked; several, numbered, to the folder picked.
    /// </summary>
    async Task<bool> ExportPagesAsync(bool jpeg)
    {
        if (_document is null || _saving || TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage) return false;
        string baseName = _isImage ? _imageName : TitleText.Text ?? "Pages";
        int count = _document.Pages.Count;
        IStorageFile? single = null;
        IStorageFolder? folder = null;
        if (count == 1)
        {
            single = await Pickers.SaveFileAsync(storage, new FilePickerSaveOptions
            {
                Title = jpeg ? "Export as JPEG" : "Export as PNG",
                SuggestedFileName = ImageDocuments.NumberedName(baseName, 0, 1, jpeg),
                DefaultExtension = jpeg ? "jpg" : "png",
                FileTypeChoices = [jpeg ? JpegType : PngType],
                ShowOverwritePrompt = true,
            });
            if (single is null) return false;
        }
        else
        {
            if (!storage.CanPickFolder) return false;
            folder = await Pickers.FolderAsync(storage, new FolderPickerOpenOptions { Title = $"Export {count} Pages to a Folder", AllowMultiple = false });
            if (folder is null) return false;
        }
        HideTextEditor();
        EditDocument snapshot = _document.Clone();
        string temp = Path.Combine(_workFolder, $"export-{Guid.NewGuid():N}.pdf");
        _saving = true;
        UpdateState();
        int written = 0;
        try
        {
            async Task Write(int index, int total, byte[] bytes)
            {
                string name = ImageDocuments.NumberedName(baseName, index, total, jpeg);
                IStorageFile target = single ?? await folder!.CreateFileAsync(name) ?? throw new IOException($"Couldn’t make {name} there.");
                await Task.Run(() => WriteAsync(target, bytes));
                written++;
                if (total > 1) Tell($"Exported {written} of {total}…", stay: true);
            }
            if (_isImage)
            {
                for (int i = 0; i < snapshot.Pages.Count; i++)
                {
                    PageEntry page = snapshot.Pages[i];
                    byte[] bytes = await Task.Run(() => ImageDocuments.Export(page, jpeg));
                    await Write(i, snapshot.Pages.Count, bytes);
                }
            }
            else
            {
                await Task.Run(() => DocumentStore.Save(snapshot, temp, keepEditable: false));
                // From a worker: opening the PDF to draw it held the screen's thread about 12 ms before its first wait.
                await Task.Run(() => ImageDocuments.ExportPagesAsync(temp, jpeg, (index, total, bytes) => Dispatcher.UIThread.InvokeAsync(() => Write(index, total, bytes))));
            }
            ActivityLog.Write($"Exported {Words.Count(written, "picture", "pictures")} ({(jpeg ? "JPEG" : "PNG")})");
            Tell(written == 1 ? $"Exported {single?.Name}." : $"Exported {written} pictures to {folder?.Name}.");
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or NotSupportedException or ToolException)
        {
            ActivityLog.Error("exporting pages as pictures", ex);
            Tell($"Couldn’t export the pages. {ex.Message}");
            return false;
        }
        finally
        {
            DocumentSaving.TryDelete(temp);
            _saving = false;
            UpdateState();
        }
    }

    /// <summary>Writes bytes into a file picked (on Android, a content link rather than a path).</summary>
    static async Task WriteAsync(IStorageFile file, byte[] bytes)
    {
        await using Stream target = await file.OpenWriteAsync();
        if (target.CanSeek) target.SetLength(0);
        await target.WriteAsync(bytes);
    }

    /// <summary>
    /// Closing an image with changes not saved as a picture: asks Save, Don't Save or Cancel. False when closing
    /// should stop.
    /// </summary>
    async Task<bool> SettleImageAsync()
    {
        if (!_isImage || _document is null || !_versions.IsDirty) return true;
        if (Prompt is null) return true;
        bool? answer = await Prompt.ChooseAsync("Save Your Changes?", _imageFile is null
            ? "This picture’s changes haven’t been saved. Sheaf saves it as a new picture, leaving the one you opened as it was."
            : $"Save the changes to {_imageFile.Name}?", "Save", "Don’t Save");
        return answer switch
        {
            true => await SaveImageAsync(ask: false),
            false => true,
            null => false,
        };
    }

    // A word under the top bar: grows in on a spring, stays a few seconds, fades (only fades with reduced motion).
    SpringMotion? _notice;
    readonly DispatcherTimer _noticeTimer = new() { Interval = TimeSpan.FromSeconds(3.5) };

    void Tell(string text, bool stay = false)
    {
        NoticeText.Text = text;
        if (_notice is null)
        {
            _noticeTimer.Tick += (_, _) =>
            {
                _noticeTimer.Stop();
                if (_notice is not null) _notice.Target = 0;
            };
            _notice = new SpringMotion(Notice, MotionTokens.Settle, shown =>
            {
                Notice.Opacity = Math.Clamp(shown, 0, 1);
                Notice.RenderTransform = new TranslateTransform(0, -10 * (1 - shown));
                Notice.IsVisible = shown > 0.01;
                Frost.InvalidateVisual();
            });
            // Something chosen while the notice shows (a signature put down after "tap the page to sign"): it moves
            // below the bar, as it would have come there.
            SelectionBar.PropertyChanged += (_, e) => { if (e.Property == IsVisibleProperty) PlaceNotice(); };
            // A capsule while it is one line; wrapped (a narrow screen, large text) its ends would bite into the words, so
            // it takes the cards' corners.
            Notice.SizeChanged += (_, e) => Notice.Classes.Set("capsule", e.NewSize.Height < 60);
        }
        PlaceNotice();
        Notice.IsVisible = true;
        _notice.Target = 1;
        _noticeTimer.Stop();
        if (!stay) _noticeTimer.Start();
    }

    /// <summary>Below the selection bar when it shows, rather than over its buttons.</summary>
    void PlaceNotice() => Notice.Margin = new Thickness(16, SelectionBar.IsVisible ? 136 : 78, 16, 0);
}
