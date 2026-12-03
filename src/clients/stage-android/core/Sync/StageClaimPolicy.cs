using Karaokay.Contracts.Hubs;

namespace Karaokay.Stage.Core.Sync;

/// <summary>Outcome of a stage join attempt.</summary>
public enum StageJoinOutcome
{
    /// <summary>The stage owns the room.</summary>
    Joined,

    /// <summary>Another live stage owns the room.</summary>
    AlreadyClaimed,

    /// <summary>The join failed for another reason.</summary>
    Failed,
}

/// <summary>Stage join classification and bounded reconnect-denial recovery.</summary>
public static class StageClaimPolicy
{
    /// <summary>User-visible denial message.</summary>
    public const string DeniedMessage = "Another stage is already connected to this room.";

    /// <summary>Delay between reconnect-denial retries.</summary>
    public const int RetryDelayMs = 30_000;

    /// <summary>Maximum automatic reconnect-denial retries.</summary>
    public const int MaxRetries = 2;

    /// <summary>Classifies a JoinAck.</summary>
    public static StageJoinOutcome Classify(JoinAck ack)
    {
        ArgumentNullException.ThrowIfNull(ack);
        if (ack.Success)
        {
            return StageJoinOutcome.Joined;
        }

        return ack.Reason == HubErrorCodes.StageAlreadyClaimed
            ? StageJoinOutcome.AlreadyClaimed
            : StageJoinOutcome.Failed;
    }

    /// <summary>True when a hub error is the stage-claim denial.</summary>
    public static bool IsAlreadyClaimed(HubErrorDto error)
    {
        ArgumentNullException.ThrowIfNull(error);
        return error.Code == HubErrorCodes.StageAlreadyClaimed;
    }
}

/// <summary>Observable retry state for the stage claim notice.</summary>
public sealed record StageClaimState(bool Denied, bool Retrying, int Attempts)
{
    /// <summary>The idle state.</summary>
    public static readonly StageClaimState Idle = new(false, false, 0);
}

/// <summary>
/// Reconnect-denial recovery (port of <c>stageClaim.ts</c>). A stage that drops and reconnects gets
/// a new connection id; for roughly 30 s the server may still see its previous connection as the
/// room's live stage and deny the rejoin. A resync denial is retried twice, ~30 s apart. A fresh
/// page join is never retried: a genuine second stage should just see the notice.
/// </summary>
public sealed class StageClaimRetryController
{
    private readonly Func<Task<bool>> _retryJoin;
    private readonly Action<StageClaimState> _onChange;
    private readonly IDelayScheduler _scheduler;

    private StageClaimState _state = StageClaimState.Idle;
    private IDisposable? _timer;
    private int _generation;
    private bool _retryInFlight;

    /// <summary>Creates a controller that retries through <paramref name="retryJoin"/>.</summary>
    public StageClaimRetryController(
        Func<Task<bool>> retryJoin,
        Action<StageClaimState> onChange,
        IDelayScheduler? scheduler = null)
    {
        _retryJoin = retryJoin ?? throw new ArgumentNullException(nameof(retryJoin));
        _onChange = onChange ?? throw new ArgumentNullException(nameof(onChange));
        _scheduler = scheduler ?? new TimerDelayScheduler();
    }

    /// <summary>The current state snapshot.</summary>
    public StageClaimState State => _state;

    /// <summary>A denial arrived. <paramref name="wasLive"/> means this stage had already joined.</summary>
    public void Denied(bool wasLive)
    {
        if (_retryInFlight)
        {
            // The retry's JoinAck completion owns the next transition; ignore the matching HubError.
            return;
        }

        if (!wasLive && _state.Attempts == 0)
        {
            // Fresh page join: never auto-retry, and tolerate the HubError + failed JoinAck pair.
            Publish(new StageClaimState(true, false, 0));
            return;
        }

        if (_state.Denied && _timer is not null)
        {
            // A retry is already queued; the duplicate HubError must not reset its countdown.
            return;
        }

        // Show the retrying state for the whole backoff, not just the in-flight attempt.
        Publish(new StageClaimState(true, true, _state.Attempts));
        Schedule();
    }

    /// <summary>The room membership was (re)established; clear the notice and cancel retries.</summary>
    public void Succeeded()
    {
        Stop();
        Publish(StageClaimState.Idle);
    }

    /// <summary>User dismissed the notice; cancel pending retries without retrying again.</summary>
    public void Dismiss()
    {
        Stop();
        Publish(StageClaimState.Idle);
    }

    /// <summary>Cleanup; cancels timers without publishing another state.</summary>
    public void Cancel() => Stop();

    private void Publish(StageClaimState next)
    {
        _state = next;
        _onChange(next);
    }

    private void Stop()
    {
        _generation++;
        _timer?.Dispose();
        _timer = null;
        _retryInFlight = false;
    }

    private void Schedule()
    {
        _timer?.Dispose();
        if (_state.Attempts >= StageClaimPolicy.MaxRetries)
        {
            Publish(new StageClaimState(true, false, _state.Attempts));
            return;
        }

        _timer = _scheduler.Schedule(
            TimeSpan.FromMilliseconds(StageClaimPolicy.RetryDelayMs),
            RunAttemptAsync);
    }

    private async Task RunAttemptAsync()
    {
        _timer = null;
        if (!_state.Denied)
        {
            return;
        }

        int attempt = _state.Attempts + 1;
        int attemptGeneration = _generation;
        _retryInFlight = true;
        Publish(new StageClaimState(true, true, attempt));

        bool joined;
        try
        {
            joined = await _retryJoin().ConfigureAwait(false);
        }
#pragma warning disable CA1031 // A failed retry is a normal denial path.
        catch (Exception)
#pragma warning restore CA1031
        {
            joined = false;
        }

        _retryInFlight = false;

        if (attemptGeneration != _generation)
        {
            // Dismissed, cancelled, or succeeded while the attempt was in flight.
            return;
        }

        if (joined)
        {
            Succeeded();
            return;
        }

        if (attempt < StageClaimPolicy.MaxRetries)
        {
            Schedule();
            return;
        }

        Publish(new StageClaimState(true, false, attempt));
    }
}
