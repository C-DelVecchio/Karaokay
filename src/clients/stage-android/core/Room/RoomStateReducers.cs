using Karaokay.Contracts.Hubs;

namespace Karaokay.Stage.Core.Room;

/// <summary>
/// Per-queue-item YouTube ingestion state. <c>SongReady</c>/<c>DownloadFailed</c>/
/// <c>QueueItemStateChanged</c> all fold into the same record so a queue row has one badge source.
/// </summary>
public sealed record QueueDownloadState(
    DownloadStage Stage,
    double Percent,
    double BytesPerSec,
    double EtaSec,
    bool Ready,
    bool Cached,
    string? FailureReason);

/// <summary>Count-in beat projection. Total beats is the largest count seen for the current item.</summary>
public sealed record CountdownTickState(
    Guid QueueItemId,
    int RemainingBeats,
    double BeatMs,
    int TotalBeats);

/// <summary>
/// Pure client-side room state (port of <c>roomState.ts</c>). A <c>RoomSnapshot</c> is the single
/// source of truth (join and rejoin take the same path); deltas apply only when contiguous.
/// </summary>
public sealed record RemoteRoomState(
    RoomSnapshot? Snapshot,
    PlaybackStateDto? Playback,
    IReadOnlyList<QueueItemDto> Queue,
    int GuestCount,
    long? QueueSequence,
    IReadOnlyDictionary<Guid, QueueDownloadState> Downloads,
    IReadOnlyList<Guid> YouTubeSongIds,
    CountdownTickState? Countdown)
{
    /// <summary>An empty state.</summary>
    public static RemoteRoomState Empty { get; } = new(
        null,
        null,
        Array.Empty<QueueItemDto>(),
        0,
        null,
        new Dictionary<Guid, QueueDownloadState>(),
        Array.Empty<Guid>(),
        null);
}

/// <summary>Pure room-state reducers mirroring <c>roomState.ts</c>.</summary>
public static class RoomStateReducers
{
    /// <summary>Server-default count-in beat length (<c>PlaybackAuthority.CountdownBeatMs</c>).</summary>
    public const double DefaultCountdownBeatMs = 500.0;

    /// <summary>Creates the empty state.</summary>
    public static RemoteRoomState CreateEmpty() => RemoteRoomState.Empty;

    /// <summary>Applies a full snapshot. Idempotent: applying the same snapshot twice is value-stable.</summary>
    public static RemoteRoomState ApplySnapshot(RemoteRoomState state, RoomSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(snapshot);

        List<QueueItemDto> queue = SortQueue(snapshot.Queue);
        return state with
        {
            Snapshot = snapshot,
            Playback = snapshot.Playback,
            Queue = queue,
            GuestCount = snapshot.GuestCount,
            QueueSequence = snapshot.QueueSequence,
            Downloads = PruneDownloads(state.Downloads, queue),
            YouTubeSongIds = state.YouTubeSongIds,
            Countdown = CountdownFromPlayback(snapshot.Playback, null),
        };
    }

    /// <summary>Applies a contiguous delta; a gap/duplicate returns the same state (caller re-syncs).</summary>
    public static RemoteRoomState ApplyDelta(RemoteRoomState state, QueueDelta delta)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(delta);

        if (state.QueueSequence is not null && !Sync.SyncPolicy.ShouldAcceptDelta(state.QueueSequence, delta.Sequence))
        {
            return state;
        }

        var removed = new HashSet<Guid>(delta.Removed);
        var queue = state.Queue.Where(item => !removed.Contains(item.Id)).ToList();

        foreach (QueueItemDto added in delta.Added)
        {
            if (!queue.Exists(item => item.Id == added.Id))
            {
                queue.Add(added);
            }
        }

        foreach (QueueItemDto updated in delta.Updated)
        {
            int index = queue.FindIndex(item => item.Id == updated.Id);
            if (index >= 0)
            {
                queue[index] = updated;
            }
            else
            {
                queue.Add(updated);
            }
        }

        queue = SortQueue(queue);

        return state with
        {
            Queue = queue,
            QueueSequence = delta.Sequence,
            Downloads = PruneDownloads(state.Downloads, queue),
            Snapshot = state.Snapshot is null
                ? null
                : state.Snapshot with { Queue = queue, QueueSequence = delta.Sequence },
        };
    }

    /// <summary>Applies an authoritative playback projection (position/status/volume/current song).</summary>
    public static RemoteRoomState ApplyPlayback(RemoteRoomState state, PlaybackStateDto playback)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(playback);

        return state with
        {
            Playback = playback,
            Countdown = CountdownFromPlayback(playback, state.Countdown),
            Snapshot = state.Snapshot is null
                ? null
                : state.Snapshot with { Status = playback.Status, Playback = playback },
        };
    }

    /// <summary>
    /// Applies one <c>CountdownTicked</c> push. Ticks for a stale item (the room already advanced)
    /// or after the status left <c>Countdown</c> are ignored; duplicates are value-stable.
    /// </summary>
    public static RemoteRoomState ApplyCountdownTick(RemoteRoomState state, CountdownDto tick)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(tick);

        PlaybackStateDto? playback = state.Playback;
        if (playback?.CurrentQueueItemId is Guid current && current != tick.QueueItemId)
        {
            return state;
        }

        if (playback is not null && playback.Status != PlaybackStatus.Countdown)
        {
            return state;
        }

        int remainingBeats = ClampBeats(tick.RemainingBeats);
        double beatMs = double.IsFinite(tick.BeatMs) && tick.BeatMs > 0
            ? tick.BeatMs
            : DefaultCountdownBeatMs;
        CountdownTickState? previous = state.Countdown;
        bool sameItem = previous?.QueueItemId == tick.QueueItemId;
        int totalBeats = Math.Max(
            1,
            Math.Max(sameItem && previous is not null ? previous.TotalBeats : 0, remainingBeats));
        var next = new CountdownTickState(tick.QueueItemId, remainingBeats, beatMs, totalBeats);

        if (previous is not null
            && previous.QueueItemId == next.QueueItemId
            && previous.RemainingBeats == next.RemainingBeats
            && previous.BeatMs == next.BeatMs
            && previous.TotalBeats == next.TotalBeats)
        {
            return state;
        }

        return state with
        {
            Countdown = next,
            Playback = playback is null
                ? null
                : playback with { CountdownRemainingBeats = remainingBeats },
        };
    }

    /// <summary>Applies the latest participant count from <c>ParticipantJoined</c>/<c>ParticipantLeft</c>.</summary>
    public static RemoteRoomState ApplyGuestCount(RemoteRoomState state, int guestCount)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (state.GuestCount == guestCount)
        {
            return state;
        }

        return state with
        {
            GuestCount = guestCount,
            Snapshot = state.Snapshot is null
                ? null
                : state.Snapshot with { GuestCount = guestCount },
        };
    }

    /// <summary>Replaces one queue row's lifecycle state without consuming a queue sequence.</summary>
    public static RemoteRoomState ApplyQueueItemState(
        RemoteRoomState state,
        Guid queueItemId,
        QueueItemState nextState)
    {
        ArgumentNullException.ThrowIfNull(state);

        var queue = new List<QueueItemDto>(state.Queue.Count);
        foreach (QueueItemDto item in state.Queue)
        {
            queue.Add(item.Id == queueItemId && item.State != nextState
                ? item with { State = nextState }
                : item);
        }

        IReadOnlyDictionary<Guid, QueueDownloadState> downloads = state.Downloads;
        if (nextState == QueueItemState.Ready)
        {
            if (state.Downloads.TryGetValue(queueItemId, out QueueDownloadState? previous))
            {
                var next = new Dictionary<Guid, QueueDownloadState>(state.Downloads)
                {
                    [queueItemId] = previous with
                    {
                        Ready = true,
                        FailureReason = null,
                        Stage = DownloadStage.Completed,
                    },
                };
                downloads = next;
            }
            else
            {
                // A cache hit is enqueued Ready before any progress event exists.
                var next = new Dictionary<Guid, QueueDownloadState>(state.Downloads)
                {
                    [queueItemId] = new QueueDownloadState(
                        DownloadStage.Completed,
                        100.0,
                        0.0,
                        0.0,
                        true,
                        true,
                        null),
                };
                downloads = next;
            }
        }
        else if (nextState == QueueItemState.Failed)
        {
            state.Downloads.TryGetValue(queueItemId, out QueueDownloadState? previous);
            var next = new Dictionary<Guid, QueueDownloadState>(state.Downloads)
            {
                [queueItemId] = new QueueDownloadState(
                    DownloadStage.Failed,
                    previous?.Percent ?? 0.0,
                    previous?.BytesPerSec ?? 0.0,
                    previous?.EtaSec ?? 0.0,
                    false,
                    false,
                    previous?.FailureReason ?? "Download failed."),
            };
            downloads = next;
        }

        return state with
        {
            Queue = queue,
            Downloads = downloads,
            Snapshot = state.Snapshot is null ? null : state.Snapshot with { Queue = queue },
        };
    }

    /// <summary>Applies a live <c>DownloadProgressChanged</c> push.</summary>
    public static RemoteRoomState ApplyDownloadProgress(RemoteRoomState state, DownloadProgressDto progress)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(progress);

        double percent = double.IsFinite(progress.Percent)
            ? Math.Min(100.0, Math.Max(0.0, progress.Percent))
            : 0.0;
        state.Downloads.TryGetValue(progress.QueueItemId, out QueueDownloadState? previous);
        bool completed = progress.Stage == DownloadStage.Completed;
        bool failed = progress.Stage == DownloadStage.Failed;

        var nextDownload = new QueueDownloadState(
            progress.Stage,
            percent,
            double.IsFinite(progress.BytesPerSec) ? progress.BytesPerSec : 0.0,
            double.IsFinite(progress.EtaSec) ? progress.EtaSec : 0.0,
            failed ? false : completed || previous?.Ready == true,
            false,
            failed ? previous?.FailureReason : null);

        var downloads = new Dictionary<Guid, QueueDownloadState>(state.Downloads)
        {
            [progress.QueueItemId] = nextDownload,
        };
        RemoteRoomState nextState = state with
        {
            Downloads = downloads,
            YouTubeSongIds = AddSongId(state.YouTubeSongIds, progress.SongId),
        };

        // A queued/progress push must not downgrade an item the queue already advanced to Playing.
        QueueItemDto? item = nextState.Queue.FirstOrDefault(candidate => candidate.Id == progress.QueueItemId);
        if (item is not null)
        {
            if (completed || failed || item.State == QueueItemState.Queued
                || item.State == QueueItemState.Downloading)
            {
                nextState = ApplyQueueItemState(
                    nextState,
                    progress.QueueItemId,
                    QueueStateForProgress(progress.Stage));
            }
        }

        return nextState;
    }

    /// <summary>Applies <c>SongReady</c>: the file exists and the row can start immediately.</summary>
    public static RemoteRoomState ApplySongReady(RemoteRoomState state, SongReadyDto ready)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(ready);

        state.Downloads.TryGetValue(ready.QueueItemId, out QueueDownloadState? previous);
        var downloads = new Dictionary<Guid, QueueDownloadState>(state.Downloads)
        {
            [ready.QueueItemId] = new QueueDownloadState(
                DownloadStage.Completed,
                100.0,
                previous?.BytesPerSec ?? 0.0,
                0.0,
                true,
                false,
                null),
        };

        RemoteRoomState withDownload = state with
        {
            Downloads = downloads,
            YouTubeSongIds = AddSongId(state.YouTubeSongIds, ready.SongId),
        };

        return ApplyQueueItemState(withDownload, ready.QueueItemId, QueueItemState.Ready);
    }

    /// <summary>Applies <c>DownloadFailed</c>: keeps the reason so the row can show it beside Retry.</summary>
    public static RemoteRoomState ApplyDownloadFailed(RemoteRoomState state, DownloadFailedDto failed)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(failed);

        state.Downloads.TryGetValue(failed.QueueItemId, out QueueDownloadState? previous);
        string reason = string.IsNullOrWhiteSpace(failed.Reason) ? "Download failed." : failed.Reason.Trim();
        var downloads = new Dictionary<Guid, QueueDownloadState>(state.Downloads)
        {
            [failed.QueueItemId] = new QueueDownloadState(
                DownloadStage.Failed,
                previous?.Percent ?? 0.0,
                previous?.BytesPerSec ?? 0.0,
                0.0,
                false,
                false,
                reason),
        };

        RemoteRoomState withDownload = state with
        {
            Downloads = downloads,
            YouTubeSongIds = AddSongId(state.YouTubeSongIds, failed.SongId),
        };

        return ApplyQueueItemState(withDownload, failed.QueueItemId, QueueItemState.Failed);
    }

    private static List<QueueItemDto> SortQueue(IReadOnlyList<QueueItemDto> queue)
        => queue
            .OrderBy(item => item.Position)
            .ThenBy(item => item.Id.ToString(), StringComparer.Ordinal)
            .ToList();

    private static List<Guid> AddSongId(IReadOnlyList<Guid> songIds, Guid songId)
    {
        var result = new List<Guid>(songIds);
        if (!result.Contains(songId))
        {
            result.Add(songId);
        }

        return result;
    }

    private static Dictionary<Guid, QueueDownloadState> PruneDownloads(
        IReadOnlyDictionary<Guid, QueueDownloadState> downloads,
        IReadOnlyList<QueueItemDto> queue)
    {
        var live = new HashSet<Guid>(queue.Select(item => item.Id));
        var next = new Dictionary<Guid, QueueDownloadState>();
        foreach (KeyValuePair<Guid, QueueDownloadState> pair in downloads)
        {
            if (live.Contains(pair.Key))
            {
                next[pair.Key] = pair.Value;
            }
        }

        return next;
    }

    private static CountdownTickState? CountdownFromPlayback(
        PlaybackStateDto playback,
        CountdownTickState? previous)
    {
        if (playback.Status != PlaybackStatus.Countdown || playback.CurrentQueueItemId is not Guid queueItemId)
        {
            return null;
        }

        bool sameItem = previous?.QueueItemId == queueItemId;
        int? raw = playback.CountdownRemainingBeats;
        if (raw is null)
        {
            return sameItem && previous is not null
                ? previous
                : new CountdownTickState(queueItemId, 0, DefaultCountdownBeatMs, 1);
        }

        int remainingBeats = ClampBeats(raw.Value);
        return new CountdownTickState(
            queueItemId,
            remainingBeats,
            sameItem && previous is not null ? previous.BeatMs : DefaultCountdownBeatMs,
            Math.Max(
                1,
                Math.Max(sameItem && previous is not null ? previous.TotalBeats : 0, remainingBeats)));
    }

    private static int ClampBeats(double value)
    {
        if (!double.IsFinite(value))
        {
            return 0;
        }

        return (int)Math.Max(0.0, Math.Min(99.0, Math.Truncate(value)));
    }

    private static QueueItemState QueueStateForProgress(DownloadStage stage) => stage switch
    {
        DownloadStage.Queued => QueueItemState.Queued,
        DownloadStage.Completed => QueueItemState.Ready,
        DownloadStage.Failed => QueueItemState.Failed,
        _ => QueueItemState.Downloading,
    };
}
