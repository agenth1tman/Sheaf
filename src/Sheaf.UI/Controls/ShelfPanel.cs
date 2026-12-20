using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;

namespace Sheaf.UI.Controls;

/// <summary>
/// Home's notebooks in rows, each row standing on a frosted ledge (<see cref="Ledge"/>) drawn behind the covers at
/// <see cref="LedgeAt"/> below the row's top. Cells are <see cref="CellWidth"/> wide; with <see cref="Columns"/> set
/// they share the width instead (a phone's three across). With <see cref="MaxRows"/> set, only that many rows show
/// (Home's two, as 1.2's are); the cells past them get no room and <see cref="Hidden"/> says how many.
/// </summary>
public sealed class ShelfPanel : Panel
{
    public static readonly StyledProperty<double> CellWidthProperty = AvaloniaProperty.Register<ShelfPanel, double>(nameof(CellWidth), 128);
    public static readonly StyledProperty<double> GapProperty = AvaloniaProperty.Register<ShelfPanel, double>(nameof(Gap), 26);
    public static readonly StyledProperty<double> LineGapProperty = AvaloniaProperty.Register<ShelfPanel, double>(nameof(LineGap), 28);
    public static readonly StyledProperty<int> ColumnsProperty = AvaloniaProperty.Register<ShelfPanel, int>(nameof(Columns));
    public static readonly StyledProperty<double> CoverRatioProperty = AvaloniaProperty.Register<ShelfPanel, double>(nameof(CoverRatio), 172.0 / 128);
    public static readonly StyledProperty<int> MaxRowsProperty = AvaloniaProperty.Register<ShelfPanel, int>(nameof(MaxRows));

    readonly List<Rect> _rows = [];

    static ShelfPanel()
    {
        AffectsMeasure<ShelfPanel>(CellWidthProperty, GapProperty, LineGapProperty, ColumnsProperty, CoverRatioProperty, MaxRowsProperty);
    }

    public double CellWidth { get => GetValue(CellWidthProperty); set => SetValue(CellWidthProperty, value); }

    public double Gap { get => GetValue(GapProperty); set => SetValue(GapProperty, value); }

    public double LineGap { get => GetValue(LineGapProperty); set => SetValue(LineGapProperty, value); }

    /// <summary>When above 0, that many cells share each row's width.</summary>
    public int Columns { get => GetValue(ColumnsProperty); set => SetValue(ColumnsProperty, value); }

    /// <summary>When above 0, the most rows shown; the cells past them are left out.</summary>
    public int MaxRows { get => GetValue(MaxRowsProperty); set => SetValue(MaxRowsProperty, value); }

    /// <summary>How many cells <see cref="MaxRows"/> left out at the last measure.</summary>
    public int Hidden { get; private set; }

    int Shown(int perRow) => MaxRows > 0 && perRow < int.MaxValue / MaxRows ? Math.Min(Children.Count, perRow * MaxRows) : Children.Count;

    /// <summary>A cover's height over its width; the ledge runs under the covers' feet.</summary>
    public double CoverRatio { get => GetValue(CoverRatioProperty); set => SetValue(CoverRatioProperty, value); }

    /// <summary>How far below a row's top its ledge is: the covers' height.</summary>
    public double LedgeAt => Cell(Bounds.Width) * CoverRatio;

    double Cell(double width) => Columns > 0 && double.IsFinite(width) && width > 0 ? Math.Max(40, (width - Gap * (Columns - 1)) / Columns) : CellWidth;

    int PerRow(double width, double cell) => Columns > 0 ? Columns : Math.Max(1, double.IsFinite(width) ? (int)((width + Gap) / (cell + Gap)) : int.MaxValue);

    protected override Size MeasureOverride(Size available)
    {
        double cell = Cell(available.Width);
        int perRow = PerRow(available.Width, cell);
        double height = 0, rowHeight = 0, widest = 0;
        int inRow = 0, shown = Shown(perRow);
        Hidden = Children.Count - shown;
        foreach (Control child in Children.Take(shown))
        {
            child.Measure(new Size(cell, double.PositiveInfinity));
            rowHeight = Math.Max(rowHeight, child.DesiredSize.Height);
            if (++inRow == perRow)
            {
                height += rowHeight + LineGap;
                widest = Math.Max(widest, perRow * cell + (perRow - 1) * Gap);
                rowHeight = 0;
                inRow = 0;
            }
        }
        if (inRow > 0)
        {
            height += rowHeight;
            widest = Math.Max(widest, inRow * cell + (inRow - 1) * Gap);
        }
        else if (height > 0) height -= LineGap;
        return new Size(double.IsFinite(available.Width) ? available.Width : widest, height);
    }

    protected override Size ArrangeOverride(Size final)
    {
        double cell = Cell(final.Width);
        int perRow = PerRow(final.Width, cell);
        _rows.Clear();
        double y = 0, rowHeight = 0;
        int inRow = 0, shown = Shown(perRow);
        var row = new List<Control>();
        void Close()
        {
            if (row.Count == 0) return;
            for (int i = 0; i < row.Count; i++) row[i].Arrange(new Rect(i * (cell + Gap), y, cell, rowHeight));
            _rows.Add(new Rect(0, y, row.Count * cell + (row.Count - 1) * Gap, rowHeight));
            y += rowHeight + LineGap;
            row.Clear();
            rowHeight = 0;
        }
        foreach (Control child in Children.Skip(shown)) child.Arrange(default);
        foreach (Control child in Children.Take(shown))
        {
            row.Add(child);
            rowHeight = Math.Max(rowHeight, child.DesiredSize.Height);
            if (++inRow == perRow)
            {
                Close();
                inRow = 0;
            }
        }
        Close();
        Arranged?.Invoke(this, EventArgs.Empty);
        return final;
    }

    /// <summary>Each row's place after the last arrange, for the ledges drawn behind it (<see cref="ShelfLedges"/>).</summary>
    public IReadOnlyList<Rect> Rows => _rows;

    /// <summary>The ledge's thickness for the cells' size.</summary>
    public double LedgeThickness => Math.Max(7, 9 * Cell(Bounds.Width) / 128);

    /// <summary>The rows were laid out again.</summary>
    public event EventHandler? Arranged;
}

/// <summary>
/// The frosted ledges under a <see cref="ShelfPanel"/>'s rows, drawn behind it (a panel can't draw under its own
/// children): each reaches a little past its row at both ends, and runs edge to edge when cells share the width.
/// </summary>
public sealed class ShelfLedges : Control
{
    ShelfPanel? _shelf;

    public ShelfLedges()
    {
        IsHitTestVisible = false;
    }

    /// <summary>The shelf whose rows stand on these ledges.</summary>
    public ShelfPanel? Shelf
    {
        get => _shelf;
        set
        {
            if (_shelf == value) return;
            if (_shelf is not null) _shelf.Arranged -= Redraw;
            _shelf = value;
            if (_shelf is not null) _shelf.Arranged += Redraw;
            InvalidateVisual();
        }
    }

    void Redraw(object? sender, EventArgs e) => InvalidateVisual();

    public override void Render(Avalonia.Media.DrawingContext context)
    {
        if (_shelf is not { IsEffectivelyVisible: true } shelf || shelf.TranslatePoint(new Point(0, 0), this) is not { } origin) return;
        double at = shelf.LedgeAt, thick = shelf.LedgeThickness;
        foreach (Rect row in shelf.Rows)
        {
            double left = origin.X + row.X - 14, right = origin.X + (shelf.Columns > 0 ? shelf.Bounds.Width + 14 : row.Right + 14);
            using (context.PushTransform(Matrix.CreateTranslation(left, origin.Y + row.Y + at)))
                Ledge.Draw(this, context, new Size(right - left, thick));
        }
    }
}

/// <summary>Holds its child at a fixed height for its width (a cover's 172 for 128).</summary>
public sealed class AspectBox : Decorator
{
    public static readonly StyledProperty<double> RatioProperty = AvaloniaProperty.Register<AspectBox, double>(nameof(Ratio), 172.0 / 128);

    static AspectBox()
    {
        AffectsMeasure<AspectBox>(RatioProperty);
    }

    public double Ratio { get => GetValue(RatioProperty); set => SetValue(RatioProperty, value); }

    protected override Size MeasureOverride(Size available)
    {
        double width = double.IsFinite(available.Width) ? available.Width : 128;
        var size = new Size(width, width * Ratio);
        Child?.Measure(size);
        return size;
    }

    protected override Size ArrangeOverride(Size final)
    {
        Child?.Arrange(new Rect(final));
        return final;
    }
}
