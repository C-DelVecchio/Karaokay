using Karaokay.Stage.Core.Lyrics;

namespace Karaokay.Stage.Core.Renderer;

/// <summary>
/// Pure decision layer for the stage renderer (docs/ARCHITECTURE.md §6.1 / ADR-003).
/// This is a literal port of <c>src/clients/web/src/features/stage/renderer/decisions.ts</c>:
/// every operation keeps the same order so the shared golden clock fixtures match bit-for-bit.
/// </summary>
public static class KaraokeDecisions
{
    /// <summary>Number of samples in a golden clock fixture.</summary>
    public const int SampleCount = 100;

    /// <summary>Clamps a value into <c>[0, 1]</c>.</summary>
    public static double Clamp01(double value)
        => Math.Min(1.0, Math.Max(0.0, value));

    /// <summary><c>easeOut(x) = 1 − (1 − x)²</c>.</summary>
    public static double EaseOut(double x)
        => 1.0 - ((1.0 - x) * (1.0 - x));

    /// <summary>The default render part: the flagged part, with the first part as fallback.</summary>
    public static VocalPart? DefaultPartOf(LyricsDocument lyrics)
    {
        ArgumentNullException.ThrowIfNull(lyrics);
        return lyrics.VocalParts.FirstOrDefault(part => part.IsDefaultRenderPart)
            ?? (lyrics.VocalParts.Count > 0 ? lyrics.VocalParts[0] : null);
    }

    /// <summary>
    /// Maximal <c>connectsToNext</c> chains. Every syllable belongs to exactly one chain;
    /// a standalone word is a chain of length one.
    /// </summary>
    public static IReadOnlyList<WordChain> GroupWordChains(IReadOnlyList<WordChainSyllable> syllables)
    {
        ArgumentNullException.ThrowIfNull(syllables);
        var chains = new List<WordChain>();
        int startIndex = 0;

        for (int index = 0; index < syllables.Count; index++)
        {
            bool isLast = index == syllables.Count - 1;
            if (isLast || !syllables[index].ConnectsToNext)
            {
                chains.Add(new WordChain(
                    startIndex,
                    index,
                    syllables[startIndex].StartMs,
                    syllables[index].EndMs));
                startIndex = index + 1;
            }
        }

        return chains;
    }

    /// <summary>Flattens the default part's lines in document order, tagging word-group metadata.</summary>
    public static IReadOnlyList<FlatLine> FlattenLines(LyricsDocument lyrics)
    {
        ArgumentNullException.ThrowIfNull(lyrics);
        VocalPart? part = DefaultPartOf(lyrics);
        if (part is null)
        {
            return Array.Empty<FlatLine>();
        }

        var lines = new List<FlatLine>();
        int flatIndex = 0;
        int lineIndex = 0;

        foreach (Phrase phrase in part.Phrases)
        {
            foreach (LyricLine line in phrase.Lines)
            {
                IReadOnlyList<Syllable> syllables = line.Syllables;
                IReadOnlyList<WordChain> chains = GroupWordChains(ToWordChainSyllables(syllables));

                // Map every index inside a chain with length > 1; standalone words are not mapped.
                var chainByIndex = new Dictionary<int, WordChain>();
                foreach (WordChain chain in chains)
                {
                    if (chain.EndIndex > chain.StartIndex)
                    {
                        for (int index = chain.StartIndex; index <= chain.EndIndex; index++)
                        {
                            chainByIndex[index] = chain;
                        }
                    }
                }

                var flatSyllables = new List<FlatSyllable>(syllables.Count);
                for (int syllableIndex = 0; syllableIndex < syllables.Count; syllableIndex++)
                {
                    Syllable syllable = syllables[syllableIndex];
                    chainByIndex.TryGetValue(syllableIndex, out WordChain? chain);
                    flatSyllables.Add(new FlatSyllable(
                        syllable.Text,
                        syllable.StartMs,
                        syllable.EndMs,
                        syllable.Talky,
                        syllable.ConnectsToNext,
                        syllable.LineBreakAfter,
                        flatIndex,
                        lineIndex,
                        syllableIndex,
                        chain?.StartMs,
                        chain?.EndMs));
                    flatIndex++;
                }

                lines.Add(new FlatLine(
                    lineIndex,
                    flatSyllables.Count > 0 ? flatSyllables[0].StartMs : 0,
                    flatSyllables.Count > 0 ? flatSyllables[^1].EndMs : 0,
                    flatSyllables));
                lineIndex++;
            }
        }

        return lines;
    }

    /// <summary>
    /// Active line at <paramref name="tMs"/>: before the first line start the first line is active;
    /// otherwise the last line whose first syllable started. During an inter-line gap the upcoming
    /// line is active. Never past the last line.
    /// </summary>
    public static int ActiveLineIndexAt(IReadOnlyList<FlatLine> lines, double tMs)
    {
        ArgumentNullException.ThrowIfNull(lines);
        if (lines.Count == 0)
        {
            return 0;
        }

        if (tMs < lines[0].FirstStartMs)
        {
            return 0;
        }

        int active = 0;
        for (int index = 0; index < lines.Count; index++)
        {
            if (lines[index].FirstStartMs <= tMs)
            {
                active = index;
            }
            else
            {
                break;
            }
        }

        if (active < lines.Count - 1 && lines[active].LastEndMs < tMs)
        {
            active += 1;
        }

        return active;
    }

    /// <summary>Word-granular fill for a connected group; the leading edge eases in over 50 ms.</summary>
    public static double WordFillAt(double startMs, double endMs, double tMs)
    {
        double progress = Clamp01((tMs - startMs) / Math.Max(1.0, endMs - startMs));
        double ease = EaseOut(Math.Min(1.0, Math.Max(0.0, (tMs - startMs) / 50.0)));
        return progress * ease;
    }

    /// <summary>The fixture "fill value" for one syllable, per §6.1.</summary>
    public static double SyllableFillAt(FlatSyllable syllable, double tMs)
    {
        ArgumentNullException.ThrowIfNull(syllable);
        if (syllable.Talky)
        {
            return tMs >= syllable.StartMs ? 1.0 : 0.0;
        }

        if (syllable.WordGroupStartMs is not null && syllable.WordGroupEndMs is not null)
        {
            return WordFillAt(syllable.WordGroupStartMs.Value, syllable.WordGroupEndMs.Value, tMs);
        }

        double progress = Clamp01((tMs - syllable.StartMs) / Math.Max(1.0, syllable.EndMs - syllable.StartMs));
        double ease = EaseOut(Math.Min(1.0, Math.Max(0.0, (tMs - syllable.StartMs) / 50.0)));
        return progress * ease;
    }

    /// <summary>True when the syllable is spoken guide text.</summary>
    public static bool SyllableIsTalky(FlatSyllable syllable)
    {
        ArgumentNullException.ThrowIfNull(syllable);
        return syllable.Talky;
    }

    /// <summary>Index into the full gap array of the active render-countdown gap, or −1.</summary>
    public static int FindActiveGapIndex(IReadOnlyList<PhraseGap> gaps, double tMs)
    {
        ArgumentNullException.ThrowIfNull(gaps);
        for (int index = 0; index < gaps.Count; index++)
        {
            PhraseGap gap = gaps[index];
            if (gap.RenderCountdown && gap.FromMs <= tMs && tMs < gap.ToMs)
            {
                return index;
            }
        }

        return -1;
    }

    /// <summary>Countdown decision at <paramref name="tMs"/>.</summary>
    public static DotState? CountdownAt(LyricsDocument lyrics, double tMs)
    {
        ArgumentNullException.ThrowIfNull(lyrics);
        VocalPart? part = DefaultPartOf(lyrics);
        if (part is null)
        {
            return null;
        }

        IReadOnlyList<PhraseGap> gaps = part.Gaps;
        int gapIndex = FindActiveGapIndex(gaps, tMs);
        if (gapIndex < 0)
        {
            return null;
        }

        PhraseGap gap = gaps[gapIndex];
        int beatsRemaining = (int)Math.Min(
            gap.CountdownBeats,
            Math.Max(0.0, Math.Ceiling((gap.ToMs - tMs) / gap.BeatMs)));
        var dotFills = new List<double>(gap.CountdownBeats);

        for (int k = 0; k < gap.CountdownBeats; k++)
        {
            double boundary = gap.ToMs - ((k + 1) * gap.BeatMs);
            dotFills.Add(Clamp01((tMs - boundary) / gap.BeatMs));
        }

        return new DotState(gapIndex, gap.CountdownBeats, beatsRemaining, dotFills);
    }

    /// <summary>All decisions for one instant; used by fixtures, guards, and the renderer.</summary>
    public static StageDecisions ComputeDecisionsAt(LyricsDocument lyrics, double tMs)
    {
        ArgumentNullException.ThrowIfNull(lyrics);
        IReadOnlyList<FlatLine> lines = FlattenLines(lyrics);
        var syllableFills = new List<double>();

        foreach (FlatLine line in lines)
        {
            foreach (FlatSyllable syllable in line.Syllables)
            {
                syllableFills.Add(SyllableFillAt(syllable, tMs));
            }
        }

        return new StageDecisions(
            ActiveLineIndexAt(lines, tMs),
            syllableFills,
            CountdownAt(lyrics, tMs));
    }

    /// <summary>Every decision boundary: syllable edges, gap edges, and per-dot beat boundaries.</summary>
    public static IReadOnlyList<double> CollectCriticalTimes(LyricsDocument lyrics)
    {
        ArgumentNullException.ThrowIfNull(lyrics);
        var times = new HashSet<double>
        {
            0.0,
            lyrics.DurationMs,
        };

        foreach (FlatLine line in FlattenLines(lyrics))
        {
            foreach (FlatSyllable syllable in line.Syllables)
            {
                times.Add(syllable.StartMs);
                times.Add(syllable.EndMs);
            }
        }

        VocalPart? part = DefaultPartOf(lyrics);
        if (part is not null)
        {
            foreach (PhraseGap gap in part.Gaps)
            {
                times.Add(gap.FromMs);
                times.Add(gap.ToMs);
                if (gap.RenderCountdown)
                {
                    for (int k = 1; k <= gap.CountdownBeats; k++)
                    {
                        times.Add(JsRound(gap.ToMs - (k * gap.BeatMs)));
                    }
                }
            }
        }

        return times
            .Where(time => time >= 0.0 && time <= lyrics.DurationMs)
            .OrderBy(time => time)
            .ToList();
    }

    /// <summary>
    /// Deterministic 100-point series: snap the even grid to nearby decision boundaries, dedupe,
    /// then repeatedly split the largest remaining gap until exactly 100 unique integer
    /// milliseconds remain.
    /// </summary>
    public static IReadOnlyList<double> BuildGoldenSampleTimes(LyricsDocument lyrics)
    {
        ArgumentNullException.ThrowIfNull(lyrics);
        double durationMs = lyrics.DurationMs;
        IReadOnlyList<double> critical = CollectCriticalTimes(lyrics);
        var snapped = new HashSet<double>();

        for (int index = 0; index < SampleCount; index++)
        {
            double gridTime = JsRound((index * durationMs) / (SampleCount - 1));
            snapped.Add(SnapToCritical(critical, gridTime));
        }

        var times = snapped.OrderBy(time => time).ToList();

        while (times.Count < SampleCount)
        {
            int splitIndex = -1;
            double largestGap = 1.0;

            for (int index = 0; index < times.Count - 1; index++)
            {
                double gap = times[index + 1] - times[index];
                if (gap > largestGap)
                {
                    largestGap = gap;
                    splitIndex = index;
                }
            }

            if (splitIndex < 0)
            {
                break;
            }

            times.Insert(splitIndex + 1, JsRound((times[splitIndex] + times[splitIndex + 1]) / 2.0));
        }

        if (times.Count != SampleCount)
        {
            throw new InvalidOperationException(
                FormattableString.Invariant(
                    $"Could not build {SampleCount} unique sample times for {lyrics.SongId}."));
        }

        return times;
    }

    private static List<WordChainSyllable> ToWordChainSyllables(IReadOnlyList<Syllable> syllables)
    {
        var result = new List<WordChainSyllable>(syllables.Count);
        foreach (Syllable syllable in syllables)
        {
            result.Add(new WordChainSyllable(syllable.StartMs, syllable.EndMs, syllable.ConnectsToNext));
        }

        return result;
    }

    private static double SnapToCritical(IReadOnlyList<double> critical, double value)
    {
        double best = value;
        double bestDistance = 11.0;

        foreach (double candidate in critical)
        {
            double distance = Math.Abs(candidate - value);
            if (distance < bestDistance || (distance == bestDistance && candidate < best))
            {
                best = candidate;
                bestDistance = distance;
            }
        }

        return best;
    }

    /// <summary>JavaScript <c>Math.round</c> for non-negative inputs (half toward +∞).</summary>
    private static double JsRound(double value) => Math.Floor(value + 0.5);
}
