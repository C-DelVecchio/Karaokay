using System.Text.Json;

namespace Karaokay.Stage.Core.Lyrics;

/// <summary>
/// Typed mirror of the canonical <c>lyrics.json</c> document (docs/ARCHITECTURE.md §4.1).
/// Property names match the wire names; System.Text.Json's web defaults bind them
/// case-insensitively, exactly like the TypeScript stage's untyped JSON parse.
/// </summary>
public sealed record TempoMapEntry(long Tick, double Bpm, double BeatMs);

/// <summary>One timed syllable. <c>talky</c> marks spoken guide text that fills as a step.</summary>
public sealed record Syllable(
    string Text,
    long StartMs,
    long EndMs,
    bool Talky,
    bool ConnectsToNext,
    bool LineBreakAfter);

/// <summary>A display line: one or more syllables that wrap together.</summary>
public sealed record LyricLine(IReadOnlyList<Syllable> Syllables);

/// <summary>A phrase groups the sung lines between gaps.</summary>
public sealed record Phrase(long StartMs, long EndMs, IReadOnlyList<LyricLine> Lines);

/// <summary>
/// An inter-phrase gap. <see cref="RenderCountdown"/> gaps drive the dot row; <see cref="BeatMs"/>
/// is the count-in beat length.
/// </summary>
public sealed record PhraseGap(
    long FromMs,
    long ToMs,
    int CountdownBeats,
    double BeatMs,
    bool RenderCountdown);

/// <summary>One vocal part. Exactly one part is the default render target.</summary>
public sealed record VocalPart(
    string Part,
    bool IsDefaultRenderPart,
    IReadOnlyList<Phrase> Phrases,
    IReadOnlyList<PhraseGap> Gaps);

/// <summary>The whole lyrics document the renderer consumes.</summary>
public sealed record LyricsDocument(
    int Version,
    string SongId,
    string Source,
    string Title,
    string Artist,
    long DurationMs,
    int TicksPerQuarterNote,
    IReadOnlyList<TempoMapEntry> TempoMap,
    long InitialSilenceMs,
    IReadOnlyList<VocalPart> VocalParts)
{
    /// <summary>True when the document parsed with a renderable vocal part.</summary>
    public bool HasRenderPart => VocalParts.Count > 0;
}

/// <summary>Loads <c>lyrics.json</c> from a string, file, or stream.</summary>
public static class LyricsLoader
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = true,
    };

    /// <summary>Parses a lyrics document. Throws <see cref="JsonException"/> on malformed JSON.</summary>
    public static LyricsDocument Parse(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        return JsonSerializer.Deserialize<LyricsDocument>(json, Options)
            ?? throw new JsonException("lyrics.json deserialized to null.");
    }

    /// <summary>Reads and parses a lyrics file.</summary>
    public static LyricsDocument LoadFile(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        return Parse(File.ReadAllText(path));
    }

    /// <summary>Parses a lyrics document from a stream.</summary>
    public static LyricsDocument Load(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        return JsonSerializer.Deserialize<LyricsDocument>(stream, Options)
            ?? throw new JsonException("lyrics.json deserialized to null.");
    }
}
