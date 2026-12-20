using System.Drawing;
using System.Text.Json.Serialization;

namespace Sheaf.Core.Editing;

public enum MarkKind
{
    Text, Rectangle, Ellipse, Line, Arrow, Ink, Image,
    Highlight, Underline, Strikeout, Note,
    Redaction,
    // Added later, so saved documents keep their numbers.
    SemiCircle, Pie, Curve, Polygon,
    Heart, Star, Parallelogram,
    /// <summary>A curve through any number of points (a <see cref="Curve"/> is the older kind with one bend handle).</summary>
    Spline,
    /// <summary>
    /// Points joined by straight or curved pieces, open or closed, as a vector app's pen draws them: each point has
    /// a handle on either side (<see cref="PageObject.Strokes"/> holds the points, then the handles in, then out).
    /// </summary>
    Path,
}

/// <summary>What an open line or curve ends in, at either end.</summary>
public enum LineEnd { None, Arrow, Triangle, Dot, Bar }

/// <summary>How the outline of a shape or the body of a line is drawn: whole, in dashes or in dots.</summary>
public enum LineDash { Solid, Dashed, Dotted }

/// <summary>How a pen stroke is laid down.</summary>
public enum PenKind { Pen, Pencil, Marker, Brush, Highlighter, Crayon, PaintBrush, Watercolor, Calligraphy }

/// <summary>The ruling printed on a blank page, as on paper notebooks.</summary>
public enum PaperStyle { Plain, Lined, NarrowLined, Grid, MathsGrid, Dotted, Cornell, Music }

/// <summary>The shape of a redaction mark; a Text mark covers words and takes only their letters out when applied.</summary>
public enum RedactShape { Rectangle, Ellipse, Freeform, Text }

public enum RedactCover { Black, White, Color, Pixelate, Blur }

public enum TextAlign { Left, Center, Right, Justify }

public enum TextAnchor { Top, Middle, Bottom }

/// <summary>
/// Where a stretch of text sits on its line: on it, raised small (x²), lowered small (H₂O), or the top (<see cref="Over"/>)
/// or bottom (<see cref="Under"/>) of a fraction: an Over stretch followed by an Under one stack with a bar between.
/// </summary>
public enum TextScript { Normal, Super, Sub, Over, Under }

/// <summary>
/// Something added to a page: text, a shape, ink, an image, markup, a note or a redaction mark.
/// Coordinates are points in the page's own view (top-left origin, after the page's /Rotate in the source file,
/// before any turn added in Sheaf), so turning a page later carries its objects with it.
/// </summary>
public sealed class PageObject
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public MarkKind Kind { get; set; }
    public float X { get; set; }
    public float Y { get; set; }
    public float Width { get; set; }
    public float Height { get; set; }

    /// <summary>
    /// Line and arrow end points, a curve's start, bend and end, ink strokes, polygon corners and freeform redaction
    /// outlines. Absolute page points.
    /// </summary>
    public List<List<PointF>> Strokes { get; set; } = [];

    /// <summary>Pen pressure (0 to 1) for each point of each ink stroke, from a stylus; empty for a mouse.</summary>
    public List<List<float>> Pressures { get; set; } = [];

    public PenKind Pen { get; set; }

    /// <summary>The look of a drawing made with one of Sheaf 2's brushes; null for the nine older pens (see <see cref="BrushLook"/>).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public BrushLook? Brush { get; set; }

    /// <summary>The ends of lines and curves. An <see cref="MarkKind.Arrow"/> without one set ends in an arrow.</summary>
    public LineEnd StartEnd { get; set; }
    public LineEnd EndEnd { get; set; }

    /// <summary>Dashes or dots along a shape's outline or a line, drawn in the plain pen; other pens stay whole.</summary>
    public LineDash Dash { get; set; }

    /// <summary>How much of the circle a pie keeps, in degrees.</summary>
    public float Sweep { get; set; } = 270;

    /// <summary>Whether a <see cref="MarkKind.Path"/> runs on from its last point back to its first.</summary>
    public bool Closed { get; set; }

    /// <summary>
    /// How far the object is turned clockwise about its middle, in degrees, and whether it is flipped across or
    /// down first. Shapes, text and images turn this way; lines and drawings turn by moving their points.
    /// </summary>
    public float Rotation { get; set; }
    public bool FlipX { get; set; }
    public bool FlipY { get; set; }

    /// <summary>
    /// A colour every visible pixel of a picture takes, its transparency kept (ARGB; 0 for the picture's own colours):
    /// a white icon on a transparent PNG becomes a blue one.
    /// </summary>
    public int Tint { get; set; }

    public string Text { get; set; } = "";
    public string FontFamily { get; set; } = "Geist";
    public float FontSize { get; set; } = 14;
    public bool Bold { get; set; }
    public bool Italic { get; set; }
    public TextAlign Align { get; set; }

    /// <summary>Where the text sits in a box taller than it: top, middle or bottom.</summary>
    public TextAnchor Anchor { get; set; }

    /// <summary>ARGB.</summary>
    public int StrokeColor { get; set; } = unchecked((int)0xFF18181B);
    /// <summary>ARGB; alpha 0 means no fill.</summary>
    public int FillColor { get; set; }
    public float StrokeWidth { get; set; } = 2;

    /// <summary>Corner radius of rectangles and text box backgrounds, in points.</summary>
    public float CornerRadius { get; set; }
    public float Opacity { get; set; } = 1;
    public byte[]? ImageData { get; set; }
    public string Comment { get; set; } = "";

    /// <summary>A name given in the layer list; empty shows what the object is ("Rectangle", its text).</summary>
    public string Name { get; set; } = "";

    /// <summary>A name given to the object's group in the layer list (kept on every member); empty shows "Group of n".</summary>
    public string GroupName { get; set; } = "";

    public bool Hidden { get; set; }

    /// <summary>A locked object can't be chosen on the page, moved or erased; the layer list unlocks it.</summary>
    public bool Locked { get; set; }

    /// <summary>
    /// How much of the object is trimmed off each side, as fractions of its box in its own frame (0 keeps it all):
    /// cropping a shape, a drawing or a line hides what lies outside the part kept.
    /// </summary>
    public float CropLeft { get; set; }
    public float CropTop { get; set; }
    public float CropRight { get; set; }
    public float CropBottom { get; set; }

    /// <summary>
    /// Styles for stretches of a text box's text (a bold word, a red phrase), covering the text end to end in order;
    /// empty when the whole box has one style.
    /// </summary>
    public List<TextSpan> Spans { get; set; } = [];

    /// <summary>
    /// Where the eraser went over the object, in its own frame: each a path rubbed out at the width in
    /// <see cref="ErasedWidths"/>; a path with a width below zero is an outline whose inside was taken whole, as lifting
    /// part of the page takes it. What lies under them doesn't show. (The eraser takes points out of drawings.)
    /// </summary>
    public List<List<PointF>> Erased { get; set; } = [];
    public List<float> ErasedWidths { get; set; } = [];

    /// <summary>Objects that share a group move and select together; null when the object is on its own.</summary>
    public Guid? Group { get; set; }

    public RedactShape RedactShape { get; set; }
    public RedactCover Cover { get; set; }

    [JsonIgnore]
    public RectangleF Bounds
    {
        get => new(X, Y, Width, Height);
        set { X = value.X; Y = value.Y; Width = value.Width; Height = value.Height; }
    }

    [JsonIgnore]
    public bool IsCropped => CropLeft > 0 || CropTop > 0 || CropRight > 0 || CropBottom > 0;

    /// <summary>The part of the box a crop keeps, in the object's own frame.</summary>
    [JsonIgnore]
    public RectangleF CropBounds => new(X + CropLeft * Width, Y + CropTop * Height,
        Math.Max(0, (1 - CropLeft - CropRight) * Width), Math.Max(0, (1 - CropTop - CropBottom) * Height));

    [JsonIgnore]
    public bool IsMarkup => Kind is MarkKind.Highlight or MarkKind.Underline or MarkKind.Strikeout or MarkKind.Note;

    public PageObject Clone()
    {
        var copy = (PageObject)MemberwiseClone();
        copy.Strokes = [.. Strokes.Select(stroke => stroke.ToList())];
        copy.Pressures = [.. Pressures.Select(stroke => stroke.ToList())];
        copy.Spans = [.. Spans.Select(span => span with { })];
        copy.Erased = [.. Erased.Select(path => path.ToList())];
        copy.ErasedWidths = [.. ErasedWidths];
        copy.Brush = Brush?.Clone();
        BrushPainter.ShareKept(this, copy);
        return copy;
    }

    /// <summary>Moves the object and its strokes by the given offset.</summary>
    public void Offset(float dx, float dy)
    {
        X += dx;
        Y += dy;
        foreach (List<PointF> stroke in Strokes.Concat(Erased))
            for (int i = 0; i < stroke.Count; i++) stroke[i] = new PointF(stroke[i].X + dx, stroke[i].Y + dy);
    }

    /// <summary>Scales the object into new bounds, strokes included.</summary>
    public void Resize(RectangleF target)
    {
        float sx = Width == 0 ? 1 : target.Width / Width, sy = Height == 0 ? 1 : target.Height / Height;
        foreach (List<PointF> stroke in Strokes.Concat(Erased))
            for (int i = 0; i < stroke.Count; i++)
                stroke[i] = new PointF(target.X + (stroke[i].X - X) * sx, target.Y + (stroke[i].Y - Y) * sy);
        // Rubbed-out paths keep their width in proportion.
        float scale = MathF.Sqrt(Math.Abs(sx * sy));
        for (int i = 0; i < ErasedWidths.Count; i++) ErasedWidths[i] *= scale;
        Bounds = target;
    }

    /// <summary>Recomputes the bounds from the strokes (lines, arrows, ink, freeform marks).</summary>
    public void FitToStrokes(float padding = 0)
    {
        var points = Strokes.SelectMany(stroke => stroke).ToList();
        if (points.Count == 0) return;
        float left = points.Min(p => p.X), top = points.Min(p => p.Y), right = points.Max(p => p.X), bottom = points.Max(p => p.Y);
        Bounds = RectangleF.FromLTRB(left - padding, top - padding, Math.Max(right + padding, left - padding + 1), Math.Max(bottom + padding, top - padding + 1));
    }
}

/// <summary>The style of a stretch of a text box's text: a word made bold, a phrase in another colour.</summary>
public sealed record TextSpan
{
    public int Length { get; set; }
    public bool Bold { get; set; }
    public bool Italic { get; set; }
    public bool Underline { get; set; }

    /// <summary>ARGB.</summary>
    public int Color { get; set; }

    /// <summary>Raised or lowered and small, for powers and subscripts.</summary>
    public TextScript Script { get; set; }

    /// <summary>A font of its own for the stretch (symbols the box's font doesn't have); empty for the box's font.</summary>
    public string Font { get; set; } = "";
}

/// <summary>
/// What makes a PDF a notebook to Sheaf, stored in it: the cover's colour, the page it was left open at, and its
/// sections (which every PDF reader also shows, as bookmarks).
/// </summary>
public sealed class NotebookMeta
{
    public int Cover { get; set; } = unchecked((int)0xFF3E63DD);

    /// <summary>The page in view when it was last saved, from 0.</summary>
    public int LastPage { get; set; }

    public List<NotebookSection> Sections { get; set; } = [];

    public NotebookMeta Clone()
    {
        var copy = (NotebookMeta)MemberwiseClone();
        copy.Sections = [.. Sections.Select(section => section with { })];
        return copy;
    }
}

/// <summary>A named part of a notebook, starting at a page (by the page's id, so it follows the page when pages move).</summary>
public sealed record NotebookSection(Guid PageId, string Name);

/// <summary>A page of the working document: a page of one of the source files, or a blank page.</summary>
public sealed class PageEntry
{
    public Guid Id { get; set; } = Guid.NewGuid();

    /// <summary>Index into <see cref="EditDocument.Sources"/>; ignored for blank pages.</summary>
    public int Source { get; set; }

    /// <summary>Zero-based page in the source, or -1 for a blank page.</summary>
    public int SourcePage { get; set; }

    /// <summary>The paper colour of a blank page (ARGB); white unless chosen.</summary>
    public int Background { get; set; } = unchecked((int)0xFFFFFFFF);

    /// <summary>The ruling of a blank page: lines, a grid, dots and so on.</summary>
    public PaperStyle Paper { get; set; }

    /// <summary>The distance between the ruling's lines in points; 0 for the style's usual spacing.</summary>
    public float PaperSpacing { get; set; }

    /// <summary>The colour of the ruling (ARGB); 0 for a soft colour that suits the paper.</summary>
    public int PaperLines { get; set; }

    /// <summary>Size of the page as shown in its source (or of the blank page), in points.</summary>
    public float Width { get; set; }
    public float Height { get; set; }

    /// <summary>Turn added in Sheaf: 0, 90, 180 or 270 degrees clockwise.</summary>
    public int Rotation { get; set; }

    /// <summary>
    /// The page's own content is mirrored left to right (<see cref="MirrorX"/>) or upside down (<see cref="MirrorY"/>),
    /// as it shows before Sheaf's turn. Objects added in Sheaf aren't mirrored, so their text stays readable.
    /// </summary>
    public bool MirrorX { get; set; }
    public bool MirrorY { get; set; }

    public bool IsMirrored => MirrorX || MirrorY;

    public List<PageObject> Objects { get; set; } = [];

    /// <summary>The words read from the page's handwriting, with boxes in page points; searchable, and saved as hidden text.</summary>
    public List<PageWord> Handwriting { get; set; } = [];

    /// <summary>Which writing <see cref="Handwriting"/> was read from (<see cref="Notes.HandwritingReader.Signature(PageEntry)"/>); empty when never read.</summary>
    public string HandwritingSignature { get; set; } = "";

    public bool IsBlank => SourcePage < 0;

    public PageEntry Clone()
    {
        var copy = (PageEntry)MemberwiseClone();
        copy.Objects = [.. Objects.Select(o => o.Clone())];
        copy.Handwriting = [.. Handwriting];
        return copy;
    }
}

/// <summary>
/// The document being edited: the files its pages come from, and the pages in order with what was added to them.
/// Source 0 is a private working copy of the opened file, so saving over the original never affects the edit.
/// </summary>
public sealed class EditDocument
{
    public List<string> Sources { get; set; } = [];
    public List<PageEntry> Pages { get; set; } = [];

    /// <summary>
    /// The title stored in the PDF, which browsers and readers show in their tab or title bar instead of the file
    /// name; null keeps the file's own.
    /// </summary>
    public string? Title { get; set; }

    /// <summary>The password the original file was opened with, if it had one.</summary>
    public string? Password { get; set; }

    /// <summary>The form fields of the opened file, as it was opened. Never changes.</summary>
    public IReadOnlyList<FormField> Fields { get; set; } = [];

    /// <summary>Values typed into form fields, by field name.</summary>
    public Dictionary<string, string> FieldValues { get; set; } = [];

    /// <summary>Set for a notebook: its cover, where it was left open, and its sections.</summary>
    public NotebookMeta? Notebook { get; set; }

    /// <summary>
    /// A full copy, for saving on a worker while editing goes on. Its pages are copied side by side on every core
    /// (each page's copy reads only that page): saving a 50-page notebook of ink held the screen's thread 22 ms with
    /// the pages copied one after another.
    /// </summary>
    public EditDocument Clone()
    {
        if (Pages.Count < 4) return Clone(page => page.Clone());
        var pages = new PageEntry[Pages.Count];
        Parallel.For(0, pages.Length, i => pages[i] = Pages[i].Clone());
        return WithPages([.. pages]);
    }

    /// <summary>A copy that shares its pages with this document, but for the pages at <paramref name="indexes"/>, which are copied.</summary>
    public EditDocument CloneSharing(IReadOnlyCollection<int> indexes)
    {
        var copied = new HashSet<PageEntry>(indexes.Where(i => i >= 0 && i < Pages.Count).Select(i => Pages[i]), ReferenceEqualityComparer.Instance);
        return Clone(page => copied.Contains(page) ? page.Clone() : page);
    }

    /// <summary>A copy whose list of pages is its own but whose pages are the same ones, for a change to the list alone.</summary>
    public EditDocument CloneSharingPages() => Clone(page => page);

    EditDocument Clone(Func<PageEntry, PageEntry> page) => WithPages([.. Pages.Select(page)]);

    EditDocument WithPages(List<PageEntry> pages) => new()
    {
        Notebook = Notebook?.Clone(),
        Sources = [.. Sources],
        Pages = pages,
        Password = Password,
        Title = Title,
        Fields = Fields,
        FieldValues = new Dictionary<string, string>(FieldValues),
    };

    /// <summary>Field values that differ from what the file holds.</summary>
    public Dictionary<string, string> ChangedFieldValues() =>
        Fields.Where(field => FieldValues.TryGetValue(field.Name, out string? value) && value != field.Value)
            .ToDictionary(field => field.Name, field => FieldValues[field.Name]);

    public int ObjectCount => Pages.Sum(page => page.Objects.Count);
}
