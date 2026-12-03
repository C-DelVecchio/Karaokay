using Karaokay.Stage.Core.Renderer;

namespace Karaokay.Stage.Tests;

/// <summary>Mirrors the essential cases of the web <c>layout.test.ts</c> with the same fake measurer.</summary>
public sealed class LayoutTests
{
    private static readonly StageLayout.TextMeasurer Measure = (text, _) => text.Length;

    private static StageLayout.LayoutSourceLine Line(
        params (string Text, bool ConnectsToNext, bool LineBreakAfter)[] syllables)
    {
        return new StageLayout.LayoutSourceLine(
            syllables
                .Select((syllable, index) => new StageLayout.LayoutSyllableInput(
                    syllable.Text,
                    index,
                    syllable.ConnectsToNext,
                    syllable.LineBreakAfter))
                .ToArray());
    }

    [Fact]
    public void UsesZeroGapInsideAConnectsToNextChain()
    {
        StageLayout.LayoutResult result = StageLayout.LayoutLines(
            [Line(("aa", true, false), ("bb", false, false))],
            Measure,
            10);

        Assert.Single(result.Rows);
        Assert.Equal(0.0, result.Rows[0].Syllables[0].X);
        Assert.Equal(2.0, result.Rows[0].Syllables[1].X);
        Assert.Equal(4.0, result.Rows[0].Width);
    }

    [Fact]
    public void UsesTwoChAfterAChainEndAndOneChBetweenUnconnectedWords()
    {
        StageLayout.LayoutResult chain = StageLayout.LayoutLines(
            [Line(("aa", true, false), ("bb", false, false), ("cc", false, false))],
            Measure,
            10);
        Assert.Equal(6.0, chain.Rows[0].Syllables[2].X);

        StageLayout.LayoutResult standalone = StageLayout.LayoutLines(
            [Line(("aa", false, false), ("bb", false, false))],
            Measure,
            10);
        Assert.Equal(3.0, standalone.Rows[0].Syllables[1].X);
    }

    [Fact]
    public void WrapsOnceAddingASyllableWouldExceedMaxLineWidthEm()
    {
        StageLayout.LayoutResult result = StageLayout.LayoutLines(
            [
                Line(
                    ("aaaaaaaaaa", false, false),
                    ("bbbbbbbbbb", false, false),
                    ("cccccccccc", false, false),
                    ("dddddddddd", false, false),
                    ("eeeeeeeeee", false, false)),
            ],
            Measure,
            10,
            5);

        Assert.Equal(2, result.Rows.Count);
        Assert.Equal(4, result.Rows[0].Syllables.Count);
        Assert.Single(result.Rows[1].Syllables);
        Assert.Equal(0.0, result.Rows[1].Syllables[0].X);
    }

    [Fact]
    public void GivesALoneSyllableWiderThanMaxLineWidthItsOwnRow()
    {
        StageLayout.LayoutResult result = StageLayout.LayoutLines(
            [Line((new string('a', 2000), false, false), ("bb", false, false))],
            Measure,
            10,
            5);

        Assert.Equal(2, result.Rows.Count);
        Assert.Equal([new string('a', 2000)], result.Rows[0].Syllables.Select(syllable => syllable.Text));
        Assert.Equal(0.0, result.Rows[0].Syllables[0].X);
        Assert.True(result.Rows[0].Width > result.MaxWidth);
        Assert.Equal(["bb"], result.Rows[1].Syllables.Select(syllable => syllable.Text));
    }

    [Fact]
    public void HonoursLineBreakAfterAsAForcedBreakEvenWhenTheRowWouldFit()
    {
        StageLayout.LayoutResult result = StageLayout.LayoutLines(
            [Line(("aa", false, true), ("bb", false, false))],
            Measure,
            10);

        Assert.Equal(2, result.Rows.Count);
        Assert.Equal(["aa"], result.Rows[0].Syllables.Select(syllable => syllable.Text));
        Assert.Equal(["bb"], result.Rows[1].Syllables.Select(syllable => syllable.Text));
    }

    [Fact]
    public void StartsEverySourceLineOnANewRowAndTagsItsSourceLineIndex()
    {
        StageLayout.LayoutResult result = StageLayout.LayoutLines(
            [
                Line(("aa", false, true)),
                Line(("bb", false, true)),
                Line(("cc", false, false)),
            ],
            Measure,
            10);

        Assert.Equal([0, 1, 2], result.Rows.Select(row => row.SourceLineIndex));
    }

    [Fact]
    public void KeepsEveryMultiSyllableRowWithinTheDerivedStageThreshold()
    {
        const double em = 48.0;
        const double maxLineWidthEm = (1280.0 - (2 * 80.0)) / em;
        string longToken = new('a', 300);
        var tokens = Enumerable.Range(0, 10)
            .Select(_ => (longToken, false, false))
            .ToArray();

        StageLayout.LayoutResult result = StageLayout.LayoutLines([Line(tokens)], Measure, em, maxLineWidthEm);

        Assert.Equal(1120.0, result.MaxWidth, 6);
        Assert.True(result.Rows.Count > 1);
        Assert.True(result.Rows.Any(row => row.Syllables.Count > 1));
        Assert.All(result.Rows, row => Assert.True(row.Width <= result.MaxWidth));
    }
}
