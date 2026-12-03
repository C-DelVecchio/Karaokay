namespace Karaokay.Stage.Core.Sync;

/// <summary>
/// Coalesces a burst of triggers into at most one in-flight task, mirroring the web
/// <c>createSingleFlight</c> helper. A reconnect storm can deliver many sequence gaps before the
/// first <c>JoinRoom</c> snapshot returns; without this guard every gap would queue another resync.
/// The next trigger after the in-flight task settles starts a fresh attempt.
/// </summary>
public sealed class SingleFlight
{
    private readonly object _gate = new();
    private Task? _inFlight;

    /// <summary>Runs <paramref name="task"/>, or returns the already-running task.</summary>
    public Task RunAsync(Func<Task> task)
    {
        ArgumentNullException.ThrowIfNull(task);

        TaskCompletionSource completion;
        lock (_gate)
        {
            if (_inFlight is not null)
            {
                return _inFlight;
            }

            completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _inFlight = completion.Task;
        }

        _ = RunCoreAsync(task, completion);
        return completion.Task;
    }

    private async Task RunCoreAsync(Func<Task> task, TaskCompletionSource completion)
    {
        try
        {
            await task().ConfigureAwait(false);
        }
#pragma warning disable CA1031 // A faulted flight must still release the single-flight latch.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            lock (_gate)
            {
                _inFlight = null;
            }

            completion.SetException(ex);
            return;
        }

        lock (_gate)
        {
            _inFlight = null;
        }

        completion.SetResult();
    }
}
