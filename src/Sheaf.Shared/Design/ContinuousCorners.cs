namespace Sheaf.Shared.Design;

/// <summary>
/// Rounded rectangles with continuous corners, as Apple draws them: each corner is a superellipse
/// (|x|ⁿ + |y|ⁿ = rⁿ) rather than a quarter circle, so the curve eases into the straight edge instead of meeting it
/// with a sudden bend. <see cref="Exponent"/> 2 is a plain circle; Sheaf uses 2^1.5, which matches CSS's
/// <c>corner-shape: superellipse(1.5)</c> in the design mock-ups.
/// </summary>
public static class ContinuousCorners
{
    public static readonly double Exponent = Math.Pow(2, 1.5);

    /// <summary>
    /// The outline, clockwise from the top edge, as points to join with straight lines. Corners get more points the
    /// bigger they are, so they stay smooth at any size. The radius is limited to half the shorter side.
    /// </summary>
    public static List<(double X, double Y)> Outline(double x, double y, double width, double height, double radius, double? exponent = null)
    {
        double n = exponent ?? Exponent;
        double r = Math.Clamp(radius, 0, Math.Min(width, height) / 2);
        var points = new List<(double, double)>();
        if (r <= 0)
        {
            points.AddRange([(x, y), (x + width, y), (x + width, y + height), (x, y + height)]);
            return points;
        }
        int steps = (int)Math.Clamp(Math.Ceiling(r / 1.5), 6, 32);
        // Corner centres, clockwise from the top right, with the angle each corner starts at.
        (double Cx, double Cy, double Start)[] corners =
        [
            (x + width - r, y + r, -Math.PI / 2),
            (x + width - r, y + height - r, 0),
            (x + r, y + height - r, Math.PI / 2),
            (x + r, y + r, Math.PI),
        ];
        foreach ((double cx, double cy, double start) in corners)
            for (int i = 0; i <= steps; i++)
            {
                double angle = start + Math.PI / 2 * i / steps;
                double c = Math.Cos(angle), s = Math.Sin(angle);
                points.Add((cx + r * Math.Sign(c) * Math.Pow(Math.Abs(c), 2 / n), cy + r * Math.Sign(s) * Math.Pow(Math.Abs(s), 2 / n)));
            }
        return points;
    }
}
