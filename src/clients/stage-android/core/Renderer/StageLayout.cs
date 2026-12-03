namespace Karaokay.Stage.Core.Renderer;

/// <summary>
/// Pure line-layout module (docs/ARCHITECTURE.md §6.1), ported from
/// <c>src/clients/web/src/features/stage/renderer/layout.ts</c>. The Skia draw layer supplies
/// the text measurer; this module never touches a rendering surface.
/// </summary>
public static class StageLayout
{
    /// <summary>Fallback wrap width for callers that do not know their drawing surface.</summary>
    public const double DefaultMaxLineWidthEm = 30.0;

    /// <summary>Measures one run of text. The syllable is passed so talky text can use italics.</summary>
    public delegate double TextMeasurer(string text, LayoutSyllableInput? syllable);

    /// <summary>Input syllable for layout.</summary>
    public sealed record LayoutSyllableInput(
        string Text,
        int FlatIndex,
        bool ConnectsToNext,
        bool LineBreakAfter,
        bool Talky = false);

    /// <summary>A source line supplied to the layout.</summary>
    public sealed record LayoutSourceLine(IReadOnlyList<LayoutSyllableInput> Syllables);

    /// <summary>A syllable positioned inside a row.</summary>
    public sealed record LayoutSyllable(
        string Text,
        int FlatIndex,
        double X,
        double Width,
        bool ConnectsToNext,
        bool LineBreakAfter);

    /// <summary>A laid-out row (a source line may produce several rows).</summary>
    public sealed record LayoutRow(
        int SourceLineIndex,
        IReadOnlyList<LayoutSyllable> Syllables,
        double Width);

    /// <summary>The full layout result.</summary>
    public sealed record LayoutResult(
        IReadOnlyList<LayoutRow> Rows,
        double Ch,
        double Em,
        double MaxWidth);

    /// <summary>
    /// Gap before a syllable inside a row: none inside a <c>connectsToNext</c> chain, 2·ch after a
    /// chain end, and 1·ch between standalone words.
    /// </summary>
    public static double GapBeforeSyllable(
        LayoutSyllableInput previous,
        LayoutSyllableInput? beforePrevious,
        double ch)
    {
        ArgumentNullException.ThrowIfNull(previous);
        if (previous.ConnectsToNext)
        {
            return 0.0;
        }

        if (beforePrevious is not null && beforePrevious.ConnectsToNext)
        {
            return 2.0 * ch;
        }

        return ch;
    }

    /// <summary>Wraps and positions the default part's lines.</summary>
    public static LayoutResult LayoutLines(
        IReadOnlyList<LayoutSourceLine> lines,
        TextMeasurer measure,
        double em,
        double maxLineWidthEm = DefaultMaxLineWidthEm)
    {
        ArgumentNullException.ThrowIfNull(lines);
        ArgumentNullException.ThrowIfNull(measure);

        double ch = measure("0", null);
        double maxWidth = maxLineWidthEm * em;
        var rows = new List<LayoutRow>();

        for (int sourceLineIndex = 0; sourceLineIndex < lines.Count; sourceLineIndex++)
        {
            IReadOnlyList<LayoutSyllableInput> syllables = lines[sourceLineIndex].Syllables;
            var rowSyllables = new List<LayoutSyllable>();
            double rowWidth = 0.0;

            void FlushRow()
            {
                if (rowSyllables.Count > 0)
                {
                    rows.Add(new LayoutRow(sourceLineIndex, rowSyllables, rowWidth));
                    rowSyllables = new List<LayoutSyllable>();
                    rowWidth = 0.0;
                }
            }

            for (int index = 0; index < syllables.Count; index++)
            {
                LayoutSyllableInput syllable = syllables[index];
                LayoutSyllableInput? previous = index > 0 ? syllables[index - 1] : null;
                LayoutSyllableInput? beforePrevious = index > 1 ? syllables[index - 2] : null;
                double width = measure(syllable.Text, syllable);
                double gap = rowSyllables.Count == 0 || previous is null
                    ? 0.0
                    : GapBeforeSyllable(previous, beforePrevious, ch);

                // The first syllable on a row is always accepted, even when it alone exceeds
                // maxWidth: an over-long token gets its own row and the canvas clips the overflow.
                // Mid-word breaks are deliberately not invented here (ADR-006).
                if (rowSyllables.Count > 0 && rowWidth + gap + width > maxWidth)
                {
                    FlushRow();
                }

                double x = rowSyllables.Count == 0 ? 0.0 : rowWidth + gap;
                rowSyllables.Add(new LayoutSyllable(
                    syllable.Text,
                    syllable.FlatIndex,
                    x,
                    width,
                    syllable.ConnectsToNext,
                    syllable.LineBreakAfter));
                rowWidth = x + width;

                if (syllable.LineBreakAfter)
                {
                    FlushRow();
                }
            }

            FlushRow();
        }

        return new LayoutResult(rows, ch, em, maxWidth);
    }

    /// <summary>Builds layout inputs from flattened decision lines.</summary>
    public static IReadOnlyList<LayoutSourceLine> FromFlatLines(IReadOnlyList<FlatLine> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);
        var result = new List<LayoutSourceLine>(lines.Count);

        foreach (FlatLine line in lines)
        {
            var syllables = new List<LayoutSyllableInput>(line.Syllables.Count);
            foreach (FlatSyllable syllable in line.Syllables)
            {
                syllables.Add(new LayoutSyllableInput(
                    syllable.Text,
                    syllable.FlatIndex,
                    syllable.ConnectsToNext,
                    syllable.LineBreakAfter,
                    syllable.Talky));
            }

            result.Add(new LayoutSourceLine(syllables));
        }

        return result;
    }
}
