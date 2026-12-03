using SkiaSharp;

using Karaokay.Stage.Core.Lyrics;
using Karaokay.Stage.Core.Renderer;

namespace Karaokay.Stage.Stage;

/// <summary>
/// Countdown dot row (docs/ARCHITECTURE.md §6.1). The in-song gap countdown is driven by the audio
/// position; the room count-in is drawn from the server's <c>CountdownTicked.remainingBeats</c>
/// broadcast and is never decremented locally.
/// </summary>
internal static class CountdownDots
{
    internal const float StageWidth = 1280.0f;
    internal const float DotY = 64.0f;
    internal const float DotRadius = 11.0f;
    internal const float DotSpacing = 28.0f;

    private static readonly SKColor StrokeColor = new(0x7d, 0x84, 0x94);
    private static readonly SKColor FillColor = new(0xf5, 0xf7, 0xff);

    /// <summary>Draws the active render-countdown gap, if any.</summary>
    internal static void DrawGapCountdown(SKCanvas canvas, LyricsDocument? lyrics, double tMs)
    {
        if (lyrics is null)
        {
            return;
        }

        VocalPart? part = KaraokeDecisions.DefaultPartOf(lyrics);
        if (part is null)
        {
            return;
        }

        int gapIndex = KaraokeDecisions.FindActiveGapIndex(part.Gaps, tMs);
        if (gapIndex < 0)
        {
            return;
        }

        PhraseGap gap = part.Gaps[gapIndex];
        if (gap.CountdownBeats <= 0)
        {
            return;
        }

        using var stroke = new SKPaint
        {
            IsAntialias = true,
            Style = SKPaintStyle.Stroke,
            StrokeWidth = 2.0f,
            Color = StrokeColor,
        };
        using var fill = new SKPaint
        {
            IsAntialias = true,
            Style = SKPaintStyle.Fill,
            Color = FillColor,
        };

        float startX = (StageWidth / 2.0f) - (((gap.CountdownBeats - 1) * DotSpacing) / 2.0f);
        for (int dotIndex = 0; dotIndex < gap.CountdownBeats; dotIndex++)
        {
            float centerX = startX + (dotIndex * DotSpacing);
            double boundary = gap.ToMs - ((dotIndex + 1) * gap.BeatMs);
            double fraction = KaraokeDecisions.Clamp01((tMs - boundary) / gap.BeatMs);

            canvas.DrawCircle(centerX, DotY, DotRadius, stroke);
            if (fraction <= 0)
            {
                continue;
            }

            canvas.Save();
            canvas.ClipRect(new SKRect(
                centerX - DotRadius,
                DotY - DotRadius,
                centerX - DotRadius + (2.0f * DotRadius * (float)fraction),
                DotY + DotRadius));
            canvas.DrawCircle(centerX, DotY, DotRadius, fill);
            canvas.Restore();
        }
    }

    /// <summary>
    /// Draws the room count-in from the last <c>CountdownTicked</c> broadcast. The rightmost
    /// <paramref name="remainingBeats"/> dots are lit, mirroring the song gap's right-to-left fill.
    /// </summary>
    internal static void DrawRoomCountIn(SKCanvas canvas, int remainingBeats, int totalBeats)
    {
        int count = Math.Max(4, totalBeats);
        int lit = Math.Clamp(remainingBeats, 0, count);

        using var stroke = new SKPaint
        {
            IsAntialias = true,
            Style = SKPaintStyle.Stroke,
            StrokeWidth = 2.0f,
            Color = StrokeColor,
        };
        using var fill = new SKPaint
        {
            IsAntialias = true,
            Style = SKPaintStyle.Fill,
            Color = FillColor,
        };

        float startX = (StageWidth / 2.0f) - (((count - 1) * DotSpacing) / 2.0f);
        for (int dotIndex = 0; dotIndex < count; dotIndex++)
        {
            float centerX = startX + (dotIndex * DotSpacing);
            canvas.DrawCircle(centerX, DotY, DotRadius, stroke);
            if (dotIndex >= count - lit)
            {
                canvas.DrawCircle(centerX, DotY, DotRadius, fill);
            }
        }
    }
}
