using Karaokay.Contracts.Hubs;

namespace Karaokay.Stage.Core.Room;

/// <summary>
/// Local dedup for <c>ReportSongEnded</c>. A queue item is reported once, but a restart or a
/// count-in re-entry re-arms the item so its later end is not suppressed.
/// </summary>
public sealed class EndedReportTracker
{
    private readonly HashSet<Guid> _reported = new();

    /// <summary>Marks an item as reported; false when it was already reported.</summary>
    public bool TryMark(Guid queueItemId) => _reported.Add(queueItemId);

    /// <summary>True when the item has already been reported.</summary>
    public bool Contains(Guid queueItemId) => _reported.Contains(queueItemId);

    /// <summary>Clears every reported item.</summary>
    public void Clear() => _reported.Clear();

    /// <summary>
    /// Observes an authoritative playback projection. A count-in re-entry or a position reset
    /// re-arms the current item so a restarted song's later end is reported.
    /// </summary>
    public void ObservePlayback(PlaybackStateDto playback)
    {
        ArgumentNullException.ThrowIfNull(playback);
        if (playback.CurrentQueueItemId is not Guid queueItemId)
        {
            return;
        }

        if (playback.Status == PlaybackStatus.Countdown || playback.PositionMs <= 0)
        {
            _reported.Remove(queueItemId);
        }
    }
}
