using System.Drawing;
using Sheaf.Core.Editing;
using Sheaf.Core.Notes;
using Sheaf.Core.Services;
using SkiaSharp;

namespace Sheaf.Core.Tests;

public class PlatformServicesTests
{
    [Fact]
    public async Task AppsWithoutAServiceSayItIsMissingRatherThanCrash()
    {
        var pdf = await Assert.ThrowsAsync<ToolException>(() => new NoPdfRenderer().OpenAsync("a.pdf", null));
        Assert.Contains("can’t be drawn", pdf.Message);

        var text = new NoTextRecognizer();
        Assert.Empty(text.Languages);
        Assert.Null(text.DefaultLanguage);
        using var picture = new SKBitmap(10, 10);
        await Assert.ThrowsAsync<ToolException>(() => text.ReadAsync(picture, null, default));

        Assert.False(new NoHandwritingRecognizer().Available);
        Assert.Empty(new NoSystemFonts().Installed());
    }

    [Fact]
    public async Task LevelLinesAreNeverHandedToTheRecogniser()
    {
        // One straight underline: Windows' recogniser crashes on writing with no height, so it is never asked.
        var underline = new PageObject { Kind = MarkKind.Ink, Strokes = [[new PointF(10, 50), new PointF(200, 50.5f)]] };
        Assert.Empty(await HandwritingReader.ReadAsync([underline]));
    }
}
