using Sheaf.Core.Editing;
using Sheaf.Platform;
using Sheaf.Ui;
using Sheaf.Ui.Controls;

namespace Sheaf.Pages.Document;

/// <summary>
/// Five kept pens in the style bar, picked with a click or the keys 1 to 5: each shows its colour, at a size
/// that hints at its width. Right-click a slot to keep the pen in use there instead.
/// </summary>
internal sealed class PenSlots : Control
{
    const int Slot = 26, Gap = 4;
    List<PenPreset> _presets = PenPresets.Load();
    int _hover = -1;

    public PenSlots()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        AccessibleName = "Kept pens";
        AccessibleRole = AccessibleRole.ToolBar;
        Size = new Size(PenPresets.Count * (Slot + Gap), Slot + 2);
        Margin = new Padding(0, 3, 8, 0);
    }

    /// <summary>The pen in use, so its slot can show as chosen.</summary>
    public PageObject? Current { get; set; }

    public event EventHandler<PenPreset>? Picked;

    public PenPreset this[int index] => _presets[index];

    protected override void OnDpiChangedAfterParent(EventArgs e)
    {
        base.OnDpiChangedAfterParent(e);
        Size = new Size(PenPresets.Count * LogicalToDeviceUnits(Slot + Gap), LogicalToDeviceUnits(Slot + 2));
    }

    Rectangle SlotBounds(int index)
    {
        int size = LogicalToDeviceUnits(Slot);
        return new Rectangle(index * LogicalToDeviceUnits(Slot + Gap), (Height - size) / 2, size, size);
    }

    int IndexAt(Point point) => Enumerable.Range(0, PenPresets.Count).FirstOrDefault(i => SlotBounds(i).Contains(point), -1);

    static string Describe(PenPreset preset, int index)
    {
        string kind = preset.Kind switch { PenKind.Highlighter => "highlighter", PenKind.Pencil => "pencil", PenKind.Marker => "marker", PenKind.Brush or PenKind.PaintBrush => "brush", PenKind.Calligraphy => "calligraphy pen", _ => "pen" };
        return $"Pen {index + 1} (key {index + 1}): {kind}, #{preset.Color & 0xFFFFFF:X6}, {preset.Width:0.#} pt";
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        int over = IndexAt(e.Location);
        if (over == _hover) return;
        _hover = over;
        Tips.Shared.SetToolTip(this, over < 0 ? null : Describe(_presets[over], over) + "\nRight-click to keep the pen in use here");
        Invalidate();
    }

    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hover = -1; Invalidate(); }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        int index = IndexAt(e.Location);
        if (index < 0) return;
        if (e.Button == MouseButtons.Left) Picked?.Invoke(this, _presets[index]);
        else if (e.Button == MouseButtons.Right) ShowMenu(index, e.Location);
    }

    void ShowMenu(int index, Point at)
    {
        var menu = Menus.Create();
        var keep = Menus.Item($"Keep the Pen in Use as Pen {index + 1}", () =>
        {
            if (Current is not { } pen) return;
            _presets[index] = new PenPreset(pen.Pen, pen.StrokeColor, pen.StrokeWidth, pen.Opacity);
            PenPresets.Save(_presets);
            Invalidate();
        });
        keep.Enabled = Current is not null;
        menu.Items.Add(keep);
        menu.Items.Add(Menus.Item("Reset All Five", () =>
        {
            _presets = [.. PenPresets.Usual];
            PenPresets.Save(_presets);
            Invalidate();
        }));
        menu.Closed += (_, _) => BeginInvoke(menu.Dispose);
        Menus.Show(menu, this, at);
    }

    bool IsCurrent(PenPreset preset) => Current is { } pen && pen.Pen == preset.Kind && pen.StrokeColor == preset.Color
        && Math.Abs(pen.StrokeWidth - preset.Width) < 0.01f && Math.Abs(pen.Opacity - preset.Opacity) < 0.01f;

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        Palette p = Theme.Current;
        g.Clear(Draw.BackgroundOf(this));
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        for (int i = 0; i < _presets.Count; i++)
        {
            Rectangle slot = SlotBounds(i);
            PenPreset preset = _presets[i];
            bool current = IsCurrent(preset);
            Draw.Box(g, slot, slot.Width / 2f, current ? p.Active : i == _hover ? p.Hover : p.Raised, current ? p.Accent : p.Line);
            // A dot from a third of the slot for the finest pen to most of it for the widest.
            float share = Math.Clamp(0.32f + preset.Width / 14f, 0.32f, 0.7f);
            int dot = Math.Max(4, (int)(slot.Width * share));
            var inner = new Rectangle(slot.X + (slot.Width - dot) / 2, slot.Y + (slot.Height - dot) / 2, dot, dot);
            int alpha = (int)Math.Round(255 * Math.Clamp(preset.Kind == PenKind.Highlighter ? Math.Max(preset.Opacity, 0.55f) : preset.Opacity, 0.2f, 1));
            using var fill = new SolidBrush(Color.FromArgb(alpha, Color.FromArgb(preset.Color)));
            g.FillEllipse(fill, inner);
        }
    }
}
