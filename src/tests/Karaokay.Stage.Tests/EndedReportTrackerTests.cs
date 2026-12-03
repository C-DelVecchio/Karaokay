using Karaokay.Contracts.Hubs;
using Karaokay.Stage.Core.Room;

namespace Karaokay.Stage.Tests;

/// <summary>Tests the ReportSongEnded restart re-arm behavior (Slice 8 audit S6).</summary>
public sealed class EndedReportTrackerTests
{
    private static readonly Guid FirstId = Guid.Parse("11111111-1111-4111-8111-111111111111");
    private static readonly Guid SecondId = Guid.Parse("33333333-3333-4333-8333-333333333333");

    private static PlaybackStateDto Playback(
        Guid? queueItemId,
        PlaybackStatus status,
        long positionMs)
        => new(
            status,
            queueItemId,
            null,
            positionMs,
            DateTimeOffset.Parse("2026-01-01T00:00:00.000Z"),
            0.6,
            null);

    [Fact]
    public void MarksOnlyOnce()
    {
        var tracker = new EndedReportTracker();

        Assert.True(tracker.TryMark(FirstId));
        Assert.False(tracker.TryMark(FirstId));
    }

    [Fact]
    public void CountdownReentryRearmsTheSameItem()
    {
        var tracker = new EndedReportTracker();
        tracker.TryMark(FirstId);

        tracker.ObservePlayback(Playback(FirstId, PlaybackStatus.Playing, 5_000));
        Assert.True(tracker.Contains(FirstId));

        tracker.ObservePlayback(Playback(FirstId, PlaybackStatus.Countdown, 5_000));
        Assert.False(tracker.Contains(FirstId));
        Assert.True(tracker.TryMark(FirstId));
    }

    [Fact]
    public void PositionResetRearmsTheSameItem()
    {
        var tracker = new EndedReportTracker();
        tracker.TryMark(FirstId);

        tracker.ObservePlayback(Playback(FirstId, PlaybackStatus.Playing, 0));

        Assert.False(tracker.Contains(FirstId));
    }

    [Fact]
    public void AReanchorForAnotherItemDoesNotClearTheCurrentOne()
    {
        var tracker = new EndedReportTracker();
        tracker.TryMark(FirstId);

        tracker.ObservePlayback(Playback(SecondId, PlaybackStatus.Countdown, 0));

        Assert.True(tracker.Contains(FirstId));
    }
}
