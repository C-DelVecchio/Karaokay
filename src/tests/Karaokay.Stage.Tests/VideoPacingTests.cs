using Karaokay.Contracts.Hubs;
using Karaokay.Stage.Core.Settings;
using Karaokay.Stage.Core.Video;

namespace Karaokay.Stage.Tests;

/// <summary>Mirrors the essential video pacing and settings behavior used by the Android stage.</summary>
public sealed class VideoPacingTests
{
    private static readonly DateTimeOffset Anchor = DateTimeOffset.Parse("2026-01-01T00:00:10.000Z");

    private static PlaybackStateDto Playback(
        PlaybackStatus status = PlaybackStatus.Playing,
        long positionMs = 5_000)
        => new(
            status,
            Guid.Parse("11111111-1111-4111-8111-111111111111"),
            new SongDto(
                Guid.Parse("22222222-2222-4222-8222-222222222222"),
                "Video song",
                "Channel",
                180_000,
                MediaSource.YouTube,
                null),
            positionMs,
            Anchor,
            0.6,
            null);

    [Fact]
    public void ExpectedPositionExtrapolatesFromTheServerAnchorWhilePlaying()
    {
        PlaybackStateDto playback = Playback();
        double anchorMs = Anchor.ToUnixTimeMilliseconds();

        Assert.Equal(10_000.0, VideoPacing.ExpectedPositionMs(playback, anchorMs + 5_000));
        Assert.Equal(5_000.0, VideoPacing.ExpectedPositionMs(playback with { Status = PlaybackStatus.Paused }, anchorMs + 5_000));
        Assert.Equal(0.0, VideoPacing.ExpectedPositionMs(null, anchorMs));
    }

    [Fact]
    public void CorrectHardSeeksBeyondOneHundredTwentyMilliseconds()
    {
        PlaybackStateDto playback = Playback();
        double anchorMs = Anchor.ToUnixTimeMilliseconds();
        VideoCorrection correction = VideoPacing.Correct(playback, actualMs: 3_000, nowMs: anchorMs + 5_000);

        Assert.Equal(10_000.0, correction.ExpectedMs);
        Assert.Equal(7_000.0, correction.DriftMs);
        Assert.Equal(10_000.0, correction.SeekMs);
        Assert.Equal(1.0, correction.Rate);
    }

    [Fact]
    public void CorrectSoftNudgesTheFortyToOneHundredTwentyBand()
    {
        PlaybackStateDto playback = Playback();
        double anchorMs = Anchor.ToUnixTimeMilliseconds();

        VideoCorrection behind = VideoPacing.Correct(playback, actualMs: 9_900, nowMs: anchorMs + 5_000);
        Assert.Null(behind.SeekMs);
        Assert.Equal(1.005, behind.Rate, 12);

        VideoCorrection ahead = VideoPacing.Correct(playback, actualMs: 10_100, nowMs: anchorMs + 5_000);
        Assert.Null(ahead.SeekMs);
        Assert.Equal(0.995, ahead.Rate, 12);
    }

    [Fact]
    public void CorrectLeavesSmallDriftAlone()
    {
        PlaybackStateDto playback = Playback();
        double anchorMs = Anchor.ToUnixTimeMilliseconds();
        VideoCorrection correction = VideoPacing.Correct(playback, actualMs: 10_020, nowMs: anchorMs + 5_000);

        Assert.Null(correction.SeekMs);
        Assert.Equal(1.0, correction.Rate);
    }

    [Fact]
    public void YouTubePlaybackNeedsAPlayingItemAndYouTubeSource()
    {
        Assert.True(VideoPacing.IsYouTubePlayback(Playback()));
        Assert.False(VideoPacing.IsYouTubePlayback(null));
        Assert.False(VideoPacing.IsYouTubePlayback(Playback() with { CurrentQueueItemId = null }));
        Assert.False(VideoPacing.IsYouTubePlayback(Playback() with { CurrentSong = null }));
    }

    [Fact]
    public void SettingsParseDefaultAndBuildAbsoluteUrls()
    {
        StageSettings defaults = StageSettings.Parse("{}");
        Assert.Equal(StageSettings.DefaultServerBaseUrl, defaults.ServerBaseUrl);
        Assert.Equal($"{StageSettings.DefaultServerBaseUrl}/hubs/stage", defaults.StageHubUrl);
        Assert.Equal($"{StageSettings.DefaultServerBaseUrl}/api/rooms", defaults.ApiUrl("api/rooms"));

        StageSettings custom = StageSettings.Parse("""{"serverBaseUrl":"http://192.168.1.20:5255/"}""");
        Assert.Equal("http://192.168.1.20:5255", custom.ServerBaseUrl);
        Assert.Equal("http://192.168.1.20:5255/api/rooms", custom.ApiUrl("/api/rooms"));
    }

    [Fact]
    public void EnginePositionPlusStartOffsetIsTheMediaPosition()
    {
        Assert.Equal(580.0, VideoPacing.MediaPositionMs(enginePositionMs: 123.5, startOffsetMs: 456.5));
    }

    [Fact]
    public void HardSeekRebasesTheStartOffsetToTheSeekTarget()
    {
        long offset = VideoPacing.RebaseStartOffset(seekTargetMs: 10_000, enginePositionMs: 5_000);
        Assert.Equal(5_000, offset);
        Assert.Equal(10_000.0, VideoPacing.MediaPositionMs(enginePositionMs: 5_000, startOffsetMs: offset));

        Assert.Equal(12_000, VideoPacing.RebaseStartOffset(12_000, 0));
        Assert.Equal(-4_000, VideoPacing.RebaseStartOffset(3_000, 7_000));
        Assert.Equal(5_000, VideoPacing.RebaseStartOffset(10_000, 5_000.4));
    }

    [Fact]
    public void EndDetectionUsesTheMediaPositionAndTolerance()
    {
        Assert.True(VideoPacing.ReachedEnd(9_900, 10_000));
        Assert.True(VideoPacing.ReachedEnd(10_000, 10_000));
        Assert.False(VideoPacing.ReachedEnd(9_800, 10_000));
    }

    [Fact]
    public void SoftNudgeHoldsForFiveSecondsThenResetsForOneTick()
    {
        PlaybackStateDto playback = Playback();
        double anchorMs = Anchor.ToUnixTimeMilliseconds();
        double serverNow = anchorMs + 5_000;
        var controller = new VideoPacingController();

        VideoCorrection started = controller.Next(playback, actualMs: 9_900, serverNow, monotonicNowMs: 0);
        Assert.Equal(1.005, started.Rate, 12);

        VideoCorrection stillNudging = controller.Next(playback, actualMs: 9_900, serverNow, monotonicNowMs: 4_999);
        Assert.Equal(1.005, stillNudging.Rate, 12);

        VideoCorrection resetTick = controller.Next(playback, actualMs: 9_900, serverNow, monotonicNowMs: 5_000);
        Assert.Equal(1.0, resetTick.Rate, 12);

        VideoCorrection restarted = controller.Next(playback, actualMs: 9_900, serverNow, monotonicNowMs: 5_001);
        Assert.Equal(1.005, restarted.Rate, 12);
    }

    [Fact]
    public void SoftNudgeDirectionFollowsTheDrift()
    {
        PlaybackStateDto playback = Playback();
        double anchorMs = Anchor.ToUnixTimeMilliseconds();
        double serverNow = anchorMs + 5_000;
        var controller = new VideoPacingController();

        VideoCorrection ahead = controller.Next(playback, actualMs: 10_100, serverNow, monotonicNowMs: 0);
        Assert.Equal(0.995, ahead.Rate, 12);
    }

    [Fact]
    public void LeavingTheBandClearsTheNudge()
    {
        PlaybackStateDto playback = Playback();
        double anchorMs = Anchor.ToUnixTimeMilliseconds();
        double serverNow = anchorMs + 5_000;
        var controller = new VideoPacingController();

        controller.Next(playback, actualMs: 9_900, serverNow, monotonicNowMs: 0);
        VideoCorrection inSync = controller.Next(playback, actualMs: 9_990, serverNow, monotonicNowMs: 100);
        Assert.Equal(1.0, inSync.Rate, 12);

        VideoCorrection again = controller.Next(playback, actualMs: 9_900, serverNow, monotonicNowMs: 200);
        Assert.Equal(1.005, again.Rate, 12);
    }

    [Fact]
    public void HardSeekClearsTheNudge()
    {
        PlaybackStateDto playback = Playback();
        double anchorMs = Anchor.ToUnixTimeMilliseconds();
        double serverNow = anchorMs + 5_000;
        var controller = new VideoPacingController();

        VideoCorrection seek = controller.Next(playback, actualMs: 5_000, serverNow, monotonicNowMs: 0);
        Assert.Equal(10_000.0, seek.SeekMs);
        Assert.Equal(1.0, seek.Rate);

        VideoCorrection nudged = controller.Next(playback, actualMs: 9_900, serverNow, monotonicNowMs: 1);
        Assert.Equal(1.005, nudged.Rate, 12);
    }
}
