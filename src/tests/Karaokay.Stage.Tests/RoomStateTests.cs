using Karaokay.Contracts.Hubs;
using Karaokay.Stage.Core.Room;

namespace Karaokay.Stage.Tests;

/// <summary>Mirrors the web <c>roomState.test.ts</c> behaviour the Android stage depends on.</summary>
public sealed class RoomStateTests
{
    private static readonly Guid FirstId = Guid.Parse("11111111-1111-4111-8111-111111111111");
    private static readonly Guid FirstSongId = Guid.Parse("22222222-2222-4222-8222-222222222222");
    private static readonly Guid SecondId = Guid.Parse("33333333-3333-4333-8333-333333333333");
    private static readonly Guid SecondSongId = Guid.Parse("44444444-4444-4444-8444-444444444444");
    private static readonly DateTimeOffset Anchor = DateTimeOffset.Parse("2026-01-01T00:00:00.000Z");

    private static QueueItemDto First(QueueItemState state = QueueItemState.Ready)
        => new(FirstId, FirstSongId, "Dancing Queen (Karaoke Version)", 0, "Ada", state);

    private static QueueItemDto Second()
        => new(SecondId, SecondSongId, "Take On Me (Karaoke Version)", 1, "Grace", QueueItemState.Ready);

    private static PlaybackStateDto Playback(
        PlaybackStatus status = PlaybackStatus.Idle,
        Guid? currentQueueItemId = null,
        int? countdownRemainingBeats = null,
        double positionMs = 0)
        => new(
            status,
            currentQueueItemId,
            null,
            (long)positionMs,
            Anchor,
            0.6,
            countdownRemainingBeats);

    private static RoomSnapshot Snapshot(
        IReadOnlyList<QueueItemDto>? queue = null,
        PlaybackStateDto? playback = null,
        PlaybackStatus status = PlaybackStatus.Idle,
        long queueSequence = 4)
        => new(
            "ABCD",
            status,
            playback ?? Playback(),
            queue ?? [First(), Second()],
            2,
            queueSequence);

    private static QueueDelta Delta(
        long sequence,
        IReadOnlyList<QueueItemDto>? added = null,
        IReadOnlyList<Guid>? removed = null,
        IReadOnlyList<QueueItemDto>? updated = null)
        => new(
            added ?? Array.Empty<QueueItemDto>(),
            removed ?? Array.Empty<Guid>(),
            updated ?? Array.Empty<QueueItemDto>(),
            sequence);

    [Fact]
    public void ApplySnapshotIsValueStableAndSortsTheQueue()
    {
        RemoteRoomState once = RoomStateReducers.ApplySnapshot(
            RoomStateReducers.CreateEmpty(),
            Snapshot(queue: [Second(), First()]));
        RemoteRoomState twice = RoomStateReducers.ApplySnapshot(once, Snapshot());

        Assert.Equal(once.Queue.Select(item => item.Id), twice.Queue.Select(item => item.Id));
        Assert.Equal(4, twice.QueueSequence);
        Assert.Equal(2, twice.GuestCount);
        Assert.Equal([FirstId, SecondId], twice.Queue.Select(item => item.Id));
    }

    [Fact]
    public void ApplyDeltaAppliesContiguousAddsRemovesAndUpdates()
    {
        RemoteRoomState initial = RoomStateReducers.ApplySnapshot(
            RoomStateReducers.CreateEmpty(),
            Snapshot());
        RemoteRoomState state = RoomStateReducers.ApplyDelta(
            initial,
            Delta(5, removed: [FirstId], updated: [Second() with { State = QueueItemState.Playing }]));

        Assert.Equal([SecondId], state.Queue.Select(item => item.Id));
        Assert.Equal(QueueItemState.Playing, state.Queue[0].State);
        Assert.Equal(5, state.QueueSequence);

        var added = new QueueItemDto(
            Guid.Parse("55555555-5555-4555-8555-555555555555"),
            Guid.Parse("66666666-6666-4666-8666-666666666666"),
            "Africa (Karaoke Version)",
            1,
            "Linus",
            QueueItemState.Ready);
        state = RoomStateReducers.ApplyDelta(state, Delta(6, added: [added]));

        Assert.Equal([SecondId, added.Id], state.Queue.Select(item => item.Id));
        Assert.Equal(6, state.QueueSequence);
    }

    [Fact]
    public void ApplyDeltaIgnoresGapsAndDuplicates()
    {
        RemoteRoomState initial = RoomStateReducers.ApplySnapshot(
            RoomStateReducers.CreateEmpty(),
            Snapshot());

        Assert.Same(initial, RoomStateReducers.ApplyDelta(initial, Delta(9, added: [First()])));
        Assert.Same(initial, RoomStateReducers.ApplyDelta(initial, Delta(4)));
    }

    [Fact]
    public void ApplyDeltaAcceptsTheFirstDeltaWithoutASnapshot()
    {
        RemoteRoomState result = RoomStateReducers.ApplyDelta(
            RoomStateReducers.CreateEmpty(),
            Delta(1, added: [First()]));

        Assert.Equal([FirstId], result.Queue.Select(item => item.Id));
        Assert.Equal(1, result.QueueSequence);
    }

    [Fact]
    public void DownloadProgressTracksPercentAndPromotesQueuedToDownloading()
    {
        RemoteRoomState initial = RoomStateReducers.ApplySnapshot(
            RoomStateReducers.CreateEmpty(),
            Snapshot(queue: [First(QueueItemState.Queued), Second()]));

        RemoteRoomState progress = RoomStateReducers.ApplyDownloadProgress(
            initial,
            new DownloadProgressDto(FirstId, FirstSongId, DownloadStage.Downloading, 42.4, 1_000, 9));

        QueueDownloadState download = progress.Downloads[FirstId];
        Assert.Equal(DownloadStage.Downloading, download.Stage);
        Assert.Equal(42.4, download.Percent);
        Assert.False(download.Ready);
        Assert.Null(download.FailureReason);
        Assert.Equal(QueueItemState.Downloading, progress.Queue[0].State);
        Assert.Equal(QueueItemState.Downloading, progress.Snapshot!.Queue[0].State);
        Assert.Equal([FirstSongId], progress.YouTubeSongIds);
    }

    [Fact]
    public void SongReadyMarksTheRowReadyAtOneHundredPercent()
    {
        RemoteRoomState initial = RoomStateReducers.ApplySnapshot(
            RoomStateReducers.CreateEmpty(),
            Snapshot(queue: [First(QueueItemState.Downloading), Second()]));
        RemoteRoomState progress = RoomStateReducers.ApplyDownloadProgress(
            initial,
            new DownloadProgressDto(FirstId, FirstSongId, DownloadStage.Downloading, 80, 0, 1));

        RemoteRoomState ready = RoomStateReducers.ApplySongReady(
            progress,
            new SongReadyDto(FirstId, FirstSongId));

        QueueDownloadState download = ready.Downloads[FirstId];
        Assert.Equal(DownloadStage.Completed, download.Stage);
        Assert.Equal(100.0, download.Percent);
        Assert.True(download.Ready);
        Assert.False(download.Cached);
        Assert.Null(download.FailureReason);
        Assert.Equal(QueueItemState.Ready, ready.Queue[0].State);
    }

    [Fact]
    public void SnapshotReadyRowBecomesACacheHitWithoutProgress()
    {
        RemoteRoomState initial = RoomStateReducers.ApplySnapshot(
            RoomStateReducers.CreateEmpty(),
            Snapshot(queue: [First(QueueItemState.Queued), Second()]));

        RemoteRoomState state = RoomStateReducers.ApplyQueueItemState(
            initial,
            FirstId,
            QueueItemState.Ready);

        QueueDownloadState download = state.Downloads[FirstId];
        Assert.True(download.Ready);
        Assert.True(download.Cached);
        Assert.Equal(100.0, download.Percent);
    }

    [Fact]
    public void DownloadFailedKeepsTheReasonAndRetryCoexists()
    {
        RemoteRoomState initial = RoomStateReducers.ApplyDownloadProgress(
            RoomStateReducers.ApplySnapshot(
                RoomStateReducers.CreateEmpty(),
                Snapshot(queue: [First(QueueItemState.Downloading), Second()])),
            new DownloadProgressDto(FirstId, FirstSongId, DownloadStage.Downloading, 55, 0, 3));

        RemoteRoomState failed = RoomStateReducers.ApplyDownloadFailed(
            initial,
            new DownloadFailedDto(FirstId, FirstSongId, "yt-dlp exited with code 1"));

        Assert.Equal(DownloadStage.Failed, failed.Downloads[FirstId].Stage);
        Assert.False(failed.Downloads[FirstId].Ready);
        Assert.Equal("yt-dlp exited with code 1", failed.Downloads[FirstId].FailureReason);
        Assert.Equal(QueueItemState.Failed, failed.Queue[0].State);

        Guid retriedId = Guid.Parse("77777777-7777-4777-8777-777777777777");
        RemoteRoomState retried = RoomStateReducers.ApplyDelta(
            failed,
            Delta(
                5,
                added:
                [
                    new QueueItemDto(
                        retriedId,
                        FirstSongId,
                        First().Title,
                        2,
                        "Ada",
                        QueueItemState.Downloading),
                ]));
        RemoteRoomState retriedProgress = RoomStateReducers.ApplyDownloadProgress(
            retried,
            new DownloadProgressDto(retriedId, FirstSongId, DownloadStage.Downloading, 5, 0, 30));

        Assert.Equal(5.0, retriedProgress.Downloads[retriedId].Percent);
        Assert.Equal(DownloadStage.Failed, retriedProgress.Downloads[FirstId].Stage);
        Assert.Equal(
            [QueueItemState.Failed, QueueItemState.Ready, QueueItemState.Downloading],
            retriedProgress.Queue.Select(item => item.State));
    }

    [Fact]
    public void RemovingARowPrunesItsDownloadEntry()
    {
        RemoteRoomState initial = RoomStateReducers.ApplyDownloadFailed(
            RoomStateReducers.ApplySnapshot(
                RoomStateReducers.CreateEmpty(),
                Snapshot(queue: [First(QueueItemState.Downloading), Second()])),
            new DownloadFailedDto(FirstId, FirstSongId, "nope"));

        RemoteRoomState removed = RoomStateReducers.ApplyDelta(initial, Delta(5, removed: [FirstId]));

        Assert.False(removed.Downloads.ContainsKey(FirstId));
    }

    [Fact]
    public void ApplyPlaybackUpdatesTheSnapshotProjection()
    {
        RemoteRoomState initial = RoomStateReducers.ApplySnapshot(
            RoomStateReducers.CreateEmpty(),
            Snapshot());
        PlaybackStateDto playback = Playback() with
        {
            Status = PlaybackStatus.Playing,
            CurrentQueueItemId = FirstId,
            PositionMs = 1_250,
        };

        RemoteRoomState state = RoomStateReducers.ApplyPlayback(initial, playback);

        Assert.Same(playback, state.Playback);
        Assert.Equal(PlaybackStatus.Playing, state.Snapshot!.Status);
        Assert.Same(playback, state.Snapshot.Playback);
    }

    [Fact]
    public void CountdownSeedsFromTheSnapshotAndClearsOnPlaying()
    {
        PlaybackStateDto countdownPlayback = Playback(
            PlaybackStatus.Countdown,
            FirstId,
            countdownRemainingBeats: 4);
        RemoteRoomState initial = RoomStateReducers.ApplySnapshot(
            RoomStateReducers.CreateEmpty(),
            Snapshot(
                playback: countdownPlayback,
                status: PlaybackStatus.Countdown));

        Assert.Equal(new CountdownTickState(FirstId, 4, 500, 4), initial.Countdown);

        RemoteRoomState playing = RoomStateReducers.ApplyPlayback(
            initial,
            countdownPlayback with
            {
                Status = PlaybackStatus.Playing,
                CountdownRemainingBeats = null,
            });
        Assert.Null(playing.Countdown);
    }

    [Fact]
    public void CountdownTicksGoFourToOneAndDuplicatesAreStable()
    {
        RemoteRoomState state = RoomStateReducers.ApplySnapshot(
            RoomStateReducers.CreateEmpty(),
            Snapshot(
                playback: Playback(PlaybackStatus.Countdown, FirstId, countdownRemainingBeats: 4),
                status: PlaybackStatus.Countdown));

        foreach (int remaining in new[] { 4, 3, 2, 1 })
        {
            state = RoomStateReducers.ApplyCountdownTick(
                state,
                new CountdownDto(FirstId, remaining, 500));
            Assert.Equal(new CountdownTickState(FirstId, remaining, 500, 4), state.Countdown);
            Assert.Equal(remaining, state.Playback!.CountdownRemainingBeats);
        }

        RemoteRoomState once = RoomStateReducers.ApplyCountdownTick(
            state,
            new CountdownDto(FirstId, 2, 500));
        RemoteRoomState twice = RoomStateReducers.ApplyCountdownTick(
            once,
            new CountdownDto(FirstId, 2, 500));

        Assert.Same(once, twice);
    }

    [Fact]
    public void CountdownTicksForStaleItemsOrAfterPlayingAreIgnored()
    {
        RemoteRoomState initial = RoomStateReducers.ApplySnapshot(
            RoomStateReducers.CreateEmpty(),
            Snapshot(
                playback: Playback(PlaybackStatus.Countdown, FirstId, countdownRemainingBeats: 4),
                status: PlaybackStatus.Countdown));

        Assert.Same(
            initial,
            RoomStateReducers.ApplyCountdownTick(initial, new CountdownDto(SecondId, 3, 500)));

        RemoteRoomState playing = RoomStateReducers.ApplyPlayback(
            initial,
            Playback(PlaybackStatus.Playing, FirstId));
        Assert.Same(
            playing,
            RoomStateReducers.ApplyCountdownTick(playing, new CountdownDto(FirstId, 1, 500)));
    }

    [Fact]
    public void ACountdownBroadcastWithoutBeatCountPreservesTheLatestTick()
    {
        RemoteRoomState ticked = RoomStateReducers.ApplyCountdownTick(
            RoomStateReducers.ApplySnapshot(
                RoomStateReducers.CreateEmpty(),
                Snapshot(
                    playback: Playback(PlaybackStatus.Countdown, FirstId, countdownRemainingBeats: 4),
                    status: PlaybackStatus.Countdown)),
            new CountdownDto(FirstId, 3, 500));

        RemoteRoomState echo = RoomStateReducers.ApplyPlayback(
            ticked,
            Playback(PlaybackStatus.Countdown, FirstId, countdownRemainingBeats: null));

        Assert.Equal(ticked.Countdown, echo.Countdown);
    }

    [Fact]
    public void GuestCountUpdatesAreValueStable()
    {
        RemoteRoomState initial = RoomStateReducers.ApplySnapshot(
            RoomStateReducers.CreateEmpty(),
            Snapshot());

        Assert.Same(initial, RoomStateReducers.ApplyGuestCount(initial, 2));
        RemoteRoomState changed = RoomStateReducers.ApplyGuestCount(initial, 3);
        Assert.Equal(3, changed.GuestCount);
        Assert.Equal(3, changed.Snapshot!.GuestCount);
    }
}
