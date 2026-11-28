namespace Karaokay.Api.Features;

/// <summary>
/// Idle thresholds and sweep cadence for <see cref="RoomGarbageCollector"/>
/// (docs/ARCHITECTURE.md §7, Slice 6). A room with no live participants is closed once its last
/// activity is older than the applicable budget; rooms that never had a participant get the shorter
/// budget so abandoned creations cannot pin a code.
/// </summary>
public sealed class RoomLifecycleOptions
{
    /// <summary>Configuration section name.</summary>
    public const string SectionName = "RoomLifecycle";

    /// <summary>Idle minutes before closing a room that has had at least one participant.</summary>
    public int JoinedRoomIdleMinutes { get; set; } = 120;

    /// <summary>Idle minutes before closing a room that never had a participant.</summary>
    public int NeverJoinedRoomIdleMinutes { get; set; } = 30;

    /// <summary>How often the collector sweeps the registry.</summary>
    public int SweepIntervalSeconds { get; set; } = 60;

    /// <summary>Sweep cadence as a <see cref="TimeSpan"/> (one minute when misconfigured).</summary>
    public TimeSpan SweepInterval => SweepIntervalSeconds > 0
        ? TimeSpan.FromSeconds(SweepIntervalSeconds)
        : TimeSpan.FromMinutes(1);
}
