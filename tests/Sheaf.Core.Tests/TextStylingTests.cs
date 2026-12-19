using Sheaf.Core.Editing;
using Sheaf.Shared.Editing;

namespace Sheaf.Core.Tests;

public class TextStylingTests
{
    static PageObject Box(string text) => new() { Kind = MarkKind.Text, Text = text, StrokeColor = unchecked((int)0xFF000000) };

    static string Bolds(PageObject item) =>
        string.Concat(TextLayout.Runs(item).Select(run => run.Style.Bold ? run.Text.ToUpperInvariant() : run.Text));

    [Fact]
    public void BoldingOneWordBoldsOnlyThatWord()
    {
        PageObject box = Box("one two three");
        TextStyling.Restyle(box, 4, 7, span => span.Bold = true);
        Assert.Equal("one TWO three", Bolds(box));
        Assert.False(box.Bold);
    }

    [Fact]
    public void TypingCarriesOnTheStyleOfTheTextBefore()
    {
        PageObject box = Box("one two three");
        TextStyling.Restyle(box, 4, 7, span => span.Bold = true);
        // At the end of the bold word, and inside it.
        TextStyling.Replace(box, 7, 0, "s");
        TextStyling.Replace(box, 5, 0, "w");
        Assert.Equal("one TWWOS three", Bolds(box));
        Assert.Equal("one twwos three", box.Text);
    }

    [Fact]
    public void TypingInAChosenStyleUsesIt()
    {
        PageObject box = Box("plain ");
        TextStyling.Replace(box, 6, 0, "loud", TextStyling.StyleAt(box, 6) with { Bold = true });
        Assert.Equal("plain LOUD", Bolds(box));
    }

    [Fact]
    public void DeletingAcrossStylesKeepsWhatIsLeftInItsOwnStyle()
    {
        PageObject box = Box("aaa bbb ccc");
        TextStyling.Restyle(box, 4, 7, span => span.Bold = true);
        TextStyling.Replace(box, 2, 4, "");
        Assert.Equal("aaB ccc", Bolds(box));
        Assert.Equal("aab ccc", box.Text);
    }

    [Fact]
    public void ColourAndUnderlineStayWithTheirWords()
    {
        PageObject box = Box("red and blue");
        TextStyling.Restyle(box, 0, 3, span => span.Color = unchecked((int)0xFFFF0000));
        TextStyling.Restyle(box, 8, 12, span => span.Underline = true);
        var runs = TextLayout.Runs(box);
        Assert.Equal(["red", " and ", "blue"], runs.Select(run => run.Text));
        Assert.Equal(unchecked((int)0xFFFF0000), runs[0].Style.Color);
        Assert.True(runs[2].Style.Underline);
        Assert.False(runs[1].Style.Underline);
    }

    [Fact]
    public void ABoxAllOfOnePlainStyleKeepsNoStretches()
    {
        // Bolding every word one at a time ends as a bold box, as Sheaf 1.2 keeps one.
        PageObject box = Box("ab cd");
        TextStyling.Restyle(box, 0, 2, span => span.Bold = true);
        TextStyling.Restyle(box, 2, 5, span => span.Bold = true);
        Assert.Empty(box.Spans);
        Assert.True(box.Bold);
        // Unbolding it all again leaves it plain.
        TextStyling.Restyle(box, 0, 5, span => span.Bold = false);
        Assert.Empty(box.Spans);
        Assert.False(box.Bold);
    }

    [Fact]
    public void AllTellsWhetherAStretchIsAllOfAStyle()
    {
        PageObject box = Box("one two");
        TextStyling.Restyle(box, 4, 7, span => span.Bold = true);
        Assert.True(TextStyling.All(box, 4, 7, span => span.Bold));
        Assert.False(TextStyling.All(box, 2, 7, span => span.Bold));
        // With nothing chosen, the style typing would take there.
        Assert.True(TextStyling.All(box, 7, 7, span => span.Bold));
    }

    [Fact]
    public void BoxesFromOlderVersionsWithShortSpansStillWork()
    {
        PageObject box = Box("abcdef");
        box.Spans = [new TextSpan { Length = 3, Bold = true, Color = box.StrokeColor }];
        TextStyling.Replace(box, 6, 0, "g");
        Assert.Equal("ABCdefg", Bolds(box));
    }
}
