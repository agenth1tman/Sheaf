using System.Drawing;
using Sheaf.Core.Editing;
using Sheaf.Core.Notes;

namespace Sheaf.Core.Tests;

public class HandwritingTests
{
    /// <summary>"cool" in single strokes, as a pen writes it, about 14 pt high at (100, 100).</summary>
    static List<PageObject> Cool()
    {
        static List<PointF> Arc(float cx, float cy, float r, double from, double to) =>
            [.. Enumerable.Range(0, 25).Select(i => { double a = from + (to - from) * i / 24; return new PointF(cx + r * (float)Math.Cos(a), cy + r * (float)Math.Sin(a)); })];
        PageObject Ink(List<PointF> stroke) => new() { Kind = MarkKind.Ink, Strokes = [stroke], StrokeColor = Color.Black.ToArgb(), StrokeWidth = 1 };
        return
        [
            Ink(Arc(107.5f, 115, 3.5f, -0.8, -0.8 - 1.65 * Math.PI)),
            Ink(Arc(117.5f, 115, 3.5f, -Math.PI / 2, -Math.PI * 2.5)),
            Ink(Arc(127.5f, 115, 3.5f, -Math.PI / 2, -Math.PI * 2.5)),
            Ink([new PointF(135, 105), new PointF(135, 118.5f)]),
        ];
    }

    [Fact]
    public async Task HandwritingIsReadSavedAsHiddenTextAndKept()
    {
        // Every Windows with a display language has a recogniser for it; a bare server image may not.
        if (!HandwritingReader.Available) return;
        using var temp = new TempFolder();
        EditDocument edit = DocumentStore.CreateBlank(temp.File("work"));
        PageEntry page = edit.Pages[0];
        page.Objects.AddRange(Cool());

        List<PageWord> words = await HandwritingReader.ReadAsync([.. HandwritingReader.Writing(page)]);
        PageWord word = Assert.Single(words);
        Assert.Equal("cool", word.Text, ignoreCase: true);
        Assert.True(word.Bounds.Left < 105 && word.Bounds.Right > 134 && word.Bounds.Top < 112 && word.Bounds.Bottom > 117, $"{word.Bounds}");

        page.Handwriting = words;
        page.HandwritingSignature = HandwritingReader.Signature(page);
        string path = temp.File("notes.pdf");
        DocumentStore.Save(edit, path, keepEditable: true);

        // Any PDF app finds the word: it is text in the page, under the ink.
        Assert.Contains(Finders.ReadWords(path)[0], found => found.Text.Equals("cool", StringComparison.OrdinalIgnoreCase));
        // Sheaf opens it with the words already read, and without the hidden text doubling up when saved again.
        EditDocument again = DocumentStore.Open(path, temp.File("again"), null);
        Assert.Equal(page.HandwritingSignature, again.Pages[0].HandwritingSignature);
        Assert.Equal("cool", Assert.Single(again.Pages[0].Handwriting).Text, ignoreCase: true);
        Assert.True(again.Pages[0].IsBlank);
        string twice = temp.File("twice.pdf");
        DocumentStore.Save(again, twice, keepEditable: true);
        Assert.Single(Finders.ReadWords(twice)[0], found => found.Text.Equals("cool", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task ALevelLineAloneIsNotRead()
    {
        // Windows' recogniser brings the process down on ink with no height; the reader mustn't hand it any.
        var line = new PageObject { Kind = MarkKind.Ink, Strokes = [[new PointF(100, 216), new PointF(250, 216.3f), new PointF(400, 216)]], StrokeWidth = 2 };
        Assert.Empty(await HandwritingReader.ReadAsync([line]));
    }

    [Fact]
    public void TheSignatureFollowsTheWritingOnly()
    {
        var page = new PageEntry { SourcePage = -1, Width = 595, Height = 842 };
        Assert.Equal("", HandwritingReader.Signature(page));
        page.Objects.AddRange(Cool());
        string written = HandwritingReader.Signature(page);
        Assert.NotEqual("", written);
        // A shape or a highlighter stroke isn't writing; another pen stroke is.
        page.Objects.Add(new PageObject { Kind = MarkKind.Rectangle, Bounds = new RectangleF(0, 0, 50, 50) });
        page.Objects.Add(new PageObject { Kind = MarkKind.Ink, Pen = PenKind.Highlighter, Strokes = [[new PointF(0, 0), new PointF(50, 0)]] });
        Assert.Equal(written, HandwritingReader.Signature(page));
        page.Objects.Add(new PageObject { Kind = MarkKind.Ink, Strokes = [[new PointF(200, 200), new PointF(210, 220)]] });
        Assert.NotEqual(written, HandwritingReader.Signature(page));
    }
}
