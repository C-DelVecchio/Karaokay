using Karaokay.Api.Hubs;
using Karaokay.Contracts.Hubs;
using Karaokay.Infrastructure.Persistence;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Karaokay.Api.Features;

/// <summary>
/// Closes idle, participant-less rooms and evicts them from the hot registry
/// (docs/ARCHITECTURE.md §7, Slice 6). The persisted <c>ClosedAtUtc</c> is what lets the filtered
/// unique index release the room's code for a future room.
/// </summary>
/// <remarks>
/// The collector never closes a participant-less room that is still inside its idle budget. It takes
/// each room's command lock and re-checks membership before writing, so a join racing the sweep
/// either wins (participant present, room kept) or finds the room already evicted and retries as
/// <c>RoomNotFound</c>. Playback state alone does not keep a room alive; an empty room is reclaimed
/// even if its persisted status says <c>Playing</c>. The absolute <see cref="RoomLifecycleOptions.MaxRoomAgeHours"/>
/// cap is the exception: past that age a room is closed even while participants are connected
/// (Slice 8). Every close broadcasts <c>RoomClosed</c> to the room group before eviction, so a
/// max-age close is visible to live clients instead of surfacing on their next hub call.
/// </remarks>
public sealed partial class RoomGarbageCollector : BackgroundService
{
    private static readonly TimeSpan DefaultSweepInterval = TimeSpan.FromMinutes(1);

    /// <summary>Reason pushed to live clients when the absolute-age guard closes their room.</summary>
    internal const string MaxAgeClosedReason =
        "This room reached its maximum age and was closed. Create a new room to continue.";

    /// <summary>Reason pushed to any remaining clients when an idle room is reclaimed.</summary>
    internal const string IdleClosedReason =
        "This room was closed after being idle. Create a new room to continue.";

    private readonly RoomRegistry _registry;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly RoomLifecycleOptions _options;
    private readonly IHubContext<StageHub, IStageHubClient> _hub;
    private readonly ILogger<RoomGarbageCollector> _logger;
    private readonly TimeProvider _time;
    private readonly TimeSpan _sweepInterval;

    public RoomGarbageCollector(
        RoomRegistry registry,
        IServiceScopeFactory scopeFactory,
        IOptions<RoomLifecycleOptions> options,
        IHubContext<StageHub, IStageHubClient> hub,
        ILogger<RoomGarbageCollector> logger)
        : this(
            registry,
            scopeFactory,
            options.Value,
            hub,
            logger,
            TimeProvider.System,
            options.Value.SweepInterval)
    {
    }

    /// <summary>Test seam: injects the wall clock and sweep cadence for deterministic GC tests.</summary>
    internal RoomGarbageCollector(
        RoomRegistry registry,
        IServiceScopeFactory scopeFactory,
        RoomLifecycleOptions options,
        IHubContext<StageHub, IStageHubClient> hub,
        ILogger<RoomGarbageCollector> logger,
        TimeProvider timeProvider,
        TimeSpan sweepInterval)
    {
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(scopeFactory);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(hub);
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentNullException.ThrowIfNull(timeProvider);

        _registry = registry;
        _scopeFactory = scopeFactory;
        _options = options;
        _hub = hub;
        _logger = logger;
        _time = timeProvider;
        _sweepInterval = sweepInterval > TimeSpan.Zero ? sweepInterval : DefaultSweepInterval;
    }

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(_sweepInterval);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
            {
                await CollectAsync(stoppingToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Host shutdown.
        }
    }

    /// <summary>
    /// One sweep. Exposed internally so unit/integration tests can drive it with a fake clock.
    /// Returns the number of rooms closed.
    /// </summary>
    internal async Task<int> CollectAsync(CancellationToken cancellationToken)
    {
        var nowUtc = _time.GetUtcNow().UtcDateTime;
        var closed = 0;

        foreach (var code in _registry.ActiveCodes)
        {
            var room = _registry.Find(code);
            if (room is null)
            {
                continue;
            }

            try
            {
                await room.CommandLock.WaitAsync(cancellationToken).ConfigureAwait(false);
                try
                {
                    // The registry may have evicted or replaced it while we waited for the lock.
                    if (!ReferenceEquals(_registry.Find(code), room))
                    {
                        continue;
                    }

                    var pastMaxAge = IsPastMaxAge(room, nowUtc);
                    if (!pastMaxAge && (room.Participants.Count > 0 || !IsIdle(room, nowUtc)))
                    {
                        continue;
                    }

                    await PersistClosedAsync(room, nowUtc, cancellationToken).ConfigureAwait(false);

                    // Tell anyone still attached before the registry forgets the room; otherwise a
                    // max-age close is silent until the client's next hub call. A failed send must
                    // never block collection: the room is already persisted closed, so log and
                    // continue to eviction instead of leaving a poisoned group alive.
                    var reason = pastMaxAge ? MaxAgeClosedReason : IdleClosedReason;
                    try
                    {
                        await _hub.Clients.Group(room.Code)
                            .RoomClosed(reason)
                            .ConfigureAwait(false);
                    }
                    catch (Exception exception)
                    {
                        LogRoomClosedBroadcastFailed(_logger, room.Code, exception);
                    }

                    _registry.Remove(code);
                    closed++;

                    if (pastMaxAge)
                    {
                        LogRoomClosedForMaxAge(_logger, room.Code, room.Id, _options.MaxRoomAgeHours);
                    }
                    else
                    {
                        LogRoomClosed(_logger, room.Code, room.Id);
                    }
                }
                finally
                {
                    room.CommandLock.Release();
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception)
            {
                LogSweepFailed(_logger, room.Code, exception);
            }
        }

        return closed;
    }

    /// <summary>
    /// True once the room has lived past the absolute <see cref="RoomLifecycleOptions.MaxRoomAgeHours"/>
    /// cap (Slice 8). Disabled when the option is non-positive. The cap deliberately ignores
    /// participants and activity: it is the hard bound on leaked or immortal rooms.
    /// </summary>
    internal bool IsPastMaxAge(RoomState room, DateTime nowUtc) =>
        _options.MaxRoomAge is { } maxAge && nowUtc - room.CreatedAtUtc >= maxAge;

    /// <summary>
    /// True when the room has been idle for at least its applicable budget. A room that has never
    /// had a participant uses <see cref="RoomLifecycleOptions.NeverJoinedRoomIdleMinutes"/>.
    /// </summary>
    internal bool IsIdle(RoomState room, DateTime nowUtc)
    {
        var idle = nowUtc - room.LastActivityUtc;
        var budget = TimeSpan.FromMinutes(
            room.HasEverHadParticipant
                ? _options.JoinedRoomIdleMinutes
                : _options.NeverJoinedRoomIdleMinutes);

        return idle >= budget;
    }

    private async Task PersistClosedAsync(
        RoomState room,
        DateTime closedAtUtc,
        CancellationToken cancellationToken)
    {
        await using var scope = _scopeFactory.CreateAsyncScope();
        var database = scope.ServiceProvider.GetService<KaraokayDbContext>();
        if (database is null)
        {
            return;
        }

        var row = await database.Rooms
            .FirstOrDefaultAsync(candidate => candidate.Id == room.Id, cancellationToken)
            .ConfigureAwait(false);

        if (row is null || row.ClosedAtUtc is not null)
        {
            return;
        }

        row.ClosedAtUtc = closedAtUtc;
        await database.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "Closed idle room {RoomCode} ({RoomId}) after the lifecycle sweep")]
    private static partial void LogRoomClosed(ILogger logger, string roomCode, Guid roomId);

    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "Closed room {RoomCode} ({RoomId}) at the absolute {MaxAgeHours} h age cap")]
    private static partial void LogRoomClosedForMaxAge(
        ILogger logger,
        string roomCode,
        Guid roomId,
        int maxAgeHours);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "RoomClosed broadcast failed for room {RoomCode}; evicting it anyway")]
    private static partial void LogRoomClosedBroadcastFailed(
        ILogger logger,
        string roomCode,
        Exception exception);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "Idle-room sweep failed for room {RoomCode}; the room remains live")]
    private static partial void LogSweepFailed(ILogger logger, string roomCode, Exception exception);
}
