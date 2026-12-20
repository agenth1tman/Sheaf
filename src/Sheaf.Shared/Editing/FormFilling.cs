using Sheaf.Core.Editing;
using Sheaf.Shared.Drawing;

namespace Sheaf.Shared.Editing;

/// <summary>
/// Filling in a PDF's own form (Fill &amp; Sign): which fields a page shows and where, the field under a point, the
/// value each holds now, and the order the Fields list gives them. Values are kept in
/// <see cref="EditDocument.FieldValues"/> and written into the form when the file is saved.
/// </summary>
public static class FormFilling
{
    /// <summary>The fields on a page: only the opened file's own pages have them (a page added or brought in has none).</summary>
    public static IEnumerable<FormField> On(EditDocument document, PageEntry entry) =>
        entry.Source != 0 || entry.IsBlank ? [] : document.Fields.Where(field => field.SourcePage == entry.SourcePage);

    /// <summary>Where a field shows on its page, in the page's frame: a mirrored page has it mirrored with its content.</summary>
    public static RectangleF BoxOf(PageEntry entry, FormField field) => PageOperations.Unmirror(entry, field.Bounds);

    /// <summary>Where a field takes a tap on its page: each of a radio group's option buttons, or the field's one box.</summary>
    public static IEnumerable<RectangleF> BoxesOf(PageEntry entry, FormField field) =>
        field.Buttons.Count > 0 ? field.Buttons.Select(button => PageOperations.Unmirror(entry, button.Bounds)) : [BoxOf(entry, field)];

    /// <summary>The option of the button of a radio group nearest a point, within <paramref name="slack"/> points; null for none, or another kind of field.</summary>
    public static string? OptionAt(PageEntry entry, FormField field, PointF point, float slack = 0)
    {
        string? best = null;
        float bestDistance = float.MaxValue;
        foreach (FieldButton button in field.Buttons)
        {
            float distance = Distance(PageOperations.Unmirror(entry, button.Bounds), point);
            if (distance <= slack && distance < bestDistance) { best = button.Option; bestDistance = distance; }
        }
        return best;
    }

    static float Distance(RectangleF box, PointF point)
    {
        float dx = Math.Max(0, Math.Max(box.Left - point.X, point.X - box.Right)), dy = Math.Max(0, Math.Max(box.Top - point.Y, point.Y - box.Bottom));
        return MathF.Sqrt(dx * dx + dy * dy);
    }

    /// <summary>What a field holds now: what was put in it, or what the file has.</summary>
    public static string ValueOf(EditDocument document, FormField field) => document.FieldValues.GetValueOrDefault(field.Name, field.Value);

    public static bool IsChanged(EditDocument document, FormField field) => ValueOf(document, field) != field.Value;

    /// <summary>The field that can be filled under a point of a page, within <paramref name="slack"/> points of it (for fingers); null for none.</summary>
    public static FormField? At(EditDocument document, PageEntry entry, PointF point, float slack = 0)
    {
        FormField? best = null;
        float bestDistance = float.MaxValue;
        foreach (FormField field in On(document, entry))
        {
            if (field.ReadOnly) continue;
            float distance = BoxesOf(entry, field).Min(box => Distance(box, point));
            if (distance <= slack && distance < bestDistance) { best = field; bestDistance = distance; }
        }
        return best;
    }

    /// <summary>A check box's value after a tap.</summary>
    public static string Toggled(string value) => value == "true" ? "false" : "true";

    /// <summary>The fields as the Fields list shows them: page by page, top to bottom, then left to right.</summary>
    public static List<FormField> InOrder(IEnumerable<FormField> fields) =>
        [.. fields.OrderBy(field => field.SourcePage).ThenBy(field => Math.Round(field.Bounds.Y / 4)).ThenBy(field => field.Bounds.X)];

    /// <summary>
    /// The fields a page draws itself, with their values: those changed since the file was opened (the PDF engine still
    /// draws the old value under them), or, where the engine leaves form fields out (Android's), every field that holds
    /// something, and every check box and option button, empty ones as their empty box or ring (else a form there shows
    /// its labels with nothing to tick). A radio group draws each of its buttons, "true" for the one chosen.
    /// </summary>
    public static List<DrawnField> Drawn(EditDocument document, PageEntry entry, bool engineDrawsFields)
    {
        var drawn = new List<DrawnField>();
        foreach (FormField field in On(document, entry))
        {
            string value = ValueOf(document, field);
            bool changed = value != field.Value;
            bool button = field.Kind is FieldKind.CheckBox or FieldKind.Radio;
            if (!changed && (engineDrawsFields || (!button && value.Length == 0))) continue;
            if (field.Kind == FieldKind.Radio)
                drawn.AddRange(field.Buttons.Select(button => new DrawnField(FieldKind.Radio, button.Option == value ? "true" : "false", PageOperations.Unmirror(entry, button.Bounds), false)));
            else drawn.Add(new DrawnField(field.Kind, value, BoxOf(entry, field), field.Multiline));
        }
        return drawn;
    }

    /// <summary>A short name for the kind of a field, for screen readers and the Fields list.</summary>
    public static string KindName(FieldKind kind) => kind switch
    {
        FieldKind.CheckBox => "Check box",
        FieldKind.Choice => "Choice",
        FieldKind.Radio => "Options",
        _ => "Text field",
    };
}
