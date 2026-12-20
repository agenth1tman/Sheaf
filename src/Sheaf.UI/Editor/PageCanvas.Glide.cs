using Sheaf.Core.Editing;
using Sheaf.Shared.Drawing;
using Sheaf.UI.Theme;
using SkiaSharp;

namespace Sheaf.UI.Editor;

/// <summary>
/// Objects changed in one go by something other than the hand (handwriting tidied) glide from where they were to
/// where they are now, rather than jump: each is drawn from its new look, moved and scaled from its old box into its
/// new one on a spring. The page changes at once (and its undo step is kept); only the drawing eases. A touch, undo
/// or another edit ends it at once; with reduced motion there is none.
/// </summary>
public partial class PageCanvas
{
    // What glides: each object, its look now as a picture, and its box before and now (page points).
    readonly List<(PageObject Item, SKPicture Look, Gdi.RectangleF From, Gdi.RectangleF To)> _gliding = [];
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
            Gdi.RectangleF to = ShapeGeometry.VisibleBounds(item);
            if (to.Width <= 0 || to.Height <= 0 || from.Width <= 0 || from.Height <= 0) continue;
            _gliding.Add((item, PageDrawing.RecordObjects(entry, [item]), from, to));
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
        foreach (var (_, look, from, to) in _gliding)
        {
            float x = from.X + (to.X - from.X) * t, y = from.Y + (to.Y - from.Y) * t;
            float w = from.Width + (to.Width - from.Width) * t, h = from.Height + (to.Height - from.Height) * t;
            canvas.Save();
            canvas.Translate(x, y);
            canvas.Scale(w / to.Width, h / to.Height);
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
