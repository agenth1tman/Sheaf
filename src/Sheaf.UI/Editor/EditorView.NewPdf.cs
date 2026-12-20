using Avalonia.Controls;
using Avalonia.Platform.Storage;
using Sheaf.Core;
using Sheaf.Core.Editing;
using Sheaf.Shared.Editing;

namespace Sheaf.UI.Editor;

/// <summary>
/// A new, blank PDF (Home's New → New PDF): one plain page of the paper chosen, belonging nowhere yet. The first Save
/// asks where it goes; from then on it is a PDF like any other, saved to that file. Closed with changes never saved, it
/// asks first, as a new image does.
/// </summary>
public partial class EditorView
{
    // A new PDF never saved; and, once saved where Sheaf can't write by path (Android's own storage), the file picked.
    bool _untitledPdf, _picking;
    IStorageFile? _pdfFile;

    /// <summary>Starts a blank PDF of one page, <paramref name="width"/> × <paramref name="height"/> points.</summary>
    public async Task OpenBlankPdfAsync(float width, float height)
    {
        _path = null;
        _notebook = false;
        _isImage = false;
        _untitledPdf = true;
        _pdfFile = null;
        TitleText.Text = "Untitled PDF";
        FitDocBar();
        Message.Text = "Opening…";
        Message.IsVisible = true;
        try
        {
            string folder = _workFolder;
            EditDocument document = await Task.Run(() => BlankDocuments.Pdf(width, height, folder));
            _document = document;
            _images = new PageImages(source => _document!.Sources[source]);
            Canvas.Load(document, _images);
            // Like a notebook: writing on the sheet below the last page adds one.
            Canvas.ShowNextSheet = true;
            _handwriting = new HandwritingWork();
            _finder.ReadAhead(document);
            Message.IsVisible = false;
            ActivityLog.Write($"Started a blank PDF of {width:0} × {height:0} points in the Avalonia app");
            Canvas.Focus();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ToolException)
        {
            ActivityLog.Error("starting a blank PDF", ex);
            Message.Text = $"Sheaf couldn’t start a new PDF. {ex.Message}";
        }
        UpdateState();
        ShowZoom();
    }

    /// <summary>
    /// Saves a new PDF: where it was saved before, or (the first time) where the person picks. Where the file picked
    /// has a path the document becomes that file, opened as usual; elsewhere (Android's storage) each save writes the
    /// picked file again. False when put aside or it failed.
    /// </summary>
    async Task<bool> SaveNewPdfAsync()
    {
        if (_document is null || _saving || _picking || TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage) return false;
        IStorageFile? file = _pdfFile;
        if (file is null)
        {
            // One picker at a time: a second Save pressed while Android's slow picker came up opened another, and both
            // saved (Untitled.pdf and Untitled.pdf (1)).
            _picking = true;
            try
            {
                file = await Pickers.SaveFileAsync(storage, new FilePickerSaveOptions
                {
                    Title = "Save PDF",
                    SuggestedFileName = "Untitled.pdf",
                    DefaultExtension = "pdf",
                    FileTypeChoices = [PdfType],
                    ShowOverwritePrompt = true,
                });
            }
            finally { _picking = false; }
        }
        if (file is null) return false;
        HideTextEditor();
        long state = _versions.State;
        EditDocument snapshot = _document.Clone();
        string temp = Path.Combine(_workFolder, $"new-{Guid.NewGuid():N}.pdf");
        _saving = true;
        UpdateState();
        try
        {
            await Task.Run(async () =>
            {
                DocumentStore.Save(snapshot, temp, keepEditable: true);
                await WriteAsync(file, await File.ReadAllBytesAsync(temp));
            });
            _versions.SavedState = state;
            _untitledPdf = false;
            if (file.TryGetLocalPath() is { } local)
            {
                _path = local;
                _pdfFile = null;
                History.Remember(local);
            }
            else _pdfFile = file;
            TitleText.Text = Path.GetFileNameWithoutExtension(file.Name);
            FitDocBar();
            ActivityLog.Write($"Saved the new PDF as {file.Name}");
            Tell($"Saved {file.Name}.");
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or NotSupportedException or ToolException)
        {
            ActivityLog.Error($"saving the new PDF as {file.Name}", ex);
            Tell($"Couldn’t save {file.Name}. {ex.Message}");
            return false;
        }
        finally
        {
            DocumentSaving.TryDelete(temp);
            _saving = false;
            UpdateState();
        }
    }

    /// <summary>Whether this document is a new PDF with nowhere to save to by path (never saved, or saved into Android's storage).</summary>
    bool SavesAsNewPdf => _untitledPdf || (_path is null && _pdfFile is not null);

    /// <summary>A new PDF closed with changes never saved: Save, Don't Save, or stay. True when it may close.</summary>
    async Task<bool> SettleNewPdfAsync()
    {
        if (!SavesAsNewPdf || _document is null || !_versions.IsDirty || Prompt is null) return true;
        bool? answer = await Prompt.ChooseAsync("Save Your Changes?", _pdfFile is null
            ? "This new PDF hasn’t been saved yet. Save it to keep it."
            : $"Save the changes to {_pdfFile.Name}?", "Save", "Don’t Save");
        return answer switch
        {
            true => await SaveNewPdfAsync(),
            false => true,
            null => false,
        };
    }
}
