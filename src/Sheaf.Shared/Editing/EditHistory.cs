using System.Globalization;
using Sheaf.Core;
using Sheaf.Core.Editing;

namespace Sheaf.Shared.Editing;

/// <summary>
/// The versions of a document being edited: what undo brings back, what redo does, and which version was saved
/// last. Each version has a number (<see cref="State"/>) that every change moves on, so comparing it with
/// <see cref="SavedState"/> says whether there is anything unsaved.
/// </summary>
public sealed class EditHistory
{
    public const int Limit = 100;

    readonly List<(EditDocument Document, long State)> _undo = [];
    readonly List<(EditDocument Document, long State)> _redo = [];
    long _nextState;

    /// <summary>The number of the version shown now.</summary>
    public long State { get; private set; }

    /// <summary>The number of the version last saved.</summary>
    public long SavedState { get; set; }

    public bool IsDirty => State != SavedState;

    public bool CanUndo => _undo.Count > 0;

    public bool CanRedo => _redo.Count > 0;

    /// <summary>How many steps undo can go back: the place of the version shown in <see cref="Versions"/>.</summary>
    public int UndoCount => _undo.Count;

    /// <summary>Whether the oldest steps have been let go to stay within <see cref="Limit"/>.</summary>
    public bool IsFull => _undo.Count + _redo.Count >= Limit;

    /// <summary>
    /// Keeps <paramref name="current"/> as an undo step before it changes. Given the one <paramref name="page"/> about
    /// to change, only that page is copied and the step shares the rest with the document: copying a whole notebook
    /// full of ink for every stroke took 40 ms and 20 MB a step. Pages are changed in place, so the rule is that each
    /// change of a page comes after a step naming it (or a whole copy, the default). Each page copied is also given to
    /// the earlier steps still sharing it, in its place, as it was until now, before the page changes.
    /// (Reading handwriting updates the words kept for search without a step; steps sharing the page see them too.)
    /// </summary>
    public void Push(EditDocument current, int page = -1) =>
        Push(current, page >= 0 && page < current.Pages.Count ? [page] : null);

    /// <summary>
    /// Keeps <paramref name="current"/> as an undo step before the pages at <paramref name="pages"/> change, copying
    /// only those (every page when null), as <see cref="Push(EditDocument, int)"/> does for one.
    /// </summary>
    public void Push(EditDocument current, IReadOnlyCollection<int>? pages)
    {
        EditDocument kept = pages is null ? current.Clone() : current.CloneSharing(pages);
        var copies = new Dictionary<PageEntry, PageEntry>(ReferenceEqualityComparer.Instance);
        for (int i = 0; i < current.Pages.Count; i++)
            if (!ReferenceEquals(current.Pages[i], kept.Pages[i])) copies[current.Pages[i]] = kept.Pages[i];
        foreach (var (document, _) in _undo)
            for (int i = 0; i < document.Pages.Count; i++)
                if (copies.TryGetValue(document.Pages[i], out PageEntry? copy)) document.Pages[i] = copy;
        _undo.Add((kept, State));
        if (_undo.Count > Limit) _undo.RemoveAt(0);
        _redo.Clear();
        State = ++_nextState;
    }

    /// <summary>
    /// Keeps <paramref name="current"/> as an undo step before a change to its list of pages alone (pages moved, added,
    /// copied or removed; sections), sharing every page with it: nothing in a page changes, so none need copying.
    /// Copying a dense notebook's every page for a page moved in the strip held the screen up for about 60 ms.
    /// </summary>
    public void PushPageList(EditDocument current)
    {
        _undo.Add((current.CloneSharingPages(), State));
        if (_undo.Count > Limit) _undo.RemoveAt(0);
        _redo.Clear();
        State = ++_nextState;
    }

    /// <summary>Takes back an undo step that ended up changing nothing.</summary>
    public void Drop()
    {
        if (_undo.Count == 0) return;
        State = _undo[^1].State;
        _undo.RemoveAt(_undo.Count - 1);
    }

    /// <summary>Moves the version on without an undo step, for a change nobody would undo (handwriting read for search).</summary>
    public void MarkChanged() => State = ++_nextState;

    /// <summary>
    /// The version before <paramref name="current"/>, to show instead; null when there is none. The version left is
    /// kept for redo as it is, not copied: it is no longer shown, so nothing changes it, and the pages it shares with
    /// the one shown stay safe because a change there pushes a step first, which lets go of redo. Copying a dense
    /// notebook at every undo held the screen up for about 40 ms.
    /// </summary>
    public EditDocument? Undo(EditDocument current)
    {
        if (_undo.Count == 0) return null;
        _redo.Add((current, State));
        var (document, state) = _undo[^1];
        _undo.RemoveAt(_undo.Count - 1);
        return Restore(current, document, state);
    }

    /// <summary>The version after <paramref name="current"/>, to show instead; null when there is none.</summary>
    public EditDocument? Redo(EditDocument current)
    {
        if (_redo.Count == 0) return null;
        // Not copied either: a later change copies each page it touches into the steps still sharing it (Push).
        _undo.Add((current, State));
        var (document, state) = _redo[^1];
        _redo.RemoveAt(_redo.Count - 1);
        return Restore(current, document, state);
    }

    /// <summary>Every version, oldest first: what undo would bring back, then <paramref name="current"/>, then what redo would.</summary>
    public IReadOnlyList<EditDocument> Versions(EditDocument current) =>
        [.. _undo.Select(step => step.Document), current, .. Enumerable.Reverse(_redo).Select(step => step.Document)];

    /// <summary>
    /// Undoes or redoes as many steps as it takes to reach version <paramref name="target"/> of <see cref="Versions"/>;
    /// null when that is the one shown.
    /// </summary>
    public EditDocument? GoTo(EditDocument current, int target)
    {
        if (target == _undo.Count) return null;
        EditDocument document = current;
        long state = State;
        while (_undo.Count > target)
        {
            _redo.Add((document, state));
            (document, state) = _undo[^1];
            _undo.RemoveAt(_undo.Count - 1);
        }
        while (_undo.Count < target && _redo.Count > 0)
        {
            _undo.Add((document, state));
            (document, state) = _redo[^1];
            _redo.RemoveAt(_redo.Count - 1);
        }
        return Restore(current, document, state);
    }

    /// <summary>An earlier or later version to show. Source files only ever get added, so the newest list is kept.</summary>
    EditDocument Restore(EditDocument current, EditDocument document, long state)
    {
        if (document.Sources.Count < current.Sources.Count) document.Sources = current.Sources;
        State = state;
        return document;
    }

    /// <summary>A name for what changed between two versions, worked out by comparing them.</summary>
    public static string StepName(EditDocument before, EditDocument after)
    {
        static string Title(string text) => CultureInfo.CurrentCulture.TextInfo.ToTitleCase(text);
        if (before.Pages.Count != after.Pages.Count)
        {
            int difference = after.Pages.Count - before.Pages.Count;
            return Title($"{(difference > 0 ? "Added" : "Removed")} {Words.Pages(Math.Abs(difference))}");
        }
        if (!before.Pages.Select(page => page.Id).SequenceEqual(after.Pages.Select(page => page.Id))) return "Moved Pages";
        var pairs = before.Pages.Zip(after.Pages).ToList();
        if (pairs.Any(pair => pair.First.Rotation != pair.Second.Rotation)) return "Turned Pages";
        if (pairs.Any(pair => pair.First.MirrorX != pair.Second.MirrorX || pair.First.MirrorY != pair.Second.MirrorY)) return "Mirrored Pages";
        if (pairs.Any(pair => pair.First.Background != pair.Second.Background)) return "Paper Colour";
        if (pairs.Any(pair => (pair.First.Paper, pair.First.PaperSpacing, pair.First.PaperLines) != (pair.Second.Paper, pair.Second.PaperSpacing, pair.Second.PaperLines))) return "Paper Lines";
        if (!(before.Notebook?.Sections ?? []).SequenceEqual(after.Notebook?.Sections ?? [])) return "Sections";

        // Pages both versions share (an undo step copies only the page it changes) can't differ: they are left out,
        // so naming every step of a long notebook for the History list stays quick.
        var differing = pairs.Where(pair => !ReferenceEquals(pair.First, pair.Second)).ToList();
        var old = differing.SelectMany(pair => pair.First.Objects).GroupBy(item => item.Id).ToDictionary(g => g.Key, g => g.First());
        var now = differing.SelectMany(pair => pair.Second.Objects).GroupBy(item => item.Id).ToDictionary(g => g.Key, g => g.First());
        var added = now.Values.Where(item => !old.ContainsKey(item.Id)).ToList();
        var removed = old.Values.Where(item => !now.ContainsKey(item.Id)).ToList();
        // A name someone gave a layer is kept as they wrote it.
        string Name(PageObject item) => item.Name.Length > 0 ? item.Name : item.Kind == MarkKind.Text ? "Text" : Title(ToolStyles.Describe(item));
        string Several(List<PageObject> items) => items.Count == 1 ? Name(items[0]) : $"{items.Count} Objects";
        if (added.Any(item => item.Comment == "Lifted area")) return "Lifted an Area";
        if (added.Count > 0 && removed.Count == 0) return $"Added {Several(added)}";
        if (removed.Count > 0 && added.Count == 0) return $"Deleted {Several(removed)}";
        if (added.Count > 0) return "Replaced Objects";

        var changed = now.Values.Where(item => old.TryGetValue(item.Id, out PageObject? earlier) && !Same(earlier, item)).ToList();
        if (changed.Count > 0)
        {
            PageObject first = changed[0], earlier = old[first.Id];
            string what = changed.Count == 1 ? Name(first) : $"{changed.Count} Objects";
            if (first.Text != earlier.Text) return "Edited Text";
            if (first.Comment != earlier.Comment) return first.Kind == MarkKind.Note ? "Wrote a Note" : "Commented";
            if (first.Group != earlier.Group) return first.Group is null ? "Ungrouped" : "Grouped";
            if (first.Hidden != earlier.Hidden) return first.Hidden ? $"Hid {what}" : $"Showed {what}";
            if (first.Locked != earlier.Locked) return first.Locked ? $"Locked {what}" : $"Unlocked {what}";
            if (first.Rotation != earlier.Rotation) return $"Turned {what}";
            if (first.Name != earlier.Name || first.GroupName != earlier.GroupName) return first.GroupName != earlier.GroupName ? "Named a Group" : $"Named {what}";
            if (first.Bounds.Size != earlier.Bounds.Size) return $"Resized {what}";
            if (first.Bounds != earlier.Bounds) return $"Moved {what}";
            return $"Restyled {what}";
        }
        bool reordered = differing.Any(pair => !pair.First.Objects.Select(item => item.Id).SequenceEqual(pair.Second.Objects.Select(item => item.Id)));
        if (reordered) return "Arranged Objects";
        if (!before.FieldValues.OrderBy(pair => pair.Key).SequenceEqual(after.FieldValues.OrderBy(pair => pair.Key))) return "Filled In the Form";
        return "Change";
    }

    static bool Same(PageObject a, PageObject b) =>
        a.Bounds == b.Bounds && a.Text == b.Text && a.StrokeColor == b.StrokeColor && a.FillColor == b.FillColor && a.StrokeWidth == b.StrokeWidth
        && a.Opacity == b.Opacity && a.CornerRadius == b.CornerRadius && a.FontFamily == b.FontFamily && a.FontSize == b.FontSize && a.Bold == b.Bold
        && a.Italic == b.Italic && a.Align == b.Align && a.Anchor == b.Anchor && a.Hidden == b.Hidden && a.Locked == b.Locked && a.Rotation == b.Rotation && a.Name == b.Name && a.GroupName == b.GroupName && a.Group == b.Group && a.Pen == b.Pen
        && a.StartEnd == b.StartEnd && a.EndEnd == b.EndEnd && a.Sweep == b.Sweep && a.Kind == b.Kind && a.Comment == b.Comment
        && a.Cover == b.Cover && (a.ImageData?.Length ?? 0) == (b.ImageData?.Length ?? 0)
        && a.Strokes.Count == b.Strokes.Count && a.Strokes.Zip(b.Strokes).All(pair => pair.First.SequenceEqual(pair.Second));
}
