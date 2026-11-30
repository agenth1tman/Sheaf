using System.Drawing.Drawing2D;
using System.Globalization;
using System.Runtime.CompilerServices;

namespace Sheaf.Ui.Controls;

/// <summary>Menus in the theme's colours, with Geist type and rounded highlight rows.</summary>
internal static class Menus
{
    public static ContextMenuStrip Create()
    {
        var menu = new ContextMenuStrip
        {
            Renderer = new MenuRenderer(),
            Font = AppFonts.Body,
            Padding = new Padding(4),
        };
        menu.Opening += (_, _) => Fit(menu);
        menu.ItemAdded += (_, e) => { if (e.Item is { } added) FadeOnHover(added); };
        MenuChrome.Attach(menu);
        return menu;
    }

    /// <summary>
    /// A text box's right-click menu in the app's style, with only what editing text needs (Windows' own adds input
    /// method and reading-order entries).
    /// </summary>
    public static ContextMenuStrip ForText(TextBoxBase box)
    {
        ContextMenuStrip menu = Create();
        menu.ShowImageMargin = false;
        ToolStripMenuItem undo = Item("Undo", box.Undo, "Ctrl+Z"), cut = Item("Cut", box.Cut, "Ctrl+X"), copy = Item("Copy", box.Copy, "Ctrl+C"),
            paste = Item("Paste", box.Paste, "Ctrl+V"), delete = Item("Delete", () => box.SelectedText = "", "Del"), all = Item("Select All", box.SelectAll, "Ctrl+A");
        menu.Items.AddRange([undo, new ToolStripSeparator(), cut, copy, paste, delete, new ToolStripSeparator(), all]);
        menu.Opening += (_, _) =>
        {
            bool picked = box.SelectionLength > 0, editable = !box.ReadOnly && box.Enabled;
            bool password = box is TextBox { UseSystemPasswordChar: true } or TextBox { PasswordChar: not '\0' };
            undo.Enabled = editable && box.CanUndo;
            cut.Enabled = delete.Enabled = picked && editable && !password;
            copy.Enabled = picked && !password;
            bool canPaste;
            try { canPaste = Clipboard.ContainsText(); }
            catch (System.Runtime.InteropServices.ExternalException) { canPaste = false; }
            paste.Enabled = editable && canPaste;
            all.Enabled = box.TextLength > 0;
        };
        box.Disposed += (_, _) => menu.Dispose();
        return menu;
    }

    /// <summary>How much of a row's hover highlight shows (0 to 1), fading in as the pointer comes and out as it goes.</summary>
    sealed class Hover
    {
        public double Shown;
        public Tween? Fade;
    }

    static readonly ConditionalWeakTable<ToolStripItem, Hover> Hovers = [];

    static void FadeOnHover(ToolStripItem item)
    {
        if (item is not ToolStripMenuItem menuItem) return;
        Hover hover = Hovers.GetOrCreateValue(item);
        void To(double target, int ms)
        {
            hover.Fade?.Cancel();
            double from = hover.Shown;
            hover.Fade = Motion.Run(ms, t => { hover.Shown = from + (target - from) * t; item.Invalidate(); });
        }
        item.MouseEnter += (_, _) => { if (item.Enabled) To(1, 90); };
        item.MouseLeave += (_, _) => To(0, 140);
        foreach (ToolStripItem inner in menuItem.DropDownItems) FadeOnHover(inner);
        menuItem.DropDown.ItemAdded += (_, e) => { if (e.Item is { } added) FadeOnHover(added); };
    }

    /// <summary>
    /// The words under a flyout opened by holding its button: a light sweeps across them, again and again while
    /// the button is held, the way "slide to unlock" asked to be slid.
    /// </summary>
    internal sealed class SlideHint : ToolStripLabel
    {
        FrameLoop? _loop;
        double _phase;

        public SlideHint(string text) : base(text)
        {
            Font = AppFonts.Small;
            Padding = new Padding(4, 4, 4, 6);
            AutoSize = true;
        }

        public void Start()
        {
            if (!Motion.Enabled || _loop is { IsRunning: true }) return;
            _loop = Motion.Loop(seconds =>
            {
                if (IsDisposed || Owner is not { Visible: true }) return false;
                _phase = (_phase + seconds / 1.8) % 1;
                Invalidate();
                return true;
            });
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) _loop?.Stop();
            base.Dispose(disposing);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            // Lined up with the names of the tools above it, not centred under them.
            int left = Padding.Left;
            if (Owner is { } owner && TextLefts.TryGetValue(owner, out StrongBox<int>? start))
            {
                // Windows draws a menu item's name a little in from its box; the same here.
                int inset = (TextRenderer.MeasureText("x", owner.Font).Width - TextRenderer.MeasureText("x", owner.Font, Size.Empty, TextFormatFlags.NoPadding).Width) / 2;
                left = start.Value + inset - Bounds.X;
            }
            Size size = TextRenderer.MeasureText(Text, Font, Size.Empty, TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);
            Rectangle area = new(left, 0, size.Width, Height);
            Color dim = Theme.Current.Text3, lit = Theme.Current.Text;
            using var format = new StringFormat(StringFormat.GenericTypographic) { LineAlignment = StringAlignment.Center, Alignment = StringAlignment.Near, FormatFlags = StringFormatFlags.NoWrap };
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
            if (_loop is not { IsRunning: true })
            {
                using var plain = new SolidBrush(dim);
                g.DrawString(Text, Font, plain, area, format);
                return;
            }
            // A band a third as wide as the words, travelling across them from left to right.
            float band = 0.35f, centre = (float)(_phase * (1 + 2 * band) - band);
            float[] positions = [0, Math.Clamp(centre - band, 0.001f, 0.997f), Math.Clamp(centre, 0.002f, 0.998f), Math.Clamp(centre + band, 0.003f, 0.999f), 1];
            for (int i = 1; i < positions.Length; i++) positions[i] = Math.Max(positions[i], positions[i - 1] + 0.0005f);
            positions[^1] = 1;
            using var brush = new System.Drawing.Drawing2D.LinearGradientBrush(new RectangleF(area.X - 1, 0, area.Width + 2, Height), dim, dim, 0f)
            {
                InterpolationColors = new System.Drawing.Drawing2D.ColorBlend { Colors = [dim, dim, lit, dim, dim], Positions = positions },
            };
            g.DrawString(Text, Font, brush, area, format);
        }
    }

    /// <summary>
    /// Readies a menu (and its submenus) to show: the theme's colours, and a column on the left only when an item
    /// has a picture, so the text of a plain menu starts near its edge. The current choice of a menu shows by a ring
    /// and its colour, not a tick in a column of its own.
    /// </summary>
    static void Fit(ToolStripDropDown menu)
    {
        menu.BackColor = MenuChrome.Background;
        var entries = menu.Items.OfType<ToolStripMenuItem>().ToList();
        if (menu is ToolStripDropDownMenu list)
        {
            // A menu holding a control (a slider, the colours) leaves the column out, so the control isn't pushed in
            // from the left; the control itself shows what is chosen.
            bool hosts = menu.Items.OfType<ToolStripControlHost>().Any();
            bool pictures = !hosts && entries.Any(item => item.Image is not null);
            list.ShowImageMargin = pictures;
            list.ShowCheckMargin = false;
        }
        foreach (ToolStripMenuItem item in entries.Where(item => item.HasDropDownItems))
        {
            ToolStripDropDown submenu = item.DropDown;
            submenu.Renderer = menu.Renderer;
            submenu.Font = menu.Font;
            submenu.Padding = menu.Padding;
            MenuChrome.Attach(submenu);
            Fit(submenu);
        }
    }

    static readonly ConditionalWeakTable<Control, StrongBox<long>> ClosedByOwner = [];

    /// <summary>
    /// Shows a menu at a point of its owner with a quick fade, as Windows' own menus open. A press on the owner
    /// while its menu is open closes the menu: that press (which closes it) doesn't open it again.
    /// </summary>
    public static void Show(ContextMenuStrip menu, Control owner, Point location)
    {
        if (ClosedByOwner.TryGetValue(owner, out StrongBox<long>? closed) && Environment.TickCount64 - closed.Value < 400)
        {
            closed.Value = 0;
            menu.Dispose();
            return;
        }
        menu.Closed += (_, e) =>
        {
            if (e.CloseReason == ToolStripDropDownCloseReason.AppClicked && !owner.IsDisposed && owner.ClientRectangle.Contains(owner.PointToClient(Cursor.Position)))
                ClosedByOwner.AddOrUpdate(owner, new StrongBox<long>(Environment.TickCount64));
        };
        if (Motion.Enabled)
        {
            menu.Opacity = 0;
            MenuChrome.SetOpacity(menu, 0);
            menu.Opened += Appear;
        }
        menu.Show(owner, location);

        void Appear(object? sender, EventArgs e)
        {
            menu.Opened -= Appear;
            Motion.Run(100, t =>
            {
                if (menu.IsDisposed || !menu.Visible) return;
                menu.Opacity = t;
                MenuChrome.SetOpacity(menu, t);
            }, Easing.Standard, () =>
            {
                if (menu.IsDisposed) return;
                menu.Opacity = 1;
                MenuChrome.SetOpacity(menu, 1);
            });
        }
    }

    // Where each menu's item names start, as last drawn, so a line of words under them (a slide hint) can start there too.
    static readonly ConditionalWeakTable<ToolStrip, StrongBox<int>> TextLefts = [];

    /// <summary>A highlight that glides from row to row of a menu, and how much of it shows.</summary>
    sealed class Glide
    {
        public RectangleF At;
        public Rectangle Target;
        public double Shown;
        public Tween? Move;
    }

    static readonly ConditionalWeakTable<ToolStrip, Glide> Glides = [];

    /// <summary>
    /// Moves the gliding highlight to a row (or fades it out for none): for a flyout opened by holding its button,
    /// it shows which tool letting go will pick, following the pointer as it slides.
    /// </summary>
    public static void GlideTo(ToolStripDropDown menu, ToolStripItem? item)
    {
        Glide glide = Glides.GetOrCreateValue(menu);
        if (item is null)
        {
            if (glide.Target.IsEmpty) return;
            glide.Target = Rectangle.Empty;
            double from = glide.Shown;
            Motion.Run(90, t => { glide.Shown = from * (1 - t); menu.Invalidate(); });
            return;
        }
        int inset = menu.LogicalToDeviceUnits(2);
        var target = new Rectangle(item.Bounds.X + inset, item.Bounds.Y, item.Bounds.Width - 2 * inset, item.Bounds.Height);
        if (target == glide.Target) return;
        bool appearing = glide.Target.IsEmpty;
        glide.Target = target;
        glide.Move?.Cancel();
        if (appearing)
        {
            glide.At = target;
            double from = glide.Shown;
            glide.Move = Motion.Run(110, t => { glide.Shown = from + (1 - from) * t; menu.Invalidate(); });
            return;
        }
        RectangleF start = glide.At;
        glide.Move = Motion.Run(130, t =>
        {
            float f = (float)t;
            glide.At = new RectangleF(start.X + (target.X - start.X) * f, start.Y + (target.Y - start.Y) * f, start.Width + (target.Width - start.Width) * f, start.Height + (target.Height - start.Height) * f);
            glide.Shown = 1;
            menu.Invalidate();
        }, Easing.Out);
    }

    static bool Gliding(ToolStrip? strip) => strip is not null && Glides.TryGetValue(strip, out Glide? glide) && glide.Shown > 0;

    /// <summary>Just under a button, where its menu opens.</summary>
    public static Point Below(Control owner) => new(0, owner.Height + owner.LogicalToDeviceUnits(4));

    public static ToolStripMenuItem Item(string text, Action action, string? shortcut = null, bool isChecked = false)
    {
        var item = new ToolStripMenuItem(text) { ShortcutKeyDisplayString = shortcut, Checked = isChecked, Padding = new Padding(4, 7, 8, 7) };
        item.Click += (_, _) => action();
        return item;
    }

    sealed class MenuRenderer() : ToolStripProfessionalRenderer(new MenuColors())
    {
        protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e)
        {
            e.Graphics.Clear(MenuChrome.Background);
            if (!Glides.TryGetValue(e.ToolStrip, out Glide? glide) || glide.Shown <= 0) return;
            // The gliding highlight: an accent tint under the row letting go would pick. (The current choice has a
            // ring of its own, which the tint fills when it comes to it.)
            int alpha = (int)Math.Round(255 * Math.Clamp(glide.Shown, 0, 1));
            Draw.Box(e.Graphics, Rectangle.Round(glide.At), e.ToolStrip.LogicalToDeviceUnits(5), Color.FromArgb(alpha * Theme.Current.AccentSoft.A / 255, Theme.Current.AccentSoft));
        }

        // The border is the frame's (MenuChrome), drawn smooth and round behind the menu; a submenu without one
        // still gets a plain edge.
        protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
        {
            if (e.ToolStrip is ToolStripDropDown drop && MenuChrome.Has(drop)) return;
            using var pen = new Pen(Theme.Current.Line2);
            e.Graphics.DrawRectangle(pen, 0, 0, e.AffectedBounds.Width - 1, e.AffectedBounds.Height - 1);
        }

        protected override void OnRenderImageMargin(ToolStripRenderEventArgs e) { }

        protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
        {
            int inset = e.Item.Owner?.LogicalToDeviceUnits(2) ?? 2, radius = e.Item.Owner?.LogicalToDeviceUnits(5) ?? 5;
            // An item can run on under the menu's right edge; its ring and fill end where the menu shows.
            int width = Math.Min(e.Item.Width, e.ToolStrip is { } strip ? strip.ClientSize.Width - strip.Padding.Right - e.Item.Bounds.X : e.Item.Width);
            var bounds = new Rectangle(inset, 0, width - 2 * inset, e.Item.Height);
            if (e.Item.Enabled && !Gliding(e.ToolStrip))
            {
                // Fading with the pointer; chosen with the keyboard, it shows at once.
                double shown = Hovers.TryGetValue(e.Item, out Hover? hover) ? hover.Shown : 0;
                if (e.Item.Selected && (hover is null || hover.Fade is null || !e.Item.Bounds.Contains(e.Item.Owner?.PointToClient(Control.MousePosition) ?? Point.Empty))) shown = 1;
                Color fill = Theme.IsDark ? Theme.Current.Active : Theme.Current.Hover;
                if (shown > 0.01) Draw.Box(e.Graphics, bounds, radius, Color.FromArgb((int)Math.Round(fill.A * Math.Clamp(shown, 0, 1)), fill));
            }
            // The current choice: a thin ring in the accent colour just inside the row, which the hover or the gliding
            // highlight fills.
            if (e.Item is ToolStripMenuItem { Checked: true })
            {
                SmoothingMode smoothing = e.Graphics.SmoothingMode;
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                RectangleF ring = RectangleF.Inflate(bounds, -inset, -inset / 2f);
                using var pen = new Pen(Color.FromArgb(Theme.IsDark ? 170 : 140, Theme.Current.Accent), Math.Max(1, inset / 2f));
                using var path = Draw.RoundRect(new RectangleF(ring.X + 0.5f, ring.Y + 0.5f, ring.Width - 1, ring.Height - 1), radius - inset / 2f);
                e.Graphics.DrawPath(pen, path);
                e.Graphics.SmoothingMode = smoothing;
            }
        }

        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            bool shortcut = e.Item is ToolStripMenuItem { ShortcutKeyDisplayString: { } keys } && e.Text == keys;
            e.TextColor = !e.Item.Enabled ? Theme.Current.Disabled
                : e.Item is ToolStripLabel ? Theme.Current.Text3
                : shortcut ? Theme.Current.Text3
                : e.Item is ToolStripMenuItem { Checked: true } ? Theme.Current.AccentText
                : Theme.Current.Text;
            // Centred in the row's full height, rather than where the menu's layout puts the line.
            Rectangle box = e.TextRectangle;
            e.TextRectangle = new Rectangle(box.X, 0, box.Width, e.Item.Height);
            if (!shortcut && e.Item is ToolStripMenuItem && e.ToolStrip is { } strip) TextLefts.AddOrUpdate(strip, new StrongBox<int>(e.Item.Bounds.X + box.X));
            e.TextFormat = (e.TextFormat & ~TextFormatFlags.Bottom) | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine;
            base.OnRenderItemText(e);
        }

        // The current choice shows by its ring and colour (OnRenderMenuItemBackground, OnRenderItemText).
        protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e) { }

        protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
        {
            using var pen = new Pen(Theme.Current.Line);
            int y = e.Item.Height / 2, inset = e.Item.Owner?.LogicalToDeviceUnits(10) ?? 10;
            e.Graphics.DrawLine(pen, inset, y, e.Item.Width - inset, y);
        }

        protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
        {
            // A chevron, like the rest of the app, rather than the classic solid triangle.
            Rectangle box = e.ArrowRectangle;
            int size = Math.Min(box.Height, e.Item?.Owner?.LogicalToDeviceUnits(12) ?? 12);
            Icons.Draw(e.Graphics, "chevron-right", new Rectangle(box.X + (box.Width - size) / 2, box.Y + (box.Height - size) / 2, size, size), Theme.Current.Text2, 2f);
        }
    }

    sealed class MenuColors : ProfessionalColorTable
    {
        public override Color ToolStripDropDownBackground => Theme.Current.Panel;
        public override Color MenuBorder => Theme.Current.Line2;
        public override Color MenuItemBorder => Color.Transparent;
        public override Color MenuItemSelected => Theme.Current.Hover;
        public override Color SeparatorDark => Theme.Current.Line;
        public override Color SeparatorLight => Theme.Current.Line;
        public override Color ImageMarginGradientBegin => Theme.Current.Panel;
        public override Color ImageMarginGradientMiddle => Theme.Current.Panel;
        public override Color ImageMarginGradientEnd => Theme.Current.Panel;
    }
}

/// <summary>A button that shows the current choice and opens a menu of the others.</summary>
internal sealed class DropDown<T> : AppButton where T : notnull
{
    (string Label, T Value)[] _options;
    T _value;

    public DropDown(string name, params (string Label, T Value)[] options) : base(options[0].Label, ButtonKind.Secondary)
    {
        _options = options;
        _value = options[0].Value;
        AccessibleName = name;
        Chevron = true;
        Click += (_, _) => Open();
    }

    public event EventHandler? Changed;

    /// <summary>Replaces the choices (the value stays when it is still one of them).</summary>
    public void SetOptions(params (string Label, T Value)[] options)
    {
        _options = options;
        Value = _value;
    }

    public T Value
    {
        get => _value;
        set
        {
            int index = Array.FindIndex(_options, option => EqualityComparer<T>.Default.Equals(option.Value, value));
            if (index < 0) return;
            _value = value;
            Text = _options[index].Label;
        }
    }

    void Open()
    {
        var menu = Menus.Create();
        foreach (var (label, value) in _options)
            menu.Items.Add(Menus.Item(label, () =>
            {
                bool changed = !EqualityComparer<T>.Default.Equals(_value, value);
                Value = value;
                if (changed) Changed?.Invoke(this, EventArgs.Empty);
            }, isChecked: EqualityComparer<T>.Default.Equals(_value, value)));
        menu.Closed += (_, _) => BeginInvoke(menu.Dispose);
        Menus.Show(menu, this, Menus.Below(this));
    }
}

/// <summary>
/// A toolbar button that shows a number ("2 pt", "75 %") and opens a slider to set it, with presets below.
/// The value changes as the slider moves; everything done while it is open shares one <see cref="Session"/>, so
/// it can be undone as one step.
/// </summary>
internal sealed class SliderDrop : AppButton
{
    readonly float _maximum, _step;
    readonly Func<float, string> _format;
    readonly float[] _presets;
    float _value;

    public SliderDrop(string name, float minimum, float maximum, float step, Func<float, string> format, params float[] presets) : base(format(minimum), ButtonKind.Secondary)
    {
        Unit = format(maximum).Split(' ').LastOrDefault(part => part is "pt" or "%") ?? "";
        Minimum = minimum;
        _maximum = maximum;
        _step = step;
        _format = format;
        _presets = presets;
        _value = minimum;
        AccessibleName = name;
        Chevron = true;
        Click += (_, _) => Open();
    }

    public event EventHandler? Changed;

    /// <summary>The unit typed values are in ("pt" or "%"), shown beside the box in the open menu.</summary>
    public string Unit { get; }

    /// <summary>The lowest value offered; it can rise for objects that need a little (a line can't be zero wide).</summary>
    public float Minimum { get; set; }

    /// <summary>Set while the slider is open; changes made in one opening carry the same object.</summary>
    public object? Session { get; private set; }

    public float Value
    {
        get => _value;
        set
        {
            _value = Math.Clamp(value, Minimum, _maximum);
            Text = _format(_value);
            AccessibleDescription = Text;
        }
    }

    void Set(float value)
    {
        float before = _value;
        Value = value;
        if (_value != before) Changed?.Invoke(this, EventArgs.Empty);
    }

    void Open()
    {
        Session = new object();
        var menu = Menus.Create();
        menu.ShowImageMargin = false;
        int steps = (int)Math.Round((_maximum - Minimum) / _step);
        var panel = new SliderPanel(AccessibleName ?? "", steps, (int)Math.Round((_value - Minimum) / _step), Unit, index => Minimum + index * _step);
        panel.ValueChanged += (_, index) => Set(Minimum + index * _step);
        panel.Typed += (_, value) => Set((float)(Math.Round(value / _step) * _step));
        menu.Items.Add(new ToolStripControlHost(panel) { AutoSize = false, Size = panel.Size, Padding = Padding.Empty, Margin = Padding.Empty });
        var presets = _presets.Where(preset => preset >= Minimum && preset <= _maximum).ToList();
        if (presets.Count > 0) menu.Items.Add(new ToolStripSeparator());
        foreach (float preset in presets)
            menu.Items.Add(Menus.Item(_format(preset), () => Set(preset), isChecked: Math.Abs(preset - _value) < _step / 2));
        menu.Closed += (_, _) =>
        {
            Session = null;
            BeginInvoke(menu.Dispose);
        };
        Menus.Show(menu, this, Menus.Below(this));
    }

    /// <summary>The slider in the open menu: its name, a box to type the value in, and the slider itself.</summary>
    sealed class SliderPanel : Panel
    {
        readonly Slider _slider;
        readonly InputBox _box = new();
        readonly Func<int, float> _valueAt;
        readonly string _name, _unit;
        bool _syncing;

        public SliderPanel(string name, int steps, int value, string unit, Func<int, float> valueAt)
        {
            _name = name;
            _unit = unit;
            _valueAt = valueAt;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
            Size = new Size(LogicalToDeviceUnits(248), LogicalToDeviceUnits(72));
            _slider = new Slider { Minimum = 0, Maximum = steps, AccessibleName = name };
            _slider.SetBounds(LogicalToDeviceUnits(10), LogicalToDeviceUnits(40), Width - LogicalToDeviceUnits(20), LogicalToDeviceUnits(26));
            _slider.Value = value;
            _slider.ValueChanged += (_, _) =>
            {
                ShowValue();
                ValueChanged?.Invoke(this, _slider.Value);
            };
            int unitWidth = unit.Length == 0 ? 0 : LogicalToDeviceUnits(22);
            _box.Caption = $"{name}, typed";
            _box.Box.Font = AppFonts.MonoSmall;
            _box.Box.TextAlign = HorizontalAlignment.Right;
            _box.Box.MaxLength = 6;
            _box.SetBounds(Width - LogicalToDeviceUnits(12) - unitWidth - LogicalToDeviceUnits(64), LogicalToDeviceUnits(6), LogicalToDeviceUnits(64), LogicalToDeviceUnits(28));
            _box.EnterPressed += (_, _) => Commit();
            _box.Box.Leave += (_, _) => Commit();
            _box.Box.KeyPress += (_, e) =>
            {
                if (!char.IsControl(e.KeyChar) && !char.IsAsciiDigit(e.KeyChar) && e.KeyChar is not '.' and not ',') e.Handled = true;
            };
            Controls.Add(_slider);
            Controls.Add(_box);
            ShowValue();
        }

        public event EventHandler<int>? ValueChanged;

        /// <summary>A value typed in the box and confirmed (Enter, or leaving the box).</summary>
        public event EventHandler<float>? Typed;

        void ShowValue()
        {
            if (_box.Box.Focused && !_syncing) return;
            _box.Text = _valueAt(_slider.Value).ToString("0.#", CultureInfo.CurrentCulture);
            Invalidate();
        }

        void Commit()
        {
            string text = _box.Text.Trim().Replace(',', '.');
            if (!float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out float value)) { _syncing = true; ShowValue(); _syncing = false; return; }
            Typed?.Invoke(this, value);
            // The slider follows the typed value (as near as its steps allow).
            int nearest = Enumerable.Range(_slider.Minimum, _slider.Maximum - _slider.Minimum + 1).MinBy(index => Math.Abs(_valueAt(index) - value));
            _syncing = true;
            _slider.Value = nearest;
            ShowValue();
            _syncing = false;
        }

        public override Color BackColor
        {
            get => MenuChrome.Background;
            set { }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(MenuChrome.Background);
            var line = new Rectangle(LogicalToDeviceUnits(12), LogicalToDeviceUnits(6), Width - LogicalToDeviceUnits(24), LogicalToDeviceUnits(28));
            Draw.Text(e.Graphics, _name, AppFonts.Small, line, Theme.Current.Text2);
            if (_unit.Length > 0) Draw.Text(e.Graphics, _unit, AppFonts.MonoSmall, line, Theme.Current.Text3, Draw.Line | TextFormatFlags.Right);
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            BeginInvoke(() => _slider.Focus());
        }
    }
}

/// <summary>
/// A swatch button. Its menu offers the ink colours, the colours picked by hand lately, <see cref="PickFromPage"/>
/// when the page is there to pick from, and Custom Colour… for anything else. With <see cref="AllowNone"/> the
/// first swatch is "no colour" (fully transparent).
/// </summary>
internal sealed class ColorButton : AppButton
{
    Color _color;

    public ColorButton(string name, Color color, bool showHex = true) : base(showHex ? Hex(color) : "", ButtonKind.Secondary)
    {
        _color = color;
        ShowHex = showHex;
        AccessibleName = name;
        Font = AppFonts.Mono;
        Click += (_, _) => Open();
    }

    bool ShowHex { get; }

    public bool AllowNone { get; init; }

    /// <summary>Starts picking a colour from the page; the callback gets the colour clicked. Null hides the choice.</summary>
    public Action<Action<Color>>? PickFromPage { get; set; }

    public event EventHandler? Changed;

    public Color Color
    {
        get => _color;
        set
        {
            _color = value;
            if (ShowHex) Text = Hex(value);
            AccessibleDescription = Hex(value);
            Invalidate();
        }
    }

    static string Hex(Color color) => color.A == 0 ? "None" : $"{color.R:X2}{color.G:X2}{color.B:X2}";

    public override Size GetPreferredSize(Size proposedSize)
    {
        Size size = base.GetPreferredSize(proposedSize);
        return ShowHex ? new Size(size.Width + LogicalToDeviceUnits(22), size.Height) : new Size(size.Height, size.Height);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        int swatch = LogicalToDeviceUnits(14);
        int x = ShowHex ? Width - LogicalToDeviceUnits(10) - swatch : (Width - swatch) / 2;
        var box = new Rectangle(x, (Height - swatch) / 2, swatch, swatch);
        Palette.DrawSwatch(e.Graphics, box, LogicalToDeviceUnits(3), _color);
    }

    void Pick(Color color, bool byHand)
    {
        Color = color;
        if (byHand) Platform.RecentColors.Add(color);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    void Open()
    {
        var menu = Menus.Create();
        menu.ShowImageMargin = true;
        var palette = new Palette(_color, AllowNone, Platform.RecentColors.All);
        palette.Picked += (_, color) => { menu.Close(); Pick(color, byHand: false); };
        menu.Items.Add(new ToolStripControlHost(palette) { AutoSize = false, Size = palette.Size, Padding = Padding.Empty, Margin = Padding.Empty });
        menu.Items.Add(new ToolStripSeparator());
        if (PickFromPage is { } pickFromPage)
        {
            var eyedropper = Menus.Item("Pick From Page", () => pickFromPage(color => Pick(color, byHand: true)));
            eyedropper.Image = IconImage("eyedropper");
            menu.Items.Add(eyedropper);
        }
        menu.Items.Add(Menus.Item("Custom Colour…", () =>
        {
            if (ColorPickerDialog.Pick(FindForm(), _color) is { } picked) Pick(picked, byHand: true);
        }));
        menu.Closed += (_, _) => BeginInvoke(menu.Dispose);
        Menus.Show(menu, this, Menus.Below(this));
    }

    Bitmap IconImage(string name)
    {
        int size = LogicalToDeviceUnits(16);
        var image = new Bitmap(size, size);
        using Graphics g = Graphics.FromImage(image);
        Icons.Draw(g, name, new Rectangle(0, 0, size, size), Theme.Current.Text2);
        return image;
    }

    /// <summary>The swatches: ink colours (and "no colour"), then the colours picked by hand lately.</summary>
    sealed class Palette : Panel, IItemHost
    {
        const int Columns = 5, Cell = 28, Inset = 6, LabelHeight = 22;
        readonly Color _current;
        readonly Color[] _colors;
        readonly int _baseCount;
        int _hover = -1;

        public Palette(Color current, bool allowNone, IReadOnlyList<Color> recent)
        {
            _current = current;
            Color[] inks = allowNone ? [Color.Transparent, .. Theme.InkColors] : Theme.InkColors;
            _baseCount = inks.Length;
            _colors = [.. inks, .. recent];
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
            int height = Rows(_baseCount) * Cell + (recent.Count > 0 ? LabelHeight + Rows(recent.Count) * Cell : 0) + 2 * Inset;
            Size = new Size(LogicalToDeviceUnits(Columns * Cell + 2 * Inset), LogicalToDeviceUnits(height));
            AccessibleRole = AccessibleRole.List;
            AccessibleName = "Colours";
        }

        static int Rows(int count) => (count + Columns - 1) / Columns;

        public event EventHandler<Color>? Picked;

        public override Size GetPreferredSize(Size proposedSize) => Size;

        protected override AccessibleObject CreateAccessibilityInstance() => new ItemHostAccessible(this, this, AccessibleRole.ListItem);

        int IItemHost.ItemCount => _colors.Length;

        string IItemHost.ItemName(int index)
        {
            Color color = _colors[index];
            if (color.A == 0) return "No colour";
            int known = index < _baseCount ? Array.FindIndex(Theme.InkColors, ink => ink.ToArgb() == color.ToArgb()) : -1;
            string name = known >= 0 ? Theme.InkColorNames[known] : $"{color.R:X2}{color.G:X2}{color.B:X2}";
            return index >= _baseCount ? $"Recent, {name}" : name;
        }

        Rectangle IItemHost.ItemBounds(int index) => CellAt(index);
        bool IItemHost.IsItemSelected(int index) => IsCurrent(index);
        int IItemHost.FocusedItem => _hover;
        void IItemHost.ActivateItem(int index) => Picked?.Invoke(this, _colors[index]);

        bool IsCurrent(int index) => _colors[index].ToArgb() == _current.ToArgb() || (_colors[index].A == 0 && _current.A == 0);

        Rectangle CellAt(int index)
        {
            bool recent = index >= _baseCount;
            int i = recent ? index - _baseCount : index;
            int top = Inset + (recent ? Rows(_baseCount) * Cell + LabelHeight : 0) + i / Columns * Cell;
            return new Rectangle(LogicalToDeviceUnits(Inset + i % Columns * Cell + 3), LogicalToDeviceUnits(top + 3), LogicalToDeviceUnits(Cell - 6), LogicalToDeviceUnits(Cell - 6));
        }

        /// <summary>A colour swatch; "no colour" is white with a red diagonal.</summary>
        public static void DrawSwatch(Graphics g, Rectangle box, float radius, Color color)
        {
            if (color.A > 0)
            {
                Draw.Box(g, box, radius, color, Theme.Current.Line2);
                return;
            }
            Draw.Box(g, box, radius, Color.White, Theme.Current.Line2);
            SmoothingMode old = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using var pen = new Pen(Theme.Current.Danger, 1.5f);
            g.DrawLine(pen, box.Left + 2, box.Bottom - 2, box.Right - 2, box.Top + 2);
            g.SmoothingMode = old;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(MenuChrome.Background);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            if (_colors.Length > _baseCount)
            {
                int top = LogicalToDeviceUnits(Inset + Rows(_baseCount) * Cell);
                Draw.Text(g, "Recent", AppFonts.Small, new Rectangle(LogicalToDeviceUnits(Inset + 3), top, Width, LogicalToDeviceUnits(LabelHeight)), Theme.Current.Text3);
            }
            for (int i = 0; i < _colors.Length; i++)
            {
                Rectangle cell = CellAt(i);
                if (IsCurrent(i) || i == _hover)
                    Draw.Box(g, Rectangle.Inflate(cell, LogicalToDeviceUnits(3), LogicalToDeviceUnits(3)), LogicalToDeviceUnits(6), Color.Transparent, IsCurrent(i) ? Theme.Current.Accent : Theme.Current.Line2, LogicalToDeviceUnits(2));
                DrawSwatch(g, cell, LogicalToDeviceUnits(4), _colors[i]);
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            int index = Enumerable.Range(0, _colors.Length).FirstOrDefault(i => Rectangle.Inflate(CellAt(i), 3, 3).Contains(e.Location), -1);
            if (index != _hover) { _hover = index; Invalidate(); }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            _hover = -1;
            Invalidate();
        }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            base.OnMouseClick(e);
            if (_hover >= 0) Picked?.Invoke(this, _colors[_hover]);
        }
    }
}
