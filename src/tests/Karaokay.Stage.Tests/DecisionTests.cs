using Karaokay.Stage.Core.Lyrics;
using Karaokay.Stage.Core.Renderer;

namespace Karaokay.Stage.Tests;

/// <summary>Mirrors the essential cases of the web <c>decisions.test.ts</c>.</summary>
public sealed class DecisionTests
{
    private static LyricsDocument Load(string songId)
        => LyricsLoader.LoadFile(TestPaths.LyricsFile(songId));

    [Fact]
    public void TalkySyllablesStepFromZeroToOne()
    {
        LyricsDocument lyrics = Load("synth-spoken-telegram");
        FlatSyllable[] talky = KaraokeDecisions.FlattenLines(lyrics)
            .SelectMany(line => line.Syllables)
            .Where(syllable => syllable.Talky)
            .ToArray();

        Assert.Equal(41, talky.Length);
        foreach (FlatSyllable syllable in talky)
        {
            Assert.Equal(0.0, KaraokeDecisions.SyllableFillAt(syllable, syllable.StartMs - 1));
            Assert.Equal(1.0, KaraokeDecisions.SyllableFillAt(syllable, syllable.StartMs));
            Assert.Equal(1.0, KaraokeDecisions.SyllableFillAt(syllable, syllable.StartMs + 1));
            Assert.Equal(1.0, KaraokeDecisions.SyllableFillAt(syllable, syllable.EndMs - 1));
        }
    }

    [Fact]
    public void CountdownDecrementsBeatsAndFillsDotsFromTheLastIndexBackwards()
    {
        LyricsDocument lyrics = Load("synth-countdown-canyon");
        VocalPart part = KaraokeDecisions.DefaultPartOf(lyrics)!;
        Assert.Equal(3, part.Gaps.Count(gap => gap.RenderCountdown));

        AssertDot(KaraokeDecisions.CountdownAt(lyrics, 0), 0, 4, 4, [0.0, 0.0, 0.0, 0.0]);
        AssertDot(KaraokeDecisions.CountdownAt(lyrics, 500), 0, 4, 3, [0.0, 0.0, 0.0, 1.0]);
        AssertDot(KaraokeDecisions.CountdownAt(lyrics, 1000), 0, 4, 2, [0.0, 0.0, 1.0, 1.0]);
        AssertDot(KaraokeDecisions.CountdownAt(lyrics, 1500), 0, 4, 1, [0.0, 1.0, 1.0, 1.0]);

        DotState finalBeat = KaraokeDecisions.CountdownAt(lyrics, 1999)!;
        Assert.Equal(1, finalBeat.BeatsRemaining);
        Assert.Equal(0.998, finalBeat.DotFills[0], 12);
        Assert.Equal([1.0, 1.0, 1.0], finalBeat.DotFills.Skip(1).ToArray());

        Assert.Null(KaraokeDecisions.CountdownAt(lyrics, 2000));
        Assert.Null(KaraokeDecisions.CountdownAt(lyrics, 13999));
        Assert.Equal(1, KaraokeDecisions.CountdownAt(lyrics, 14000)!.GapIndex);
    }

    [Fact]
    public void WordGranularSweepAppliesTheGroupFillToEverySyllableInAChain()
    {
        LyricsDocument lyrics = Load("synth-twinkle-variations");
        FlatLine firstLine = KaraokeDecisions.FlattenLines(lyrics)[0];
        FlatSyllable twin = firstLine.Syllables[0];
        FlatSyllable kle = firstLine.Syllables[1];

        Assert.Equal("Twin", twin.Text);
        Assert.Equal("kle", kle.Text);
        Assert.True(twin.ConnectsToNext);
        Assert.Equal(2000.0, twin.WordGroupStartMs);
        Assert.Equal(3000.0, twin.WordGroupEndMs);
        Assert.Equal(2000.0, kle.WordGroupStartMs);

        const double tMs = 2250.0;
        const double wordFill = 0.25; // (250 / 1000) * easeOut(1)
        Assert.Equal(wordFill, KaraokeDecisions.SyllableFillAt(twin, tMs), 12);
        Assert.Equal(wordFill, KaraokeDecisions.SyllableFillAt(kle, tMs), 12);

        // Per-syllable fill for "kle" would still be zero at 2250 ms (it starts at 2500).
        Assert.True(tMs < kle.StartMs);
    }

    [Fact]
    public void ReportsTheChainsForTheFirstTwinkleLine()
    {
        LyricsDocument lyrics = Load("synth-twinkle-variations");
        FlatLine firstLine = KaraokeDecisions.FlattenLines(lyrics)[0];
        IReadOnlyList<WordChain> chains = KaraokeDecisions.GroupWordChains(
            firstLine.Syllables
                .Select(syllable => new WordChainSyllable(
                    syllable.StartMs,
                    syllable.EndMs,
                    syllable.ConnectsToNext))
                .ToArray());

        Assert.Equal(new WordChain(0, 1, 2000, 3000), chains[0]);
        Assert.Equal(new WordChain(2, 3, 3000, 4000), chains[1]);
    }

    [Fact]
    public void ActiveLineClampsAndMovesToTheUpcomingLineInAGap()
    {
        LyricsDocument lyrics = Load("synth-twinkle-variations");
        IReadOnlyList<FlatLine> lines = KaraokeDecisions.FlattenLines(lyrics);

        Assert.Equal(0, KaraokeDecisions.ActiveLineIndexAt(lines, -1));
        Assert.Equal(0, KaraokeDecisions.ActiveLineIndexAt(lines, 0));
        Assert.Equal(lines.Count - 1, KaraokeDecisions.ActiveLineIndexAt(lines, 999_999));

        Assert.Equal(0, KaraokeDecisions.ActiveLineIndexAt(lines, 5500));
        Assert.Equal(1, KaraokeDecisions.ActiveLineIndexAt(lines, 5750));
        Assert.Equal(1, KaraokeDecisions.ActiveLineIndexAt(lines, 6000));
    }

    [Theory]
    [InlineData("synth-twinkle-variations")]
    [InlineData("synth-spoken-telegram")]
    [InlineData("synth-countdown-canyon")]
    public void GoldenSampleTimesAreHundredUniqueAscendingIntegers(string songId)
    {
        LyricsDocument lyrics = Load(songId);
        IReadOnlyList<double> times = KaraokeDecisions.BuildGoldenSampleTimes(lyrics);

        Assert.Equal(100, times.Count);
        Assert.Equal(0.0, times[0]);
        Assert.Equal(lyrics.DurationMs, times[^1]);
        for (int index = 0; index < times.Count; index++)
        {
            Assert.Equal(Math.Floor(times[index]), times[index]);
            if (index > 0)
            {
                Assert.True(times[index] > times[index - 1]);
            }
        }
    }

    private static void AssertDot(
        DotState? actual,
        int gapIndex,
        int countdownBeats,
        int beatsRemaining,
        double[] dotFills)
    {
        Assert.NotNull(actual);
        Assert.Equal(gapIndex, actual.GapIndex);
        Assert.Equal(countdownBeats, actual.CountdownBeats);
        Assert.Equal(beatsRemaining, actual.BeatsRemaining);
        Assert.Equal(dotFills.Length, actual.DotFills.Count);
        for (int index = 0; index < dotFills.Length; index++)
        {
            Assert.Equal(dotFills[index], actual.DotFills[index]);
        }
    }
}
