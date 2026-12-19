using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace Sheaf.UI.Controls;

/// <summary>
/// Cards in as many equal columns as fit at <see cref="MinCellWidth"/> or wider (one on a phone), rows as tall as
/// their tallest card.
/// </summary>
public sealed class CardGrid : Panel
{
    public static readonly StyledProperty<double> MinCellWidthProperty = AvaloniaProperty.Register<CardGrid, double>(nameof(MinCellWidth), 190);
    public static readonly StyledProperty<double> GapProperty = AvaloniaProperty.Register<CardGrid, double>(nameof(Gap), 18);

    static CardGrid()
    {
        AffectsMeasure<CardGrid>(MinCellWidthProperty, GapProperty);
    }

    public double MinCellWidth { get => GetValue(MinCellWidthProperty); set => SetValue(MinCellWidthProperty, value); }

    public double Gap { get => GetValue(GapProperty); set => SetValue(GapProperty, value); }

    (int Columns, double Cell) Layout(double width)
    {
        if (!double.IsFinite(width) || width <= 0) return (1, MinCellWidth);
        int columns = Math.Max(1, (int)((width + Gap) / (MinCellWidth + Gap)));
        return (columns, (width - Gap * (columns - 1)) / columns);
    }

    protected override Size MeasureOverride(Size available)
    {
        (int columns, double cell) = Layout(available.Width);
        double height = 0, row = 0;
        int i = 0;
        foreach (Control child in Children)
        {
            child.Measure(new Size(cell, double.PositiveInfinity));
            row = Math.Max(row, child.DesiredSize.Height);
            if (++i % columns == 0)
            {
                height += row + Gap;
                row = 0;
            }
        }
        height += i % columns == 0 ? (i > 0 ? -Gap : 0) : row;
        return new Size(double.IsFinite(available.Width) ? available.Width : columns * cell, Math.Max(0, height));
    }

    protected override Size ArrangeOverride(Size final)
    {
        (int columns, double cell) = Layout(final.Width);
        var children = Children.ToList();
        double y = 0;
        for (int start = 0; start < children.Count; start += columns)
        {
            var row = children.Skip(start).Take(columns).ToList();
            double height = row.Max(child => child.DesiredSize.Height);
            for (int j = 0; j < row.Count; j++) row[j].Arrange(new Rect(j * (cell + Gap), y, cell, height));
            y += height + Gap;
        }
        return final;
    }
}

/// <summary>
/// Home with no notebooks yet: the ledge with the dashed outline of a notebook standing on it, where the first one
/// will go.
/// </summary>
public sealed class EmptyLedge : Control
{
    public override void Render(DrawingContext context)
    {
        if (Bounds.Width <= 0 || Bounds.Height <= 0) return;
        double coverHeight = Math.Min(172, Bounds.Height - 20), coverWidth = coverHeight * 128 / 172;
        var board = new Rect(14, Bounds.Height - 12 - coverHeight, coverWidth, coverHeight);
        IBrush? line = this.TryFindResource("Line2", ActualThemeVariant, out object? found) ? found as IBrush : null;
        IBrush? soft = this.TryFindResource("AccentSoft", ActualThemeVariant, out object? s) ? s as IBrush : null;
        context.DrawRectangle(soft, new Pen(line, 1.5, new DashStyle([4, 3], 0)), NotebookCover.Board(board, coverWidth / 128));
        using (context.PushTransform(Matrix.CreateTranslation(0, Bounds.Height - 12)))
            Ledge.Draw(this, context, new Size(Bounds.Width, 9));
    }
}
