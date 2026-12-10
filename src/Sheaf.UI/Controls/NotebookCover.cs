using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Sheaf.UI.Theme;

namespace Sheaf.UI.Controls;

/// <summary>A notebook's cover: its colour with a darker spine and a band, and a paper label with its title.</summary>
public sealed class NotebookCover : Control
{
    public static readonly StyledProperty<int> CoverProperty = AvaloniaProperty.Register<NotebookCover, int>(nameof(Cover));

    public static readonly StyledProperty<string> TitleProperty = AvaloniaProperty.Register<NotebookCover, string>(nameof(Title), "");

    static readonly Typeface LabelFace = new(new FontFamily("avares://Sheaf.UI/Assets/Fonts#Sheaf Geist"), FontStyle.Normal, FontWeight.Medium);
    static readonly IBrush Paper = new SolidColorBrush(Color.FromRgb(250, 248, 242));
    static readonly IBrush Ink = new SolidColorBrush(Color.FromRgb(40, 40, 44));
    static readonly IBrush Band = new SolidColorBrush(Color.FromArgb(70, 0, 0, 0));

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

    public override void Render(DrawingContext context)
    {
        var box = new Rect(Bounds.Size);
        if (box.Width < 20 || box.Height < 20) return;
        double unit = box.Width / 120;
        Color colour = Palettes.ToColor(Cover | unchecked((int)0xFF000000));
        var cover = new RoundedRect(box, 8 * unit);
        using (context.PushClip(cover))
        {
            context.FillRectangle(new SolidColorBrush(colour), box);
            context.FillRectangle(new SolidColorBrush(Shade(colour, 0.78)), new Rect(0, 0, 12 * unit, box.Height));
            context.FillRectangle(Band, new Rect(box.Width - 10 * unit, 0, 4 * unit, box.Height));
        }
        var label = new Rect(19 * unit, 24 * unit, box.Width - 34 * unit, 54 * unit);
        context.DrawRectangle(Paper, null, new RoundedRect(label, 4 * unit));
        FormattedText text = Fitted(Title, new Size(label.Width - 8 * unit, label.Height - 8 * unit), unit);
        context.DrawText(text, new Point(label.X + 4 * unit, label.Y + (label.Height - text.Height) / 2));
    }

    /// <summary>
    /// The title in the largest type from 11 down to 6.5 points that keeps every word whole on the label and the
    /// lines within it; the smallest, cut short, when none does.
    /// </summary>
    static FormattedText Fitted(string title, Size room, double unit)
    {
        FormattedText Make(double size) => new(title, System.Globalization.CultureInfo.CurrentCulture, FlowDirection.LeftToRight, LabelFace, size * unit, Ink)
        {
            MaxTextWidth = room.Width,
            MaxTextHeight = room.Height,
            TextAlignment = TextAlignment.Center,
            Trimming = TextTrimming.CharacterEllipsis,
        };
        string[] words = title.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        for (double size = 11; size > 6.5; size -= 0.5)
        {
            bool wordsFit = words.All(word => new FormattedText(word, System.Globalization.CultureInfo.CurrentCulture, FlowDirection.LeftToRight, LabelFace, size * unit, Ink).Width <= room.Width);
            if (!wordsFit) continue;
            FormattedText text = Make(size);
            var whole = new FormattedText(title, System.Globalization.CultureInfo.CurrentCulture, FlowDirection.LeftToRight, LabelFace, size * unit, Ink) { MaxTextWidth = room.Width };
            if (whole.Height <= room.Height) return text;
        }
        return Make(6.5);
    }

    static Color Shade(Color colour, double by) =>
        Color.FromRgb((byte)(colour.R * by), (byte)(colour.G * by), (byte)(colour.B * by));
}
