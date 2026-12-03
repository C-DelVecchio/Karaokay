using Microsoft.AspNetCore.SignalR.Client;

using Karaokay.Contracts.Hubs;
using Karaokay.Stage.Core.Room;
using Karaokay.Stage.Core.Settings;
using Karaokay.Stage.Core.Sync;

namespace Karaokay.Stage.Core.Room;

/// <summary>
/// Typed SignalR glue for <c>/hubs/stage</c> (docs/ARCHITECTURE.md §4.3/§5.2/§5.3). This is the
/// Android counterpart of the web <c>StageClient</c>: automatic reconnect ladder, snapshot-based
/// rejoin, contiguous queue-delta guard, bounded stage-claim retry, and the Ping/Pong clock filter.
/// </summary>
public sealed class RoomConnectionService : IAsyncDisposable
{
    private static readonly TimeSpan[] ReconnectDelays =
    [
        TimeSpan.FromSeconds(0),
        TimeSpan.FromSeconds(1),
        TimeSpan.FromSeconds(3),
        TimeSpan.FromSeconds(5),
        TimeSpan.FromSeconds(10),
    ];

    private readonly object _gate = new();
    private readonly Func<double> _nowMs;
    private readonly string _displayName;
    private readonly HubConnection _connection;
    private readonly ClockSyncSampler _clockSampler;
    private readonly StageClaimRetryController _claim;
    private readonly SingleFlight _resyncFlight = new();
    private readonly EndedReportTracker _endedReports = new();

    private JoinRequest? _joinOptions;
    private string? _sessionToken;
    private bool _hasJoined;
    private long? _lastQueueSequence;
    private double? _receiptAnchorOffsetMs;
    private double _clockOffsetMs;
    private bool _clockConfident;
    private StageConnectionStatus _status = StageConnectionStatus.Idle;
    private RemoteRoomState _state = RemoteRoomState.Empty;

    /// <summary>Creates a room connection for the configured server.</summary>
    public RoomConnectionService(
        StageSettings settings,
        string displayName = "Karaokay Stage",
        Func<double>? nowMs = null,
        IDelayScheduler? scheduler = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        _displayName = displayName;
        _nowMs = nowMs ?? (() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());

        _connection = new HubConnectionBuilder()
            .WithUrl(settings.StageHubUrl)
            .WithAutomaticReconnect(ReconnectDelays)
            .Build();

        RegisterHandlers();

        _claim = new StageClaimRetryController(
            RetryJoinAsync,
            state => StageClaimChanged?.Invoke(state),
            scheduler);

        _clockSampler = new ClockSyncSampler(new ClockSyncSamplerOptions
        {
            Ping = PingAsync,
            Now = _nowMs,
            Scheduler = scheduler,
            OnChange = (offsetMs, confident) =>
            {
                lock (_gate)
                {
                    _clockOffsetMs = offsetMs;
                    _clockConfident = confident;
                }

                ClockOffsetChanged?.Invoke(offsetMs, confident);
            },
        });
    }

    /// <summary>Current connection lifecycle.</summary>
    public StageConnectionStatus Status
    {
        get
        {
            lock (_gate)
            {
                return _status;
            }
        }
    }

    /// <summary>Hub session token from the last successful <c>JoinAck</c>.</summary>
    public string? SessionToken
    {
        get
        {
            lock (_gate)
            {
                return _sessionToken;
            }
        }
    }

    /// <summary>The latest reducer state.</summary>
    public RemoteRoomState State
    {
        get
        {
            lock (_gate)
            {
                return _state;
            }
        }
    }

    /// <summary>True when this stage currently owns the room.</summary>
    public bool HasJoined
    {
        get
        {
            lock (_gate)
            {
                return _hasJoined;
            }
        }
    }

    /// <summary>Current stage-claim notice state.</summary>
    public StageClaimState ClaimState => _claim.State;

    /// <summary>Raised whenever the connection lifecycle changes.</summary>
    public event Action<StageConnectionStatus>? StatusChanged;

    /// <summary>Raised for every authoritative snapshot (join and every rejoin).</summary>
    public event Action<RoomSnapshot>? SnapshotChanged;

    /// <summary>Raised for every reducer state change.</summary>
    public event Action<RemoteRoomState>? StateChanged;

    /// <summary>Raised for authoritative playback changes (including the snapshot's playback).</summary>
    public event Action<PlaybackStateDto>? PlaybackChanged;

    /// <summary>Raised for each count-in tick.</summary>
    public event Action<CountdownDto>? CountdownTicked;

    /// <summary>Raised for each participant count change.</summary>
    public event Action<int>? GuestCountChanged;

    /// <summary>Raised for structured hub errors that are not stage-claim denials.</summary>
    public event Action<HubErrorDto>? HubError;

    /// <summary>Raised when the room closes.</summary>
    public event Action<string>? RoomClosed;

    /// <summary>Raised when the stage-claim retry state changes.</summary>
    public event Action<StageClaimState>? StageClaimChanged;

    /// <summary>Raised when the clock filter publishes a new offset.</summary>
    public event Action<double, bool>? ClockOffsetChanged;

    /// <summary>
    /// Connects (if needed) and joins the room as the stage. A successful join arms
    /// snapshot-based reconnection and starts the clock sampler.
    /// </summary>
    public async Task<JoinAck> JoinAsync(string roomCode, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(roomCode);

        var request = new JoinRequest(roomCode.Trim().ToUpperInvariant(), _displayName, "stage");
        HubConnection connection = await EnsureStartedAsync(cancellationToken).ConfigureAwait(false);
        JoinAck ack = await connection
            .InvokeAsync<JoinAck>(nameof(IStageHub.JoinRoom), request, cancellationToken)
            .ConfigureAwait(false);

        switch (StageClaimPolicy.Classify(ack))
        {
            case StageJoinOutcome.Joined:
                lock (_gate)
                {
                    _joinOptions = request;
                    _sessionToken = ack.SessionToken;
                    _hasJoined = true;
                }

                _claim.Succeeded();
                StartClockSync();
                break;
            case StageJoinOutcome.AlreadyClaimed:
                _claim.Denied(HasJoined);
                break;
            default:
                break;
        }

        return ack;
    }

    /// <summary>Manually restarts a closed connection and re-joins the remembered room.</summary>
    public async Task RestartAsync(CancellationToken cancellationToken = default)
    {
        await EnsureStartedAsync(cancellationToken).ConfigureAwait(false);
        if (_joinOptions is not null)
        {
            await ResyncAsync().ConfigureAwait(false);
        }
    }

    /// <summary>Performs one clock exchange.</summary>
    public async Task<Pong?> PingAsync()
    {
        HubConnection connection = await EnsureStartedAsync(CancellationToken.None).ConfigureAwait(false);
        double t1 = _nowMs();
        return await connection
            .InvokeAsync<Pong>(nameof(IStageHub.Ping), new PingPayload((long)t1))
            .ConfigureAwait(false);
    }

    /// <summary>Server wall-clock estimate: filtered offset while confident, receipt anchor otherwise.</summary>
    public double ServerNowMs()
    {
        double localNow = _nowMs();
        double offset;
        lock (_gate)
        {
            offset = _clockConfident ? _clockOffsetMs : _receiptAnchorOffsetMs ?? _clockOffsetMs;
        }

        return ClockSync.ServerNowMs(localNow, offset);
    }

    /// <summary>Starts the current song's playback.</summary>
    public Task StartPlaybackAsync(CancellationToken cancellationToken = default)
        => InvokeAsync(nameof(IStageHub.StartPlayback), cancellationToken);

    /// <summary>Pauses playback, preserving position.</summary>
    public Task PausePlaybackAsync(CancellationToken cancellationToken = default)
        => InvokeAsync(nameof(IStageHub.PausePlayback), cancellationToken);

    /// <summary>Resumes playback from the preserved position.</summary>
    public Task ResumePlaybackAsync(CancellationToken cancellationToken = default)
        => InvokeAsync(nameof(IStageHub.ResumePlayback), cancellationToken);

    /// <summary>Skips the current song.</summary>
    public Task SkipSongAsync(CancellationToken cancellationToken = default)
        => InvokeAsync(nameof(IStageHub.SkipSong), cancellationToken);

    /// <summary>Restarts the current song from zero.</summary>
    public Task RestartSongAsync(CancellationToken cancellationToken = default)
        => InvokeAsync(nameof(IStageHub.RestartSong), cancellationToken);

    /// <summary>Sets the guide-vocal bus level; the server clamps to <c>0..1</c>.</summary>
    public Task SetGuideVocalVolumeAsync(double volume, CancellationToken cancellationToken = default)
        => InvokeAsync(nameof(IStageHub.SetGuideVocalVolume), cancellationToken, volume);

    /// <summary>Reports stage audio latency/capabilities.</summary>
    public Task UpdateStageCapabilitiesAsync(
        int audioLatencyEstimateMs,
        CancellationToken cancellationToken = default)
        => InvokeAsync(
            nameof(IStageHub.UpdateStageCapabilities),
            cancellationToken,
            new StageCapabilities(audioLatencyEstimateMs));

    /// <summary>
    /// Reports that the current song ended. Duplicate reports for the same queue item are dropped
    /// locally before reaching the hub (which is also idempotent).
    /// </summary>
    public async Task ReportSongEndedAsync(Guid queueItemId, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            if (!_endedReports.TryMark(queueItemId))
            {
                return;
            }
        }

        await InvokeAsync(nameof(IStageHub.ReportSongEnded), cancellationToken, queueItemId)
            .ConfigureAwait(false);
    }

    /// <summary>Stops the connection and forgets the joined room.</summary>
    public async ValueTask DisposeAsync()
    {
        _claim.Cancel();
        StopClockSync();
        await _connection.DisposeAsync().ConfigureAwait(false);
        lock (_gate)
        {
            _sessionToken = null;
            _joinOptions = null;
            _hasJoined = false;
            _lastQueueSequence = null;
            _endedReports.Clear();
        }

        SetStatus(StageConnectionStatus.Idle);
    }

    private async Task<HubConnection> EnsureStartedAsync(CancellationToken cancellationToken)
    {
        if (_connection.State != HubConnectionState.Disconnected)
        {
            return _connection;
        }

        SetStatus(StageConnectionStatus.Connecting);
        try
        {
            await _connection.StartAsync(cancellationToken).ConfigureAwait(false);
            SetStatus(StageConnectionStatus.Connected);
            return _connection;
        }
#pragma warning disable CA1031 // Surface every start failure to the caller after publishing status.
        catch (Exception)
#pragma warning restore CA1031
        {
            SetStatus(StageConnectionStatus.Disconnected);
            throw;
        }
    }

    private async Task InvokeAsync(
        string method,
        CancellationToken cancellationToken,
        params object?[] args)
    {
        HubConnection connection = await EnsureStartedAsync(cancellationToken).ConfigureAwait(false);
        await connection.InvokeCoreAsync(method, args, cancellationToken).ConfigureAwait(false);
    }

    private void RegisterHandlers()
    {
        _connection.On<RoomSnapshot>(nameof(IStageHubClient.JoinedRoom), OnJoinedRoom);
        _connection.On<QueueDelta>(nameof(IStageHubClient.QueueChanged), OnQueueChanged);
        _connection.On<Guid, QueueItemState>(
            nameof(IStageHubClient.QueueItemStateChanged),
            OnQueueItemStateChanged);
        _connection.On<DownloadProgressDto>(
            nameof(IStageHubClient.DownloadProgressChanged),
            OnDownloadProgressChanged);
        _connection.On<SongReadyDto>(nameof(IStageHubClient.SongReady), OnSongReady);
        _connection.On<DownloadFailedDto>(nameof(IStageHubClient.DownloadFailed), OnDownloadFailed);
        _connection.On<PlaybackStateDto>(nameof(IStageHubClient.PlaybackChanged), OnPlaybackChanged);
        _connection.On<CountdownDto>(nameof(IStageHubClient.CountdownTicked), OnCountdownTicked);
        _connection.On<string, int>(nameof(IStageHubClient.ParticipantJoined), OnParticipantChanged);
        _connection.On<string, int>(nameof(IStageHubClient.ParticipantLeft), OnParticipantChanged);
        _connection.On<HubErrorDto>(nameof(IStageHubClient.HubError), OnHubError);
        _connection.On<string>(nameof(IStageHubClient.RoomClosed), OnRoomClosed);

        _connection.Reconnecting += _ =>
        {
            StopClockSync();
            SetStatus(StageConnectionStatus.Reconnecting);
            return Task.CompletedTask;
        };

        _connection.Reconnected += connectionId =>
        {
            SetStatus(StageConnectionStatus.Connected);
            StartClockSync();
            if (SyncPolicy.DecideReconnectAction(HasJoined, StageConnectionStatus.Connected)
                == ReconnectAction.Rejoin)
            {
                _ = ResyncAsync();
            }

            return Task.CompletedTask;
        };

        _connection.Closed += _ =>
        {
            StopClockSync();
            SetStatus(StageConnectionStatus.Disconnected);
            return Task.CompletedTask;
        };
    }

    private void OnJoinedRoom(RoomSnapshot snapshot)
    {
        RemoteRoomState next;
        lock (_gate)
        {
            _hasJoined = true;
            _lastQueueSequence = snapshot.QueueSequence;
            _receiptAnchorOffsetMs = ClockSync.ReceiptAnchorOffsetMs(
                snapshot.Playback.TimeAnchorUtc.ToUnixTimeMilliseconds(),
                _nowMs());
            _endedReports.ObservePlayback(snapshot.Playback);
            next = RoomStateReducers.ApplySnapshot(_state, snapshot);
            _state = next;
        }

        _claim.Succeeded();
        StartClockSync();
        SnapshotChanged?.Invoke(snapshot);
        RaiseState(next);
        PlaybackChanged?.Invoke(snapshot.Playback);
    }

    private void OnQueueChanged(QueueDelta delta)
    {
        RemoteRoomState next;
        lock (_gate)
        {
            if (!SyncPolicy.ShouldAcceptDelta(_lastQueueSequence, delta.Sequence))
            {
                _ = ResyncAsync();
                return;
            }

            _lastQueueSequence = delta.Sequence;
            next = RoomStateReducers.ApplyDelta(_state, delta);
            _state = next;
        }

        RaiseState(next);
    }

    private void OnQueueItemStateChanged(Guid queueItemId, QueueItemState state)
    {
        RemoteRoomState next;
        lock (_gate)
        {
            next = RoomStateReducers.ApplyQueueItemState(_state, queueItemId, state);
            _state = next;
        }

        RaiseState(next);
    }

    private void OnDownloadProgressChanged(DownloadProgressDto progress)
    {
        RemoteRoomState next;
        lock (_gate)
        {
            next = RoomStateReducers.ApplyDownloadProgress(_state, progress);
            _state = next;
        }

        RaiseState(next);
    }

    private void OnSongReady(SongReadyDto ready)
    {
        RemoteRoomState next;
        lock (_gate)
        {
            next = RoomStateReducers.ApplySongReady(_state, ready);
            _state = next;
        }

        RaiseState(next);
    }

    private void OnDownloadFailed(DownloadFailedDto failed)
    {
        RemoteRoomState next;
        lock (_gate)
        {
            next = RoomStateReducers.ApplyDownloadFailed(_state, failed);
            _state = next;
        }

        RaiseState(next);
    }

    private void OnPlaybackChanged(PlaybackStateDto playback)
    {
        RemoteRoomState next;
        lock (_gate)
        {
            _receiptAnchorOffsetMs = ClockSync.ReceiptAnchorOffsetMs(
                playback.TimeAnchorUtc.ToUnixTimeMilliseconds(),
                _nowMs());
            _endedReports.ObservePlayback(playback);
            next = RoomStateReducers.ApplyPlayback(_state, playback);
            _state = next;
        }

        RaiseState(next);
        PlaybackChanged?.Invoke(playback);
    }

    private void OnCountdownTicked(CountdownDto tick)
    {
        RemoteRoomState next;
        bool accepted;
        lock (_gate)
        {
            RemoteRoomState previous = _state;
            next = RoomStateReducers.ApplyCountdownTick(_state, tick);
            accepted = !ReferenceEquals(next, previous);
            _state = next;
        }

        if (!accepted)
        {
            return;
        }

        RaiseState(next);
        CountdownTicked?.Invoke(tick);
    }

    private void OnParticipantChanged(string displayName, int guestCount)
    {
        RemoteRoomState next;
        lock (_gate)
        {
            next = RoomStateReducers.ApplyGuestCount(_state, guestCount);
            _state = next;
        }

        RaiseState(next);
        GuestCountChanged?.Invoke(guestCount);
    }

    private void OnHubError(HubErrorDto error)
    {
        if (StageClaimPolicy.IsAlreadyClaimed(error))
        {
            _claim.Denied(HasJoined);
        }

        HubError?.Invoke(error);
    }

    private void OnRoomClosed(string reason) => RoomClosed?.Invoke(reason);

    private Task ResyncAsync() => _resyncFlight.RunAsync(ResyncCoreAsync);

    private async Task ResyncCoreAsync()
    {
        if (_joinOptions is null)
        {
            return;
        }

        if (await RetryJoinAsync().ConfigureAwait(false))
        {
            _claim.Succeeded();
            StartClockSync();
        }
    }

    /// <summary>Idempotent rejoin used by both the reconnect path and the stage-claim retry.</summary>
    private async Task<bool> RetryJoinAsync()
    {
        JoinRequest? request;
        lock (_gate)
        {
            request = _joinOptions;
        }

        if (request is null)
        {
            return false;
        }

        try
        {
            HubConnection connection = await EnsureStartedAsync(CancellationToken.None).ConfigureAwait(false);
            JoinAck ack = await connection
                .InvokeAsync<JoinAck>(nameof(IStageHub.JoinRoom), request)
                .ConfigureAwait(false);
            if (ack.Success)
            {
                lock (_gate)
                {
                    _sessionToken = ack.SessionToken;
                }

                return true;
            }

            if (ack.Reason == HubErrorCodes.StageAlreadyClaimed)
            {
                _claim.Denied(true);
            }

            return false;
        }
#pragma warning disable CA1031 // A still-unstable connection retries through SignalR or the next action.
        catch (Exception)
#pragma warning restore CA1031
        {
            return false;
        }
    }

    private void StartClockSync()
    {
        if (HasJoined)
        {
            _clockSampler.Start();
        }
    }

    private void StopClockSync() => _clockSampler.Stop();

    private void RaiseState(RemoteRoomState next) => StateChanged?.Invoke(next);

    private void SetStatus(StageConnectionStatus status)
    {
        bool changed;
        lock (_gate)
        {
            changed = _status != status;
            _status = status;
        }

        if (changed)
        {
            StatusChanged?.Invoke(status);
        }
    }
}
