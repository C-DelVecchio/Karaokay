using Karaokay.Stage.Core.Lyrics;
using Karaokay.Stage.Core.Renderer;

namespace Karaokay.Stage.Tests;

/// <summary>
/// Headline Slice 8 proof: replay every committed web golden-clock sample through the C# decision
/// port and require byte-for-byte equality of the decisions (ADR-003: decisions, not pixels).
/// </summary>
public sealed class GoldenClockParityTests
{
    public static IEnumerable<object[]> DemoSongs()
    {
        yield return ["synth-twinkle-variations"];
        yield return ["synth-spoken-telegram"];
        yield return ["synth-countdown-canyon"];
    }

    [Theory]
    [MemberData(nameof(DemoSongs))]
    public void DecisionsMatchTheWebGoldenFixture(string songId)
    {
        GoldenFixture fixture = TestPaths.LoadJson<GoldenFixture>(TestPaths.GoldenFixture(songId));
        LyricsDocument lyrics = LyricsLoader.LoadFile(TestPaths.LyricsFile(songId));

        Assert.Equal(1, fixture.FormatVersion);
        Assert.Equal(songId, fixture.SongId);
        Assert.Equal(KaraokeDecisions.SampleCount, fixture.SampleCount);
        Assert.Equal(KaraokeDecisions.SampleCount, fixture.Samples.Count);

        IReadOnlyList<double> expectedTimes = KaraokeDecisions.BuildGoldenSampleTimes(lyrics);
        Assert.Equal(expectedTimes.Count, fixture.Samples.Count);
        for (int index = 0; index < expectedTimes.Count; index++)
        {
            Assert.True(
                expectedTimes[index] == fixture.Samples[index].TMs,
                FormattableString.Invariant(
                    $"{songId}: sample {index} time expected {expectedTimes[index]:R} but fixture has {fixture.Samples[index].TMs:R}."));
        }

        for (int sampleIndex = 0; sampleIndex < fixture.Samples.Count; sampleIndex++)
        {
            GoldenSample expected = fixture.Samples[sampleIndex];
            StageDecisions actual = KaraokeDecisions.ComputeDecisionsAt(lyrics, expected.TMs);

            Assert.True(
                expected.ActiveLineIndex == actual.ActiveLineIndex,
                FormattableString.Invariant(
                    $"{songId} @ {expected.TMs:R} ms: active line expected {expected.ActiveLineIndex} but got {actual.ActiveLineIndex}."));

            Assert.Equal(expected.SyllableFills.Count, actual.SyllableFills.Count);
            for (int syllableIndex = 0; syllableIndex < expected.SyllableFills.Count; syllableIndex++)
            {
                Assert.True(
                    expected.SyllableFills[syllableIndex] == actual.SyllableFills[syllableIndex],
                    FormattableString.Invariant(
                        $"{songId} @ {expected.TMs:R} ms: syllable {syllableIndex} fill expected {expected.SyllableFills[syllableIndex]:R} but got {actual.SyllableFills[syllableIndex]:R}."));
            }

            if (expected.DotState is null)
            {
                Assert.Null(actual.DotState);
                continue;
            }

            Assert.NotNull(actual.DotState);
            Assert.True(expected.DotState.GapIndex == actual.DotState.GapIndex);
            Assert.True(expected.DotState.CountdownBeats == actual.DotState.CountdownBeats);
            Assert.True(expected.DotState.BeatsRemaining == actual.DotState.BeatsRemaining);
            Assert.Equal(expected.DotState.DotFills.Count, actual.DotState.DotFills.Count);
            for (int dotIndex = 0; dotIndex < expected.DotState.DotFills.Count; dotIndex++)
            {
                Assert.True(
                    expected.DotState.DotFills[dotIndex] == actual.DotState.DotFills[dotIndex],
                    FormattableString.Invariant(
                        $"{songId} @ {expected.TMs:R} ms: dot {dotIndex} fill expected {expected.DotState.DotFills[dotIndex]:R} but got {actual.DotState.DotFills[dotIndex]:R}."));
            }
        }
    }

    public sealed record GoldenFixture(
        int FormatVersion,
        string SongId,
        int SampleCount,
        List<GoldenSample> Samples);

    public sealed record GoldenSample(
        double TMs,
        int ActiveLineIndex,
        List<double> SyllableFills,
        GoldenDotState? DotState);

    public sealed record GoldenDotState(
        int GapIndex,
        int CountdownBeats,
        int BeatsRemaining,
        List<double> DotFills);
}
