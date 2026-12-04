using Android.Content;

using SkiaSharp;
using SkiaSharp.Views.Android;

using Karaokay.Stage.Core.Lyrics;
using Karaokay.Stage.Core.Renderer;

namespace Karaokay.Stage.Stage;

/// <summary>
/// SkiaSharp port of the web <c>CanvasLyricsRenderer</c> draw pass (docs/ARCHITECTURE.md §6.1).
/// Decisions come from <see cref="KaraokeDecisions"/>; this class only owns fonts, geometry, the
/// clip-rect partial fill, the word-group sweep, the 1.15× active-syllable pulse and the line fades.
/// </summary>
internal sealed class KaraokeRenderer : SKCanvasView
{
    internal const int StageWidth = 1280;
    internal const int StageHeight = 720;

    private const float MarginX = 80.0f;
    private const float Em = 48.0f;
    private const double StageUsableWidth = StageWidth - (2 * MarginX);
    private const double MaxLineWidthEm = StageUsableWidth / Em;
    private const double PreviousFadeMs = 300.0;
    private const double DimScale = 0.85;

    private static readonly float[] RowBaselines = [190.0f, 330.0f, 470.0f, 610.0f];

    private static readonly SKColor TextFilled = new(0xf5, 0xf7, 0xff);
    private static readonly SKColor TextUnfilled = new(0x52, 0x58, 0x66);
    private static readonly SKColor DimTextFilled = new(0x9a, 0xa0, 0xad);
    private static readonly SKColor DimTextUnfilled = new(0x3f, 0x44, 0x50);
    private static readonly SKColor FadeTextFilled = new(0xc7, 0xcb, 0xd5);
    private static readonly SKColor FadeTextUnfilled = new(0x4a, 0x4f, 0x5b);

    private readonly SKPaint _textPaint = new()
    {
        IsAntialias = true,
        Style = SKPaintStyle.Fill,
    };

    private readonly SKTypeface _uprightTypeface;
    private readonly SKTypeface _talkyTypeface;
    private readonly SKFont _font;

    private LyricsDocument? _lyrics;
    private IReadOnlyList<FlatLine> _flatLines = Array.Empty<FlatLine>();
    private readonly List<RowRuntime> _rows = new();
    private float _capHeight;

    private double _tMs;
    private int _activeUnitIndex = -1;
    private double _activeUnitFill;
    private int _pulseSyllableIndex = -1;
    private double _pulseScale = 1.0;

    private int? _roomCountInRemaining;
    private int _roomCountInTotal = 4;

    internal KaraokeRenderer(Context context)
        : base(context)
    {
        _uprightTypeface = SKTypeface.FromFamilyName("sans-serif", SKFontStyle.Bold)
            ?? SKTypeface.Default;
        _talkyTypeface = SKTypeface.FromFamilyName("sans-serif", SKFontStyle.BoldItalic)
            ?? _uprightTypeface;
        _font = new SKFont(_uprightTypeface, Em, 1.0f, 0.0f);

        SetWillNotDraw(false);
        IgnorePixelScaling = false;
    }

    /// <summary>Measures and lays out the song once.</summary>
    internal void Load(LyricsDocument lyrics)
    {
        ArgumentNullException.ThrowIfNull(lyrics);
        _lyrics = lyrics;
        _flatLines = KaraokeDecisions.FlattenLines(lyrics);
        _rows.Clear();
        _roomCountInRemaining = null;

        IReadOnlyList<StageLayout.LayoutSourceLine> inputs = StageLayout.FromFlatLines(_flatLines);
        StageLayout.LayoutResult layout = StageLayout.LayoutLines(
            inputs,
            Measure,
            Em,
            MaxLineWidthEm);

        _font.Typeface = _uprightTypeface;
        _font.Size = Em;
        SKFontMetrics metrics = _font.Metrics;
        _capHeight = metrics.CapHeight > 0 ? metrics.CapHeight : Em * 0.72f;

        var runtimeByFlatIndex = new Dictionary<int, SyllableRuntime>(_flatLines.Sum(line => line.Syllables.Count));
        foreach (FlatLine line in _flatLines)
        {
            foreach (FlatSyllable syllable in line.Syllables)
            {
                runtimeByFlatIndex[syllable.FlatIndex] = new SyllableRuntime(syllable);
            }
        }

        foreach (StageLayout.LayoutRow layoutRow in layout.Rows)
        {
            var syllables = new List<SyllableRuntime>(layoutRow.Syllables.Count);
            double firstStartMs = double.PositiveInfinity;
            double lastEndMs = double.NegativeInfinity;
            foreach (StageLayout.LayoutSyllable laidOut in layoutRow.Syllables)
            {
                SyllableRuntime runtime = runtimeByFlatIndex[laidOut.FlatIndex];
                runtime.X = laidOut.X;
                runtime.Width = laidOut.Width;
                syllables.Add(runtime);
                firstStartMs = Math.Min(firstStartMs, runtime.Source.StartMs);
                lastEndMs = Math.Max(lastEndMs, runtime.Source.EndMs);
            }

            _rows.Add(new RowRuntime(
                layoutRow.SourceLineIndex,
                double.IsFinite(firstStartMs) ? firstStartMs : 0.0,
                double.IsFinite(lastEndMs) ? lastEndMs : 0.0,
                layoutRow.Width,
                syllables,
                BuildUnits(syllables)));
        }

        _tMs = 0.0;
        Invalidate();
    }

    /// <summary>Updates the audio-clock position used by the next paint.</summary>
    internal void SetTimeMs(double tMs)
    {
        _tMs = tMs;
        Invalidate();
    }

    /// <summary>Sets or clears the room count-in dots from the latest broadcast.</summary>
    internal void SetRoomCountIn(int? remainingBeats, int totalBeats = 4)
    {
        _roomCountInRemaining = remainingBeats;
        _roomCountInTotal = Math.Max(4, totalBeats);
        Invalidate();
    }

    /// <summary>Clears the current song.</summary>
    internal void Clear()
    {
        _lyrics = null;
        _flatLines = Array.Empty<FlatLine>();
        _rows.Clear();
        _roomCountInRemaining = null;
        Invalidate();
    }

    /// <inheritdoc />
    protected override void OnPaintSurface(SKPaintSurfaceEventArgs e)
    {
        base.OnPaintSurface(e);
        SKCanvas canvas = e.Surface.Canvas;
        canvas.Clear(SKColors.Transparent);

        float width = e.Info.Width;
        float height = e.Info.Height;
        if (width <= 0 || height <= 0)
        {
            return;
        }

        float scale = Math.Min(width / StageWidth, height / StageHeight);
        float offsetX = (width - (StageWidth * scale)) / 2.0f;
        float offsetY = (height - (StageHeight * scale)) / 2.0f;

        canvas.Save();
        canvas.Translate(offsetX, offsetY);
        canvas.Scale(scale);

        if (_rows.Count > 0)
        {
            int activeRow = ActiveRowIndex(_tMs);
            int firstRow = activeRow > 0 ? activeRow - 1 : 0;
            int lastRow = Math.Min(_rows.Count - 1, activeRow + 2);

            for (int rowIndex = firstRow; rowIndex <= lastRow; rowIndex++)
            {
                DrawRow(canvas, _rows[rowIndex], _tMs, rowIndex - activeRow + 1);
            }
        }

        if (_roomCountInRemaining is int remaining)
        {
            CountdownDots.DrawRoomCountIn(canvas, remaining, _roomCountInTotal);
        }
        else
        {
            CountdownDots.DrawGapCountdown(canvas, _lyrics, _tMs);
        }

        canvas.Restore();
    }

    private int ActiveRowIndex(double tMs)
    {
        for (int index = 0; index < _rows.Count; index++)
        {
            if (_rows[index].LastEndMs >= tMs)
            {
                return index;
            }
        }

        return _rows.Count - 1;
    }

    private void DrawRow(SKCanvas canvas, RowRuntime row, double tMs, int slot)
    {
        bool isPrevious = slot == 0;
        bool isUpcoming = slot >= 2;

        double alpha = 1.0;
        if (isPrevious)
        {
            alpha = KaraokeDecisions.Clamp01(1.0 - ((tMs - row.LastEndMs) / PreviousFadeMs));
            if (alpha <= 0)
            {
                return;
            }
        }

        double scale = isUpcoming ? DimScale : 1.0;
        float baseline = RowBaselines[Math.Min(slot, RowBaselines.Length - 1)];
        float clipY = baseline - _capHeight - (Em * 0.2f);
        float clipHeight = Em * 1.35f;
        double partialWidth = ComputeRowFill(row, tMs) * scale;

        _pulseSyllableIndex = -1;
        _pulseScale = 1.0;
        if (slot == 1)
        {
            ComputePulse(row, tMs);
        }

        _textPaint.Color = isUpcoming
            ? DimTextFilled
            : isPrevious ? FadeTextFilled : TextFilled;

        canvas.Save();
        canvas.ClipRect(new SKRect(MarginX, clipY, MarginX + (float)partialWidth, clipY + clipHeight));
        DrawRowText(canvas, row, baseline, scale);
        canvas.Restore();

        _textPaint.Color = isUpcoming
            ? DimTextUnfilled
            : isPrevious ? FadeTextUnfilled : TextUnfilled;
        DrawRowText(canvas, row, baseline, scale);
    }

    private void DrawRowText(SKCanvas canvas, RowRuntime row, float baseline, double scale)
    {
        _font.Size = (float)(Em * scale);
        for (int index = 0; index < row.Syllables.Count; index++)
        {
            SyllableRuntime syllable = row.Syllables[index];
            _font.Typeface = syllable.Source.Talky ? _talkyTypeface : _uprightTypeface;
            float x = MarginX + ((float)(syllable.X * scale));

            if (index == _pulseSyllableIndex && _pulseScale != 1.0)
            {
                float centerX = MarginX + ((float)((syllable.X + (syllable.Width / 2.0)) * scale));
                canvas.Save();
                canvas.Translate(centerX, baseline);
                canvas.Scale((float)_pulseScale, 1.0f);
                canvas.Translate(-centerX, -baseline);
                canvas.DrawText(syllable.Source.Text, x, baseline, SKTextAlign.Left, _font, _textPaint);
                canvas.Restore();
            }
            else
            {
                canvas.DrawText(syllable.Source.Text, x, baseline, SKTextAlign.Left, _font, _textPaint);
            }
        }
    }

    private double ComputeRowFill(RowRuntime row, double tMs)
    {
        double partialWidth = 0.0;
        _activeUnitIndex = -1;
        _activeUnitFill = 0.0;

        for (int index = 0; index < row.Units.Count; index++)
        {
            UnitRuntime unit = row.Units[index];
            if (tMs < unit.StartMs)
            {
                break;
            }

            double fill = UnitFill(unit, tMs);
            if (tMs < unit.EndMs)
            {
                _activeUnitIndex = index;
                _activeUnitFill = fill;
                partialWidth = unit.X + (unit.Width * fill);
                break;
            }

            partialWidth = unit.X + unit.Width;
        }

        return partialWidth;
    }

    private void ComputePulse(RowRuntime row, double tMs)
    {
        _pulseSyllableIndex = -1;
        _pulseScale = 1.0;

        if (_activeUnitIndex < 0)
        {
            return;
        }

        double fill = _activeUnitFill;
        if (fill <= 0 || fill >= 1)
        {
            return;
        }

        UnitRuntime unit = row.Units[_activeUnitIndex];
        int chosen = -1;
        for (int index = unit.FirstSyllableIndex; index <= unit.LastSyllableIndex; index++)
        {
            SyllableRuntime syllable = row.Syllables[index];
            if (syllable.Source.StartMs <= tMs)
            {
                chosen = index;
            }

            if (syllable.Source.StartMs <= tMs && tMs < syllable.Source.EndMs)
            {
                chosen = index;
                break;
            }
        }

        if (chosen < 0 || row.Syllables[chosen].Source.Talky)
        {
            return;
        }

        _pulseSyllableIndex = chosen;
        _pulseScale = 1.0 + (0.15 * 4.0 * fill * (1.0 - fill));
    }

    private static double UnitFill(UnitRuntime unit, double tMs)
    {
        if (unit.IsTalky)
        {
            return tMs >= unit.StartMs ? 1.0 : 0.0;
        }

        if (unit.IsWordGroup)
        {
            double startMs = unit.WordGroupStartMs >= 0 ? unit.WordGroupStartMs : unit.StartMs;
            double endMs = unit.WordGroupEndMs >= 0 ? unit.WordGroupEndMs : unit.EndMs;
            return KaraokeDecisions.WordFillAt(startMs, endMs, tMs);
        }

        double progress = KaraokeDecisions.Clamp01(
            (tMs - unit.StartMs) / Math.Max(1.0, unit.EndMs - unit.StartMs));
        double ease = KaraokeDecisions.EaseOut(
            Math.Min(1.0, Math.Max(0.0, (tMs - unit.StartMs) / 50.0)));
        return progress * ease;
    }

    private static List<UnitRuntime> BuildUnits(List<SyllableRuntime> syllables)
    {
        var units = new List<UnitRuntime>();
        int index = 0;

        while (index < syllables.Count)
        {
            SyllableRuntime first = syllables[index];

            // Talky syllables always fill as a step, even when the importer marked connectsToNext.
            if (first.Source.Talky)
            {
                units.Add(new UnitRuntime(
                    first.Source.StartMs,
                    first.Source.EndMs,
                    -1,
                    -1,
                    false,
                    true,
                    first.X,
                    first.Width,
                    index,
                    index));
                index++;
                continue;
            }

            int endIndex = index;
            while (endIndex < syllables.Count - 1
                && syllables[endIndex].Source.ConnectsToNext
                && !syllables[endIndex + 1].Source.Talky)
            {
                endIndex++;
            }

            SyllableRuntime last = syllables[endIndex];
            double wordGroupStart = first.Source.WordGroupStartMs ?? -1;
            units.Add(new UnitRuntime(
                first.Source.StartMs,
                last.Source.EndMs,
                wordGroupStart,
                first.Source.WordGroupEndMs ?? -1,
                wordGroupStart >= 0,
                false,
                first.X,
                last.X + last.Width - first.X,
                index,
                endIndex));
            index = endIndex + 1;
        }

        return units;
    }

    private double Measure(string text, StageLayout.LayoutSyllableInput? syllable)
    {
        _font.Typeface = syllable?.Talky == true ? _talkyTypeface : _uprightTypeface;
        _font.Size = Em;
        return _font.MeasureText(text, _textPaint);
    }

    /// <inheritdoc />
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _textPaint.Dispose();
            _font.Dispose();
            _uprightTypeface.Dispose();
            if (!ReferenceEquals(_uprightTypeface, _talkyTypeface))
            {
                _talkyTypeface.Dispose();
            }
        }

        base.Dispose(disposing);
    }

    private sealed class SyllableRuntime(FlatSyllable source)
    {
        internal FlatSyllable Source { get; } = source;
        internal double X { get; set; }
        internal double Width { get; set; }
    }

    private sealed record UnitRuntime(
        double StartMs,
        double EndMs,
        double WordGroupStartMs,
        double WordGroupEndMs,
        bool IsWordGroup,
        bool IsTalky,
        double X,
        double Width,
        int FirstSyllableIndex,
        int LastSyllableIndex);

    private sealed record RowRuntime(
        int SourceLineIndex,
        double FirstStartMs,
        double LastEndMs,
        double Width,
        List<SyllableRuntime> Syllables,
        List<UnitRuntime> Units);
}
