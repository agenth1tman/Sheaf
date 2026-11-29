using Sheaf.Core.Editing;
using Sheaf.Core.Notes;
using Sheaf.Ui;
using Sheaf.Ui.Controls;
using FormField = Sheaf.Ui.Controls.FormField;

namespace Sheaf.Pages;

/// <summary>What a new notebook is: its name, cover, paper and page size.</summary>
internal sealed record NotebookChoice(string Title, int Cover, PaperStyle Paper, int PaperColour, SizeF Size);

/// <summary>Asks for a new notebook's name, cover colour, ruling, paper colour and page size.</summary>
internal sealed class NewNotebookDialog : DialogForm
{
    static readonly (string Name, int Argb)[] PaperColours =
    [
        ("White Paper", unchecked((int)0xFFFFFFFF)), ("Cream Paper", unchecked((int)0xFFFBF6E9)), ("Pale Blue Paper", unchecked((int)0xFFEAF2FC)),
        ("Pale Green Paper", unchecked((int)0xFFEAF6EC)), ("Dark Paper", unchecked((int)0xFF1C1C1F)),
    ];

    readonly InputBox _title = Make.Input(maxLength: 120);
    readonly FormField _titleField;
    readonly Swatches _cover = new([.. Notebooks.Covers]);
    readonly DropDown<PaperStyle> _ruling = new("Ruling", [.. PaperPattern.Styles]);
    readonly DropDown<int> _paper = new("Paper colour", PaperColours);
    readonly DropDown<string> _size = new("Page size", [("A4", "A4"), ("Letter", "Letter"), ("A5", "A5"), ("B5", "B5")]);
    readonly ChoiceGroup<bool> _landscape = new("Orientation", horizontal: true, ("Portrait", false), ("Landscape", true));
    NotebookChoice? _choice;

    NewNotebookDialog() : base("New Notebook", "A notebook is a PDF in your notebook library. It saves as you write.", 440)
    {
        _title.Placeholder = "Physics, Meeting Notes, Sketches…";
        _titleField = new FormField("Name", _title);
        AddContent(_titleField, 18);
        AddContent(new FormField("Cover", _cover), 4);
        _ruling.Value = PaperStyle.Lined;
        _ruling.Margin = new Padding(0, 0, 8, 0);
        AddContent(new FormField("Paper", Make.Row(_ruling, _paper)), 4);
        _size.Margin = new Padding(0, 0, 12, 0);
        AddContent(new FormField("Page size", Make.Row(_size, _landscape)), 4);
        AddButtons("Create", Accept);
        Shown += (_, _) => _title.Focus();
    }

    bool Accept()
    {
        string title = _title.Text.Trim();
        if (title.Length == 0) return _titleField.Check("Type a name for the notebook.");
        SizeF portrait = NewBlankDialog.Papers.First(paper => paper.Name == _size.Value).Points;
        SizeF size = _landscape.Value ? new SizeF(portrait.Height, portrait.Width) : portrait;
        _choice = new NotebookChoice(title, _cover.Value, _ruling.Value, _paper.Value, size);
        return true;
    }

    public static NotebookChoice? Ask(IWin32Window? owner)
    {
        using var dialog = new NewNotebookDialog();
        return dialog.ShowDialog(owner) == DialogResult.OK ? dialog._choice : null;
    }
}

/// <summary>A row of colour circles to pick one from, with arrow keys or a click.</summary>
internal sealed class Swatches : Control
{
    const int SwatchSize = 26, Gap = 8;
    readonly (string Name, int Argb)[] _colours;
    int _index, _hover = -1;

    public Swatches((string Name, int Argb)[] colours)
    {
        _colours = colours;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
        TabStop = true;
        AccessibleRole = AccessibleRole.List;
        AccessibleName = "Cover colour";
        Height = SwatchSize + 6;
        Width = colours.Length * (SwatchSize + Gap);
    }

    public int Value => _colours[_index].Argb;

    protected override void OnDpiChangedAfterParent(EventArgs e)
    {
        base.OnDpiChangedAfterParent(e);
        Height = LogicalToDeviceUnits(SwatchSize + 6);
        Width = _colours.Length * LogicalToDeviceUnits(SwatchSize + Gap);
    }

    Rectangle Swatch(int index)
    {
        int size = LogicalToDeviceUnits(SwatchSize), step = LogicalToDeviceUnits(SwatchSize + Gap);
        return new Rectangle(index * step + LogicalToDeviceUnits(3), (Height - size) / 2, size, size);
    }

    void Choose(int index)
    {
        _index = Math.Clamp(index, 0, _colours.Length - 1);
        AccessibleDescription = _colours[_index].Name;
        ScreenReader.Say(this, _colours[_index].Name);
        Invalidate();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        int over = Enumerable.Range(0, _colours.Length).FirstOrDefault(i => Swatch(i).Contains(e.Location), -1);
        if (over == _hover) return;
        _hover = over;
        Cursor = over >= 0 ? Cursors.Hand : Cursors.Default;
        Invalidate();
    }

    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hover = -1; Invalidate(); }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        Focus();
        int index = Enumerable.Range(0, _colours.Length).FirstOrDefault(i => Swatch(i).Contains(e.Location), -1);
        if (index >= 0) Choose(index);
    }

    protected override bool IsInputKey(Keys keyData) => (keyData & Keys.KeyCode) is Keys.Left or Keys.Right || base.IsInputKey(keyData);

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.KeyCode == Keys.Left) Choose(_index - 1);
        else if (e.KeyCode == Keys.Right) Choose(_index + 1);
    }

    protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
    protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        Palette p = Theme.Current;
        g.Clear(Draw.BackgroundOf(this));
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        for (int i = 0; i < _colours.Length; i++)
        {
            Rectangle swatch = Swatch(i);
            using (var fill = new SolidBrush(Color.FromArgb(_colours[i].Argb))) g.FillEllipse(fill, swatch);
            if (i == _index || i == _hover)
            {
                Rectangle ring = Rectangle.Inflate(swatch, LogicalToDeviceUnits(2), LogicalToDeviceUnits(2));
                using var pen = new Pen(i == _index ? (Focused && ShowFocusCues ? p.Accent : p.Text) : p.Text3, LogicalToDeviceUnits(2));
                g.DrawEllipse(pen, ring);
            }
        }
    }
}
