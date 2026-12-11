namespace Sheaf.Shared.Editing;

/// <summary>The parts of a crop box a pointer can take hold of: an edge, a corner (two edges) or the whole box.</summary>
[Flags]
public enum CropEdges { None = 0, Left = 1, Top = 2, Right = 4, Bottom = 8, Whole = Left | Top | Right | Bottom }

/// <summary>
/// The box that says how much of a picture to keep, in fractions of the picture (0 to 1 each way), and how dragging
/// its edges, corners or middle changes it. It never leaves the picture or gets smaller than <see cref="Smallest"/>.
/// </summary>
public static class CropFrame
{
    public const float Smallest = 0.05f;

    public static readonly RectangleF All = new(0, 0, 1, 1);

    /// <summary>
    /// What a pointer at <paramref name="at"/> takes hold of: the edges within reach (<paramref name="reachX"/> and
    /// <paramref name="reachY"/>, in fractions), else the whole box when inside it, else nothing.
    /// </summary>
    public static CropEdges HandleAt(RectangleF part, PointF at, float reachX, float reachY)
    {
        bool acrossIt = at.X >= part.Left - reachX && at.X <= part.Right + reachX;
        bool downIt = at.Y >= part.Top - reachY && at.Y <= part.Bottom + reachY;
        if (!acrossIt || !downIt) return CropEdges.None;
        CropEdges edges = CropEdges.None;
        // The nearer of two edges wins, for a box squeezed narrower than the reach.
        if (Math.Abs(at.X - part.Left) <= reachX && Math.Abs(at.X - part.Left) <= Math.Abs(at.X - part.Right)) edges |= CropEdges.Left;
        else if (Math.Abs(at.X - part.Right) <= reachX) edges |= CropEdges.Right;
        if (Math.Abs(at.Y - part.Top) <= reachY && Math.Abs(at.Y - part.Top) <= Math.Abs(at.Y - part.Bottom)) edges |= CropEdges.Top;
        else if (Math.Abs(at.Y - part.Bottom) <= reachY) edges |= CropEdges.Bottom;
        if (edges != CropEdges.None) return edges;
        return part.Contains(at) ? CropEdges.Whole : CropEdges.None;
    }

    /// <summary>The box after dragging <paramref name="edges"/> of <paramref name="start"/> by a distance, in fractions.</summary>
    public static RectangleF Drag(RectangleF start, CropEdges edges, float dx, float dy)
    {
        if (edges == CropEdges.Whole)
        {
            float x = Math.Clamp(start.X + dx, 0, 1 - start.Width), y = Math.Clamp(start.Y + dy, 0, 1 - start.Height);
            return new RectangleF(x, y, start.Width, start.Height);
        }
        float left = start.Left, top = start.Top, right = start.Right, bottom = start.Bottom;
        if (edges.HasFlag(CropEdges.Left)) left = Math.Clamp(left + dx, 0, right - Smallest);
        if (edges.HasFlag(CropEdges.Right)) right = Math.Clamp(right + dx, left + Smallest, 1);
        if (edges.HasFlag(CropEdges.Top)) top = Math.Clamp(top + dy, 0, bottom - Smallest);
        if (edges.HasFlag(CropEdges.Bottom)) bottom = Math.Clamp(bottom + dy, top + Smallest, 1);
        return RectangleF.FromLTRB(left, top, right, bottom);
    }

    /// <summary>Whether the box keeps the whole picture, so cropping would change nothing.</summary>
    public static bool IsWhole(RectangleF part) => part.Left <= 0.001f && part.Top <= 0.001f && part.Right >= 0.999f && part.Bottom >= 0.999f;
}
