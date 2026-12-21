using Sheaf.Core.Editing;
using Sheaf.Core.Notes;

namespace Sheaf.Shared.Editing;

/// <summary>
/// The handwriting of a document being edited: which strokes tidying as you write has already lined up, and which
/// were read last time, so a change re-reads only the lines it touched.
/// </summary>
public sealed class HandwritingWork
{
    // Strokes already tidied, or written before tidying as you write was on: left alone by it.
    readonly HashSet<Guid> _tidied = [];
    // For each page, the strokes its words were read from and where they were.
    readonly Dictionary<Guid, Dictionary<Guid, RectangleF>> _readStrokes = [];

    /// <summary>Counts everything in the document as tidied already, as when it opens or tidying is turned on.</summary>
    public void MarkTidied(EditDocument document) => MarkTidied(document.Pages.SelectMany(page => page.Objects));

    public void MarkTidied(IEnumerable<PageObject> items)
    {
        foreach (PageObject item in items) _tidied.Add(item.Id);
    }

    /// <summary>The pages with writing that tidying as you write hasn't lined up yet.</summary>
    public List<PageEntry> UntidiedPages(EditDocument document) => [.. document.Pages.Where(IsUntidied)];

    /// <summary>Whether any writing waits for tidying as you write: checked at every change, so it stops at the first.</summary>
    public bool HasUntidied(EditDocument document) => document.Pages.Any(IsUntidied);

    bool IsUntidied(PageEntry page) => HandwritingReader.Writing(page).Any(item => !_tidied.Contains(item.Id));

    /// <summary>
    /// Lines up what was written since the last tidy on these pages with what's already on its line (or sets it on
    /// the ruling), at the page's size.
    /// </summary>
    public void TidyFresh(IEnumerable<PageEntry> pages)
    {
        foreach (PageEntry page in pages)
        {
            var writing = HandwritingReader.Writing(page).ToList();
            var fresh = writing.Where(item => !_tidied.Contains(item.Id)).Select(item => item.Id).ToHashSet();
            List<PageWord> known = page.HandwritingSignature.Length > 0 ? page.Handwriting : [];
            HandwritingTidy.Tidy(writing, known, HandwritingTidy.Ruling(page), only: fresh);
            _tidied.UnionWith(fresh);
        }
    }

    /// <summary>
    /// A page's tidying, worked out away from the screen's thread: copies of its writing as it was (taken by
    /// <see cref="StartTidy"/>), tidied by <see cref="TidyPlan.Work"/> on a worker, then put onto the page by
    /// <see cref="FinishTidy"/> if the fresh strokes are still as they were.
    /// </summary>
    public sealed class TidyPlan
    {
        internal PageEntry Page { get; init; } = null!;
        internal List<PageObject> Copies { get; init; } = [];
        internal List<PageWord> Known { get; init; } = [];
        internal IReadOnlyList<float> Ruling { get; init; } = [];
        internal HashSet<Guid> Fresh { get; init; } = [];
        // Each fresh stroke as it was when copied: the object, its points (the same lists, if nothing replaced them) and its box.
        internal List<(PageObject Item, List<List<PointF>> Strokes, RectangleF Bounds)> Was { get; init; } = [];

        /// <summary>The page this tidies.</summary>
        public PageEntry Of => Page;

        /// <summary>The tidying itself, on the copies: a page full of writing takes tens of milliseconds.</summary>
        public void Work() => HandwritingTidy.Tidy(Copies, Known, Ruling, only: Fresh);
    }

    /// <summary>
    /// Copies what tidying a page needs (on the screen's thread, where the page may be read), so the work can be done
    /// on a worker: done there, it held the screen 50 to 140 ms on a full page a moment after every pause of the pen,
    /// longer on a phone. Null when nothing on the page waits.
    /// </summary>
    public TidyPlan? StartTidy(PageEntry page)
    {
        var writing = HandwritingReader.Writing(page).ToList();
        var fresh = writing.Where(item => !_tidied.Contains(item.Id)).ToList();
        if (fresh.Count == 0) return null;
        return new TidyPlan
        {
            Page = page,
            Copies = [.. writing.Select(item => item.Clone())],
            Known = page.HandwritingSignature.Length > 0 ? [.. page.Handwriting] : [],
            Ruling = HandwritingTidy.Ruling(page),
            Fresh = [.. fresh.Select(item => item.Id)],
            Was = [.. fresh.Select(item => (item, item.Strokes, item.Bounds))],
        };
    }

    /// <summary>Whether a plan's fresh strokes are on the page still, unchanged since it was made.</summary>
    public static bool StillFits(TidyPlan plan) =>
        plan.Was.All(was => ReferenceEquals(was.Item.Strokes, was.Strokes) && was.Item.Bounds == was.Bounds && plan.Page.Objects.Contains(was.Item));

    /// <summary>
    /// Puts a worked-out plan's tidied strokes onto the page (the caller has checked <see cref="StillFits"/> and kept
    /// the page for undo), and counts them as tidied.
    /// </summary>
    public void FinishTidy(TidyPlan plan)
    {
        Dictionary<Guid, PageObject> tidied = plan.Copies.Where(copy => plan.Fresh.Contains(copy.Id)).ToDictionary(copy => copy.Id);
        foreach (var (item, _, _) in plan.Was)
        {
            if (!tidied.TryGetValue(item.Id, out PageObject? copy)) continue;
            item.Strokes = copy.Strokes;
            item.Pressures = copy.Pressures;
            item.Erased = copy.Erased;
            item.Bounds = copy.Bounds;
        }
        _tidied.UnionWith(plan.Fresh);
    }

    /// <summary>The words in some writing: the page's, when read since it last changed, or read now.</summary>
    public static async Task<List<PageWord>> WordsInAsync(PageEntry page, IReadOnlyList<PageObject> writing, bool pageWords)
    {
        if (pageWords && page.Handwriting.Count > 0 && page.HandwritingSignature == HandwritingReader.Signature(page)) return page.Handwriting;
        if (!HandwritingReader.Available) return [];
        List<PageObject> copies = [.. writing.Select(item => item.Clone())];
        try { return await Task.Run(() => HandwritingReader.ReadAsync(copies)); }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or InvalidOperationException) { return []; }
    }

    /// <summary>Notes the strokes a page's words were read from, as it opens with them already read.</summary>
    public void NoteRead(PageEntry page) => _readStrokes[page.Id] = HandwritingReader.Writing(page).ToDictionary(item => item.Id, item => item.Bounds);

    /// <summary>
    /// Reads the handwriting of pages whose writing changed since it was last read, and keeps the words on the
    /// pages. A page written on again while it is read keeps its new state; it's read again next time. Stops when
    /// <paramref name="stillCurrent"/> says the document was closed or replaced. Returns whether any page got new words.
    /// </summary>
    public async Task<bool> ReadAsync(EditDocument document, Func<bool> stillCurrent)
    {
        bool changed = false;
        // Every page's fingerprint is worked out on a worker, from a copy of its list of objects: on the screen's
        // thread, the pass over a dense notebook held it 10 to 28 ms a moment after every change.
        List<PageEntry> pages = [.. document.Pages];
        List<PageObject[]> lists = [.. pages.Select(page => page.Objects.ToArray())];
        string?[] signatures = await Task.Run(() => lists.Select(HandwritingReader.TrySignature).ToArray());
        if (!stillCurrent()) return false;
        for (int i = 0; i < pages.Count; i++)
        {
            PageEntry page = pages[i];
            if (signatures[i] is not { } signature || signature == page.HandwritingSignature) continue;
            var current = HandwritingReader.Writing(page).ToList();
            // Only the lines that changed are read again: a page full of writing takes the recogniser seconds of
            // every core. The first reading of a page reads all of it.
            RectangleF? band = page.HandwritingSignature.Length > 0 && _readStrokes.TryGetValue(page.Id, out var known) ? ChangedBand(page, current, known) : null;
            List<PageObject> writing = band is { } area
                ? [.. current.Where(item => item.Bounds.Bottom >= area.Top && item.Bounds.Top <= area.Bottom).Select(item => item.Clone())]
                : [.. current.Select(item => item.Clone())];
            // Grown to the whole of every stroke read, so no word is both kept and read again.
            if (band is not null && writing.Count > 0)
                band = RectangleF.FromLTRB(0, Math.Min(band.Value.Top, writing.Min(item => item.Bounds.Top)), page.Width, Math.Max(band.Value.Bottom, writing.Max(item => item.Bounds.Bottom)));
            List<PageWord> words;
            try { words = writing.Count == 0 ? [] : await Task.Run(() => HandwritingReader.ReadAsync(writing)); }
            catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or InvalidOperationException)
            {
                ActivityLog.Error("reading handwriting", ex);
                return false;
            }
            if (!stillCurrent()) return false;
            // The page as it is now: written on meanwhile, it waits for the next reading.
            if (document.Pages.FirstOrDefault(entry => entry.Id == page.Id) is not { } now || HandwritingReader.Signature(now) != signature) continue;
            if (band is { } read)
                words = [.. now.Handwriting.Where(word => word.Bounds.Top + word.Bounds.Height / 2 is var middle && (middle < read.Top || middle > read.Bottom)), .. words];
            now.Handwriting = words;
            now.HandwritingSignature = signature;
            NoteRead(now);
            changed = true;
        }
        return changed;
    }

    /// <summary>
    /// The band of the page (its full width) where writing was added, moved, changed or erased since it was read,
    /// half a line taller at either side; null when nothing there changed.
    /// </summary>
    static RectangleF? ChangedBand(PageEntry page, List<PageObject> current, Dictionary<Guid, RectangleF> known)
    {
        var ids = current.Select(item => item.Id).ToHashSet();
        var boxes = current.Where(item => !known.TryGetValue(item.Id, out RectangleF was) || was != item.Bounds).Select(item => item.Bounds)
            .Concat(known.Where(pair => !ids.Contains(pair.Key)).Select(pair => pair.Value)).ToList();
        if (boxes.Count == 0) return null;
        float line = page.Handwriting.Count > 0 ? page.Handwriting.Select(word => word.Bounds.Height).Order().ElementAt(page.Handwriting.Count / 2) : 20;
        return RectangleF.FromLTRB(0, boxes.Min(box => box.Top) - line / 2, page.Width, boxes.Max(box => box.Bottom) + line / 2);
    }

    /// <summary>
    /// What words read from writing say, as lines of text top to bottom with words left to right, with the
    /// writing's usual word height and how many lines there are.
    /// </summary>
    public static (string Text, float WordHeight, int Lines) AsText(List<PageWord> words)
    {
        float height = words.Select(word => word.Bounds.Height).Order().ElementAt(words.Count / 2);
        var lines = new List<List<PageWord>>();
        foreach (PageWord word in words.OrderBy(word => word.Bounds.Top + word.Bounds.Height / 2))
        {
            float middle = word.Bounds.Top + word.Bounds.Height / 2;
            if (lines.LastOrDefault() is { } line && Math.Abs(line.Average(other => other.Bounds.Top + other.Bounds.Height / 2) - middle) < height * 0.6f) line.Add(word);
            else lines.Add([word]);
        }
        string text = string.Join("\n", lines.Select(line => string.Join(" ", line.OrderBy(word => word.Bounds.Left).Select(word => word.Text))));
        return (text, height, lines.Count);
    }
}
