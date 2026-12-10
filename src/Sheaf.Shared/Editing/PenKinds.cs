using Sheaf.Core.Editing;

namespace Sheaf.Shared.Editing;

/// <summary>The kinds of pen, with the names and descriptions the pen pickers show.</summary>
public static class PenKinds
{
    public static IReadOnlyList<(PenKind Pen, string Name, string About)> All { get; } =
    [
        (PenKind.Pen, "Pen", "A steady line"),
        (PenKind.Pencil, "Pencil", "Grainy, like graphite"),
        (PenKind.Marker, "Marker", "Bold and solid"),
        (PenKind.Highlighter, "Highlighter", "Wide and see-through; follows the lines of text it crosses"),
        (PenKind.Brush, "Brush", "Swells and tapers"),
        (PenKind.Crayon, "Crayon", "Waxy, with the paper showing through"),
        (PenKind.PaintBrush, "Paint Brush", "Bristles of paint that run dry towards the end"),
        (PenKind.Watercolor, "Watercolour", "Thin washes of colour that deepen where they overlap"),
        (PenKind.Calligraphy, "Calligraphy", "A broad nib at an angle: thick and thin as the stroke turns"),
    ];

    public static string NameOf(PenKind pen) => All.FirstOrDefault(kind => kind.Pen == pen).Name ?? "Pen";
}
