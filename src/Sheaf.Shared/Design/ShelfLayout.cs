namespace Sheaf.Shared.Design;

/// <summary>
/// Where the tiles of a shelf go, in pixels: side by side in a row that slides, wrapped in a grid, or one per line
/// in a list. <paramref name="Width"/> is the width the shelf has.
/// </summary>
public readonly record struct ShelfLayout(ShelfView View, Size TileSize, int GapX, int GapY, int ListRowHeight, int Width)
{
    /// <summary>From one tile's left edge to the next one's.</summary>
    public int PitchX => TileSize.Width + GapX;

    public int Columns => Math.Max(1, (Width + GapX) / PitchX);

    /// <summary>How far the row can slide: until its last tile is at the right edge.</summary>
    public float MaxOffset(int count) => View == ShelfView.Row ? Math.Max(0, count * PitchX - GapX - Width) : 0;

    /// <summary>Where a tile is, with the row slid along by <paramref name="offset"/>.</summary>
    public Rectangle Tile(int index, float offset) => View switch
    {
        ShelfView.Row => new Rectangle((int)MathF.Round(index * PitchX - offset), 0, TileSize.Width, TileSize.Height),
        ShelfView.List => new Rectangle(0, index * ListRowHeight, Width, ListRowHeight),
        _ => new Rectangle(index % Columns * PitchX, index / Columns * (TileSize.Height + GapY), TileSize.Width, TileSize.Height),
    };

    /// <summary>How tall the shelf is with <paramref name="shown"/> of its <paramref name="count"/> tiles showing.</summary>
    public int Height(int count, int shown) => View switch
    {
        ShelfView.Row => count == 0 ? 0 : TileSize.Height,
        ShelfView.List => shown * ListRowHeight,
        _ => shown == 0 ? 0 : (shown + Columns - 1) / Columns * (TileSize.Height + GapY) - GapY,
    };

    /// <summary>
    /// How many tiles show: all of them in the row, or when <paramref name="expanded"/>, or with no limit
    /// (<paramref name="collapsedRows"/> 0); otherwise that many rows' worth.
    /// </summary>
    public int Shown(int count, int collapsedRows, bool expanded) => View == ShelfView.Row || expanded || collapsedRows <= 0
        ? count : Math.Min(count, collapsedRows * (View == ShelfView.Grid ? Columns : 1));

    /// <summary>The row slid to <paramref name="offset"/>, then to the nearest tile's edge, within its ends.</summary>
    public float Snapped(float offset, int count) =>
        Math.Clamp(MathF.Round(Math.Clamp(offset, 0, MaxOffset(count)) / PitchX) * PitchX, 0, MaxOffset(count));

    /// <summary>The first tile the row shows once it settles at <paramref name="offset"/>.</summary>
    public int FirstShown(float offset, int count) =>
        View == ShelfView.Row ? Math.Clamp((int)MathF.Round(offset / PitchX), 0, Math.Max(0, count - 1)) : 0;

    /// <summary>How many tiles fit in view in the row; all of them otherwise.</summary>
    public int ShownCount(int count) => View == ShelfView.Row ? Math.Max(1, (Width + GapX) / PitchX) : count;
}
