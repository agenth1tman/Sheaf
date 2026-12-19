using System.Text.Json;
using PdfSharp.Drawing;
using PdfSharp.Pdf;
using PdfSharp.Pdf.Advanced;
using Sheaf.Core.Notes;
using Sheaf.Core.Ocr;
using Sheaf.Core.Pdf;

namespace Sheaf.Core.Editing;

/// <summary>
/// Opens PDFs for editing and saves edits. With "keep editable", Sheaf flattens its objects into each page as
/// usual (so every reader shows them) and also stores them, with a pointer to the content stream it added, so
/// the next time Sheaf opens the file it removes that stream and the objects can be moved and changed again.
/// </summary>
public static partial class DocumentStore
{
    const string ObjectsKey = "/SheafObjects";
    const string OverlayKey = "/SheafOverlay";
    // A blank page's colour and ruling: how to make it again, and the content streams that draw it.
    const string PageKey = "/SheafPage";
    const string PaperKey = "/SheafPaper";
    const int White = unchecked((int)0xFFFFFFFF);
    // In the catalog of a notebook: its cover, last page and sections.
    const string NotebookKey = "/SheafNotebook";
    // The words read from a page's handwriting, and which writing they were read from.
    const string WordsKey = "/SheafWords";
    static readonly StoreJson Json = StoreJson.Default;

    // What Sheaf stores in a PDF, as JSON written by generated code rather than found by reflection, so the Android
    // app can be trimmed and compiled ahead of time. The output is the same as before.
    [System.Text.Json.Serialization.JsonSourceGenerationOptions(IncludeFields = false, Converters = [typeof(CompactPointConverter), typeof(CompactFloatConverter)])]
    [System.Text.Json.Serialization.JsonSerializable(typeof(StoredWords))]
    [System.Text.Json.Serialization.JsonSerializable(typeof(StoredNotebook))]
    [System.Text.Json.Serialization.JsonSerializable(typeof(StoredPaper))]
    [System.Text.Json.Serialization.JsonSerializable(typeof(List<PageObject>))]
    sealed partial class StoreJson : System.Text.Json.Serialization.JsonSerializerContext;

    /// <summary>How a page's objects are written and read, for tests of what older and newer copies of Sheaf read.</summary>
    internal static System.Text.Json.Serialization.Metadata.JsonTypeInfo<List<PageObject>> ObjectsJson => Json.ListPageObject;

    /// <summary>A blank A4 document.</summary>
    public static EditDocument CreateBlank(string workFolder) => CreateBlank(workFolder, 595.28f, 841.89f);

    /// <summary>A document of one blank page of the given size in points (an image of w × h pixels is 0.75 w × 0.75 h).</summary>
    public static EditDocument CreateBlank(string workFolder, float width, float height)
    {
        Directory.CreateDirectory(workFolder);
        string basePath = Path.Combine(workFolder, "base.pdf");
        using (var document = new PdfDocument())
        {
            PdfPage page = document.AddPage();
            page.Width = XUnit.FromPoint(width);
            page.Height = XUnit.FromPoint(height);
            document.Save(basePath);
        }
        return new EditDocument
        {
            Sources = [basePath],
            // A blank page of its own, so its paper colour can be chosen like that of any blank page.
            Pages = [new PageEntry { Source = 0, SourcePage = -1, Width = width, Height = height }],
        };
    }

    /// <summary>
    /// Copies the file into <paramref name="workFolder"/> without Sheaf's own layer and without a password,
    /// and returns its pages with the objects Sheaf stored in it.
    /// </summary>
    public static EditDocument Open(string path, string workFolder, string? password)
    {
        Directory.CreateDirectory(workFolder);
        string basePath = Path.Combine(workFolder, "base.pdf");
        var document = new EditDocument { Sources = [basePath], Password = password };

        using (PdfDocument pdf = PdfFiles.OpenForModify(path, password))
        {
            for (int i = 0; i < pdf.PageCount; i++)
            {
                PdfPage page = pdf.Pages[i];
                XSize size = PageCanvas.VisualSize(page);
                document.Pages.Add(new PageEntry
                {
                    Source = 0,
                    SourcePage = i,
                    Width = (float)size.Width,
                    Height = (float)size.Height,
                    Objects = TakeStoredObjects(page),
                });
                TakeStoredPaper(page, document.Pages[^1]);
                TakeStoredWords(page, document.Pages[^1]);
            }
            document.Title = string.IsNullOrWhiteSpace(pdf.Info.Title) ? null : pdf.Info.Title;
            document.Notebook = ReadNotebook(pdf, document.Pages);
            document.Fields = FormFields.Read(pdf);
            document.FieldValues = document.Fields.ToDictionary(field => field.Name, field => field.Value);
            if (password is not null) PdfSecurity.RemoveProtection(pdf);
            PdfFiles.Save(pdf, basePath);
        }
        return document;
    }

    /// <summary>Adds another PDF as a source of pages, for inserting pages from a file.</summary>
    public static IReadOnlyList<PageEntry> AddSource(EditDocument document, string path, string workFolder)
    {
        string copy = Path.Combine(workFolder, $"source-{document.Sources.Count}.pdf");
        var entries = new List<PageEntry>();
        using (PdfDocument pdf = PdfFiles.OpenForModify(path))
        {
            int source = document.Sources.Count;
            for (int i = 0; i < pdf.PageCount; i++)
            {
                XSize size = PageCanvas.VisualSize(pdf.Pages[i]);
                entries.Add(new PageEntry { Source = source, SourcePage = i, Width = (float)size.Width, Height = (float)size.Height, Objects = TakeStoredObjects(pdf.Pages[i]) });
                TakeStoredPaper(pdf.Pages[i], entries[^1]);
                TakeStoredWords(pdf.Pages[i], entries[^1]);
            }
            PdfFiles.Save(pdf, copy);
        }
        document.Sources.Add(copy);
        return entries;
    }

    /// <summary>Writes the document to <paramref name="path"/>. Objects are flattened; with <paramref name="keepEditable"/> they are also stored.</summary>
    public static void Save(EditDocument document, string path, bool keepEditable, CancellationToken cancel = default)
    {
        var imports = new Dictionary<int, PdfDocument>();
        var images = new List<XImage>();
        try
        {
            using PdfDocument output = PdfFiles.OpenForModify(document.Sources[0]);
            List<PdfPage> pages = AssemblePages(output, document, imports);
            for (int i = 0; i < pages.Count; i++)
            {
                cancel.ThrowIfCancellationRequested();
                PageEntry entry = document.Pages[i];
                PdfPage page = pages[i];
                // Before the objects go on, so they aren't mirrored with it.
                PageOps.Mirror(page, entry.MirrorX, entry.MirrorY);
                if (entry.IsBlank) DrawPaper(page, entry, keepEditable);
                var visible = entry.Objects.Where(o => !o.Hidden).ToList();
                // Handwriting read from the page goes under it as hidden text, so any PDF app finds the words.
                bool words = entry.Handwriting.Count > 0 && entry.HandwritingSignature == HandwritingReader.Signature(entry);
                if (visible.Count > 0 || words)
                {
                    int contentsBefore = page.Contents.Elements.Count;
                    if (visible.Count > 0) images.AddRange(OverlayWriter.Draw(page, visible));
                    if (words) TextLayer.Add(page, entry.Handwriting);
                    if (keepEditable) Store(page, entry, words, contentsBefore);
                }
                page.Rotate = PageOps.NormalizeRotation(page.Rotate + entry.Rotation);
                Pack(page);
            }
            FormFields.Apply(output, document.ChangedFieldValues());
            if (document.Notebook is { } notebook) WriteNotebook(output, notebook, document.Pages, pages);
            if (document.Title is { } title)
            {
                output.Info.Title = title;
                // Readers and browsers then show the title in their tab instead of the file name.
                // Set in the dictionary itself: PDFsharp's typed ViewerPreferences fails on one a file already has.
                var catalog = output.Internals.Catalog.Elements;
                if (catalog.GetDictionary("/ViewerPreferences") is not { } preferences)
                {
                    preferences = new PdfDictionary(output);
                    catalog["/ViewerPreferences"] = preferences;
                }
                preferences.Elements.SetBoolean("/DisplayDocTitle", title.Length > 0);
            }
            if (document.Password is { } password) PdfSecurity.Protect(output, password);
            PdfFiles.Save(output, path);
        }
        finally
        {
            foreach (PdfDocument import in imports.Values) import.Dispose();
            foreach (XImage image in images) image.Dispose();
        }
    }

    /// <summary>Arranges the output's pages to match the document: originals kept in place, others imported or created.</summary>
    static List<PdfPage> AssemblePages(PdfDocument output, EditDocument document, Dictionary<int, PdfDocument> imports)
    {
        var originals = output.Pages.Cast<PdfPage>().ToList();
        var used = new HashSet<int>();
        var final = new List<PdfPage>();
        foreach (PageEntry entry in document.Pages)
        {
            PdfPage page;
            if (entry.IsBlank)
            {
                page = output.AddPage();
                page.Width = XUnit.FromPoint(entry.Width);
                page.Height = XUnit.FromPoint(entry.Height);
            }
            else if (entry.Source == 0 && used.Add(entry.SourcePage))
            {
                page = originals[entry.SourcePage];
            }
            else
            {
                if (!imports.TryGetValue(entry.Source, out PdfDocument? source))
                    imports[entry.Source] = source = PdfFiles.OpenForImport(document.Sources[entry.Source]);
                page = output.AddPage(source.Pages[entry.SourcePage]);
            }
            final.Add(page);
        }

        foreach (PdfPage page in originals.Where(page => !final.Contains(page)))
            output.Pages.Remove(page);
        for (int target = 0; target < final.Count; target++)
        {
            int current = IndexOf(output, final[target]);
            if (current != target) output.Pages.MovePage(current, target);
        }
        return final;
    }

    static int IndexOf(PdfDocument document, PdfPage page)
    {
        for (int i = 0; i < document.PageCount; i++)
            if (ReferenceEquals(document.Pages[i], page) || document.Pages[i].Reference == page.Reference) return i;
        return -1;
    }

    /// <summary>
    /// Stores the objects as compressed JSON in a stream of their own (files saved before kept it in a plain string,
    /// which still reads), with a pointer to the content stream that draws them.
    /// </summary>
    static void Store(PdfPage page, PageEntry entry, bool words, int contentsBefore)
    {
        // Every stream added: the drawing and the hidden text under handwriting.
        var added = new PdfArray(page.Owner);
        for (int i = contentsBefore; i < page.Contents.Elements.Count; i++)
            if (page.Contents.Elements[i] is PdfReference reference) added.Elements.Add(reference);
        if (added.Elements.Count > 0) page.Elements[OverlayKey] = added;
        if (words)
            page.Elements.SetString(WordsKey, JsonSerializer.Serialize(new StoredWords
            {
                Signature = entry.HandwritingSignature,
                Words = [.. entry.Handwriting.Select(word => new StoredWord { T = word.Text, X = word.Bounds.X, Y = word.Bounds.Y, W = word.Bounds.Width, H = word.Bounds.Height })],
            }, Json.StoredWords));
        byte[] json = JsonSerializer.SerializeToUtf8Bytes(entry.Objects, Json.ListPageObject);
        using var packed = new MemoryStream();
        using (var zlib = new System.IO.Compression.ZLibStream(packed, System.IO.Compression.CompressionLevel.Fastest, leaveOpen: true)) zlib.Write(json);
        var stream = new PdfDictionary(page.Owner);
        stream.CreateStream(packed.ToArray());
        stream.Elements["/Filter"] = new PdfName("/FlateDecode");
        page.Owner.Internals.AddObject(stream);
        page.Elements[ObjectsKey] = stream.Reference;
    }

    /// <summary>
    /// Compresses a page's content streams that aren't yet: the drawing Sheaf added, and any the file had plain.
    /// Handwriting and drawings shrink to about a third.
    /// </summary>
    static void Pack(PdfPage page)
    {
        foreach (PdfItem item in page.Contents.Elements)
        {
            if ((item is PdfReference reference ? reference.Value : item) is not PdfDictionary { Stream: { Length: > 0 } stream } content) continue;
            if (content.Elements.ContainsKey("/Filter")) continue;
            using var packed = new MemoryStream();
            using (var zlib = new System.IO.Compression.ZLibStream(packed, System.IO.Compression.CompressionLevel.Fastest, leaveOpen: true)) zlib.Write(stream.Value);
            stream.Value = packed.ToArray();
            content.Elements["/Filter"] = new PdfName("/FlateDecode");
        }
    }

    /// <summary>The stored objects' JSON: from their stream, or from the string files saved before used.</summary>
    static string? StoredJson(PdfPage page) => page.Elements[ObjectsKey] switch
    {
        PdfReference { Value: PdfDictionary { Stream: { } stream } } => System.Text.Encoding.UTF8.GetString(stream.UnfilteredValue),
        PdfString text => text.Value,
        _ => page.Elements.GetString(ObjectsKey),
    };

    sealed class StoredWords
    {
        public string Signature { get; set; } = "";
        public List<StoredWord> Words { get; set; } = [];
    }

    sealed class StoredWord
    {
        public string T { get; set; } = "";
        public float X { get; set; }
        public float Y { get; set; }
        public float W { get; set; }
        public float H { get; set; }
    }

    /// <summary>Reads back the words read from a page's handwriting, so they needn't be read again until it changes.</summary>
    static void TakeStoredWords(PdfPage page, PageEntry entry)
    {
        if (page.Elements.GetString(WordsKey) is not { Length: > 0 } json) return;
        page.Elements.Remove(WordsKey);
        try
        {
            if (JsonSerializer.Deserialize(json, Json.StoredWords) is not { } stored) return;
            entry.HandwritingSignature = stored.Signature;
            entry.Handwriting = [.. stored.Words.Select(word => new PageWord(word.T, new RectangleF(word.X, word.Y, word.W, word.H)))];
        }
        catch (JsonException) { }
    }

    /// <summary>A notebook's details as the file stores them: sections by page number, as page ids don't last.</summary>
    sealed class StoredNotebook
    {
        public int Cover { get; set; }
        public int LastPage { get; set; }
        public List<StoredSection> Sections { get; set; } = [];
    }

    sealed class StoredSection
    {
        public int Page { get; set; }
        public string Name { get; set; } = "";
    }

    static NotebookMeta? ReadNotebook(PdfDocument pdf, List<PageEntry> pages)
    {
        if (pdf.Internals.Catalog.Elements.GetString(NotebookKey) is not { Length: > 0 } json) return null;
        StoredNotebook? stored;
        try { stored = JsonSerializer.Deserialize(json, Json.StoredNotebook); }
        catch (JsonException) { stored = null; }
        if (stored is null) return new NotebookMeta();
        return new NotebookMeta
        {
            Cover = stored.Cover,
            LastPage = Math.Clamp(stored.LastPage, 0, Math.Max(0, pages.Count - 1)),
            Sections = [.. stored.Sections.Where(section => section.Page >= 0 && section.Page < pages.Count).Select(section => new NotebookSection(pages[section.Page].Id, section.Name))],
        };
    }

    /// <summary>Stores a notebook's details, and writes its sections as the file's bookmarks (a notebook's bookmarks are its sections).</summary>
    static void WriteNotebook(PdfDocument output, NotebookMeta notebook, List<PageEntry> entries, List<PdfPage> pages)
    {
        var sections = notebook.Sections
            .Select(section => (Index: entries.FindIndex(entry => entry.Id == section.PageId), section.Name))
            .Where(section => section.Index >= 0).OrderBy(section => section.Index).ToList();
        output.Internals.Catalog.Elements.SetString(NotebookKey, JsonSerializer.Serialize(new StoredNotebook
        {
            Cover = notebook.Cover,
            LastPage = notebook.LastPage,
            Sections = [.. sections.Select(section => new StoredSection { Page = section.Index, Name = section.Name })],
        }, Json.StoredNotebook));
        output.Outlines.Clear();
        foreach (var (index, name) in sections) output.Outlines.Add(name, pages[index], opened: true);
        output.PageMode = sections.Count > 0 ? PdfPageMode.UseOutlines : PdfPageMode.UseNone;
    }

    /// <summary>How a blank page was made, stored with it so it opens as a blank page again.</summary>
    sealed class StoredPaper
    {
        public int Background { get; set; } = White;
        public PaperStyle Paper { get; set; }
        public float PaperSpacing { get; set; }
        public int PaperLines { get; set; }
        public float Width { get; set; }
        public float Height { get; set; }
        public int Rotation { get; set; }
    }

    /// <summary>
    /// Draws a blank page's colour and ruling under everything else. With <paramref name="keepEditable"/>, also
    /// stores how, and which streams draw them, so the page opens as a blank page whose paper can still change.
    /// </summary>
    static void DrawPaper(PdfPage page, PageEntry entry, bool keepEditable)
    {
        bool coloured = entry.Background != White && entry.Background >> 24 != 0;
        IReadOnlyList<PaperMark> marks = PaperPattern.Marks(entry);
        var before = page.Contents.Elements.OfType<PdfReference>().Select(reference => reference.ObjectID).ToHashSet();
        if (coloured || marks.Count > 0)
        {
            using var gfx = XGraphics.FromPdfPage(page, XGraphicsPdfPageOptions.Prepend);
            if (coloured)
            {
                var color = System.Drawing.Color.FromArgb(entry.Background);
                gfx.DrawRectangle(new XSolidBrush(XColor.FromArgb(255, color.R, color.G, color.B)), 0, 0, entry.Width, entry.Height);
            }
            foreach (var group in marks.GroupBy(mark => (mark.Color, mark.Width, mark.Dot)))
            {
                var color = System.Drawing.Color.FromArgb(group.Key.Color);
                // A dot is a line of no length with round ends: a few bytes each, where a circle would be four curves.
                var pen = new XPen(XColor.FromArgb(color.A, color.R, color.G, color.B), group.Key.Width) { LineCap = group.Key.Dot ? XLineCap.Round : XLineCap.Flat };
                foreach (PaperMark mark in group) gfx.DrawLine(pen, mark.From.X, mark.From.Y, mark.To.X, mark.To.Y);
            }
        }
        if (!keepEditable) return;
        var added = new PdfArray(page.Owner);
        foreach (PdfReference reference in page.Contents.Elements.OfType<PdfReference>().Where(reference => !before.Contains(reference.ObjectID)))
            added.Elements.Add(reference);
        page.Elements[PaperKey] = added;
        page.Elements.SetString(PageKey, JsonSerializer.Serialize(new StoredPaper
        {
            Background = entry.Background, Paper = entry.Paper, PaperSpacing = entry.PaperSpacing, PaperLines = entry.PaperLines,
            Width = entry.Width, Height = entry.Height, Rotation = entry.Rotation,
        }, Json.StoredPaper));
    }

    /// <summary>
    /// Turns a page Sheaf saved from a blank page back into one: its paper streams come off and its colour and
    /// ruling come back as settings. A page that has gained content of its own elsewhere is left as it is.
    /// </summary>
    static void TakeStoredPaper(PdfPage page, PageEntry entry)
    {
        if (!page.Elements.ContainsKey(PageKey)) return;
        StoredPaper? stored = null;
        try { stored = JsonSerializer.Deserialize(page.Elements.GetString(PageKey), Json.StoredPaper); }
        catch (JsonException) { }
        var paper = (page.Elements.GetArray(PaperKey)?.Elements.OfType<PdfReference>() ?? []).Select(reference => reference.ObjectID).ToHashSet();
        page.Elements.Remove(PageKey);
        page.Elements.Remove(PaperKey);
        var contents = page.Contents.Elements;
        bool blank = stored is { Width: > 0, Height: > 0 } && Enumerable.Range(0, contents.Count)
            .All(i => contents[i] is PdfReference reference && paper.Contains(reference.ObjectID) || IsStateOnly(contents[i]));
        if (!blank) return;
        for (int i = contents.Count - 1; i >= 0; i--) contents.RemoveAt(i);
        entry.SourcePage = -1;
        entry.Background = stored!.Background;
        entry.Paper = stored.Paper;
        entry.PaperSpacing = stored.PaperSpacing;
        entry.PaperLines = stored.PaperLines;
        entry.Width = stored.Width;
        entry.Height = stored.Height;
        entry.Rotation = stored.Rotation;
    }

    /// <summary>A content stream that only saves or restores the graphics state ("q", "Q"), as PDFsharp adds around layers.</summary>
    static bool IsStateOnly(PdfItem item)
    {
        if ((item is PdfReference reference ? reference.Value : item) is not PdfDictionary { Stream: { } stream }) return false;
        string text = System.Text.Encoding.Latin1.GetString(stream.UnfilteredValue);
        return text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).All(token => token is "q" or "Q");
    }

    /// <summary>Reads Sheaf's stored objects from a page and removes its flattened layer and comments.</summary>
    static List<PageObject> TakeStoredObjects(PdfPage page)
    {
        if (!page.Elements.ContainsKey(ObjectsKey)) return [];
        List<PageObject> objects;
        try
        {
            objects = StoredJson(page) is { Length: > 0 } json ? JsonSerializer.Deserialize(json, Json.ListPageObject) ?? [] : [];
        }
        catch (JsonException)
        {
            return [];
        }

        // One stream (files saved before) or several: the drawing and the hidden text under handwriting.
        var overlays = page.Elements[OverlayKey] switch
        {
            PdfReference one => [one.ObjectID],
            PdfArray many => many.Elements.OfType<PdfReference>().Select(reference => reference.ObjectID).ToHashSet(),
            _ => new HashSet<PdfObjectID>(),
        };
        if (overlays.Count > 0)
        {
            var contents = page.Contents.Elements;
            for (int i = contents.Count - 1; i >= 0; i--)
                if (contents[i] is PdfReference reference && overlays.Contains(reference.ObjectID)) contents.RemoveAt(i);
        }
        page.Elements.Remove(OverlayKey);
        page.Elements.Remove(ObjectsKey);

        PdfArray? annotations = page.Elements.GetArray("/Annots");
        if (annotations is not null)
            for (int i = annotations.Elements.Count - 1; i >= 0; i--)
                if (annotations.Elements.GetDictionary(i)?.Elements.ContainsKey(OverlayWriter.AnnotationIdKey) == true)
                    annotations.Elements.RemoveAt(i);
        return objects;
    }
}
