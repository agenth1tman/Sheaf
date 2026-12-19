using Sheaf.Core.Editing;

namespace Sheaf.Shared.Ink;

/// <summary>
/// A brush changed in Brush Studio, kept as its own copy of the built-in brush it came from (which stays as it was):
/// every setting Brush Studio offers. Kept in brushes.json in the data folder; drawings made with it carry their own
/// copy of its look, so changing it later never changes the page.
/// </summary>
public sealed record OwnBrush(
    string Id, string Name, string BasedOn, PenKind Kind, float Width, float Opacity,
    double Stabiliser, double Speed, double TaperStart, double TaperEnd, float Tip,
    float PressureLow, float PressureHigh, BrushLook Look)
{
    /// <summary>The brush as the rest of Sheaf uses it: its set, prediction and smoothing are its built-in brush's.</summary>
    public BrushInfo ToInfo()
    {
        BrushInfo based = BrushSet.BuiltIn(BasedOn) ?? BrushSet.ForKind(Kind);
        InkFeel feel = based.Feel with
        {
            Stabiliser = Math.Clamp(Stabiliser, 0, 24),
            Pressure = PressureLow == PressureHigh ? PressureCurve.None with { Normal = based.Feel.Pressure.Normal }
                : new(PressureLow, PressureHigh, based.Feel.Pressure.Normal),
            Dynamics = new(Math.Clamp(Speed, 0, 1), Math.Max(0, TaperStart), Math.Max(0, TaperEnd), Math.Clamp(Tip, 0, 1)),
        };
        BrushLook look = Look.Clone();
        look.Id = Id;
        return new BrushInfo(Id, Name, based.Set, Kind, Width, Opacity, feel, look, based.About) { BasedOn = based.Id };
    }

    /// <summary>A copy of a brush's settings, under an id and name of its own (or the same, to change one already yours).</summary>
    public static OwnBrush From(BrushInfo brush, string id, string name, string basedOn)
    {
        InkFeel f = brush.Feel;
        BrushLook look = brush.NewLook();
        look.Id = id;
        return new OwnBrush(id, name, basedOn, brush.Kind, brush.Width, brush.Opacity, f.Stabiliser, f.Dynamics.Speed,
            f.Dynamics.TaperStart, f.Dynamics.TaperEnd, f.Dynamics.Tip, f.Pressure.Low, f.Pressure.High, look);
    }

    /// <summary>A new id for a brush of one's own.</summary>
    public static string NewId() => "own-" + Guid.NewGuid().ToString("N")[..8];
}

/// <summary>Loads and saves the brushes of one's own, and hands them to <see cref="BrushSet"/>.</summary>
public static class OwnBrushes
{
    public static IReadOnlyList<OwnBrush> Load()
    {
        List<OwnBrush> brushes = SettingsStore.ReadJson(AppPaths.BrushesFile, AppJson.Default.ListOwnBrush) ?? [];
        // A brush whose id isn't one of one's own, or names a brush that doesn't exist, is left out.
        brushes = [.. brushes.Where(b => b.Id.StartsWith("own-", StringComparison.Ordinal) && BrushSet.BuiltIn(b.BasedOn) is not null)];
        BrushSet.SetOwn(brushes.Select(b => b.ToInfo()));
        return brushes;
    }

    public static void Save(IReadOnlyList<OwnBrush> brushes)
    {
        SettingsStore.WriteJson(AppPaths.BrushesFile, brushes.ToList(), AppJson.Default.ListOwnBrush);
        BrushSet.SetOwn(brushes.Select(b => b.ToInfo()));
    }
}
