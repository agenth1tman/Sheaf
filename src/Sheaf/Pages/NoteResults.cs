using Sheaf.Platform;
using Sheaf.Ui;
using Sheaf.Ui.Controls;

namespace Sheaf.Pages;

/// <summary>Pages of notebooks that have what was searched for on Home: the notebook, the page and the words around it.</summary>
internal sealed class NoteResults : Control, IItemHost
{
    const int RowHeight = 54, Shown = 12;
    List<NoteHit> _hits = [];
    int _hover = -1, _focus;

    public NoteResults()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
        TabStop = true;
        AccessibleName = "Found in notebooks";
        AccessibleRole = AccessibleRole.List;
        Theme.Changed += OnThemeChanged;
    }

    public event EventHandler<NoteHit>? Opened;

    /// <summary>How many pages matched, including any beyond the ones shown.</summary>
    public int Total { get; private set; }

    public void SetHits(List<NoteHit> hits)
    {
        Total = hits.Count;
        _hits = [.. hits.Take(Shown)];
        _focus = 0;
        _hover = -1;
        Height = LogicalToDeviceUnits(RowHeight) * _hits.Count;
        Invalidate();
    }

    Rectangle Row(int index) => new(0, index * LogicalToDeviceUnits(RowHeight), ClientSize.Width, LogicalToDeviceUnits(RowHeight));

    int IndexAt(Point point) => point.Y < 0 ? -1 : Math.Min(_hits.Count, point.Y / LogicalToDeviceUnits(RowHeight)) is int i && i < _hits.Count ? i : -1;

    protected override void OnDpiChangedAfterParent(EventArgs e)
    {
        base.OnDpiChangedAfterParent(e);
        Height = LogicalToDeviceUnits(RowHeight) * _hits.Count;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        int over = IndexAt(e.Location);
        if (over == _hover) return;
        _hover = over;
        Cursor = over >= 0 ? Cursors.Hand : Cursors.Default;
        Invalidate();
    }

    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hover = -1; Invalidate(); }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.Button == MouseButtons.Left && IndexAt(e.Location) is int index and >= 0) Opened?.Invoke(this, _hits[index]);
    }

    protected override bool IsInputKey(Keys keyData) => (keyData & Keys.KeyCode) is Keys.Up or Keys.Down || base.IsInputKey(keyData);

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (_hits.Count == 0) return;
        if (e.KeyCode is Keys.Up or Keys.Down)
        {
            _focus = Math.Clamp(_focus + (e.KeyCode == Keys.Down ? 1 : -1), 0, _hits.Count - 1);
            ItemHostAccessible.ItemFocused(this, _focus);
            Invalidate();
            e.Handled = true;
        }
        else if (e.KeyCode == Keys.Enter)
        {
            Opened?.Invoke(this, _hits[_focus]);
            e.Handled = true;
        }
    }

    protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); ItemHostAccessible.ItemFocused(this, _focus); }
    protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        Palette p = Theme.Current;
        Color back = Draw.BackgroundOf(this);
        g.Clear(back);
        int pad = LogicalToDeviceUnits(12);
        for (int i = 0; i < _hits.Count; i++)
        {
            Rectangle row = Rectangle.Inflate(Row(i), 0, -LogicalToDeviceUnits(2));
            NoteHit hit = _hits[i];
            Color fill = i == _hover ? p.Hover : back;
            if (i == _hover) Draw.Box(g, row, LogicalToDeviceUnits(Theme.RadiusLarge), p.Hover);
            if (Focused && ShowFocusCues && i == _focus) Draw.FocusRing(g, row, LogicalToDeviceUnits(Theme.RadiusLarge), LogicalToDeviceUnits(2));
            int icon = LogicalToDeviceUnits(18);
            Icons.Draw(g, "file", new Rectangle(row.X + pad, row.Y + (row.Height - icon) / 2, icon, icon), p.Text3);
            int left = row.X + pad + icon + LogicalToDeviceUnits(12);
            string title = $"{hit.Notebook}  ·  Page {hit.Page + 1}";
            Draw.Text(g, title, AppFonts.BodyMedium, new Rectangle(left, row.Y + LogicalToDeviceUnits(7), row.Right - left - pad, AppFonts.BodyMedium.Height + 2), p.Text, fill);
            Draw.Text(g, hit.Snippet, AppFonts.Small, new Rectangle(left, row.Y + LogicalToDeviceUnits(7) + AppFonts.BodyMedium.Height + LogicalToDeviceUnits(3), row.Right - left - pad, AppFonts.Small.Height + 2), p.Text2, fill);
        }
    }

    void OnThemeChanged(object? sender, EventArgs e) => Invalidate();

    protected override void Dispose(bool disposing)
    {
        if (disposing) Theme.Changed -= OnThemeChanged;
        base.Dispose(disposing);
    }

    protected override AccessibleObject CreateAccessibilityInstance() => new ItemHostAccessible(this, this, AccessibleRole.ListItem);

    int IItemHost.ItemCount => _hits.Count;

    string IItemHost.ItemName(int index) => $"{_hits[index].Notebook}, page {_hits[index].Page + 1}: {_hits[index].Snippet}";

    Rectangle IItemHost.ItemBounds(int index) => Row(index);

    bool IItemHost.IsItemSelected(int index) => index == _focus;

    int IItemHost.FocusedItem => _hits.Count == 0 ? -1 : _focus;

    void IItemHost.ActivateItem(int index) => Opened?.Invoke(this, _hits[index]);
}
