using Avalonia;
using Avalonia.Media;
using Sheaf.Core.Editing;
using Sheaf.Shared.Drawing;
using Sheaf.Shared.Editing;
using SkiaSharp;

namespace Sheaf.UI.Editor;

/// <summary>
/// Comment and Fill &amp; Sign on the page (phase 13): highlights, underlines and strike-throughs that follow a PDF's
/// words as the pointer moves (<see cref="TextMarking"/>), notes, signatures, dates, ticks and crosses put down with a
/// tap, and the form's fields, tinted while filling in, which a tap fills.
/// </summary>
public partial class PageCanvas
{
    /// <summary>The words of a page's own content, once read (null meanwhile, and for blank pages); set by the editor.</summary>
    public Func<int, IReadOnlyList<PageWord>?>? WordsOf { get; set; }

    /// <summary>The kept signature, or null when none has been made yet; set by the editor.</summary>
    public Func<PageObject?>? Signature { get; set; }

    /// <summary>Fill &amp; Sign: the form's fields show tinted, and a tap on one fills it.</summary>
    public bool ShowFields
    {
        get => _showFields;
        set
        {
            if (value == _showFields) return;
            _showFields = value;
            InvalidateVisual();
        }
    }

    bool _showFields;

    /// <summary>The field being filled in now (typed into in place, or chosen in the Fields list): tinted more strongly.</summary>
    public FormField? FocusedField
    {
        get => _focusedField;
        set
        {
            _focusedField = value;
            InvalidateVisual();
        }
    }

    FormField? _focusedField;

    /// <summary>Android's PDF engine leaves form fields out of its pictures of pages, so there the page draws every field that holds something.</summary>
    static readonly bool EngineDrawsFields = !OperatingSystem.IsAndroid();

    /// <summary>A field was tapped in Fill &amp; Sign, with the tool in hand (and, for a radio group, the option of the button tapped).</summary>
    public event EventHandler<(int Page, FormField Field, string? Option)>? FieldTapped;

    /// <summary>A note's or a mark's comment is to be written: a note just put down, or one tapped twice.</summary>
    public event EventHandler<(int Page, PageObject Item)>? CommentAsked;

    /// <summary>The Signature tool was tapped on the page with no signature made yet: the editor asks for one, then calls <see cref="Place"/>.</summary>
    public event EventHandler<(int Page, Gdi.PointF At)>? SignatureWanted;

    /// <summary>The fields a page draws over its own picture: changed ones (or, on Android, every filled one); null for a document without a form.</summary>
    IReadOnlyList<DrawnField>? FieldsDrawn(PageEntry entry) => _document is { Fields.Count: > 0 } document ? FormFilling.Drawn(document, entry, EngineDrawsFields) : null;

    /// <summary>The tools that put something down where the page is tapped.</summary>
    static bool PlacesOnTap(EditTool tool) => tool is EditTool.Note or EditTool.Signature or EditTool.Date or EditTool.Check or EditTool.Cross;

    /// <summary>Where a box of a page shows on the canvas now.</summary>
    public Rect OnScreen(int page, Gdi.RectangleF box)
    {
        if (page < 0 || page >= _pages.Count) return default;
        SKRect mapped = PageToCanvas(page).MapRect(new SKRect(box.Left, box.Top, box.Right, box.Bottom));
        return new Rect(mapped.Left, mapped.Top, mapped.Width, mapped.Height);
    }

    /// <summary>Brings a box of a page into view (a comment or a field chosen in a list), scrolling only when it is out of sight.</summary>
    public void Reveal(int page, Gdi.RectangleF box)
    {
        if (_document is null || page < 0 || page >= _pages.Count) return;
        TurnToPageIfAway(page);
        Rect shown = OnScreen(page, box);
        if (shown.Top < Bounds.Height * 0.15 || shown.Bottom > Bounds.Height * 0.75) ScrollBy(0, shown.Center.Y - Bounds.Height * 0.4);
    }

    // Marking text -------------------------------------------------------------------------------------------------

    readonly List<PageObject> _marks = [];
    PageObject? _markStyle;
    Gdi.PointF _markFrom;
    bool _markMoved;

    /// <summary>A drag that marks words begins: with a mark tool, or a highlighter pen begun on the words (its own <paramref name="style"/>).</summary>
    void StartMarking(int page, Gdi.PointF at, PageObject? style = null)
    {
        ClearSelection();
        _gesture = Gesture.Marking;
        _livePage = page;
        _markFrom = at;
        _markMoved = false;
        _markStyle = style ?? Styled(Tool, page);
        UpdateMarking(at);
    }

    /// <summary>
    /// The marks follow the pointer: over the words, from the word where it began to the word nearest it now, one mark a
    /// line; begun off the words, the box it covers.
    /// </summary>
    void UpdateMarking(Gdi.PointF to)
    {
        if (_document is null || _markStyle is null || _livePage < 0 || _livePage >= _document.Pages.Count) return;
        if (!_markMoved && ShapeGeometry.Distance(_markFrom, to) * _zoom > 4) _markMoved = true;
        PageEntry entry = _document.Pages[_livePage];
        IReadOnlyList<Gdi.RectangleF> boxes = WordsOf?.Invoke(_livePage) is { Count: > 0 } words && TextMarking.LinesBetween(entry, words, _markFrom, to) is { Count: > 0 } lines
            ? lines
            : _markMoved ? [TextMarking.DraggedBox(_markFrom, to)] : [];
        _marks.Clear();
        _marks.AddRange(TextMarking.Marks(_markStyle, boxes));
        InvalidateVisual();
    }

    void FinishMarking()
    {
        _gesture = Gesture.None;
        List<PageObject> made = [.. _marks];
        _marks.Clear();
        _markStyle = null;
        if (made.Count == 0 || _document is null || _livePage < 0 || _livePage >= _document.Pages.Count)
        {
            InvalidateVisual();
            return;
        }
        BeforeChange?.Invoke(this, _livePage);
        _document.Pages[_livePage].Objects.AddRange(made);
        Done(_livePage);
    }

    /// <summary>The marks being made, as a picture over their page (see Render).</summary>
    PlacedPicture? MarkingPicture()
    {
        if (_gesture != Gesture.Marking || _marks.Count == 0 || _document is null || _livePage < 0 || _livePage >= _pages.Count) return null;
        PageEntry entry = _document.Pages[_livePage];
        return new PlacedPicture(PageDrawing.RecordLive(_marks, new SKRect(-entry.Width, -entry.Height, entry.Width * 2, entry.Height * 2)), PageToCanvas(_livePage), SKRect.Empty);
    }

    // Putting things down with a tap -----------------------------------------------------------------------------

    Gdi.PointF _placeAt;

    void StartPlacing(int page, Gdi.PointF at)
    {
        ClearSelection();
        _gesture = Gesture.Placing;
        _livePage = page;
        _placeAt = at;
    }

    void FinishPlacing()
    {
        _gesture = Gesture.None;
        if (_document is null || _livePage < 0 || _livePage >= _document.Pages.Count) return;
        if (Tool == EditTool.Signature)
        {
            if (Signature?.Invoke() is { } kept) Place(_livePage, _placeAt, Signatures.ToPlace(kept));
            else SignatureWanted?.Invoke(this, (_livePage, _placeAt));
            return;
        }
        Place(_livePage, _placeAt, Styled(Tool, _livePage));
    }

    /// <summary>
    /// Puts an object down where the page was tapped, as one undo step: a date starts at the tap (its middle level
    /// with it), anything else is centred on it, and it stays on the page. A note then asks for its comment; anything
    /// else is chosen, to move or size straight away.
    /// </summary>
    public void Place(int page, Gdi.PointF at, PageObject item)
    {
        if (_document is null || page < 0 || page >= _document.Pages.Count) return;
        PageEntry entry = _document.Pages[page];
        bool fromLeft = item.Kind == MarkKind.Text && !Signatures.IsSignature(item);
        item.Offset(at.X - item.X - (fromLeft ? 0 : item.Width / 2), at.Y - item.Y - item.Height / 2);
        item.Offset(Math.Max(0, -item.X), Math.Max(0, -item.Y));
        item.Offset(Math.Min(0, entry.Width - item.X - item.Width), Math.Min(0, entry.Height - item.Y - item.Height));
        BeforeChange?.Invoke(this, page);
        entry.Objects.Add(item);
        Done(page);
        if (item.Kind == MarkKind.Note)
        {
            CommentAsked?.Invoke(this, (page, item));
            return;
        }
        _selection.Clear();
        _selection.Add(item);
        _selectionPage = page;
        SelectionChanged?.Invoke(this, EventArgs.Empty);
        InvalidateVisual();
    }

    /// <summary>
    /// One finger tapped the page while fingers only move it (a pen has been used, so a resting hand draws nothing): a
    /// tap still fills a field, puts down a note, a signature, the date, a tick or a cross, or places a text box, as
    /// the pen would. A tap draws nothing, so palm rejection loses nothing by it.
    /// </summary>
    void FingerTapped(Point at)
    {
        if (_document is null || !ToPage(at, out int page, out Gdi.PointF point) || page >= _document.Pages.Count) return;
        if (StartFieldTap(page, point, finger: true)) FinishFieldTap();
        else if (PlacesOnTap(Tool))
        {
            StartPlacing(page, point);
            FinishPlacing();
        }
        else if (Tool == EditTool.Text) PlaceText(page, point, onlyExisting: Editing is not null || Environment.TickCount64 - _textEndedAt < 400);
    }

    // The form's fields --------------------------------------------------------------------------------------------

    FormField? _fieldPressed;
    string? _optionPressed;

    /// <summary>
    /// In Fill &amp; Sign a press on a field (with any tool but the signature, which goes where it is put) fills it on
    /// release; with Select an object over the field is chosen instead. Fingers get a little room around small boxes.
    /// </summary>
    bool StartFieldTap(int page, Gdi.PointF at, bool finger)
    {
        if (!_showFields || _document is null || Tool is EditTool.Signature or EditTool.Hand or EditTool.Zoom) return false;
        float slack = (float)((finger ? 8 : 2) / _zoom);
        if (FormFilling.At(_document, _document.Pages[page], at, slack) is not { } field) return false;
        if (Tool == EditTool.Select && _document.Pages[page].Objects.Any(item => !item.Hidden && !item.Locked && EditorGeometry.Hits(item, at, (float)(6 / _zoom)))) return false;
        ClearSelection();
        _gesture = Gesture.FieldTap;
        _livePage = page;
        _fieldPressed = field;
        _optionPressed = FormFilling.OptionAt(_document.Pages[page], field, at, slack);
        return true;
    }

    void FinishFieldTap()
    {
        _gesture = Gesture.None;
        FormField? field = _fieldPressed;
        _fieldPressed = null;
        if (field is not null) FieldTapped?.Invoke(this, (_livePage, field, _optionPressed));
    }

    /// <summary>A field's value changed: its page draws it again.</summary>
    public void FieldChanged(FormField field)
    {
        if (_document is null) return;
        for (int i = 0; i < _document.Pages.Count; i++)
            if (_document.Pages[i] is { Source: 0, IsBlank: false } entry && entry.SourcePage == field.SourcePage) PageChanged(i);
    }

    /// <summary>The page of the document where a field is (its first, should the page have been copied); -1 when its page was taken out.</summary>
    public int PageOf(FormField field) => _document?.Pages.FindIndex(entry => entry is { Source: 0, IsBlank: false } && entry.SourcePage == field.SourcePage) ?? -1;

    static Color _fieldsFor;
    static IBrush _fieldFill = Brushes.Transparent, _fieldFocusFill = Brushes.Transparent;
    static IPen _fieldPen = new Pen(Brushes.Gray);

    /// <summary>While filling in, every field shows as a soft tint of the accent with a hairline, the one being filled more strongly.</summary>
    void DrawFieldTints(DrawingContext context)
    {
        if (!_showFields || _document is not { Fields.Count: > 0 } document) return;
        Gdi.Color accent = Shared.Design.Theme.Current.Accent;
        var colour = Color.FromRgb(accent.R, accent.G, accent.B);
        if (colour != _fieldsFor)
        {
            _fieldsFor = colour;
            _fieldFill = new SolidColorBrush(Color.FromArgb(34, colour.R, colour.G, colour.B));
            _fieldFocusFill = new SolidColorBrush(Color.FromArgb(70, colour.R, colour.G, colour.B));
            _fieldPen = new Pen(new SolidColorBrush(Color.FromArgb(150, colour.R, colour.G, colour.B)), 1);
        }
        for (int i = 0; i < _pages.Count && i < document.Pages.Count; i++)
        {
            Rect shown = Shown(i);
            if (shown.Bottom < 0 || shown.Top > Bounds.Height) continue;
            PageEntry entry = document.Pages[i];
            foreach (FormField field in FormFilling.On(document, entry))
            {
                if (field.ReadOnly) continue;
                // A radio group's buttons each tinted, round as they are.
                double corner = field.Buttons.Count > 0 ? double.MaxValue : 2;
                foreach (Gdi.RectangleF each in FormFilling.BoxesOf(entry, field))
                {
                    Rect box = OnScreen(i, each);
                    context.DrawRectangle(ReferenceEquals(field, _focusedField) ? _fieldFocusFill : _fieldFill, _fieldPen, box, Math.Min(corner, box.Width / 2), Math.Min(corner, box.Height / 2));
                }
            }
        }
    }

    bool _overField;

    /// <summary>A mouse over a field while filling in shows the hand, as a link does: a click fills it.</summary>
    void HoverField(Point at)
    {
        bool over = _showFields && _document is not null && ToPage(at, out int page, out Gdi.PointF point) && page < _document.Pages.Count
            && Tool is not (EditTool.Signature or EditTool.Hand or EditTool.Zoom) && FormFilling.At(_document, _document.Pages[page], point) is not null;
        if (over == _overField) return;
        _overField = over;
        if (over) Cursor = new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.Hand);
        else ShowToolCursor();
    }
}
