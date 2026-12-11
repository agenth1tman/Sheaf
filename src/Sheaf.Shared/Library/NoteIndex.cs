using System.Text.Json;
using Sheaf.Core.Editing;

namespace Sheaf.Shared;

/// <summary>A page of a notebook that has the words searched for, and the words around them.</summary>
public sealed record NoteHit(string Path, string Notebook, int Page, string Snippet);

/// <summary>
/// The text of every notebook in the library, page by page, for searching from Home: the file's own text, text
/// boxes, and handwriting (which Sheaf saves as hidden text under the ink). Kept in notebook-index.json and read
/// again only for notebooks that changed since.
/// </summary>
public static partial class NoteIndex
{
    sealed class Entry
    {
        public DateTime Written { get; set; }
        public long Length { get; set; }
        public List<string> Pages { get; set; } = [];
    }

    // Written by generated code rather than found by reflection, so the Android app can be trimmed.
    [System.Text.Json.Serialization.JsonSerializable(typeof(Dictionary<string, Entry>))]
    sealed partial class IndexJson : System.Text.Json.Serialization.JsonSerializerContext;

    static readonly SemaphoreSlim Busy = new(1, 1);
    static Dictionary<string, Entry>? _entries;

    static string IndexFile => Path.Combine(AppPaths.DataFolder, "notebook-index.json");

    /// <summary>Brings the index up to date with the library (off the UI thread) and searches it.</summary>
    public static async Task<List<NoteHit>> SearchAsync(string root, string query, CancellationToken cancel)
    {
        string phrase = query.Trim();
        if (phrase.Length < 2) return [];
        await Busy.WaitAsync(cancel);
        try
        {
            return await Task.Run(() =>
            {
                Dictionary<string, Entry> entries = _entries ??= Load();
                var files = NotebookFiles(root);
                bool changed = false;
                foreach (string path in files)
                {
                    cancel.ThrowIfCancellationRequested();
                    var file = new FileInfo(path);
                    if (entries.TryGetValue(path, out Entry? known) && known.Written == file.LastWriteTimeUtc && known.Length == file.Length) continue;
                    try
                    {
                        entries[path] = new Entry { Written = file.LastWriteTimeUtc, Length = file.Length, Pages = [.. Finders.ReadWords(path, cancel).Select(words => string.Join(" ", words.Select(word => word.Text)))] };
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        // A file that can't be read (locked, damaged) is left out until it changes.
                        entries[path] = new Entry { Written = file.LastWriteTimeUtc, Length = file.Length };
                    }
                    changed = true;
                }
                foreach (string gone in entries.Keys.Where(path => !files.Contains(path)).ToList())
                {
                    entries.Remove(gone);
                    changed = true;
                }
                if (changed) Save(entries);
                return Find(entries, phrase);
            }, cancel);
        }
        finally { Busy.Release(); }
    }

    static HashSet<string> NotebookFiles(string root)
    {
        var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string folder in new[] { root }.Concat(NotebookLibrary.Shelves(root)))
        {
            try { if (Directory.Exists(folder)) files.UnionWith(Directory.GetFiles(folder, "*.pdf")); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        return files;
    }

    static List<NoteHit> Find(Dictionary<string, Entry> entries, string phrase)
    {
        var hits = new List<NoteHit>();
        var titles = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (path, entry) in entries.OrderByDescending(pair => pair.Value.Written))
            for (int page = 0; page < entry.Pages.Count; page++)
            {
                string text = entry.Pages[page];
                int at = text.IndexOf(phrase, StringComparison.CurrentCultureIgnoreCase);
                if (at < 0) continue;
                if (!titles.TryGetValue(path, out string? title)) titles[path] = title = Core.Notes.Notebooks.ReadInfo(path).Title;
                hits.Add(new NoteHit(path, title, page, Snippet(text, at, phrase.Length)));
            }
        return hits;
    }

    /// <summary>The words around a match, cut at word breaks: "…which the internal energy of a system…".</summary>
    static string Snippet(string text, int at, int length)
    {
        int start = Math.Max(0, at - 40), end = Math.Min(text.Length, at + length + 60);
        if (start > 0 && text.IndexOf(' ', start) is int space and >= 0 && space < at) start = space + 1;
        if (end < text.Length && text.LastIndexOf(' ', end) is int last && last > at + length) end = last;
        return (start > 0 ? "…" : "") + text[start..end].Trim() + (end < text.Length ? "…" : "");
    }

    static Dictionary<string, Entry> Load()
    {
        try
        {
            if (File.Exists(IndexFile) && JsonSerializer.Deserialize(File.ReadAllText(IndexFile), IndexJson.Default.DictionaryStringEntry) is { } stored)
                return new Dictionary<string, Entry>(stored, StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException) { }
        return new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
    }

    static void Save(Dictionary<string, Entry> entries)
    {
        try { File.WriteAllText(IndexFile, JsonSerializer.Serialize(entries, IndexJson.Default.DictionaryStringEntry)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { ActivityLog.Error("saving the notebook index", ex); }
    }
}
