using System.Drawing;
using System.Text.Json;
using System.Text.Json.Nodes;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;
using Sheaf.Core.Editing;
using Sheaf.Core.Pdf;

namespace Sheaf.Core.Notes;

/// <summary>A notebook as the library lists it.</summary>
public sealed record NotebookInfo(string Path, string Title, int Cover, int Pages, DateTime Modified);

/// <summary>
/// Notebooks are ordinary PDFs kept in a library folder, with their cover, last page and sections stored inside
/// (<see cref="NotebookMeta"/>), so they open in any app and Sheaf keeps them editable.
/// </summary>
public static class Notebooks
{
    /// <summary>Cover colours to choose from, the first the usual one.</summary>
    public static IReadOnlyList<(string Name, int Argb)> Covers { get; } =
    [
        ("Blue", unchecked((int)0xFF3E63DD)), ("Teal", unchecked((int)0xFF12A594)), ("Green", unchecked((int)0xFF30A46C)), ("Amber", unchecked((int)0xFFE09A00)),
        ("Orange", unchecked((int)0xFFE5641F)), ("Red", unchecked((int)0xFFDC3E42)), ("Pink", unchecked((int)0xFFD6409F)), ("Purple", unchecked((int)0xFF8E4EC6)),
        ("Graphite", unchecked((int)0xFF4B4F58)), ("Sand", unchecked((int)0xFFB59F7B)),
    ];

    /// <summary>
    /// Reads a notebook's title, cover and page count without opening it for editing. A PDF that isn't one of
    /// Sheaf's notebooks (dropped into the folder) lists with its file name and the usual cover.
    /// </summary>
    public static NotebookInfo ReadInfo(string path)
    {
        var file = new FileInfo(path);
        string title = System.IO.Path.GetFileNameWithoutExtension(path);
        int cover = Covers[0].Argb, pages = 0;
        try
        {
            using PdfDocument pdf = PdfReader.Open(path, PdfDocumentOpenMode.Import);
            pages = pdf.PageCount;
            if (pdf.Internals.Catalog.Elements.GetString("/SheafNotebook") is { Length: > 0 } json)
            {
                // A notebook's own title can have what a file name can't, such as a colon.
                if (!string.IsNullOrWhiteSpace(pdf.Info.Title)) title = pdf.Info.Title.Trim();
                using JsonDocument stored = JsonDocument.Parse(json);
                if (stored.RootElement.TryGetProperty("Cover", out JsonElement value) && value.TryGetInt32(out int argb) && argb != 0) cover = argb;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or PdfReaderException)
        {
            // Listed all the same: opening it says what's wrong.
        }
        return new NotebookInfo(path, title, cover, pages, file.LastWriteTime);
    }

    /// <summary>Makes a new notebook of one blank page in <paramref name="folder"/> and returns its path.</summary>
    public static string Create(string folder, string title, int cover, SizeF pageSize, int paperColour, PaperStyle paper, string workFolder)
    {
        Directory.CreateDirectory(folder);
        string path = UniquePath(folder, title);
        EditDocument document = DocumentStore.CreateBlank(workFolder, pageSize.Width, pageSize.Height);
        PageEntry first = document.Pages[0];
        first.Background = paperColour;
        first.Paper = paper;
        document.Title = title.Trim();
        document.Notebook = new NotebookMeta { Cover = cover };
        DocumentStore.Save(document, path, keepEditable: true);
        return path;
    }

    /// <summary>
    /// Changes a closed notebook's title or cover in place. Nothing else in the file changes, so what Sheaf
    /// stored for editing stays as it was.
    /// </summary>
    public static void SetDetails(string path, string? title = null, int? cover = null)
    {
        using (PdfDocument pdf = PdfFiles.OpenForModify(path))
        {
            if (title is not null) pdf.Info.Title = title.Trim();
            if (cover is { } argb)
            {
                var catalog = pdf.Internals.Catalog.Elements;
                // Whatever else is stored there stays as it is, without knowing its shape.
                var details = new JsonObject();
                if (catalog.GetString("/SheafNotebook") is { Length: > 0 } json)
                {
                    try { details = JsonNode.Parse(json) as JsonObject ?? details; }
                    catch (JsonException) { }
                }
                details["Cover"] = argb;
                catalog.SetString("/SheafNotebook", details.ToJsonString());
            }
            PdfFiles.Save(pdf, path);
        }
    }

    /// <summary>A file name made from a title: characters Windows doesn't allow in names are left out.</summary>
    public static string FileName(string title)
    {
        var invalid = System.IO.Path.GetInvalidFileNameChars();
        string name = new string([.. title.Trim().Where(c => !invalid.Contains(c))]).Trim().TrimEnd('.');
        return name.Length == 0 ? "Notebook" : name;
    }

    /// <summary>The path for a new notebook or shelf named <paramref name="title"/>: "Physics", then "Physics (2)" if that's taken.</summary>
    public static string UniquePath(string folder, string title, string extension = ".pdf")
    {
        string name = FileName(title);
        string path = System.IO.Path.Combine(folder, name + extension);
        for (int i = 2; File.Exists(path) || Directory.Exists(path); i++) path = System.IO.Path.Combine(folder, $"{name} ({i}){extension}");
        return path;
    }
}
