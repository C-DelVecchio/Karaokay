namespace Karaokay.Stage.Core.Sync;

/// <summary>
/// Minimal timer seam so the clock sampler and stage-claim retry state machine can be driven
/// deterministically by tests without real wall-clock waits.
/// </summary>
public interface IDelayScheduler
{
    /// <summary>Schedules <paramref name="action"/> to run once after <paramref name="delay"/>.</summary>
    IDisposable Schedule(TimeSpan delay, Func<Task> action);
}

/// <summary>Production scheduler backed by <see cref="Task.Delay(TimeSpan, CancellationToken)"/>.</summary>
public sealed class TimerDelayScheduler : IDelayScheduler
{
    /// <inheritdoc />
    public IDisposable Schedule(TimeSpan delay, Func<Task> action)
    {
        ArgumentNullException.ThrowIfNull(action);
        var cancellation = new CancellationTokenSource();
        _ = RunAsync(delay, action, cancellation.Token);
        return new Cancellation(cancellation);
    }

    private static async Task RunAsync(TimeSpan delay, Func<Task> action, CancellationToken token)
    {
        try
        {
            if (delay > TimeSpan.Zero)
            {
                await Task.Delay(delay, token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            return;
        }

        if (token.IsCancellationRequested)
        {
            return;
        }

        await action().ConfigureAwait(false);
    }

    private sealed class Cancellation(CancellationTokenSource cancellation) : IDisposable
    {
        private readonly CancellationTokenSource _cancellation = cancellation;

        public void Dispose()
        {
            _cancellation.Cancel();
            _cancellation.Dispose();
        }
    }
}
