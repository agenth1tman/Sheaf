using System.Text.Json.Serialization;

namespace Sheaf.Core.Editing;

/// <summary>The tooth a textured brush leaves: holes in the stroke where the paper shows through.</summary>
public enum BrushGrain { None, Paper, Charcoal, Wax, Canvas, Spray }

/// <summary>How a brush's edge ends: crisp, blurred like an airbrush, or wandering like a wash of watercolour.</summary>
public enum BrushEdge { Hard, Soft, Wet }

/// <summary>
/// How a drawing made with one of Sheaf 2's brushes looks beyond its pen kind, copied from the brush when the stroke was
/// made, so changing a brush later never changes what is already on the page. Its width along the stroke (speed,
/// pressure, taper) is in the drawing's widths, and its steadying in its points, so only the look is here. The
/// drawing's <see cref="PageObject.Pen"/> stays the nearest of the nine older kinds, which is what Sheaf 1.2.3 and
/// older draw. Null on drawings made with those nine.
/// </summary>
public sealed class BrushLook
{
    /// <summary>Which brush: a built-in one ("fountain", "charcoal"...) or "own-" and a number for one made from it.</summary>
    public string Id { get; set; } = "";

    public BrushGrain Grain { get; set; }

    /// <summary>How strongly the grain shows, from 0 (not at all) to 1.</summary>
    public float GrainAmount { get; set; }

    /// <summary>How coarse the grain is: 1 is the brush's own, 2 twice as coarse.</summary>
    public float GrainScale { get; set; } = 1;

    public BrushEdge Edge { get; set; }

    /// <summary>For a soft edge, how much of the stroke's width is blurred, from 0 to 1.</summary>
    public float Softness { get; set; }

    /// <summary>A paint brush's bristles laid side by side; 0 for a solid stroke.</summary>
    public int Bristles { get; set; }

    /// <summary>Whether this is drawn as a picture (grain, a soft or wet edge, bristles) rather than plain shapes.</summary>
    [JsonIgnore]
    public bool Textured => (Grain != BrushGrain.None && GrainAmount > 0) || Edge != BrushEdge.Hard || Bristles > 0;

    public BrushLook Clone() => (BrushLook)MemberwiseClone();

    /// <summary>A number standing for everything that changes how it looks, for the drawing caches.</summary>
    public int Stamp() => HashCode.Combine(Id, Grain, GrainAmount, GrainScale, Edge, Softness, Bristles);
}
