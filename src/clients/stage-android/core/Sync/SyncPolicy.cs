namespace Karaokay.Stage.Core.Sync;

/// <summary>Connection lifecycle exposed by the stage room connection.</summary>
public enum StageConnectionStatus
{
    /// <summary>No connection attempt has been made.</summary>
    Idle,

    /// <summary>A connection attempt is in progress.</summary>
    Connecting,

    /// <summary>Connected and able to invoke hub methods.</summary>
    Connected,

    /// <summary>Automatic reconnect is in progress.</summary>
    Reconnecting,

    /// <summary>The connection closed.</summary>
    Disconnected,
}

/// <summary>Action to take after a SignalR reconnect.</summary>
public enum ReconnectAction
{
    /// <summary>Re-join the remembered room for a fresh snapshot.</summary>
    Rejoin,

    /// <summary>Do nothing.</summary>
    None,
}

/// <summary>Pure queue-sequence and reconnect policies (port of <c>sync.ts</c>).</summary>
public static class SyncPolicy
{
    /// <summary>
    /// Per-room <c>QueueDelta.Sequence</c> guard. A gap means the client missed a delta; the caller
    /// must ignore it and re-join for a full snapshot. <c>null</c> means no sequence observed yet.
    /// </summary>
    public static bool ShouldAcceptDelta(long? previousSequence, long nextSequence)
    {
        if (previousSequence is null)
        {
            return true;
        }

        return nextSequence == previousSequence.Value + 1;
    }

    /// <summary>
    /// Once a connection has successfully joined a room, returning to the connected state after an
    /// automatic reconnect requires an idempotent <c>JoinRoom</c> re-sync.
    /// </summary>
    public static ReconnectAction DecideReconnectAction(
        bool hasJoinedRoom,
        StageConnectionStatus status)
        => hasJoinedRoom && status == StageConnectionStatus.Connected
            ? ReconnectAction.Rejoin
            : ReconnectAction.None;
}
