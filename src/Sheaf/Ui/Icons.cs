using System.Drawing.Drawing2D;
using System.Globalization;

namespace Sheaf.Ui;

/// <summary>
/// The stroke icons (<see cref="IconShapes"/>) parsed once into GraphicsPaths, so they stay sharp at any size and DPI.
/// </summary>
internal static class Icons
{
    static readonly IReadOnlyDictionary<string, string> Data = IconShapes.Paths;

    static readonly Dictionary<string, GraphicsPath> Parsed = [];

    public static bool Has(string name) => Data.ContainsKey(name);

    /// <summary>Draws the icon in <paramref name="bounds"/> with a stroke that stays about 1.75 px at 24 px.</summary>
    public static void Draw(Graphics g, string name, Rectangle bounds, Color color, float strokeUnits = 1.75f)
    {
        if (!Data.ContainsKey(name)) return;
        if (!Parsed.TryGetValue(name, out GraphicsPath? source))
            Parsed[name] = source = SvgPath.Parse(Data[name]);

        float scale = Math.Min(bounds.Width, bounds.Height) / 24f;
        using var path = (GraphicsPath)source.Clone();
        using var transform = new Matrix();
        transform.Translate(bounds.X + (bounds.Width - 24 * scale) / 2, bounds.Y + (bounds.Height - 24 * scale) / 2);
        transform.Scale(scale, scale);
        path.Transform(transform);

        SmoothingMode old = g.SmoothingMode;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using var pen = new Pen(color, Math.Max(1f, strokeUnits * scale)) { LineJoin = LineJoin.Round, StartCap = LineCap.Round, EndCap = LineCap.Round };
        g.DrawPath(pen, path);
        g.SmoothingMode = old;
    }
}

/// <summary>Parses SVG path data (M L H V C S Q T A Z, absolute and relative) into a GraphicsPath.</summary>
internal static class SvgPath
{
    public static GraphicsPath Parse(string data)
    {
        var path = new GraphicsPath();
        var tokens = new Tokens(data);
        PointF current = default, start = default, lastControl = default;
        char command = 'M', previous = ' ';
        while (tokens.More)
        {
            if (tokens.PeekCommand() is char next) { command = next; tokens.Skip(); }
            bool relative = char.IsLower(command);
            PointF Rel(float x, float y) => relative ? new PointF(current.X + x, current.Y + y) : new PointF(x, y);
            switch (char.ToUpperInvariant(command))
            {
                case 'M':
                    current = start = Rel(tokens.Number(), tokens.Number());
                    path.StartFigure();
                    command = relative ? 'l' : 'L';
                    break;
                case 'L':
                {
                    PointF to = Rel(tokens.Number(), tokens.Number());
                    path.AddLine(current, to);
                    current = to;
                    break;
                }
                case 'H':
                {
                    float x = tokens.Number();
                    PointF to = new(relative ? current.X + x : x, current.Y);
                    path.AddLine(current, to);
                    current = to;
                    break;
                }
                case 'V':
                {
                    float y = tokens.Number();
                    PointF to = new(current.X, relative ? current.Y + y : y);
                    path.AddLine(current, to);
                    current = to;
                    break;
                }
                case 'C':
                {
                    PointF c1 = Rel(tokens.Number(), tokens.Number()), c2 = Rel(tokens.Number(), tokens.Number()), to = Rel(tokens.Number(), tokens.Number());
                    path.AddBezier(current, c1, c2, to);
                    lastControl = c2;
                    current = to;
                    break;
                }
                case 'S':
                {
                    PointF c1 = "CcSs".Contains(previous) ? Reflect(lastControl, current) : current;
                    PointF c2 = Rel(tokens.Number(), tokens.Number()), to = Rel(tokens.Number(), tokens.Number());
                    path.AddBezier(current, c1, c2, to);
                    lastControl = c2;
                    current = to;
                    break;
                }
                case 'Q':
                {
                    PointF q = Rel(tokens.Number(), tokens.Number()), to = Rel(tokens.Number(), tokens.Number());
                    AddQuadratic(path, current, q, to);
                    lastControl = q;
                    current = to;
                    break;
                }
                case 'T':
                {
                    PointF q = "QqTt".Contains(previous) ? Reflect(lastControl, current) : current;
                    PointF to = Rel(tokens.Number(), tokens.Number());
                    AddQuadratic(path, current, q, to);
                    lastControl = q;
                    current = to;
                    break;
                }
                case 'A':
                {
                    float rx = tokens.Number(), ry = tokens.Number(), angle = tokens.Number();
                    bool large = tokens.Number() != 0, sweep = tokens.Number() != 0;
                    PointF to = Rel(tokens.Number(), tokens.Number());
                    AddArc(path, current, to, rx, ry, angle, large, sweep);
                    current = to;
                    break;
                }
                case 'Z':
                    path.CloseFigure();
                    current = start;
                    break;
                default:
                    tokens.Skip();
                    break;
            }
            previous = command;
        }
        return path;
    }

    static PointF Reflect(PointF control, PointF about) => new(2 * about.X - control.X, 2 * about.Y - control.Y);

    static void AddQuadratic(GraphicsPath path, PointF from, PointF q, PointF to) =>
        path.AddBezier(from,
            new PointF(from.X + 2f / 3 * (q.X - from.X), from.Y + 2f / 3 * (q.Y - from.Y)),
            new PointF(to.X + 2f / 3 * (q.X - to.X), to.Y + 2f / 3 * (q.Y - to.Y)), to);

    /// <summary>SVG's endpoint arc, converted to its centre form and drawn as cubic Béziers.</summary>
    static void AddArc(GraphicsPath path, PointF from, PointF to, double rx, double ry, double angleDegrees, bool large, bool sweep)
    {
        if (rx == 0 || ry == 0 || from == to)
        {
            path.AddLine(from, to);
            return;
        }
        rx = Math.Abs(rx); ry = Math.Abs(ry);
        double phi = angleDegrees * Math.PI / 180, cos = Math.Cos(phi), sin = Math.Sin(phi);
        double dx = (from.X - to.X) / 2.0, dy = (from.Y - to.Y) / 2.0;
        double x1 = cos * dx + sin * dy, y1 = -sin * dx + cos * dy;
        double lambda = x1 * x1 / (rx * rx) + y1 * y1 / (ry * ry);
        if (lambda > 1) { rx *= Math.Sqrt(lambda); ry *= Math.Sqrt(lambda); }
        double numerator = rx * rx * ry * ry - rx * rx * y1 * y1 - ry * ry * x1 * x1;
        double factor = Math.Sqrt(Math.Max(0, numerator / (rx * rx * y1 * y1 + ry * ry * x1 * x1))) * (large == sweep ? -1 : 1);
        double cx1 = factor * rx * y1 / ry, cy1 = -factor * ry * x1 / rx;
        double cx = cos * cx1 - sin * cy1 + (from.X + to.X) / 2.0, cy = sin * cx1 + cos * cy1 + (from.Y + to.Y) / 2.0;
        double theta = Angle(1, 0, (x1 - cx1) / rx, (y1 - cy1) / ry);
        double delta = Angle((x1 - cx1) / rx, (y1 - cy1) / ry, (-x1 - cx1) / rx, (-y1 - cy1) / ry);
        if (!sweep && delta > 0) delta -= 2 * Math.PI;
        else if (sweep && delta < 0) delta += 2 * Math.PI;

        int segments = (int)Math.Ceiling(Math.Abs(delta) / (Math.PI / 2));
        double step = delta / segments, k = 4.0 / 3 * Math.Tan(step / 4);
        PointF Point(double t) => new((float)(cx + rx * Math.Cos(t) * cos - ry * Math.Sin(t) * sin), (float)(cy + rx * Math.Cos(t) * sin + ry * Math.Sin(t) * cos));
        PointF Derivative(double t) => new((float)(-rx * Math.Sin(t) * cos - ry * Math.Cos(t) * sin), (float)(-rx * Math.Sin(t) * sin + ry * Math.Cos(t) * cos));
        for (int i = 0; i < segments; i++)
        {
            double a = theta + i * step, b = a + step;
            PointF p0 = Point(a), p3 = Point(b), d0 = Derivative(a), d3 = Derivative(b);
            path.AddBezier(p0, new PointF(p0.X + (float)k * d0.X, p0.Y + (float)k * d0.Y), new PointF(p3.X - (float)k * d3.X, p3.Y - (float)k * d3.Y), p3);
        }
    }

    static double Angle(double ux, double uy, double vx, double vy) =>
        Math.Atan2(ux * vy - uy * vx, ux * vx + uy * vy);

    sealed class Tokens(string text)
    {
        int _position;

        public bool More
        {
            get
            {
                SkipSeparators();
                return _position < text.Length;
            }
        }

        public char? PeekCommand()
        {
            SkipSeparators();
            return _position < text.Length && char.IsLetter(text[_position]) ? text[_position] : null;
        }

        public void Skip() => _position++;

        public float Number()
        {
            SkipSeparators();
            int start = _position;
            if (_position < text.Length && (text[_position] == '-' || text[_position] == '+')) _position++;
            bool dot = false;
            while (_position < text.Length)
            {
                char c = text[_position];
                if (char.IsDigit(c)) { _position++; continue; }
                if (c == '.' && !dot) { dot = true; _position++; continue; }
                if ((c == 'e' || c == 'E') && _position + 1 < text.Length) { _position += 2; continue; }
                break;
            }
            return start == _position ? 0 : float.Parse(text.AsSpan(start, _position - start), NumberStyles.Float, CultureInfo.InvariantCulture);
        }

        void SkipSeparators()
        {
            while (_position < text.Length && (char.IsWhiteSpace(text[_position]) || text[_position] == ',')) _position++;
        }
    }
}
