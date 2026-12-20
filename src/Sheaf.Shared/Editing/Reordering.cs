namespace Sheaf.Shared.Editing;

/// <summary>
/// The sums of dragging one item of a list (a page in the page strip) to another place: where it would land from
/// where it is held, and how far each other item steps aside meanwhile. Items may be of different sizes.
/// </summary>
public static class Reordering
{
    /// <summary>
    /// Where the dragged item lands (its index in the list once moved): among the other items, after every one whose
    /// middle its own middle has passed.
    /// </summary>
    /// <param name="starts">Each item's start (top), in order.</param>
    /// <param name="sizes">Each item's size (height).</param>
    /// <param name="dragged">The item held.</param>
    /// <param name="middle">Where the held item's middle is now.</param>
    public static int Target(IReadOnlyList<double> starts, IReadOnlyList<double> sizes, int dragged, double middle)
    {
        int target = 0;
        for (int i = 0; i < starts.Count; i++)
            if (i != dragged && starts[i] + sizes[i] / 2 < middle) target++;
        return target;
    }

    /// <summary>
    /// How far an item steps aside while <paramref name="dragged"/> is held over <paramref name="target"/>: the held
    /// item's room (its size and the gap) up for those it has passed going down, down for those going up, else 0.
    /// </summary>
    public static double Shift(int item, int dragged, int target, double room)
    {
        if (item == dragged) return 0;
        if (target > dragged && item > dragged && item <= target) return -room;
        if (target < dragged && item >= target && item < dragged) return room;
        return 0;
    }

    /// <summary>
    /// Where the held item settles when let go over <paramref name="target"/>: its start in the list as it will be,
    /// given each item's start and size as they are now (the gaps between them stay as they are).
    /// </summary>
    public static double Landing(IReadOnlyList<double> starts, IReadOnlyList<double> sizes, int dragged, int target)
    {
        if (target == dragged) return starts[dragged];
        if (target < dragged) return starts[target];
        // Going down: it ends where the item it passed last ended, less its own size.
        return starts[target] + sizes[target] - sizes[dragged];
    }

    /// <summary>The index <see cref="PageOperations.Move"/> takes (the item it should come before) for a drop at <paramref name="target"/>.</summary>
    public static int Before(int dragged, int target) => target > dragged ? target + 1 : target;
}
