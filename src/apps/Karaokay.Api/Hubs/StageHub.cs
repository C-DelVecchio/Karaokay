using Karaokay.Api.Features;
using Karaokay.Contracts;
using Karaokay.Contracts.Hubs;
using Karaokay.Infrastructure.MediaIngest;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Options;

namespace Karaokay.Api.Hubs;

/// <summary>
/// The single SignalR stage hub at <c>/hubs/stage</c> (docs/ARCHITECTURE.md §4.3/§5.1). A hub
/// instance is created per invocation, so role/room tracking lives in the singleton
/// <see cref="RoomRegistry"/>, keyed by connection id. Joins are idempotent full-state resyncs.
/// </summary>
public sealed partial class StageHub : Hub<IStageHubClient>, IStageHub
{
    private const int MaxDisplayNameLength = 64;

    private static readonly IReadOnlyList<YouTubeSearchResultDto> EmptySearchResults = [];

    private readonly RoomRegistry _registry;
    private readonly RoomService _rooms;
    private readonly QueueService _queue;
    private readonly PlaybackAuthority _playback;
    private readonly YouTubeIngestionService _youtube;
    private readonly FeatureOptions _features;
    private readonly ILogger<StageHub> _logger;

    public StageHub(
        RoomRegistry registry,
        RoomService rooms,
        QueueService queue,
        PlaybackAuthority playback,
        YouTubeIngestionService youtube,
        IOptions<FeatureOptions> features,
        ILogger<StageHub> logger)
    {
        _registry = registry;
        _rooms = rooms;
        _queue = queue;
        _playback = playback;
        _youtube = youtube;
        _features = features.Value;
        _logger = logger;
    }

    /// <inheritdoc />
    public async Task<JoinAck> JoinRoom(JoinRequest request)
    {
        if (request is null)
        {
            return new JoinAck(false, null, HubErrorCodes.InvalidRequest);
        }

        var code = (request.RoomCode ?? string.Empty).Trim().ToUpperInvariant();
        if (!RoomRegistry.IsValidCode(code))
        {
            return new JoinAck(false, null, HubErrorCodes.InvalidRequest);
        }

        if (!RoomRoles.IsValid(request.Role))
        {
            return new JoinAck(false, null, HubErrorCodes.InvalidRequest);
        }

        var room = _rooms.Find(code);
        if (room is null)
        {
            return new JoinAck(false, null, HubErrorCodes.RoomNotFound);
        }

        await DetachFromPreviousRoomAsync(code).ConfigureAwait(false);

        // Joining mutates room membership and the single stage claim, so it shares the room command
        // lock with queue/playback commands and the idle collector (docs/ARCHITECTURE.md §7, Slice 6).
        await room.CommandLock.WaitAsync(Context.ConnectionAborted).ConfigureAwait(false);
        try
        {
            // The collector may have evicted the room while this join waited for the lock.
            if (!ReferenceEquals(_registry.Find(code), room))
            {
                return new JoinAck(false, null, HubErrorCodes.RoomNotFound);
            }

            var displayName = NormalizeDisplayName(request.DisplayName);
            var role = RoomRoles.Normalize(request.Role);
            var previousParticipant = room.RemoveParticipant(Context.ConnectionId);
            var identityChanged = previousParticipant is not null
                && (!string.Equals(previousParticipant.Role, role, StringComparison.Ordinal)
                    || !string.Equals(previousParticipant.DisplayName, displayName, StringComparison.Ordinal));
            if (identityChanged)
            {
                // Rejoin as a different identity or role: drop the old group subscription before
                // re-evaluating the join. This also covers a denied stage claim, so a former guest
                // connection stops receiving room broadcasts even though it is no longer a member.
                room.Touch(DateTime.UtcNow);
                await Groups.RemoveFromGroupAsync(Context.ConnectionId, room.Code).ConfigureAwait(false);
                await Clients.Group(room.Code)
                    .ParticipantLeft(previousParticipant!.DisplayName, room.GuestCount)
                    .ConfigureAwait(false);
            }

            var sessionToken = Guid.NewGuid();
            var participant = new RoomParticipant(
                Context.ConnectionId,
                displayName,
                role,
                sessionToken.ToString("N"),
                sessionToken);

            if (participant.IsStage && room.HasOtherStage(Context.ConnectionId))
            {
                // One live stage per room. The caller is deliberately NOT registered as a member,
                // receives no room snapshot (it must not render room state), and is not added to the
                // group; a failed JoinAck plus the HubError is the complete denial contract.
                await SendErrorAsync(
                        HubErrorCodes.StageAlreadyClaimed,
                        "Another stage is already connected to this room.")
                    .ConfigureAwait(false);
                LogStageClaimDenied(_logger, room.Code, Context.ConnectionId);
                return new JoinAck(false, null, HubErrorCodes.StageAlreadyClaimed);
            }

            if (participant.IsStage)
            {
                if (!room.TryRegisterStage(participant))
                {
                    // Defensive: HasOtherStage and TryRegisterStage share SyncRoot, so this cannot
                    // fire unless a non-hub caller bypassed the command lock.
                    await SendErrorAsync(
                            HubErrorCodes.StageAlreadyClaimed,
                            "Another stage is already connected to this room.")
                        .ConfigureAwait(false);
                    return new JoinAck(false, null, HubErrorCodes.StageAlreadyClaimed);
                }
            }
            else
            {
                room.UpsertParticipant(participant);
            }

            room.NoteParticipantJoined(DateTime.UtcNow);
            _registry.SetMembership(new ConnectionMembership(room.Code, participant));

            await Groups.AddToGroupAsync(Context.ConnectionId, room.Code).ConfigureAwait(false);

            // Join and rejoin take exactly the same path: always a full snapshot, never delta replay.
            await Clients.Caller.JoinedRoom(_queue.BuildRoomSnapshot(room)).ConfigureAwait(false);
            await Clients.OthersInGroup(room.Code)
                .ParticipantJoined(displayName, room.GuestCount)
                .ConfigureAwait(false);

            LogJoined(_logger, room.Code, Context.ConnectionId, role);
            return new JoinAck(true, participant.SessionToken, null);
        }
        finally
        {
            room.CommandLock.Release();
        }
    }

    /// <inheritdoc />
    public async Task<Pong> Ping(PingPayload payload)
    {
        // Stamp T2 at method entry, before the room lookup: the NTP-style offset estimate must not
        // include server-side registry latency. The room requirement still gates the exchange.
        var receivedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        await RequireRoomAsync().ConfigureAwait(false);
        return new Pong(payload?.T1 ?? 0, receivedAt);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<YouTubeSearchResultDto>> SearchYouTube(string query)
    {
        var (room, _) = await RequireRoomAsync().ConfigureAwait(false);

        if (!_features.EnableYouTubeIngestion)
        {
            await SendErrorAsync(
                    HubErrorCodes.YouTubeDisabled,
                    "YouTube ingestion is disabled on this server.")
                .ConfigureAwait(false);
            return EmptySearchResults;
        }

        try
        {
            var results = await _youtube
                .SearchAsync(query ?? string.Empty, maxResults: 0, Context.ConnectionAborted)
                .ConfigureAwait(false);
            LogSearchCompleted(_logger, room.Code, query ?? string.Empty, results.Count);
            return results;
        }
        catch (YouTubeServiceException exception)
        {
            LogSearchFailed(_logger, room.Code, query ?? string.Empty, exception);
            await SendErrorAsync(HubErrorCodes.InvalidRequest, exception.Message).ConfigureAwait(false);
            return EmptySearchResults;
        }
    }

    /// <inheritdoc />
    public async Task<QueueAck> EnqueueLibrarySong(Guid songId)
    {
        var (room, participant) = await RequireRoomAsync().ConfigureAwait(false);
        var ack = await _queue.EnqueueLibrarySongAsync(room, participant, songId, CancellationToken.None)
            .ConfigureAwait(false);

        if (!ack.Success)
        {
            var message = ack.Reason == HubErrorCodes.QueueFull
                ? "The room queue is full. Try again once a song finishes."
                : "The requested song was not found.";
            await SendErrorAsync(ack.Reason ?? HubErrorCodes.NotFound, message)
                .ConfigureAwait(false);
        }

        return ack;
    }

    /// <inheritdoc />
    public async Task<QueueAck> EnqueueYouTubeSong(YouTubeQueueRequest request)
    {
        var (room, participant) = await RequireRoomAsync().ConfigureAwait(false);

        if (request is null)
        {
            await SendErrorAsync(
                    HubErrorCodes.InvalidRequest,
                    "A YouTube queue request is required.")
                .ConfigureAwait(false);
            throw new HubException("A YouTube queue request is required.");
        }

        if (!_features.EnableYouTubeIngestion)
        {
            await SendErrorAsync(
                    HubErrorCodes.YouTubeDisabled,
                    "YouTube ingestion is disabled on this server.")
                .ConfigureAwait(false);
            return new QueueAck(false, Guid.Empty, HubErrorCodes.YouTubeDisabled);
        }

        if (!VideoIdValidator.IsValid(request.VideoId))
        {
            await SendErrorAsync(
                    HubErrorCodes.InvalidRequest,
                    "A video id must be exactly eleven URL-safe base64 characters.")
                .ConfigureAwait(false);
            return new QueueAck(false, Guid.Empty, HubErrorCodes.InvalidRequest);
        }

        var ack = await _youtube
            .EnqueueAsync(
                room,
                participant.DisplayName,
                participant.SessionTokenId,
                request,
                Context.ConnectionAborted)
            .ConfigureAwait(false);

        if (!ack.Success)
        {
            var message = ack.Reason == HubErrorCodes.QueueFull
                ? "The YouTube download queue is full. Try again once an earlier download finishes."
                : "The YouTube item could not be enqueued.";
            await SendErrorAsync(ack.Reason ?? HubErrorCodes.NotFound, message)
                .ConfigureAwait(false);
        }

        return ack;
    }

    /// <inheritdoc />
    public async Task RemoveQueueItem(Guid queueItemId)
    {
        var (room, _) = await RequireRoomAsync().ConfigureAwait(false);

        // Membership/role checks stay at the hub (above), but the removal and the playback reset it
        // may trigger are playback state, so the single-writer authority owns them (§5.1 rule 6).
        var removed = await EnqueuePlaybackCommandAsync(
                room,
                RoomCommandTypes.RemoveQueueItem,
                queueItemId: queueItemId)
            .ConfigureAwait(false);

        if (!removed)
        {
            await SendErrorAsync(HubErrorCodes.NotFound, "That queue item no longer exists.")
                .ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    public async Task MoveQueueItem(Guid queueItemId, int newPosition)
    {
        var (room, _) = await RequireRoomAsync().ConfigureAwait(false);
        var result = await _queue
            .MoveQueueItemAsync(room, queueItemId, newPosition, CancellationToken.None)
            .ConfigureAwait(false);

        switch (result)
        {
            case QueueMoveResult.NotFound:
                await SendErrorAsync(HubErrorCodes.NotFound, "That queue item no longer exists.")
                    .ConfigureAwait(false);
                break;
            case QueueMoveResult.NotMovable:
                await SendErrorAsync(
                        HubErrorCodes.InvalidRequest,
                        "Only upcoming songs can be reordered.")
                    .ConfigureAwait(false);
                break;
        }
    }

    /// <inheritdoc />
    public async Task StartPlayback()
    {
        var (room, _) = await RequireRoomAsync().ConfigureAwait(false);
        await EnqueuePlaybackCommandAsync(room, RoomCommandTypes.StartPlayback)
            .ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task PausePlayback()
    {
        var (room, _) = await RequireRoomAsync().ConfigureAwait(false);
        await EnqueuePlaybackCommandAsync(room, RoomCommandTypes.PausePlayback)
            .ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task ResumePlayback()
    {
        var (room, _) = await RequireRoomAsync().ConfigureAwait(false);
        await EnqueuePlaybackCommandAsync(room, RoomCommandTypes.ResumePlayback)
            .ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task SkipSong()
    {
        var (room, _) = await RequireRoomAsync().ConfigureAwait(false);
        await EnqueuePlaybackCommandAsync(room, RoomCommandTypes.SkipSong).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task RestartSong()
    {
        var (room, _) = await RequireRoomAsync().ConfigureAwait(false);
        await EnqueuePlaybackCommandAsync(room, RoomCommandTypes.RestartSong)
            .ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task ReportSongEnded(Guid queueItemId)
    {
        var (room, _) = await RequireStageAsync().ConfigureAwait(false);

        // Idempotent by construction: anything but the current item is silently ignored so a
        // duplicate stage report and the duration watchdog can never double-advance (§5.1 rule 1).
        await EnqueuePlaybackCommandAsync(
                room,
                RoomCommandTypes.ReportSongEnded,
                queueItemId: queueItemId)
            .ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task SetGuideVocalVolume(double volume)
    {
        var (room, _) = await RequireRoomAsync().ConfigureAwait(false);
        await EnqueuePlaybackCommandAsync(
                room,
                RoomCommandTypes.SetGuideVocalVolume,
                volume: volume)
            .ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task UpdateStageCapabilities(StageCapabilities caps)
    {
        var (room, _) = await RequireStageAsync().ConfigureAwait(false);

        if (caps is null)
        {
            await SendErrorAsync(
                    HubErrorCodes.InvalidRequest,
                    "Stage capabilities are required.")
                .ConfigureAwait(false);
            throw new HubException("Stage capabilities are required.");
        }

        lock (room.SyncRoot)
        {
            room.StageCapabilities = caps;
        }

        LogCapabilities(_logger, room.Code, caps.AudioLatencyEstimateMs);
    }

    /// <inheritdoc />
    public override async Task OnDisconnectedAsync(Exception? exception)
    {
        var membership = _registry.RemoveMembership(Context.ConnectionId);
        if (membership is not null)
        {
            var room = _registry.Find(membership.RoomCode);
            var left = room?.RemoveParticipant(Context.ConnectionId);
            if (room is not null && left is not null)
            {
                // Removing the stage participant also frees the room's stage claim; the next stage
                // join succeeds. Disconnect counts as activity for the idle collector.
                room.Touch(DateTime.UtcNow);
                await Clients.Group(room.Code)
                    .ParticipantLeft(left.DisplayName, room.GuestCount)
                    .ConfigureAwait(false);
                LogLeft(_logger, room.Code, left.DisplayName);
            }
        }

        await base.OnDisconnectedAsync(exception).ConfigureAwait(false);
    }

    private async Task<(RoomState Room, RoomParticipant Participant)> RequireRoomAsync()
    {
        var membership = _registry.FindMembership(Context.ConnectionId);
        var room = membership is null ? null : _registry.Find(membership.RoomCode);
        if (membership is null || room is null)
        {
            await SendErrorAsync(HubErrorCodes.NotJoined, "Join a room before invoking room commands.")
                .ConfigureAwait(false);
            throw new HubException("Join a room before invoking room commands.");
        }

        return (room, membership.Participant);
    }

    private async Task<(RoomState Room, RoomParticipant Participant)> RequireStageAsync()
    {
        var (room, participant) = await RequireRoomAsync().ConfigureAwait(false);
        if (!participant.IsStage)
        {
            await SendErrorAsync(
                    HubErrorCodes.ForbiddenRole,
                    "This operation is only available to the stage.")
                .ConfigureAwait(false);
            throw new HubException("This operation is only available to the stage.");
        }

        return (room, participant);
    }

    private Task SendErrorAsync(string code, string message) =>
        Clients.Caller.HubError(new HubErrorDto(code, message));

    /// <summary>
    /// Hands a playback transition to the single-writer <see cref="PlaybackAuthority"/> (§5.1
    /// rule 6) and waits until it has been persisted and broadcast, so the invoking client's next
    /// snapshot already reflects the transition. The result is the command outcome (used by removal
    /// to surface <c>NotFound</c>). Enqueue/move keep their direct serialized path in
    /// <see cref="QueueService"/>; removal is authority-owned because deleting the current item
    /// resets playback.
    /// </summary>
    private Task<bool> EnqueuePlaybackCommandAsync(
        RoomState room,
        string type,
        Guid? queueItemId = null,
        double? volume = null) =>
        _playback.EnqueueAsync(
            new RoomCommand
            {
                Type = type,
                RoomCode = room.Code,
                ConnectionId = Context.ConnectionId,
                QueueItemId = queueItemId,
                Volume = volume,
            },
            CancellationToken.None);

    private async Task DetachFromPreviousRoomAsync(string newCode)
    {
        var previous = _registry.RemoveMembership(Context.ConnectionId);
        if (previous is null || string.Equals(previous.RoomCode, newCode, StringComparison.Ordinal))
        {
            return;
        }

        var previousRoom = _registry.Find(previous.RoomCode);
        var left = previousRoom?.RemoveParticipant(Context.ConnectionId);
        if (previousRoom is not null && left is not null)
        {
            previousRoom.Touch(DateTime.UtcNow);
            await Groups.RemoveFromGroupAsync(Context.ConnectionId, previousRoom.Code).ConfigureAwait(false);
            await Clients.Group(previousRoom.Code)
                .ParticipantLeft(left.DisplayName, previousRoom.GuestCount)
                .ConfigureAwait(false);
        }
    }

    private static string NormalizeDisplayName(string? displayName)
    {
        var trimmed = displayName?.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return "Guest";
        }

        return trimmed.Length <= MaxDisplayNameLength
            ? trimmed
            : trimmed[..MaxDisplayNameLength];
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Connection {ConnectionId} joined room {RoomCode} as {Role}")]
    private static partial void LogJoined(ILogger logger, string roomCode, string connectionId, string role);

    [LoggerMessage(Level = LogLevel.Information, Message = "Room {RoomCode} denied stage join for connection {ConnectionId}: another stage is live")]
    private static partial void LogStageClaimDenied(ILogger logger, string roomCode, string connectionId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Room {RoomCode} YouTube search for '{Query}' returned {Count} result(s)")]
    private static partial void LogSearchCompleted(ILogger logger, string roomCode, string query, int count);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Room {RoomCode} YouTube search for '{Query}' failed")]
    private static partial void LogSearchFailed(ILogger logger, string roomCode, string query, Exception exception);

    [LoggerMessage(Level = LogLevel.Information, Message = "Room {RoomCode} stage latency estimate is {LatencyMs} ms")]
    private static partial void LogCapabilities(ILogger logger, string roomCode, int latencyMs);

    [LoggerMessage(Level = LogLevel.Information, Message = "Participant {DisplayName} left room {RoomCode}")]
    private static partial void LogLeft(ILogger logger, string roomCode, string displayName);
}
