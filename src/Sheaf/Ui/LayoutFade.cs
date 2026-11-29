namespace Sheaf.Ui;

/// <summary>
/// Fades a control from how it looked to how it looks after a change of layout (a window turned upright, bars going
/// onto two rows), instead of jumping: pictures of before and after, crossed over a fifth of a second, on top of the
/// control while the change settles under them.
/// </summary>
internal static class LayoutFade
{
    const int Ms = 220;

    sealed class Cover : Control
    {
        readonly Bitmap _before, _after;
        public float Shown = 1;

        public Cover(Bitmap before, Bitmap after)
        {
            (_before, _after) = (before, after);
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.DrawImageUnscaled(_after, 0, 0);
            using var look = new System.Drawing.Imaging.ImageAttributes();
            look.SetColorMatrix(new System.Drawing.Imaging.ColorMatrix { Matrix33 = Math.Clamp(Shown, 0, 1) });
            e.Graphics.DrawImage(_before, new Rectangle(0, 0, _before.Width, _before.Height), 0, 0, _before.Width, _before.Height, GraphicsUnit.Pixel, look);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _before.Dispose();
                _after.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    public static void Run(Control control, Action change)
    {
        Size size = control.ClientSize;
        if (size.Width <= 0 || size.Height <= 0)
        {
            change();
            return;
        }
        Bitmap before = Snapshot(control, size);
        control.SuspendLayout();
        change();
        control.ResumeLayout(true);
        Bitmap after = Snapshot(control, size);
        var cover = new Cover(before, after) { Bounds = new Rectangle(Point.Empty, size) };
        control.Controls.Add(cover);
        cover.BringToFront();
        Motion.Run(Ms, t =>
        {
            cover.Shown = 1 - (float)t;
            cover.Invalidate();
        }, Easing.Standard, () =>
        {
            control.Controls.Remove(cover);
            cover.Dispose();
        });
    }

    static Bitmap Snapshot(Control control, Size size)
    {
        var picture = new Bitmap(size.Width, size.Height);
        control.DrawToBitmap(picture, new Rectangle(Point.Empty, size));
        return picture;
    }
}
