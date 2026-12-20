using System.Globalization;
using Sheaf.Core.Editing;

namespace Sheaf.Shared.Editing;

/// <summary>
/// A new, blank PDF: one plain page of a paper size, not yet saved anywhere (the first Save asks where), as Sheaf 1.2's
/// Home offers it. More pages come from the next sheet below the last, or Add Page.
/// </summary>
public static class BlankDocuments
{
    /// <summary>The paper sizes offered, in points, upright: the usual size where the person lives comes first.</summary>
    public static IReadOnlyList<(string Name, float Width, float Height)> Papers(RegionInfo? region = null)
    {
        (string Name, float Width, float Height)[] all =
        [
            ("A4", 595.28f, 841.89f), ("Letter", 612, 792), ("Legal", 612, 1008), ("A3", 841.89f, 1190.55f), ("A5", 419.53f, 595.28f),
        ];
        // Letter and Legal are the usual paper in the United States, Canada and a few places more (where measures
        // aren't metric); A4 everywhere else.
        bool letter = !(region ?? RegionInfo.CurrentRegion).IsMetric;
        return letter ? [all[1], all[2], all[0], all[3], all[4]] : all;
    }

    /// <summary>A blank document of one page of the size given, in points, its files in <paramref name="workFolder"/>.</summary>
    public static EditDocument Pdf(float width, float height, string workFolder) => DocumentStore.CreateBlank(workFolder, width, height);
}
