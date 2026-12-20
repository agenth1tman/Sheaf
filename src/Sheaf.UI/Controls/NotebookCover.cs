using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Sheaf.UI.Theme;

namespace Sheaf.UI.Controls;

/// <summary>
/// A notebook's cover as Atelier draws it: a matte board in its pigment, bound on the left (a darker strip with a
/// fine light line), lit from the top left, a hairline mark at the top and the title in italic serif at the bottom
/// left, white on dark pigments and ink on light ones. It casts a long soft shadow, as an object standing on a ledge.
/// Drawn to any size from a 128 × 172 design.
/// </summary>
public sealed class NotebookCover : Control
{
    public static readonly StyledProperty<int> CoverProperty = AvaloniaProperty.Register<NotebookCover, int>(nameof(Cover));

    public static readonly StyledProperty<string> TitleProperty = AvaloniaProperty.Register<NotebookCover, string>(nameof(Title), "");

    static readonly Typeface TitleFace = new(TextLook.Serif, FontStyle.Italic, FontWeight.Normal);
    static readonly IBrush Binding = new SolidColorBrush(Color.FromArgb(46, 0, 0, 0));
    static readonly IBrush BindingLine = new SolidColorBrush(Color.FromArgb(36, 255, 255, 255));
    static readonly IPen Edge = new Pen(new SolidColorBrush(Color.FromArgb(64, 0, 0, 0)), 0.5);
    static readonly IBrush Sheen = new LinearGradientBrush
    {
        StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
        EndPoint = new RelativePoint(0.55, 0.85, RelativeUnit.Relative),
        GradientStops = { new GradientStop(Color.FromArgb(41, 255, 255, 255), 0), new GradientStop(Color.FromArgb(0, 255, 255, 255), 0.5) },
    };

    static NotebookCover()
    {
        AffectsRender<NotebookCover>(CoverProperty, TitleProperty);
    }

    public int Cover
    {
        get => GetValue(CoverProperty);
        set => SetValue(CoverProperty, value);
    }

    public string Title
    {
        get => GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    /// <summary>The board's outline: nearly square at the binding, rounder at the open edge.</summary>
    public static RoundedRect Board(Rect box, double unit) => new(box, 3 * unit, 11 * unit, 11 * unit, 3 * unit);

    public override void Render(DrawingContext context)
    {
        var box = new Rect(Bounds.Size);
        if (box.Width < 20 || box.Height < 20) return;
        double unit = box.Width / 128;
        int argb = Cover | unchecked((int)0xFF000000);
        bool light = Atelier.IsLightCover(argb);
        RoundedRect board = Board(box, unit);
        var shadows = new BoxShadows(
            new BoxShadow { OffsetY = 1 * unit, Blur = 1 * unit, Color = Color.FromArgb(26, 0, 0, 0) },
            [new BoxShadow { OffsetY = 20 * unit, Blur = 30 * unit, Spread = -14 * unit, Color = Color.FromArgb(115, 0, 0, 0) }]);
        ShadowCache.Draw(context, this, board, shadows);
        context.DrawRectangle(new SolidColorBrush(Palettes.ToColor(argb)), Edge, board);
        using (context.PushClip(board))
        {
            context.FillRectangle(Binding, new Rect(0, 0, 7 * unit, box.Height));
            context.FillRectangle(BindingLine, new Rect(7 * unit, 0, 1 * unit, box.Height));
            context.FillRectangle(Sheen, box);
        }
        var mark = new SolidColorBrush(light ? Color.FromArgb(102, 20, 18, 14) : Color.FromArgb(140, 255, 255, 255));
        context.FillRectangle(mark, new Rect(20 * unit, 18 * unit, 16 * unit, Math.Max(1, unit)));

        var ink = new SolidColorBrush(light ? Color.FromArgb(219, 22, 20, 16) : Color.FromArgb(240, 255, 255, 255));
        var room = new Size(box.Width - 32 * unit, box.Height - 52 * unit);
        FormattedText title = Fitted(Title, room, unit, ink);
        context.DrawText(title, new Point(20 * unit, box.Height - 15 * unit - title.Height));
    }

    // Fitted titles, kept: working one out lays the text out up to nine sizes over, and Home draws every cover afresh
    // when it is built again (a notebook carried onto a shelf), 18 ms of a 72 ms hold-up at the end of the carry.
    static readonly Dictionary<(string Title, double Width, double Height, double Unit, Color Ink), FormattedText> FittedTitles = [];

    /// <summary>The title as large as fits, from 20 down to 12 (in the design's units), words kept whole where possible.</summary>
    static FormattedText Fitted(string title, Size room, double unit, IBrush ink)
    {
        var key = (title, Math.Round(room.Width, 1), Math.Round(room.Height, 1), Math.Round(unit, 3), (ink as ISolidColorBrush)?.Color ?? default);
        if (FittedTitles.TryGetValue(key, out FormattedText? kept)) return kept;
        if (FittedTitles.Count > 256) FittedTitles.Clear();
        return FittedTitles[key] = FitTitle(title, room, unit, ink);
    }

    static FormattedText FitTitle(string title, Size room, double unit, IBrush ink)
    {
        FormattedText Make(double size) => new(title, System.Globalization.CultureInfo.CurrentCulture, FlowDirection.LeftToRight, TitleFace, size * unit, ink)
        {
            MaxTextWidth = Math.Max(1, room.Width),
            LineHeight = size * unit * 1.02,
            MaxTextHeight = Math.Max(1, room.Height),
            Trimming = TextTrimming.CharacterEllipsis,
        };
        string[] words = title.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        for (double size = 20; size >= 12; size -= 1)
        {
            bool wordsFit = words.All(word => new FormattedText(word, System.Globalization.CultureInfo.CurrentCulture, FlowDirection.LeftToRight, TitleFace, size * unit, ink).Width <= room.Width);
            if (!wordsFit) continue;
            var whole = new FormattedText(title, System.Globalization.CultureInfo.CurrentCulture, FlowDirection.LeftToRight, TitleFace, size * unit, ink)
            {
                MaxTextWidth = Math.Max(1, room.Width),
                LineHeight = size * unit * 1.02,
            };
            if (whole.Height <= room.Height) return Make(size);
        }
        return Make(12);
    }
}

/// <summary>A shelf on Home: the spines of notebooks standing side by side, of slightly different heights.</summary>
public sealed class ShelfSpines : Control
{
    public static readonly StyledProperty<string> TitleProperty = AvaloniaProperty.Register<ShelfSpines, string>(nameof(Title), "");
    public static readonly StyledProperty<int> CountProperty = AvaloniaProperty.Register<ShelfSpines, int>(nameof(Count), 5);

    static readonly double[] Heights = [0.96, 0.88, 1, 0.92, 0.84];
    static readonly IPen Edge = new Pen(new SolidColorBrush(Color.FromArgb(64, 0, 0, 0)), 0.5);

    static ShelfSpines()
    {
        AffectsRender<ShelfSpines>(TitleProperty, CountProperty);
    }

    /// <summary>The shelf's name: it picks which pigments its spines are, so each shelf keeps its own.</summary>
    public string Title
    {
        get => GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    /// <summary>How many notebooks it holds: one spine each, up to five; none shows an empty shelf's outline.</summary>
    public int Count
    {
        get => GetValue(CountProperty);
        set => SetValue(CountProperty, value);
    }

    public override void Render(DrawingContext context)
    {
        var box = new Rect(Bounds.Size);
        if (box.Width < 20 || box.Height < 20) return;
        double unit = box.Width / 128, gap = 3 * unit, width = (box.Width - gap * 4) / 5;
        if (Count <= 0)
        {
            // Empty: the outline of where spines would stand, as the empty ledge draws one.
            if (!this.TryFindResource("Line", ActualThemeVariant, out object? found) || found is not IBrush line) return;
            var dashed = new Pen(line, Math.Max(1, unit), new DashStyle([4, 3], 0));
            context.DrawRectangle(null, dashed, new RoundedRect(new Rect(0, box.Height * 0.12, width * 2 + gap, box.Height * 0.88).Deflate(unit), 3 * unit));
            return;
        }
        int seed = 0;
        foreach (char c in Title) seed = seed * 31 + c;
        var covers = Atelier.Covers;
        for (int i = 0; i < Math.Min(5, Count); i++)
        {
            int argb = covers[(int)((uint)(seed + i * 3) % (uint)covers.Count)].Argb;
            double height = box.Height * Heights[i];
            var spine = new Rect(i * (width + gap), box.Height - height, width, height);
            var shadow = new BoxShadows(new BoxShadow { OffsetY = 16 * unit, Blur = 26 * unit, Spread = -12 * unit, Color = Color.FromArgb(102, 0, 0, 0) });
            ShadowCache.Draw(context, this, new RoundedRect(spine, 3 * unit), shadow);
            context.DrawRectangle(new SolidColorBrush(Palettes.ToColor(argb)), Edge, new RoundedRect(spine, 3 * unit));
            bool light = Atelier.IsLightCover(argb);
            var band = new SolidColorBrush(light ? Color.FromArgb(90, 20, 18, 14) : Color.FromArgb(128, 255, 255, 255));
            context.FillRectangle(band, new Rect(spine.X + width * 0.35, spine.Y + 16 * unit, width * 0.3, Math.Max(1, unit)));
        }
    }
}

/// <summary>
/// The frosted ledge notebooks stand on: a thin glass shelf with a lit top edge and a long shadow under it.
/// </summary>
public static class Ledge
{
    public static void Draw(Control owner, DrawingContext context, Size size)
    {
        if (size.Width <= 0 || size.Height <= 0) return;
        var shelf = new RoundedRect(new Rect(size), size.Height / 2);
        IBrush? fill = owner.TryFindResource("Ledge", owner.ActualThemeVariant, out object? found) ? found as IBrush : null;
        IBrush? line = owner.TryFindResource("Line", owner.ActualThemeVariant, out object? edge) ? edge as IBrush : null;
        var shadow = new BoxShadows(new BoxShadow { OffsetY = 14, Blur = 24, Spread = -10, Color = Color.FromArgb(64, 0, 0, 0) });
        ShadowCache.Draw(context, owner, shelf, shadow);
        context.DrawRectangle(fill, line is null ? null : new Pen(line, 0.5), shelf);
        bool dark = owner.ActualThemeVariant == Avalonia.Styling.ThemeVariant.Dark;
        context.FillRectangle(new SolidColorBrush(Color.FromArgb(dark ? (byte)41 : (byte)230, 255, 255, 255)),
            new Rect(size.Height / 2, 0.5, Math.Max(0, size.Width - size.Height), 1));
    }
}
