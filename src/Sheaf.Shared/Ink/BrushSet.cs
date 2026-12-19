using Sheaf.Core.Editing;

namespace Sheaf.Shared.Ink;

/// <summary>
/// One of Sheaf 2's pens and brushes: its name and set in the library, the older pen kind its drawings fall back to
/// (what Sheaf 1.2.3 and older draw, and how its passes are made), its usual width and opacity, how it feels in the
/// hand, and its look beyond that kind (null when the kind says it all).
/// </summary>
public sealed record BrushInfo(string Id, string Name, string Set, PenKind Kind, float Width, float Opacity, InkFeel Feel, BrushLook? Look, string About)
{
    /// <summary>The built-in brush this one came from (one's own brushes); its own id for a built-in brush.</summary>
    public string BasedOn { get => _basedOn ?? Id; init => _basedOn = value; }

    readonly string? _basedOn;

    /// <summary>The look a drawing made with this brush keeps: a copy, so changing the brush never changes the page.</summary>
    public BrushLook NewLook()
    {
        BrushLook look = Look?.Clone() ?? new BrushLook();
        look.Id = Id;
        return look;
    }
}

/// <summary>
/// The built-in pens and brushes (chosen by Umer from the mock-ups, 2026-12-12): writing pens as GoodNotes has them and
/// art brushes as Procreate does. Writing pens are steadied only against jitter and thin a little with speed; brushes
/// trail on a short string and answer speed and pressure strongly.
/// </summary>
public static class BrushSet
{
    public const string Writing = "Writing", Inking = "Inking", Sketching = "Sketching", Painting = "Painting", Airbrush = "Airbrush";

    public static IReadOnlyList<string> Sets { get; } = [Writing, Inking, Sketching, Painting, Airbrush];

    // Writing pens and brushes alike: no stabiliser and no prediction (see InkFeel.Prediction).
    // Smoothing light enough that the line keeps up with the hand (the steadied line's end stays within a DIP of the
    // pen at writing speed), and no string to trail on: a brush trailing a few DIPs behind on its string felt like
    // dragging a stick round, not a pen. Streamline is still there in Brush Studio for whoever wants it.
    static InkFeel Pen(PressureCurve pressure, InkDynamics dynamics) => new(InkFeel.Cutoff, InkFeel.Follow, 0, pressure, InkFeel.Prediction, dynamics);
    static InkFeel Brush(PressureCurve pressure, InkDynamics dynamics) => new(InkFeel.Cutoff, InkFeel.Follow, 0, pressure, 0, dynamics);

    public static IReadOnlyList<BrushInfo> All { get; } =
    [
        new("fountain", "Fountain Pen", Writing, PenKind.Pen, 1.6f, 1, Pen(new(0.35f, 1.35f, 1), new(0.55, 3, 5, 0.18f)), null, "Thins when fast, swells on turns"),
        new("ball", "Ballpoint", Writing, PenKind.Pen, 1.2f, 1, Pen(new(0.6f, 1.15f, 1), new(0.12, 2, 3, 0.5f)), null, "Even, with a little give"),
        new("fineliner", "Fineliner", Writing, PenKind.Pen, 1, 1, Pen(PressureCurve.None, default), null, "Exact, one width"),
        new("pencil", "Pencil", Writing, PenKind.Pencil, 1.2f, 1, Pen(new(0.45f, 1.2f, 1), default), null, "Graphite on paper"),
        new("highlighter", "Highlighter", Writing, PenKind.Highlighter, 3.5f, 1, Pen(PressureCurve.None, default), null, "See-through, flat ends"),
        new("marker", "Marker", Writing, PenKind.Marker, 2.5f, 1, Pen(new(0.8f, 1.1f, 1), new(0.15, 1, 1.5, 0.6f)), null, "Bold felt tip"),
        new("inkbrush", "Ink Brush", Inking, PenKind.Brush, 3, 1, Brush(new(0.15f, 1.4f, 1), new(0.75, 5, 8, 0.02f)), new BrushLook(), "Sumi ink, sharp points"),
        new("brushpen", "Brush Pen", Inking, PenKind.Brush, 2, 1, Brush(new(0.25f, 1.3f, 1), new(0.6, 4, 6, 0.08f)), new BrushLook(), "Lettering, thick and thin"),
        new("calligraphy", "Calligraphy", Inking, PenKind.Calligraphy, 2.5f, 1, InkFeel.For(PenKind.Calligraphy), null, "Broad nib at 45°"),
        new("6b", "6B Pencil", Sketching, PenKind.Pencil, 3, 0.85f, Brush(new(0.45f, 1.3f, 1), new(0.2, 2, 3, 0.4f)),
            new BrushLook { Grain = BrushGrain.Paper, GrainAmount = 0.8f }, "Soft, dark graphite"),
        new("charcoal", "Charcoal", Sketching, PenKind.Crayon, 3, 0.95f, Brush(new(0.4f, 1.3f, 1), new(0.2, 2, 3, 0.4f)),
            new BrushLook { Grain = BrushGrain.Charcoal, GrainAmount = 1 }, "Torn edges, paper tooth"),
        new("crayon", "Crayon", Sketching, PenKind.Crayon, 2.5f, 0.95f, Pen(new(0.6f, 1.2f, 1), new(0.05, 1, 1.5, 0.6f)),
            new BrushLook { Grain = BrushGrain.Wax, GrainAmount = 1 }, "Wax that skips"),
        new("gouache", "Gouache", Painting, PenKind.PaintBrush, 4, 1, Brush(new(0.3f, 1.3f, 1), new(0.3, 2, 3, 0.35f)),
            new BrushLook { Bristles = 9, Grain = BrushGrain.Canvas, GrainAmount = 0.7f }, "Bristles that run dry"),
        new("watercolour", "Watercolour", Painting, PenKind.Watercolor, 5, 0.45f, Brush(new(0.5f, 1.3f, 1), new(0.25, 1.5, 2, 0.3f)),
            new BrushLook { Edge = BrushEdge.Wet }, "Washes that pool"),
        new("air", "Soft Airbrush", Airbrush, PenKind.Watercolor, 5, 0.6f, Brush(new(0.5f, 1.2f, 1), new(0, 1, 1.5, 0.5f)),
            new BrushLook { Edge = BrushEdge.Soft, Softness = 0.6f }, "Soft, builds up"),
        new("spray", "Spray", Airbrush, PenKind.Crayon, 4, 0.9f, Brush(new(0.5f, 1.2f, 1), new(0, 1, 1.5, 0.6f)),
            new BrushLook { Edge = BrushEdge.Soft, Softness = 0.25f, Grain = BrushGrain.Spray, GrainAmount = 1 }, "Speckled paint"),
    ];

    static readonly Dictionary<string, BrushInfo> ById = All.ToDictionary(b => b.Id);
    static Dictionary<string, BrushInfo> _own = [];

    /// <summary>The brushes of one's own (changed in Brush Studio), set from brushes.json.</summary>
    public static IReadOnlyList<BrushInfo> Own => [.. _own.Values];

    /// <summary>Every brush the library shows: the built-in ones, then one's own.</summary>
    public static IReadOnlyList<BrushInfo> Library => [.. All, .. _own.Values];

    public static void SetOwn(IEnumerable<BrushInfo> brushes) => _own = brushes.ToDictionary(b => b.Id);

    public static bool IsOwn(string? id) => id is not null && _own.ContainsKey(id);

    /// <summary>A brush by its id, one's own or built in, or null.</summary>
    public static BrushInfo? Find(string? id) =>
        id is null ? null : _own.TryGetValue(id, out BrushInfo? own) ? own : ById.TryGetValue(id, out BrushInfo? brush) ? brush : null;

    /// <summary>A built-in brush by its id, or null: what Reset goes back to.</summary>
    public static BrushInfo? BuiltIn(string? id) => id is not null && ById.TryGetValue(id, out BrushInfo? brush) ? brush : null;

    /// <summary>The brush that stands for one of the nine older pen kinds, for kept pens saved before there were brushes.</summary>
    public static BrushInfo ForKind(PenKind kind) => kind switch
    {
        PenKind.Pencil => ById["pencil"],
        PenKind.Marker => ById["marker"],
        PenKind.Brush => ById["inkbrush"],
        PenKind.Highlighter => ById["highlighter"],
        PenKind.Crayon => ById["crayon"],
        PenKind.PaintBrush => ById["gouache"],
        PenKind.Watercolor => ById["watercolour"],
        PenKind.Calligraphy => ById["calligraphy"],
        _ => ById["ball"],
    };

    /// <summary>How a drawing being started should feel: its brush's feel, or its pen kind's for a drawing without one.</summary>
    public static InkFeel FeelOf(PageObject item) => Find(item.Brush?.Id)?.Feel ?? InkFeel.For(item.Pen);

    /// <summary>
    /// Gives a new drawing a brush: its fallback kind and its look. Every brush's drawings keep its id (a fountain pen's
    /// drawing is otherwise a plain pen's), which costs a few bytes.
    /// </summary>
    public static void Apply(PageObject item, BrushInfo brush)
    {
        item.Pen = brush.Kind;
        item.Brush = brush.NewLook();
    }
}
