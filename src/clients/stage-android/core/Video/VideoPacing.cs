using Karaokay.Contracts.Hubs;

namespace Karaokay.Stage.Core.Video;

/// <summary>The doc's hard-seek / soft-nudge correction for one video sample.</summary>
public sealed record VideoCorrection(
    double ExpectedMs,
    double DriftMs,
    double? SeekMs,
    double Rate);

/// <summary>
/// Pure video-mode pacing decisions (docs/ARCHITECTURE.md §5.3), ported from
/// <c>src/clients/web/src/features/stage/videoSync.ts</c>. The Android video surface feeds the
/// engine clock as <c>actualMs</c> and applies the returned seek/rate.
/// </summary>
public static class VideoPacing
{
    /// <summary>Drift above this triggers a hard seek.</summary>
    public const double HardNudgeMs = 120.0;

    /// <summary>Drift above this triggers a gentle playback-rate nudge.</summary>
    public const double SoftNudgeMs = 40.0;

    /// <summary>Gentle rate delta (1 ± 0.005).</summary>
    public const double SoftNudgeRate = 0.005;

    /// <summary>How long a soft nudge is applied before returning to 1×.</summary>
    public const int SoftNudgeResetMs = 5_000;

    /// <summary>True when the authoritative playback item is a YouTube video.</summary>
    public static bool IsYouTubePlayback(PlaybackStateDto? playback)
    {
        return playback?.CurrentQueueItemId is not null
            && playback.CurrentSong is not null
            && playback.CurrentSong.Source == MediaSource.YouTube;
    }

    /// <summary>
    /// Authoritative position extrapolation: <c>PositionMs + (now − TimeAnchorUtc)</c> while
    /// playing; paused/idle positions are already folded into <c>PositionMs</c>.
    /// </summary>
    public static double ExpectedPositionMs(PlaybackStateDto? playback, double nowMs)
    {
        if (playback is null)
        {
            return 0.0;
        }

        double baseMs = Math.Max(0.0, playback.PositionMs);
        if (playback.Status != PlaybackStatus.Playing)
        {
            return baseMs;
        }

        double anchorMs = playback.TimeAnchorUtc.ToUnixTimeMilliseconds();
        return Math.Max(0.0, baseMs + Math.Max(0.0, nowMs - anchorMs));
    }

    /// <summary>Computes the hard-seek / soft-nudge correction for one sample.</summary>
    public static VideoCorrection Correct(PlaybackStateDto? playback, double actualMs, double nowMs)
    {
        double expectedMs = ExpectedPositionMs(playback, nowMs);
        double driftMs = expectedMs - actualMs;

        if (Math.Abs(driftMs) > HardNudgeMs)
        {
            return new VideoCorrection(expectedMs, driftMs, expectedMs, 1.0);
        }

        if (Math.Abs(driftMs) > SoftNudgeMs)
        {
            return new VideoCorrection(
                expectedMs,
                driftMs,
                null,
                driftMs > 0 ? 1.0 + SoftNudgeRate : 1.0 - SoftNudgeRate);
        }

        return new VideoCorrection(expectedMs, driftMs, null, 1.0);
    }
}
