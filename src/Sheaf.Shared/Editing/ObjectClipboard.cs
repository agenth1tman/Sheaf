using Sheaf.Core.Editing;

namespace Sheaf.Shared.Editing;

/// <summary>
/// Objects copied in Sheaf, kept in the app so they paste onto any page of any open document. The system's
/// clipboard gets only a mark saying so, with a stamp to tell copies apart: pasting knows from it whether what is
/// there now is Sheaf's or something copied in another app since.
/// </summary>
public static class ObjectClipboard
{
    /// <summary>The name of the mark put on the system's clipboard.</summary>
    public const string Mark = "Sheaf.PageObjects";

    static List<PageObject> _objects = [];

    /// <summary>The stamp of the latest copy, to put on the system's clipboard under <see cref="Mark"/>.</summary>
    public static string Stamp { get; private set; } = "";

    public static bool HasObjects => _objects.Count > 0;

    /// <summary>Keeps copies of <paramref name="items"/> and gives them a new stamp.</summary>
    public static void Copy(IEnumerable<PageObject> items)
    {
        _objects = [.. items.Select(item => item.Clone())];
        Stamp = Guid.NewGuid().ToString("N");
    }

    /// <summary>Whether a stamp read from the system's clipboard is the one this copy put there.</summary>
    public static bool IsOurs(object? stamp) => stamp is string text && text.Length > 0 && text == Stamp;

    /// <summary>Fresh copies of what was copied, to add to a page.</summary>
    public static List<PageObject> Paste() => FreshCopies(_objects, 0);

    /// <summary>Copies with new ids, nudged along; copies of a group form a new group of their own.</summary>
    public static List<PageObject> FreshCopies(IEnumerable<PageObject> items, float offset)
    {
        var groups = new Dictionary<Guid, Guid>();
        return [.. items.Select(item =>
        {
            PageObject copy = item.Clone();
            copy.Id = Guid.NewGuid();
            if (copy.Group is { } group)
            {
                if (!groups.TryGetValue(group, out Guid fresh)) groups[group] = fresh = Guid.NewGuid();
                copy.Group = fresh;
            }
            copy.Offset(offset, offset);
            return copy;
        })];
    }

    /// <summary>Moves pasted objects to be centred on <paramref name="at"/>, or a little down and right of where they were copied from.</summary>
    public static void Place(List<PageObject> items, PointF? at)
    {
        RectangleF box = items.Select(ShapeGeometry.VisibleBounds).Aggregate(RectangleF.Union);
        PointF shift = at is { } point ? new PointF(point.X - (box.X + box.Width / 2), point.Y - (box.Y + box.Height / 2)) : new PointF(12, 12);
        foreach (PageObject item in items) item.Offset(shift.X, shift.Y);
    }

    /// <summary>Moves objects back onto a page when some of them would hang off it.</summary>
    public static void KeepOnPage(PageEntry entry, List<PageObject> items)
    {
        RectangleF box = items.Select(ShapeGeometry.VisibleBounds).Aggregate(RectangleF.Union);
        float dx = box.Width > entry.Width ? -box.X : Math.Clamp(0, -box.X, entry.Width - box.Right);
        float dy = box.Height > entry.Height ? -box.Y : Math.Clamp(0, -box.Y, entry.Height - box.Bottom);
        if (dx != 0 || dy != 0) foreach (PageObject item in items) item.Offset(dx, dy);
    }
}
