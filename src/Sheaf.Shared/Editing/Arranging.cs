using System.Drawing;
using Sheaf.Core.Editing;
using SkiaSharp;

namespace Sheaf.Shared.Editing;

/// <summary>Which edges or middles <see cref="Arranging.Align"/> lines objects up on.</summary>
public enum AlignEdge { Left, Centre, Right, Top, Middle, Bottom }

/// <summary>
/// Arranging what is on a page, as a drawing app does: lining objects up, spacing them evenly, their order in the
/// page's stack, groups, locking and hiding, turning by any angle and resizing several in one box. Only the sums: the
/// editor takes the undo step before and draws the page after.
/// </summary>
public static class Arranging
{
    /// <summary>The box round objects as they show on the page (turned ones by their corners).</summary>
    public static RectangleF Box(IEnumerable<PageObject> items) => items.Select(ShapeGeometry.VisibleBounds).Aggregate(RectangleF.Union);

    // Lining up and spacing -------------------------------------------------------------------------------------

    /// <summary>
    /// Lines objects up: several against the edges or middles of the box round them all, one against its page.
    /// Locked objects stay where they are, but count for the box.
    /// </summary>
    public static void Align(IReadOnlyList<PageObject> items, AlignEdge edge, PageEntry page)
    {
        if (items.Count == 0) return;
        RectangleF area = items.Count == 1 ? new RectangleF(0, 0, page.Width, page.Height) : Box(items);
        foreach (PageObject item in items.Where(item => !item.Locked))
        {
            RectangleF b = ShapeGeometry.VisibleBounds(item);
            float dx = edge switch
            {
                AlignEdge.Left => area.Left - b.Left,
                AlignEdge.Centre => area.Left + (area.Width - b.Width) / 2 - b.Left,
                AlignEdge.Right => area.Right - b.Right,
                _ => 0,
            };
            float dy = edge switch
            {
                AlignEdge.Top => area.Top - b.Top,
                AlignEdge.Middle => area.Top + (area.Height - b.Height) / 2 - b.Top,
                AlignEdge.Bottom => area.Bottom - b.Bottom,
                _ => 0,
            };
            item.Offset(dx, dy);
        }
    }

    public static bool CanDistribute(IReadOnlyCollection<PageObject> items) => items.Count(item => !item.Locked) >= 3;

    /// <summary>Spaces three or more objects evenly between the outermost two, by their middles, across or down.</summary>
    public static void Distribute(IReadOnlyList<PageObject> items, bool across)
    {
        if (!CanDistribute(items)) return;
        float Middle(PageObject item)
        {
            RectangleF b = ShapeGeometry.VisibleBounds(item);
            return across ? b.X + b.Width / 2 : b.Y + b.Height / 2;
        }
        var ordered = items.Where(item => !item.Locked).OrderBy(Middle).ToList();
        float first = Middle(ordered[0]), step = (Middle(ordered[^1]) - first) / (ordered.Count - 1);
        for (int i = 1; i < ordered.Count - 1; i++)
        {
            float by = first + step * i - Middle(ordered[i]);
            ordered[i].Offset(across ? by : 0, across ? 0 : by);
        }
    }

    // The order in the page's stack (the end of the list is on top) ---------------------------------------------

    /// <summary>Moves the chosen objects to the top of the page's stack (or the bottom), keeping their own order. False when nothing moved.</summary>
    public static bool ToEnd(List<PageObject> objects, IReadOnlyCollection<PageObject> chosen, bool front)
    {
        var moving = objects.Where(item => chosen.Contains(item)).ToList();
        var rest = objects.Where(item => !chosen.Contains(item)).ToList();
        List<PageObject> order = front ? [.. rest, .. moving] : [.. moving, .. rest];
        if (order.SequenceEqual(objects)) return false;
        objects.Clear();
        objects.AddRange(order);
        return true;
    }

    /// <summary>
    /// Moves each chosen object one place up the stack (or down), past the object next to it that isn't chosen.
    /// False when nothing moved (already at that end).
    /// </summary>
    public static bool Step(List<PageObject> objects, IReadOnlyCollection<PageObject> chosen, bool forward)
    {
        bool moved = false;
        // From the end they move towards, so each moves one place and none leapfrogs another.
        IEnumerable<int> indexes = forward ? Enumerable.Range(0, objects.Count).Reverse() : Enumerable.Range(0, objects.Count);
        foreach (int i in indexes.ToList())
        {
            int next = forward ? i + 1 : i - 1;
            if (next < 0 || next >= objects.Count || !chosen.Contains(objects[i]) || chosen.Contains(objects[next])) continue;
            (objects[i], objects[next]) = (objects[next], objects[i]);
            moved = true;
        }
        return moved;
    }

    public static bool CanStep(List<PageObject> objects, IReadOnlyCollection<PageObject> chosen, bool forward)
    {
        if (chosen.Count == 0) return false;
        int end = forward ? objects.FindLastIndex(item => !chosen.Contains(item)) : objects.FindIndex(item => !chosen.Contains(item));
        if (end < 0) return false;
        return forward ? objects.FindIndex(chosen.Contains) < end : objects.FindLastIndex(chosen.Contains) > end;
    }

    // Groups, locking and hiding ------------------------------------------------------------------------------------

    /// <summary>Two or more objects not already one group.</summary>
    public static bool CanGroup(IReadOnlyCollection<PageObject> chosen) =>
        chosen.Count > 1 && !(chosen.All(item => item.Group is not null) && chosen.Select(item => item.Group).Distinct().Count() == 1);

    public static bool CanUngroup(IReadOnlyCollection<PageObject> chosen) => chosen.Any(item => item.Group is not null);

    /// <summary>
    /// Joins the objects into one group, which chooses and moves as one, and brings them together in the stack at the
    /// place of the topmost, so the group is one layer in the Layers list.
    /// </summary>
    public static void Group(List<PageObject> objects, IReadOnlyCollection<PageObject> chosen)
    {
        if (!CanGroup(chosen)) return;
        var group = Guid.NewGuid();
        foreach (PageObject item in chosen) (item.Group, item.GroupName) = (group, "");
        int top = objects.FindLastIndex(chosen.Contains);
        var members = objects.Where(chosen.Contains).ToList();
        List<PageObject> below = [.. objects.Take(top + 1).Where(item => !chosen.Contains(item))];
        List<PageObject> above = [.. objects.Skip(top + 1)];
        objects.Clear();
        objects.AddRange([.. below, .. members, .. above]);
    }

    public static void Ungroup(IReadOnlyCollection<PageObject> chosen)
    {
        foreach (PageObject item in chosen) (item.Group, item.GroupName) = (null, "");
    }

    /// <summary>Locks or unlocks: a locked object can't be chosen on the page, moved, erased or deleted. False when none changed.</summary>
    public static bool SetLocked(IEnumerable<PageObject> items, bool locked) => SetEach(items, item => item.Locked, (item, value) => item.Locked = value, locked);

    /// <summary>Hides or shows: a hidden object isn't drawn, chosen or saved into the PDF's look, but stays in the Layers list.</summary>
    public static bool SetHidden(IEnumerable<PageObject> items, bool hidden) => SetEach(items, item => item.Hidden, (item, value) => item.Hidden = value, hidden);

    static bool SetEach(IEnumerable<PageObject> items, Func<PageObject, bool> get, Action<PageObject, bool> set, bool value)
    {
        bool changed = false;
        foreach (PageObject item in items.Where(item => get(item) != value))
        {
            set(item, value);
            changed = true;
        }
        return changed;
    }

    /// <summary>
    /// Puts a page's objects in a new order (top first), each in the group given or in none: what dragging layers in
    /// the Layers list does. A group left with one object stops being one. False when the list doesn't hold exactly the
    /// page's objects, or nothing changed.
    /// </summary>
    public static bool Restack(List<PageObject> objects, IReadOnlyList<(PageObject Item, Guid? Group)> topFirst)
    {
        if (topFirst.Count != objects.Count || topFirst.Select(entry => entry.Item).Distinct(ReferenceEqualityComparer.Instance).Count() != objects.Count
            || topFirst.Any(entry => !objects.Contains(entry.Item))) return false;
        List<PageObject> order = [.. topFirst.Reverse().Select(entry => entry.Item)];
        bool changed = !order.SequenceEqual(objects) || topFirst.Any(entry => entry.Item.Group != entry.Group);
        if (!changed) return false;
        objects.Clear();
        foreach (var (item, group) in topFirst.Reverse())
        {
            if (item.Group != group) item.GroupName = "";
            item.Group = group;
            objects.Add(item);
        }
        foreach (PageObject single in objects.Where(item => item.Group is not null).GroupBy(item => item.Group).Where(g => g.Count() < 2).SelectMany(g => g).ToList())
            (single.Group, single.GroupName) = (null, "");
        return true;
    }

    // Turning by any angle -------------------------------------------------------------------------------------------

    /// <summary>How near a right angle (in degrees) the turn handle settles onto it, as a magnet would.</summary>
    public const float RightAnglePull = 2;

    /// <summary>The steps Shift keeps the turn handle to, in degrees.</summary>
    public const float TurnStep = 15;

    /// <summary>
    /// The turn the handle gives, in degrees from where the turn began: the pointer's angle about the middle now, less
    /// where it was pressed, added to <paramref name="startAngle"/> (the angle the choice already shows). With
    /// <paramref name="steps"/> (Shift) it keeps to 15° steps; otherwise it settles onto a right angle when within 2° of
    /// one. The result is how far to turn from the start, between -180 and 180.
    /// </summary>
    public static float HandleTurn(PointF centre, PointF pressed, PointF now, float startAngle, bool steps)
    {
        double turn = EditorGeometry.AngleOf(centre, now) - EditorGeometry.AngleOf(centre, pressed);
        double shown = startAngle + turn;
        if (steps) shown = Math.Round(shown / TurnStep) * TurnStep;
        else
        {
            double nearest = Math.Round(shown / 90) * 90;
            if (Math.Abs(shown - nearest) <= RightAnglePull) shown = nearest;
        }
        return (float)EditorGeometry.Normalize(shown - startAngle);
    }

    /// <summary>
    /// Turns objects about <paramref name="pivot"/> by <paramref name="degrees"/> clockwise, from how they were
    /// (<c>Was</c>), so a drag can turn them afresh at every move. Shapes, text and pictures keep their form and turn
    /// about their middle, which goes round the pivot; lines and drawings have their points moved round.
    /// </summary>
    public static void Turn(IReadOnlyList<(PageObject Item, PageObject Was)> items, float degrees, PointF pivot)
    {
        SKMatrix turn = SKMatrix.CreateRotationDegrees(degrees, pivot.X, pivot.Y);
        foreach (var (item, was) in items)
        {
            if (!EditorGeometry.Turnable(item) || item.Locked) continue;
            if (ShapeGeometry.TurnsAsBox(item.Kind))
            {
                float x = was.X + was.Width / 2, y = was.Y + was.Height / 2;
                SKPoint middle = turn.MapPoint(x, y);
                item.Bounds = was.Bounds;
                item.Offset(middle.X - x, middle.Y - y);
                // What was rubbed out is in the object's own frame, so it turns with it as it is.
                item.Erased = [.. was.Erased.Select(path => path.ToList())];
                item.Rotation = EditorGeometry.Normalize(was.Rotation + degrees);
                continue;
            }
            item.Strokes = [.. was.Strokes.Select(stroke => stroke.ToList())];
            item.Erased = [.. was.Erased.Select(path => path.ToList())];
            item.Bounds = was.Bounds;
            EditorGeometry.Transform(item, turn);
        }
    }

    // Resizing several in one box ------------------------------------------------------------------------------------

    /// <summary>
    /// Resizes objects from the box round them all (<paramref name="from"/>) into <paramref name="to"/>, each from how
    /// it was, as a design app resizes a selection: lines and drawings have their points moved; a shape, text or
    /// picture gets a new box, a turned one keeping its turn (its middle moves with the box, and its sides scale along
    /// the page's axes they lie closest to). With <paramref name="scaleText"/> text grows or shrinks with the box (several
    /// objects); without, a text box only gets the new width and its text wraps again (one text box on its own).
    /// </summary>
    public static void ResizeInto(IReadOnlyList<(PageObject Item, PageObject Was)> items, RectangleF from, RectangleF to, bool scaleText)
    {
        float sx = from.Width < 0.01f ? 1 : to.Width / from.Width, sy = from.Height < 0.01f ? 1 : to.Height / from.Height;
        PointF Map(PointF p) => new(to.X + (p.X - from.X) * sx, to.Y + (p.Y - from.Y) * sy);
        foreach (var (item, was) in items)
        {
            if (item.Locked) continue;
            item.Bounds = was.Bounds;
            item.Strokes = [.. was.Strokes.Select(stroke => stroke.ToList())];
            item.Erased = [.. was.Erased.Select(path => path.ToList())];
            item.ErasedWidths = [.. was.ErasedWidths];
            item.FontSize = was.FontSize;
            item.Spans = [.. was.Spans.Select(span => span with { })];
            if (!ShapeGeometry.TurnsAsBox(item.Kind) && item.Strokes.Count > 0)
            {
                EditorGeometry.Transform(item, new SKMatrix(sx, 0, to.X - from.X * sx, 0, sy, to.Y - from.Y * sy, 0, 0, 1));
                continue;
            }
            PointF middle = Map(new PointF(was.X + was.Width / 2, was.Y + was.Height / 2));
            bool across = Math.Abs(Math.Abs(EditorGeometry.Normalize(was.Rotation)) - 90) < 45;
            float width = was.Width * (across ? sy : sx), height = was.Height * (across ? sx : sy);
            if (item.Kind == MarkKind.Text && scaleText)
                item.FontSize = Math.Max(1, was.FontSize * MathF.Sqrt(Math.Abs(sx * sy)));
            item.Resize(new RectangleF(middle.X - width / 2, middle.Y - height / 2, Math.Max(1, width), Math.Max(1, height)));
        }
    }

    /// <summary>
    /// The box a selection is resized into when a handle is dragged to <paramref name="to"/>: corners 0 to 3 (top
    /// left, top right, bottom right, bottom left) move two sides, sides 4 to 7 (top, right, bottom, left) one. With
    /// <paramref name="keepShape"/> a corner keeps the box's proportions. Never thinner than <paramref name="least"/>.
    /// </summary>
    public static RectangleF Dragged(RectangleF box, int handle, PointF to, bool keepShape, float least = 2)
    {
        float left = box.Left, top = box.Top, right = box.Right, bottom = box.Bottom;
        if (handle is 0 or 3 or 7) left = Math.Min(to.X, right - least);
        if (handle is 1 or 2 or 5) right = Math.Max(to.X, left + least);
        if (handle is 0 or 1 or 4) top = Math.Min(to.Y, bottom - least);
        if (handle is 2 or 3 or 6) bottom = Math.Max(to.Y, top + least);
        if (keepShape && handle < 4 && box.Width > 0.01f && box.Height > 0.01f)
        {
            // By how far the pointer has come along the box's diagonal, so either way of dragging feels the same.
            float scale = Math.Max((right - left) / box.Width, (bottom - top) / box.Height);
            float width = box.Width * scale, height = box.Height * scale;
            if (handle is 0 or 3) left = right - width; else right = left + width;
            if (handle is 0 or 1) top = bottom - height; else bottom = top + height;
        }
        return RectangleF.FromLTRB(left, top, right, bottom);
    }
}

/// <summary>A row of the Layers list: an object, or a group's heading with its members under it.</summary>
public sealed record LayerRow(PageObject? Item, IReadOnlyList<PageObject> Members, string Name, string Icon, bool Hidden, bool Locked, int Depth)
{
    public bool IsGroup => Item is null;

    public Guid? Group => IsGroup ? Members[0].Group : Item!.Group;
}

/// <summary>The Layers list and the History list as rows, for any screen to show.</summary>
public static class ArrangeLists
{
    /// <summary>
    /// A page's objects top first, as a drawing app's layer list shows them: a group as a heading at the place of its
    /// topmost member, with all its members under it, top first.
    /// </summary>
    public static List<LayerRow> Layers(PageEntry page)
    {
        var rows = new List<LayerRow>();
        var listed = new HashSet<Guid>();
        foreach (PageObject item in Enumerable.Reverse(page.Objects))
        {
            if (item.Group is not { } group)
            {
                rows.Add(new LayerRow(item, [item], ToolStyles.Describe(item), ToolStyles.IconOf(item), item.Hidden, item.Locked, 0));
                continue;
            }
            if (!listed.Add(group)) continue;
            List<PageObject> members = [.. Enumerable.Reverse(page.Objects).Where(other => other.Group == group)];
            rows.Add(new LayerRow(null, members, ToolStyles.GroupTitle(members), "group", members.All(m => m.Hidden), members.All(m => m.Locked), 0));
            rows.AddRange(members.Select(m => new LayerRow(m, [m], ToolStyles.Describe(m), ToolStyles.IconOf(m), m.Hidden, m.Locked, 1)));
        }
        return rows;
    }

    /// <summary>The page's order and groups the Layers list stands for, top first, for <see cref="Arranging.Restack"/>.</summary>
    public static List<(PageObject Item, Guid? Group)> Stack(IEnumerable<LayerRow> rows) =>
        [.. rows.Where(row => !row.IsGroup).Select(row => (row.Item!, row.Item!.Group))];

    /// <summary>
    /// Every version of the document by name, oldest first ("Opened", then what each step did), and which is shown
    /// now: tapping one goes to it with <see cref="EditHistory.GoTo"/>.
    /// </summary>
    public static (List<string> Steps, int Current) History(EditHistory history, EditDocument current)
    {
        IReadOnlyList<EditDocument> versions = history.Versions(current);
        var steps = new List<string>(versions.Count) { history.IsFull ? "Earlier Steps" : "Opened" };
        for (int i = 1; i < versions.Count; i++) steps.Add(EditHistory.StepName(versions[i - 1], versions[i]));
        return (steps, history.UndoCount);
    }
}
