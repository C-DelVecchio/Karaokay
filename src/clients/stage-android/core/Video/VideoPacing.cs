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

    /// <summary>
    /// Video media position from the engine's YouTube clock. The engine counts frames pushed since
    /// <c>BeginYoutube</c>; a mid-song start seek means the true media position is
    /// <c>enginePosition + startOffset</c>.
    /// </summary>
    public static double MediaPositionMs(double enginePositionMs, double startOffsetMs)
        => enginePositionMs + startOffsetMs;

    /// <summary>
    /// Rebases the start offset after a player seek so the media position equals the seek target at
    /// the instant of the seek: <c>offset = seekTarget − enginePosition</c>. The engine clock keeps
    /// advancing from its current value, so subsequent media positions stay aligned.
    /// </summary>
    public static long RebaseStartOffset(long seekTargetMs, double enginePositionMs)
        => (long)Math.Round(seekTargetMs - enginePositionMs, MidpointRounding.AwayFromZero);

    /// <summary>True once the media position reaches the song duration within the end tolerance.</summary>
    public static bool ReachedEnd(double mediaPositionMs, long durationMs, double toleranceMs = 150.0)
        => mediaPositionMs >= durationMs - toleranceMs;
}

/// <summary>
/// Stateful soft-nudge controller for the video pacing loop. It keeps a nudge rate for a bounded
/// 5 s window instead of restarting the window on every in-band tick; when the window expires the
/// rate returns to 1× for a tick and a new nudge is allowed only if the drift is still in-band.
/// </summary>
public sealed class VideoPacingController
{
    private double? _nudgeRate;
    private double _nudgeUntilMs;

    /// <summary>Clears the nudge state (new song, seek, or transition out of video mode).</summary>
    public void Reset()
    {
        _nudgeRate = null;
        _nudgeUntilMs = 0.0;
    }

    /// <summary>Advances the controller by one sample.</summary>
    public VideoCorrection Next(
        PlaybackStateDto? playback,
        double actualMs,
        double serverNowMs,
        double monotonicNowMs)
    {
        VideoCorrection correction = VideoPacing.Correct(playback, actualMs, serverNowMs);
        if (correction.SeekMs is not null)
        {
            Reset();
            return correction with { Rate = 1.0 };
        }

        double driftMs = correction.DriftMs;
        bool inBand = Math.Abs(driftMs) > VideoPacing.SoftNudgeMs
            && Math.Abs(driftMs) <= VideoPacing.HardNudgeMs;
        if (!inBand)
        {
            Reset();
            return correction with { Rate = 1.0 };
        }

        if (_nudgeRate is null)
        {
            _nudgeRate = driftMs > 0
                ? 1.0 + VideoPacing.SoftNudgeRate
                : 1.0 - VideoPacing.SoftNudgeRate;
            _nudgeUntilMs = monotonicNowMs + VideoPacing.SoftNudgeResetMs;
            return correction with { Rate = _nudgeRate.Value };
        }

        if (monotonicNowMs >= _nudgeUntilMs)
        {
            // Window elapsed: give the rate one tick at 1×. The next tick may start a fresh nudge
            // only if the drift is still or again in-band.
            Reset();
            return correction with { Rate = 1.0 };
        }

        return correction with { Rate = _nudgeRate.Value };
    }
}
