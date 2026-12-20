using System.Runtime.CompilerServices;
using Sheaf.Core.Editing;
using Sheaf.Core.Rendering;
using SkiaSharp;

namespace Sheaf.Shared.Drawing;

/// <summary>A form field a page draws itself: its kind, the value to show, where it is on the page, and whether it wraps.</summary>
public readonly record struct DrawnField(FieldKind Kind, string Value, RectangleF Box, bool Multiline);

/// <summary>
/// Draws pages and what is on them with Skia, the way the saved PDF shows them: the paper and its ruling, the page's
/// own content, then each object (drawings in their pen's passes, shapes, lines, text, pictures and markup). The same
/// on every platform; the screens only say where a page goes.
/// </summary>
public static class PageDrawing
{
    const float HighlightAlpha = 0.4f;
    const float TextInset = 2;

    /// <summary>Maps page points (before Sheaf's turn) to <paramref name="target"/>, the page's place as it shows.</summary>
    public static SKMatrix Transform(PageEntry entry, SKRect target)
    {
        bool sideways = entry.Rotation is 90 or 270;
        float scale = target.Width / (sideways ? entry.Height : entry.Width);
        SKMatrix matrix = SKMatrix.CreateTranslation(target.Left, target.Top).PreConcat(SKMatrix.CreateScale(scale, scale));
        return entry.Rotation switch
        {
            90 => matrix.PreConcat(SKMatrix.CreateTranslation(entry.Height, 0)).PreConcat(SKMatrix.CreateRotationDegrees(90)),
            180 => matrix.PreConcat(SKMatrix.CreateTranslation(entry.Width, entry.Height)).PreConcat(SKMatrix.CreateRotationDegrees(180)),
            270 => matrix.PreConcat(SKMatrix.CreateTranslation(0, entry.Width)).PreConcat(SKMatrix.CreateRotationDegrees(270)),
            _ => matrix,
        };
    }

    /// <summary>
    /// Draws a page into <paramref name="target"/>: its paper, <paramref name="page"/> (its own content, drawn by the PDF
    /// engine, or null for a blank page or one still drawing) and its objects, those <paramref name="include"/> lets through.
    /// </summary>
    public static void DrawPage(SKCanvas canvas, PageEntry entry, SKImage? page, SKRect target, Func<PageObject, bool>? include = null)
    {
        canvas.Save();
        canvas.Concat(Transform(entry, target));
        var bounds = new SKRect(0, 0, entry.Width, entry.Height);
        FillPaper(canvas, entry, bounds);
        if (page is not null)
        {
            canvas.Save();
            Mirror(canvas, entry);
            using var paint = new SKPaint();
            float shown = target.Width / Math.Max(1, page.Width);
            canvas.DrawImage(page, bounds, Pictures.Smooth(shown), paint);
            canvas.Restore();
        }
        SKRect clip = canvas.LocalClipBounds;
        foreach (PageObject item in entry.Objects)
        {
            if (item.Hidden || (include is not null && !include(item))) continue;
            if (OutsideOf(item, clip)) continue;
            DrawObject(canvas, item);
        }
        canvas.Restore();
    }

    /// <summary>
    /// A page as a picture in page points, to draw again and again at any zoom: its paper, <paramref name="page"/> (its
    /// own content as the PDF engine drew it, or null) and its objects, those <paramref name="include"/> lets through.
    /// Pictures are made where the page lives and can be drawn anywhere, so a screen keeps one per page and makes it
    /// again only when the page changes.
    /// </summary>
    public static SKPicture Record(PageEntry entry, SKImage? page, Func<PageObject, bool>? include = null, IReadOnlyList<DrawnField>? fields = null)
    {
        var bounds = new SKRect(0, 0, entry.Width, entry.Height);
        using var recorder = new SKPictureRecorder();
        SKCanvas canvas = recorder.BeginRecording(bounds);
        FillPaper(canvas, entry, bounds);
        if (page is not null)
        {
            canvas.Save();
            Mirror(canvas, entry);
            canvas.DrawImage(page, bounds, new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
            canvas.Restore();
        }
        DrawFields(canvas, fields);
        foreach (PageObject item in entry.Objects)
            if (!item.Hidden && (include is null || include(item))) DrawObject(canvas, item);
        return recorder.EndRecording();
    }

    /// <summary>
    /// A page with the given objects (already chosen and in order), as a picture in page points: it never reads the
    /// page's own list, so it can be made on another thread while the list is changed.
    /// </summary>
    public static SKPicture Record(PageEntry entry, SKImage? page, IReadOnlyList<PageObject> objects, IReadOnlyList<DrawnField>? fields = null)
    {
        var bounds = new SKRect(0, 0, entry.Width, entry.Height);
        using var recorder = new SKPictureRecorder();
        SKCanvas canvas = recorder.BeginRecording(bounds);
        FillPaper(canvas, entry, bounds);
        if (page is not null)
        {
            canvas.Save();
            Mirror(canvas, entry);
            canvas.DrawImage(page, bounds, new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
            canvas.Restore();
        }
        DrawFields(canvas, fields);
        foreach (PageObject item in objects) DrawObject(canvas, item);
        return recorder.EndRecording();
    }

    /// <summary>
    /// Some of a page's objects as a picture in page points, drawn as the page's own picture draws them: what was just
    /// added to a page, to draw over its earlier picture until the whole page is drawn again.
    /// </summary>
    public static SKPicture RecordObjects(PageEntry entry, IEnumerable<PageObject> items)
    {
        using var recorder = new SKPictureRecorder();
        SKCanvas canvas = recorder.BeginRecording(new SKRect(0, 0, entry.Width, entry.Height));
        foreach (PageObject item in items) DrawObject(canvas, item);
        return recorder.EndRecording();
    }

    /// <summary>One picture drawn over another, as a picture of the same bounds: made without drawing either again.</summary>
    public static SKPicture Over(SKPicture under, SKPicture over)
    {
        using var recorder = new SKPictureRecorder();
        SKCanvas canvas = recorder.BeginRecording(under.CullRect);
        canvas.DrawPicture(under);
        canvas.DrawPicture(over);
        return recorder.EndRecording();
    }

    /// <summary>One object as a picture in page points: the stroke being drawn, or what is being moved.</summary>
    public static SKPicture RecordLive(IEnumerable<PageObject> items, SKRect bounds)
    {
        using var recorder = new SKPictureRecorder();
        SKCanvas canvas = recorder.BeginRecording(bounds);
        foreach (PageObject item in items) DrawLive(canvas, item);
        return recorder.EndRecording();
    }

    /// <summary>Whether nothing of a drawing, line or shape can show inside <paramref name="clip"/> (page points).</summary>
    static bool OutsideOf(PageObject item, SKRect clip)
    {
        if (item.Kind is not (MarkKind.Ink or MarkKind.Line or MarkKind.Arrow or MarkKind.Curve or MarkKind.Spline) && !ShapeGeometry.IsClosedShape(item.Kind))
            return false;
        RectangleF box = item.Rotation == 0 && !item.FlipX && !item.FlipY ? item.Bounds : ShapeGeometry.VisibleBounds(item);
        float room = ShapeGeometry.PenWidth(item) * 2 + Math.Max(box.Width, box.Height) * 0.25f + 4;
        return !SKRect.Inflate(new SKRect(box.Left, box.Top, box.Right, box.Bottom), room, room).IntersectsWith(clip);
    }

    /// <summary>Whether a page has no paper: a see-through blank page.</summary>
    public static bool IsSeeThrough(PageEntry entry) => entry.IsBlank && entry.Background >> 24 == 0;

    static readonly SKColor Checks = new(225, 225, 228);

    /// <summary>The paper: white, the colour chosen for a blank page, or grey checks for a see-through one; then its ruling.</summary>
    static void FillPaper(SKCanvas canvas, PageEntry entry, SKRect bounds)
    {
        using var paint = new SKPaint { Color = IsSeeThrough(entry) ? SKColors.White : entry.IsBlank ? Colour(entry.Background | unchecked((int)0xFF000000)) : SKColors.White };
        canvas.DrawRect(bounds, paint);
        if (IsSeeThrough(entry))
        {
            paint.Color = Checks;
            const float Cell = 8;
            for (float y = 0; y < bounds.Height; y += Cell)
                for (float x = (int)(y / Cell) % 2 == 0 ? 0 : Cell; x < bounds.Width; x += Cell * 2)
                    canvas.DrawRect(new SKRect(x, y, Math.Min(bounds.Width, x + Cell), Math.Min(bounds.Height, y + Cell)), paint);
        }
        if (entry.IsBlank && entry.Paper != PaperStyle.Plain) DrawRuling(canvas, entry);
    }

    // The ruling of each kind of page drawn lately, one path per colour and width: a dotted page is thousands of dots.
    static readonly Dictionary<(PaperStyle, float, int, float, float), List<(SKPath Path, SKColor Color, float Width, bool Dots)>> Rulings = [];
    static readonly Lock RulingGate = new();

    static void DrawRuling(SKCanvas canvas, PageEntry entry)
    {
        var key = (entry.Paper, PaperPattern.SpacingOf(entry), PaperPattern.LineColorOf(entry), entry.Width, entry.Height);
        List<(SKPath Path, SKColor Color, float Width, bool Dots)>? parts;
        lock (RulingGate)
        {
            if (!Rulings.TryGetValue(key, out parts))
            {
                if (Rulings.Count > 24)
                {
                    foreach (var part in Rulings.Values.SelectMany(list => list)) part.Path.Dispose();
                    Rulings.Clear();
                }
                parts = [];
                foreach (var group in PaperPattern.Marks(entry).GroupBy(mark => (mark.Color, mark.Width, mark.Dot)))
                {
                    var path = new SKPath();
                    foreach (PaperMark mark in group)
                    {
                        if (mark.Dot) path.AddCircle(mark.From.X, mark.From.Y, mark.Width / 2);
                        else
                        {
                            path.MoveTo(mark.From.X, mark.From.Y);
                            path.LineTo(mark.To.X, mark.To.Y);
                        }
                    }
                    parts.Add((path, Colour(group.Key.Color), group.Key.Width, group.Key.Dot));
                }
                Rulings[key] = parts;
            }
        }
        using var paint = new SKPaint { IsAntialias = true };
        foreach (var (path, color, width, dots) in parts)
        {
            paint.Color = color;
            paint.Style = dots ? SKPaintStyle.Fill : SKPaintStyle.Stroke;
            paint.StrokeWidth = width;
            canvas.DrawPath(path, paint);
        }
    }

    static void Mirror(SKCanvas canvas, PageEntry entry)
    {
        if (entry.MirrorX)
        {
            canvas.Translate(entry.Width, 0);
            canvas.Scale(-1, 1);
        }
        if (entry.MirrorY)
        {
            canvas.Translate(0, entry.Height);
            canvas.Scale(1, -1);
        }
    }

    // Objects that failed to draw once, so the log gets one line each rather than one per frame.
    static readonly HashSet<Guid> FailedToDraw = [];

    /// <summary>An object still being drawn: its passes are worked out afresh, as it changes at every move.</summary>
    public static void DrawLive(SKCanvas canvas, PageObject item)
    {
        if (item.Kind == MarkKind.Ink && item.Rotation == 0 && !item.IsCropped && item.Erased.Count == 0)
        {
            if (BrushPainter.Paints(item)) BrushPainter.Paint(canvas, item);
            else DrawPieces(canvas, item, ShapeGeometry.InkPieces(item, item.Strokes, item.Pressures));
        }
        else DrawObject(canvas, item);
    }

    /// <summary>Draws an object in page points; one that can't be drawn is skipped and logged once.</summary>
    public static void DrawObject(SKCanvas canvas, PageObject item)
    {
        canvas.Save();
        try
        {
            if (ShapeGeometry.Transform(item) is { } turn) canvas.Concat(turn);
            if (item.IsCropped)
            {
                RectangleF crop = ShapeGeometry.CropClip(item);
                canvas.ClipRect(new SKRect(crop.Left, crop.Top, crop.Right, crop.Bottom), antialias: true);
            }
            using (SKPath? erased = ShapeGeometry.ErasedPath(item))
                if (erased is not null) canvas.ClipPath(erased, SKClipOperation.Difference, antialias: true);
            DrawObjectUnguarded(canvas, item);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or OverflowException)
        {
            if (FailedToDraw.Add(item.Id)) ActivityLog.Error($"drawing a {item.Kind} object", ex);
        }
        finally { canvas.Restore(); }
    }

    static void DrawObjectUnguarded(SKCanvas canvas, PageObject item)
    {
        RectangleF box = item.Bounds;
        var rect = new SKRect(box.Left, box.Top, box.Right, box.Bottom);
        switch (item.Kind)
        {
            case MarkKind.Text: DrawText(canvas, item, rect); break;
            case var _ when ShapeGeometry.IsClosedShape(item.Kind):
                using (SKPath outline = ShapeGeometry.Outline(item))
                {
                    if (item.FillColor >> 24 != 0)
                        using (var fill = new SKPaint { IsAntialias = true, Color = WithAlpha(item.FillColor, item.Opacity) }) canvas.DrawPath(outline, fill);
                    if (item.StrokeWidth <= 0) break;
                    // A plain outline has sharp corners where the shape has; any other pen draws it in its own passes.
                    if (item.Pen == PenKind.Pen)
                        using (SKPaint pen = Pen(item, SKStrokeJoin.Miter))
                        using (SKPathEffect? dash = DashOf(item))
                        {
                            pen.PathEffect = dash;
                            canvas.DrawPath(outline, pen);
                        }
                    else DrawPieces(canvas, item, ShapeGeometry.InkPieces(item, ShapeGeometry.PenStrokes(item), []));
                }
                break;
            case var _ when ShapeGeometry.IsLine(item.Kind): DrawLine(canvas, item); break;
            case MarkKind.Ink when BrushPainter.Paints(item): BrushPainter.PaintKept(canvas, item); break;
            case MarkKind.Ink: DrawInk(canvas, item, InkPiecesOf(item)); break;
            case MarkKind.Image: DrawImage(canvas, item, rect); break;
            case MarkKind.Highlight:
                using (var paint = new SKPaint { Color = WithAlpha(item.StrokeColor, item.Opacity * HighlightAlpha) }) canvas.DrawRect(rect, paint);
                DrawCommentMark(canvas, item, rect);
                break;
            case MarkKind.Underline:
                using (SKPaint pen = Pen(item)) canvas.DrawLine(rect.Left, rect.Bottom - item.StrokeWidth / 2, rect.Right, rect.Bottom - item.StrokeWidth / 2, pen);
                DrawCommentMark(canvas, item, rect);
                break;
            case MarkKind.Strikeout:
                using (SKPaint pen = Pen(item)) canvas.DrawLine(rect.Left, rect.MidY, rect.Right, rect.MidY, pen);
                DrawCommentMark(canvas, item, rect);
                break;
            case MarkKind.Note: DrawNote(canvas, item, rect); break;
            case MarkKind.Redaction: DrawRedaction(canvas, item); break;
        }
    }

    // Lines -------------------------------------------------------------------------------------------

    static void DrawLine(SKCanvas canvas, PageObject item)
    {
        using SKPaint pen = Pen(item);
        if (item.Pen == PenKind.Pen)
            using (SKPath line = ShapeGeometry.Stroke(item))
            using (SKPaint body = Pen(item))
            using (SKPathEffect? dash = DashOf(item))
            {
                // Only the body is dashed; an open arrow head stays whole.
                body.PathEffect = dash;
                canvas.DrawPath(line, body);
            }
        else DrawPieces(canvas, item, ShapeGeometry.InkPieces(item, ShapeGeometry.PenStrokes(item), []));
        using var solid = new SKPaint { IsAntialias = true, Color = WithAlpha(item.StrokeColor, item.Opacity) };
        foreach (EndMark end in ShapeGeometry.EndMarks(item))
        {
            if (item.Pen != PenKind.Pen)
            {
                // The ends in the same pen as the line: a pencil arrow has a pencil head.
                if (end.Filled)
                    using (var fill = new SKPaint { IsAntialias = true, Color = WithAlpha(item.StrokeColor, item.Opacity * ShapeGeometry.FillAlpha(item.Pen)) })
                    using (SKPath head = Polygon(ShapeGeometry.EndMarkStrokes(end)[0], close: true))
                        canvas.DrawPath(head, fill);
                DrawPieces(canvas, item, ShapeGeometry.InkPieces(item, ShapeGeometry.EndMarkStrokes(end), []));
                continue;
            }
            if (ShapeGeometry.IsDot(end)) canvas.DrawOval(new SKRect(end.Points[0].X, end.Points[0].Y, end.Points[1].X, end.Points[1].Y), solid);
            else
                using (SKPath mark = Polygon(end.Points, close: end.Filled)) canvas.DrawPath(mark, end.Filled ? solid : pen);
        }
    }

    static SKPath Polygon(IReadOnlyList<PointF> points, bool close)
    {
        var path = new SKPath();
        if (points.Count == 0) return path;
        path.MoveTo(points[0].X, points[0].Y);
        for (int i = 1; i < points.Count; i++) path.LineTo(points[i].X, points[i].Y);
        if (close) path.Close();
        return path;
    }

    // Ink -------------------------------------------------------------------------------------------

    // Each drawing's passes as last joined, with the stamp of what they came from, so a page of handwriting is worked
    // out once rather than every frame; any change to its strokes, pen or width does it again.
    static readonly ConditionalWeakTable<PageObject, InkShape> InkShapes = new();

    sealed record InkShape((long, int) Stamp, List<InkPiece> Pieces);

    static List<InkPiece> InkPiecesOf(PageObject item)
    {
        (long, int) stamp = ShapeGeometry.InkStamp(item);
        if (InkShapes.TryGetValue(item, out InkShape? shape) && shape.Stamp == stamp) return shape.Pieces;
        List<InkPiece> pieces = Joined(ShapeGeometry.InkPieces(item));
        InkShapes.AddOrUpdate(item, new InkShape(stamp, pieces));
        return pieces;
    }

    /// <summary>
    /// Solid pieces that run on from one another at nearly the same width, joined into one line: a stroke with pen
    /// pressure is worked out a piece per point, and drawn a run at a time it draws several times faster.
    /// </summary>
    static List<InkPiece> Joined(List<InkPiece> pieces)
    {
        var joined = new List<InkPiece>(pieces.Count);
        var run = new List<PointF>();
        InkPiece? first = null;
        void Close()
        {
            if (first is not null) joined.Add(first with { Points = [.. run] });
            run.Clear();
            first = null;
        }
        foreach (InkPiece piece in pieces)
        {
            bool joins = first is not null && piece.Alpha >= 1 && !piece.Square && piece.Points.Length == 2 && run[^1] == piece.Points[0]
                && Math.Abs(piece.Width - first.Width) <= Math.Max(0.03f, first.Width * 0.04f);
            if (joins)
            {
                run.Add(piece.Points[1]);
                continue;
            }
            Close();
            if (piece.Alpha >= 1 && !piece.Square && piece.Points.Length == 2)
            {
                first = piece;
                run.AddRange(piece.Points);
            }
            else joined.Add(piece);
        }
        Close();
        return joined;
    }

    /// <summary>
    /// A drawing; one in a see-through solid pen is drawn at full strength inside a layer of its transparency, so the
    /// round ends of its pieces (one a point where pressure varies) don't darken where they overlap.
    /// </summary>
    static void DrawInk(SKCanvas canvas, PageObject item, List<InkPiece> pieces)
    {
        if (item.Opacity >= 1 || pieces.Count < 2 || pieces.Any(piece => piece.Alpha < 1))
        {
            DrawPieces(canvas, item, pieces);
            return;
        }
        using (var layer = new SKPaint { Color = SKColors.White.WithAlpha((byte)Math.Round(Math.Clamp(item.Opacity, 0, 1) * 255)) })
            canvas.SaveLayer(layer);
        DrawPieces(canvas, item, pieces, opacity: 1);
        canvas.Restore();
    }

    /// <summary>Pen strokes as the saved PDF draws them, in the passes their pen makes; <paramref name="opacity"/> in place of the object's own.</summary>
    public static void DrawPieces(SKCanvas canvas, PageObject item, List<InkPiece> pieces, float? opacity = null)
    {
        float strength = opacity ?? item.Opacity;
        using var pen = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeJoin = SKStrokeJoin.Round };
        using var path = new SKPath();
        foreach (InkPiece piece in pieces)
        {
            pen.Color = WithAlpha(item.StrokeColor, strength * piece.Alpha);
            pen.StrokeCap = piece.Square ? SKStrokeCap.Square : SKStrokeCap.Round;
            pen.StrokeWidth = piece.Width;
            if (piece.Points.Length == 2)
            {
                canvas.DrawLine(piece.Points[0].X, piece.Points[0].Y, piece.Points[1].X, piece.Points[1].Y, pen);
                continue;
            }
            path.Rewind();
            path.MoveTo(piece.Points[0].X, piece.Points[0].Y);
            for (int i = 1; i < piece.Points.Length; i++) path.LineTo(piece.Points[i].X, piece.Points[i].Y);
            canvas.DrawPath(path, pen);
        }
    }

    // Text ------------------------------------------------------------------------------------------

    static SKFont FontFor(PageObject item, TextStyle style)
    {
        SKTypeface typeface = Typefaces.Get(TextLayout.FamilyOf(item, style), style.Bold, style.Italic);
        return new SKFont(typeface, TextLayout.SizeOf(item, style))
        {
            Subpixel = true,
            Edging = SKFontEdging.SubpixelAntialias,
            SkewX = Typefaces.NeedsSlant(typeface, style.Italic) ? -0.2f : 0,
            Embolden = style.Bold && !typeface.IsBold,
        };
    }

    static TextStyle BoxStyle(PageObject item, bool bold, bool italic) => new(bold, italic, false, item.StrokeColor);

    /// <summary>A text box laid out the way the saved PDF lays it out (wrapped by the core's <see cref="TextLayout"/>).</summary>
    static List<TextLine> Lines(PageObject item, float width) =>
        TextLayout.Lay(item, width, (text, style) =>
        {
            using SKFont font = FontFor(item, style);
            return Typefaces.Measure(font, text);
        },
        // A line is as tall as the box's own font makes it, whatever symbols or small raised letters are on it.
        style =>
        {
            using SKFont font = FontFor(item, BoxStyle(item, style.Bold, style.Italic));
            return font.Spacing;
        });

    static void DrawText(SKCanvas canvas, PageObject item, SKRect rect)
    {
        if (item.FillColor >> 24 != 0)
        {
            using var fill = new SKPaint { IsAntialias = true, Color = WithAlpha(item.FillColor, item.Opacity) };
            if (item.CornerRadius > 0) canvas.DrawRoundRect(rect, item.CornerRadius, item.CornerRadius, fill);
            else canvas.DrawRect(rect, fill);
        }
        if (string.IsNullOrEmpty(item.Text)) return;
        List<TextLine> lines = Lines(item, Math.Max(1, rect.Width - 2 * TextInset));
        float spare = Math.Max(0, rect.Height - lines.Sum(line => line.Height) - 2 * TextInset);
        float shift = item.Anchor switch { TextAnchor.Middle => spare / 2, TextAnchor.Bottom => spare, _ => 0 };
        using var paint = new SKPaint { IsAntialias = true };
        foreach (TextLine line in lines)
            foreach (TextPiece piece in line.Pieces)
            {
                paint.Color = WithAlpha(piece.Style.Color, item.Opacity);
                float x = rect.Left + TextInset + piece.X, top = rect.Top + TextInset + shift + line.Top + line.Lead;
                if (piece.Bar)
                {
                    // A fraction's bar, across the wider of its top and bottom.
                    paint.Style = SKPaintStyle.Stroke;
                    paint.StrokeWidth = TextLayout.BarThickness(item);
                    float barY = top + TextLayout.BarDrop(item);
                    canvas.DrawLine(x, barY, x + piece.Width, barY, paint);
                    paint.Style = SKPaintStyle.Fill;
                    continue;
                }
                using SKFont font = FontFor(item, piece.Style);
                float y = top + TextLayout.Drop(item, piece.Style);
                if (piece.Text.Trim().Length > 0) Typefaces.Draw(canvas, piece.Text, x, y - font.Metrics.Ascent, font, paint);
                if (!piece.Style.Underline) continue;
                float thickness = Math.Max(0.5f, item.FontSize * 0.06f), under = y + line.Height * 0.8f + thickness * 1.5f;
                paint.Style = SKPaintStyle.Stroke;
                paint.StrokeWidth = thickness;
                canvas.DrawLine(x, under, x + piece.Width, under, paint);
                paint.Style = SKPaintStyle.Fill;
            }
    }

    /// <summary>The width of a text box's longest line, in points.</summary>
    public static float TextWidth(PageObject item)
    {
        using SKFont font = FontFor(item, BoxStyle(item, item.Bold, item.Italic));
        return item.Text.Split('\n').Max(line => font.MeasureText(line.Length == 0 ? " " : line));
    }

    /// <summary>The height a text box needs for its text at its width, in points.</summary>
    public static float TextHeight(PageObject item)
    {
        string own = item.Text;
        if (own.Length == 0 || own.EndsWith('\n')) item.Text += "Ag";
        try { return Lines(item, Math.Max(1, item.Width - 2 * TextInset)).Sum(line => line.Height) + 6; }
        finally { item.Text = own; }
    }

    // Pictures ----------------------------------------------------------------------------------------

    // Each picture decoded once while its bytes stay the same; rounded, faded or recoloured ones kept as drawn.
    static readonly ConditionalWeakTable<byte[], SKImage> Images = new();
    static readonly ConditionalWeakTable<byte[], StyledImage> StyledImages = new();

    sealed record StyledImage(float Radius, float Opacity, int Tint, float Width, float Height, SKImage Picture);

    /// <summary>The picture of an image object as decoded, or null when it can't be read.</summary>
    public static SKImage? ImageOf(PageObject item)
    {
        if (item.ImageData is not { } data) return null;
        if (Images.TryGetValue(data, out SKImage? image)) return image;
        try
        {
            using SKBitmap bitmap = Pictures.Decode(Core.Pdf.PdfImages.Readable(data));
            image = SKImage.FromBitmap(bitmap);
            Images.AddOrUpdate(data, image);
            return image;
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    static void DrawImage(SKCanvas canvas, PageObject item, SKRect rect)
    {
        if (ImageOf(item) is not { } image) return;
        SKImage shown = image;
        if (ImageLook.IsStyled(item))
        {
            byte[] data = item.ImageData!;
            if (!StyledImages.TryGetValue(data, out StyledImage? kept) || kept.Radius != item.CornerRadius || kept.Opacity != item.Opacity
                || kept.Tint != item.Tint || kept.Width != item.Width || kept.Height != item.Height)
            {
                using SKBitmap source = SKBitmap.FromImage(image);
                using SKBitmap styled = ImageLook.Render(source, item, 1600);
                kept = new StyledImage(item.CornerRadius, item.Opacity, item.Tint, item.Width, item.Height, SKImage.FromBitmap(styled));
                StyledImages.AddOrUpdate(data, kept);
            }
            shown = kept.Picture;
        }
        float scale = canvas.TotalMatrix.ScaleX * rect.Width / Math.Max(1, shown.Width);
        canvas.DrawImage(shown, rect, Pictures.Smooth(Math.Abs(scale)));
    }

    // Markup ------------------------------------------------------------------------------------------

    static void DrawNote(SKCanvas canvas, PageObject item, SKRect rect)
    {
        float fold = rect.Width * 0.3f;
        using var path = new SKPath();
        path.MoveTo(rect.Left, rect.Top);
        path.LineTo(rect.Right, rect.Top);
        path.LineTo(rect.Right, rect.Bottom - fold);
        path.LineTo(rect.Right - fold, rect.Bottom);
        path.LineTo(rect.Left, rect.Bottom);
        path.Close();
        using var paint = new SKPaint { IsAntialias = true, Color = Colour(item.StrokeColor) };
        canvas.DrawPath(path, paint);
        paint.Style = SKPaintStyle.Stroke;
        paint.StrokeWidth = 0.75f;
        paint.Color = new SKColor(0, 0, 0, 90);
        canvas.DrawPath(path, paint);
    }

    /// <summary>
    /// A mark with a comment shows a small note at its top-right corner, where the saved PDF puts the comment every
    /// reader lists (OverlayWriter.AddNote).
    /// </summary>
    static void DrawCommentMark(SKCanvas canvas, PageObject item, SKRect rect)
    {
        const float Size = 12;
        if (item.Comment.Length == 0) return;
        DrawNote(canvas, CommentNote, SKRect.Create(rect.Right - Size / 2, rect.Top - Size / 2, Size, Size));
    }

    static readonly PageObject CommentNote = new() { StrokeColor = unchecked((int)0xFFFDE047) };

    // Form fields -------------------------------------------------------------------------------------

    /// <summary>
    /// The fields a page draws over its own picture (see <c>FormFilling.Drawn</c>): white behind, so the value the file
    /// had doesn't show through, then the tick, the option button (a ring, with a dot when chosen), the choice or the
    /// text.
    /// </summary>
    static void DrawFields(SKCanvas canvas, IReadOnlyList<DrawnField>? fields)
    {
        if (fields is null) return;
        foreach (DrawnField field in fields) DrawField(canvas, field);
    }

    public static void DrawField(SKCanvas canvas, DrawnField field)
    {
        RectangleF b = field.Box;
        var r = new SKRect(b.Left, b.Top, b.Right, b.Bottom);
        if (r.Width <= 0 || r.Height <= 0) return;
        using var paint = new SKPaint { IsAntialias = true, Color = SKColors.White };
        canvas.DrawRect(r, paint);
        paint.Color = new SKColor(0x18, 0x18, 0x1B);
        if (field.Kind == FieldKind.Radio)
        {
            float radius = Math.Min(r.Width, r.Height) / 2;
            paint.Style = SKPaintStyle.Stroke;
            paint.StrokeWidth = Math.Max(0.5f, radius * 0.12f);
            paint.Color = new SKColor(0x52, 0x52, 0x5B);
            canvas.DrawCircle(r.MidX, r.MidY, radius - paint.StrokeWidth / 2, paint);
            if (field.Value != "true") return;
            paint.Style = SKPaintStyle.Fill;
            paint.Color = new SKColor(0x18, 0x18, 0x1B);
            canvas.DrawCircle(r.MidX, r.MidY, radius * 0.5f, paint);
            return;
        }
        if (field.Kind == FieldKind.CheckBox)
        {
            // Its box, as the form's own look has one (the white behind took it away).
            paint.Style = SKPaintStyle.Stroke;
            paint.StrokeWidth = Math.Max(0.5f, r.Height * 0.06f);
            paint.Color = new SKColor(0x52, 0x52, 0x5B);
            float inset = paint.StrokeWidth / 2;
            canvas.DrawRect(new SKRect(r.Left + inset, r.Top + inset, r.Right - inset, r.Bottom - inset), paint);
            if (field.Value != "true") return;
            paint.Color = new SKColor(0x18, 0x18, 0x1B);
            paint.StrokeWidth = Math.Max(1, r.Height * 0.12f);
            paint.StrokeCap = SKStrokeCap.Round;
            paint.StrokeJoin = SKStrokeJoin.Round;
            using var tick = new SKPath();
            tick.MoveTo(r.Left + r.Width * 0.2f, r.Top + r.Height * 0.55f);
            tick.LineTo(r.Left + r.Width * 0.42f, r.Top + r.Height * 0.78f);
            tick.LineTo(r.Left + r.Width * 0.8f, r.Top + r.Height * 0.25f);
            canvas.DrawPath(tick, paint);
            return;
        }
        float size = field.Multiline ? 10 : Math.Clamp(r.Height * 0.62f, 6, 12);
        using var font = new SKFont(Typefaces.Get("Geist", false, false), size);
        font.GetFontMetrics(out SKFontMetrics metrics);
        canvas.Save();
        canvas.ClipRect(r);
        float left = r.Left + 2, width = Math.Max(1, r.Width - 4);
        if (!field.Multiline)
        {
            string text = field.Value.Replace('\n', ' ');
            // Too long for the box: cut with an ellipsis, where a reader's own field would scroll it out of sight.
            if (Typefaces.Measure(font, text) > width)
            {
                while (text.Length > 0 && Typefaces.Measure(font, text + "…") > width) text = text[..^1];
                text += "…";
            }
            Typefaces.Draw(canvas, text, left, r.MidY - (metrics.Ascent + metrics.Descent) / 2, font, paint);
        }
        else
        {
            float y = r.Top + 2 - metrics.Ascent;
            foreach (string line in Wrapped(field.Value, font, width))
            {
                if (y + metrics.Descent > r.Bottom + 1) break;
                Typefaces.Draw(canvas, line, left, y, font, paint);
                y += metrics.Descent - metrics.Ascent;
            }
        }
        canvas.Restore();
    }

    /// <summary>Text broken into lines that fit a width: at spaces where it can, mid-word where one word alone is too long.</summary>
    internal static IEnumerable<string> Wrapped(string text, SKFont font, float width)
    {
        foreach (string paragraph in text.Replace("\r", "").Split('\n'))
        {
            string line = "";
            foreach (string word in paragraph.Split(' '))
            {
                string tried = line.Length == 0 ? word : line + " " + word;
                if (Typefaces.Measure(font, tried) <= width)
                {
                    line = tried;
                    continue;
                }
                if (line.Length > 0) yield return line;
                line = word;
                while (line.Length > 1 && Typefaces.Measure(font, line) > width)
                {
                    int fits = line.Length - 1;
                    while (fits > 1 && Typefaces.Measure(font, line[..fits]) > width) fits--;
                    yield return line[..fits];
                    line = line[fits..];
                }
            }
            yield return line;
        }
    }

    static readonly SKColor RedactRed = new(229, 72, 77);

    /// <summary>An unapplied redaction mark: a red outline over diagonal hatching, so the page stays readable.</summary>
    static void DrawRedaction(SKCanvas canvas, PageObject item)
    {
        using SKPath shape = Redactor.Shape(item);
        using var paint = new SKPaint { IsAntialias = true, Color = RedactRed.WithAlpha(30) };
        canvas.DrawPath(shape, paint);
        canvas.Save();
        canvas.ClipPath(shape, antialias: true);
        SKRect box = shape.Bounds;
        paint.Color = RedactRed.WithAlpha(110);
        paint.Style = SKPaintStyle.Stroke;
        paint.StrokeWidth = 2;
        for (float x = box.Left - box.Height; x < box.Right; x += 6) canvas.DrawLine(x, box.Bottom, x + box.Height, box.Top, paint);
        canvas.Restore();
        paint.Color = RedactRed;
        paint.StrokeWidth = 1.2f;
        canvas.DrawPath(shape, paint);
    }

    // Colours and pens ------------------------------------------------------------------------------

    static SKPathEffect? DashOf(PageObject item) => ShapeGeometry.DashIntervals(item) is { } intervals ? SKPathEffect.CreateDash(intervals, 0) : null;

    static SKPaint Pen(PageObject item, SKStrokeJoin join = SKStrokeJoin.Round) => new()
    {
        IsAntialias = true,
        Style = SKPaintStyle.Stroke,
        Color = WithAlpha(item.StrokeColor, item.Opacity),
        StrokeWidth = Math.Max(0.1f, item.StrokeWidth),
        StrokeCap = SKStrokeCap.Round,
        StrokeJoin = join,
    };

    public static SKColor Colour(int argb) => new(unchecked((uint)argb));

    /// <summary>A colour with its own alpha multiplied by <paramref name="opacity"/>.</summary>
    public static SKColor WithAlpha(int argb, float opacity)
    {
        SKColor colour = Colour(argb);
        return colour.WithAlpha((byte)Math.Round(colour.Alpha * Math.Clamp(opacity, 0, 1)));
    }
}
