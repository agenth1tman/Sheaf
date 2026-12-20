using Sheaf.Core.Editing;
using Sheaf.Shared.Drawing;
using Sheaf.UI.Theme;
using SkiaSharp;

namespace Sheaf.UI.Editor;

/// <summary>
/// Objects changed in one go by something other than the hand (handwriting tidied) glide from where they were to
/// where they are now, rather than jump: each is drawn in its new shape, its points moved and stretched from its old
/// box into its new one on a spring, its lines keeping their width. The page changes at once (and its undo step is
/// kept); only the drawing eases. A touch, undo or another edit ends it at once; with reduced motion there is none.
/// </summary>
public partial class PageCanvas
{
    // What glides: each object, a copy of it drawn at each frame with its points moved (or, for what can't be moved
    // point by point, its look as a picture), and its box before and now (page points).
    readonly List<(PageObject Item, PageObject? Moving, SKPicture? Look, Gdi.RectangleF From, Gdi.RectangleF To)> _gliding = [];
    readonly HashSet<PageObject> _glidingSet = new(ReferenceEqualityComparer.Instance);
    int _glidePage = -1;
    SpringMotion? _glideMotion;
    SKPicture? _glidePicture;

    /// <summary>
    /// The objects given changed on a page (each with its box before): they glide from those boxes to where they are.
    /// The owner kept the undo step and changed them already.
    /// </summary>
    public void GlideObjects(int page, IReadOnlyList<(PageObject Item, Gdi.RectangleF From)> moved)
    {
        EndObjectGlide();
        if (_document is null || page < 0 || page >= _document.Pages.Count) return;
        PageEntry entry = _document.Pages[page];
        if (Motion.Reduced || Avalonia.Controls.TopLevel.GetTopLevel(this) is null)
        {
            Done(page);
            return;
        }
        foreach (var (item, from) in moved)
        {
            Gdi.RectangleF to = item.Bounds;
            if (to.Width <= 0 && to.Height <= 0) continue;
            // A picture of it scaled from box to box thinned or thickened its lines with the scale, so the writing
            // flicked thinner as the glide began. Pens are drawn afresh at each frame instead; a textured stroke (kept
            // as a picture of itself), a turned one or a rubbed one is still scaled as a picture.
            bool byPoints = item.Kind == MarkKind.Ink && !BrushPainter.Paints(item) && item.Rotation == 0 && item.Erased.Count == 0;
            _gliding.Add((item, byPoints ? item.Clone() : null, byPoints ? null : PageDrawing.RecordObjects(entry, [item]), from, to));
            _glidingSet.Add(item);
        }
        _glidePage = page;
        // The page's picture leaves them out while they glide over it.
        Done(page);
        _glideMotion = new SpringMotion(this, Shared.Design.MotionTokens.Settle, t =>
        {
            if (_gliding.Count == 0) return;
            _glidePicture = GlideFrame((float)t);
            InvalidateVisual();
            if (t >= 0.999) EndObjectGlide();
        }, 0);
        _glidePicture = GlideFrame(0);
        _glideMotion.Target = 1;
    }

    /// <summary>One frame of the glide: each object's picture placed in its box part way from before to now.</summary>
    SKPicture GlideFrame(float t)
    {
        using var recorder = new SKPictureRecorder();
        PageEntry entry = _document!.Pages[_glidePage];
        SKCanvas canvas = recorder.BeginRecording(new SKRect(-entry.Width, -entry.Height, entry.Width * 2, entry.Height * 2));
        foreach (var (item, moving, look, from, to) in _gliding)
        {
            float x = from.X + (to.X - from.X) * t, y = from.Y + (to.Y - from.Y) * t;
            float w = from.Width + (to.Width - from.Width) * t, h = from.Height + (to.Height - from.Height) * t;
            // A box with no width or no height (one level line) moves without stretching that way.
            float sx = to.Width > 0.01f ? w / to.Width : 1, sy = to.Height > 0.01f ? h / to.Height : 1;
            if (moving is not null)
            {
                for (int s = 0; s < item.Strokes.Count && s < moving.Strokes.Count; s++)
                {
                    List<Gdi.PointF> source = item.Strokes[s], target = moving.Strokes[s];
                    for (int i = 0; i < source.Count && i < target.Count; i++)
                        target[i] = new Gdi.PointF(x + (source[i].X - to.X) * sx, y + (source[i].Y - to.Y) * sy);
                }
                moving.Bounds = new Gdi.RectangleF(x, y, w, h);
                PageDrawing.DrawObject(canvas, moving);
                continue;
            }
            canvas.Save();
            canvas.Translate(x, y);
            canvas.Scale(sx, sy);
            canvas.Translate(-to.X, -to.Y);
            canvas.DrawPicture(look);
            canvas.Restore();
        }
        return recorder.EndRecording();
    }

    /// <summary>Ends a glide where it is going: the objects are back in the page's picture, where they are.</summary>
    void EndObjectGlide()
    {
        if (_gliding.Count == 0 && _glideMotion is null) return;
        _glideMotion?.Catch();
        _glideMotion = null;
        _gliding.Clear();
        _glidingSet.Clear();
        _glidePicture = null;
        int page = _glidePage;
        _glidePage = -1;
        if (_document is not null && page >= 0 && page < _document.Pages.Count) PageChanged(page);
        InvalidateVisual();
    }
}
