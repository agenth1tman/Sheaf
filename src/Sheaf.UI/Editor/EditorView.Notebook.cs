using System.Globalization;
using Avalonia;
using Sheaf.Core;
using Sheaf.Core.Editing;
using Sheaf.Core.Notes;
using Sheaf.Shared.Editing;
using Sheaf.UI.Views;

namespace Sheaf.UI.Editor;

/// <summary>
/// The notebook's own parts of the editor: the page strip's menu and moving pages in it, sections, tidying chosen
/// handwriting, and the ruler, protractor and compass.
/// </summary>
public partial class EditorView
{
    /// <summary>Asks the questions the editor needs (a section's name, an angle); set by the main view.</summary>
    public PromptSheet? Prompt { get; set; }

    void InitNotebook()
    {
        Strip.MoveAsked += (_, move) =>
            ChangePages(list => PageOperations.Move(list, [move.From], Reordering.Before(move.From, move.To)), move.To);
        Strip.MenuAsked += (_, ask) => OpenMenuAt(Strip, ask.At, PageMenu(ask.Page));
        PageButton.Click += (_, _) => ShowSections();
        TidyButton.Click += async (_, _) => await TidySelectionAsync();
        Canvas.InstrumentMenuAsked += (_, at) => OpenMenuAt(Canvas, at, InstrumentMenu());
        Canvas.InstrumentChanged += (_, _) => UpdateState();
    }

    // Pages ------------------------------------------------------------------------------------------------------

    /// <summary>A page's menu in the strip: turning, copying, adding and moving it, its section and paper, deleting it.</summary>
    List<MenuChoice> PageMenu(int page)
    {
        if (_document is null || page < 0 || page >= _document.Pages.Count) return [];
        int count = _document.Pages.Count;
        var items = new List<MenuChoice>
        {
            new("Turn Left", "rotate-left", false, () => ChangePages(list => PageOperations.Rotate(list, [page], 270), page, turned: true)),
            new("Turn Right", "rotate", false, () => ChangePages(list => PageOperations.Rotate(list, [page], 90), page, turned: true)),
            new("Duplicate Page", "duplicate", false, () => ChangePages(list => PageOperations.Duplicate(list, [page]), page + 1)),
            new("Blank Page After", "file-plus", false, () => ChangePages(list => list.Insert(page + 1, PageOperations.NextSheet(list[page])), page + 1)),
            new("Move Up", "up", false, () => ChangePages(list => PageOperations.Move(list, [page], page - 1), page - 1), Off: page == 0),
            new("Move Down", "down", false, () => ChangePages(list => PageOperations.Move(list, [page], page + 2), page + 1), Off: page >= count - 1),
        };
        if (_document.Notebook is not null)
        {
            items.Add(new("-"));
            string? section = NotebookSections.StartingAt(_document, page);
            items.Add(new(section is null ? "Start a Section Here…" : "Rename Section…", "bookmark", false, () => _ = NameSectionAsync(page)));
            if (section is not null) items.Add(new("Remove Section", "close", false, () => ChangeSections(() => NotebookSections.Remove(_document, page))));
        }
        if (_document.Pages[page].IsBlank) items.Add(new("Paper", "pages", Sub: PaperChoices(page)));
        items.Add(new("-"));
        items.Add(new("Delete Page", "trash", false, () => ChangePages(list => PageOperations.Remove(list, [page]), Math.Min(page, count - 2)), Off: count <= 1));
        return items;
    }

    // Sections ---------------------------------------------------------------------------------------------------

    /// <summary>Starts a section at a page, or renames the one that starts there, asking its name.</summary>
    async Task NameSectionAsync(int page)
    {
        if (_document is not { } document || Prompt is null) return;
        string? was = NotebookSections.StartingAt(document, page);
        string? name = await Prompt.AskAsync(was is null ? "New Section" : "Rename Section",
            "Sections show on the pages in the strip, and as bookmarks in every PDF reader.", was is null ? "Start Section" : "Rename", was ?? "");
        if (name is null || _document != document || page >= document.Pages.Count) return;
        ChangeSections(() => NotebookSections.Start(document, page, name));
    }

    /// <summary>Changes the sections as one undo step (none when nothing changed).</summary>
    void ChangeSections(Func<bool> change)
    {
        if (_document is null) return;
        _versions.PushPageList(_document);
        if (!change())
        {
            _versions.Drop();
            return;
        }
        Strip.InvalidateVisual();
        UpdateState();
        ShowPage();
    }

    /// <summary>The page pill pressed: the notebook's sections, to go to one, and starting one at the page in view.</summary>
    void ShowSections()
    {
        if (_document is null) return;
        int page = Canvas.CurrentPage;
        var items = new List<MenuChoice>();
        List<SectionPlace> sections = NotebookSections.List(_document);
        SectionPlace? here = NotebookSections.Of(_document, page);
        foreach (SectionPlace section in sections)
        {
            int start = section.Start;
            items.Add(new($"{section.Name}  ·  {Words.Pages(section.Pages)}", null, here?.Start == start, () => Canvas.TurnToPage(start)));
        }
        if (_document.Notebook is not null)
        {
            if (sections.Count > 0) items.Add(new("-"));
            string? starting = NotebookSections.StartingAt(_document, page);
            items.Add(new(starting is null ? "Start a Section Here…" : "Rename This Section…", "bookmark", false, () => _ = NameSectionAsync(page)));
        }
        if (items.Count > 0) items.Add(new("-"));
        items.Add(new("First Page", "up", false, () => Canvas.TurnToPage(0), Off: page == 0));
        items.Add(new("Last Page", "down", false, () => Canvas.TurnToPage(_document.Pages.Count - 1), Off: page >= _document.Pages.Count - 1));
        ShowMenu(PageButton, items);
    }

    /// <summary>What the page pill says: the page in view of how many, after its section's name when it has one.</summary>
    string PageLabel()
    {
        if (_document is null) return "";
        int page = Canvas.CurrentPage;
        string label = $"Page {page + 1} of {_document.Pages.Count}";
        return NotebookSections.Of(_document, page) is { } section ? $"{section.Name}  ·  {label}" : label;
    }

    // Tidying chosen handwriting -------------------------------------------------------------------------------

    /// <summary>Whether what is chosen holds handwriting to tidy.</summary>
    bool ChoiceHasWriting => Canvas.Selection.Any(EditorGeometry.IsWriting);

    /// <summary>
    /// Tidies the chosen handwriting: smoothed, each line levelled and its words set on one baseline at one size, on
    /// the page's ruling. One undo step; the strokes glide to their tidy places.
    /// </summary>
    async Task TidySelectionAsync()
    {
        if (_document is not { } document) return;
        int page = Canvas.SelectionPage;
        List<PageObject> writing = [.. Canvas.Selection.Where(EditorGeometry.IsWriting)];
        if (page < 0 || page >= document.Pages.Count || writing.Count == 0) return;
        List<PageWord> words = await HandwritingWork.WordsInAsync(document.Pages[page], writing, pageWords: true);
        if (_document != document || page >= document.Pages.Count) return;
        // Still on the page (by reference: objects compare by value).
        List<PageObject> live = [.. writing.Where(item => document.Pages[page].Objects.Any(other => ReferenceEquals(other, item)))];
        if (live.Count == 0) return;
        List<Gdi.RectangleF> before = [.. live.Select(ShapeGeometry.VisibleBounds)];
        _versions.Push(document, page);
        int tidied = HandwritingTidy.Tidy(live, words, HandwritingTidy.Ruling(document.Pages[page]));
        _handwriting.MarkTidied(live);
        if (tidied == 0)
        {
            _versions.Drop();
            return;
        }
        Canvas.GlideObjects(page, [.. live.Zip(before)]);
        UpdateState();
    }

    // The ruler, protractor and compass ----------------------------------------------------------------------------

    /// <summary>Showing or putting away the ruler, protractor or compass, for the Shapes menu, More and the page's menu.</summary>
    List<MenuChoice> InstrumentChoices()
    {
        InstrumentKind shown = Canvas.ShownInstrument;
        var items = new List<MenuChoice>
        {
            new("Ruler", "ruler", shown == InstrumentKind.Ruler, () => ToggleInstrument(InstrumentKind.Ruler)),
            new("Protractor", "protractor", shown == InstrumentKind.Protractor, () => ToggleInstrument(InstrumentKind.Protractor)),
            new("Compass", "compass", shown == InstrumentKind.Compass, () => ToggleInstrument(InstrumentKind.Compass)),
        };
        if (shown != InstrumentKind.None) items.Add(new($"Put the {shown} Away", "close", false, () => Canvas.ShowInstrument(InstrumentKind.None)));
        items.Add(new("-"));
        return items;
    }

    void ToggleInstrument(InstrumentKind kind) => Canvas.ShowInstrument(Canvas.ShownInstrument == kind ? InstrumentKind.None : kind);

    /// <summary>The instrument's own menu (right-click or a finger held on it): its angle typed in or levelled, the compass's radius, putting it away.</summary>
    List<MenuChoice> InstrumentMenu()
    {
        InstrumentKind shown = Canvas.ShownInstrument;
        var items = new List<MenuChoice>();
        if (shown is InstrumentKind.Ruler or InstrumentKind.Protractor)
        {
            items.Add(new("Set Angle…", "rotate", false, () => _ = SetInstrumentAngleAsync()));
            items.Add(new("Make Level (0°)", "minus", false, () => Canvas.TurnInstrumentTo(0)));
        }
        if (shown == InstrumentKind.Compass) items.Add(new("Set Radius…", "compass", false, () => _ = SetCompassRadiusAsync()));
        items.Add(new("-"));
        items.Add(new($"Put the {shown} Away", "close", false, () => Canvas.ShowInstrument(InstrumentKind.None)));
        return items;
    }

    async Task SetInstrumentAngleAsync()
    {
        if (Prompt is null) return;
        string now = Canvas.InstrumentTilt.ToString("0", CultureInfo.CurrentCulture);
        if (await Prompt.AskAsync($"{Canvas.ShownInstrument} Angle", "Degrees from level: up is more than 0, down is less.", "Turn", now) is not { } typed) return;
        if (float.TryParse(typed.Replace("°", "").Trim(), NumberStyles.Float, CultureInfo.CurrentCulture, out float degrees)) Canvas.TurnInstrumentTo(degrees);
    }

    async Task SetCompassRadiusAsync()
    {
        if (Prompt is null) return;
        string now = Canvas.CompassRadiusCm.ToString("0.0", CultureInfo.CurrentCulture);
        if (await Prompt.AskAsync("Compass Radius", "In centimetres on the page, from 0.3 to 40.", "Set", now) is not { } typed) return;
        if (float.TryParse(typed.Replace("cm", "").Trim(), NumberStyles.Float, CultureInfo.CurrentCulture, out float cm)) Canvas.CompassRadiusCm = cm;
    }
}
