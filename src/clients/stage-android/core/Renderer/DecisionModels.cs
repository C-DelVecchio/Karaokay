namespace Karaokay.Stage.Core.Renderer;

/// <summary>One flattened syllable with its line/word-group metadata (mirror of decisions.ts).</summary>
public sealed record FlatSyllable(
    string Text,
    double StartMs,
    double EndMs,
    bool Talky,
    bool ConnectsToNext,
    bool LineBreakAfter,
    int FlatIndex,
    int LineIndex,
    int SyllableIndexInLine,
    double? WordGroupStartMs,
    double? WordGroupEndMs);

/// <summary>One document line after flattening.</summary>
public sealed record FlatLine(
    int LineIndex,
    double FirstStartMs,
    double LastEndMs,
    IReadOnlyList<FlatSyllable> Syllables);

/// <summary>A minimal syllable projection for word-chain grouping.</summary>
public sealed record WordChainSyllable(double StartMs, double EndMs, bool ConnectsToNext);

/// <summary>A maximal run of <c>connectsToNext</c> syllables.</summary>
public sealed record WordChain(int StartIndex, int EndIndex, double StartMs, double EndMs);

/// <summary>Countdown dot state at one instant.</summary>
public sealed record DotState(
    int GapIndex,
    int CountdownBeats,
    int BeatsRemaining,
    IReadOnlyList<double> DotFills);

/// <summary>All renderer decisions for one audio-clock instant.</summary>
public sealed record StageDecisions(
    int ActiveLineIndex,
    IReadOnlyList<double> SyllableFills,
    DotState? DotState);

/// <summary>One word-group boundary used by the layout port.</summary>
public sealed record WordGroupRange(double StartMs, double EndMs);
