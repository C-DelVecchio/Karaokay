using Karaokay.Stage.Core.Sync;

namespace Karaokay.Stage.Tests;

/// <summary>
/// Deterministic <see cref="IDelayScheduler"/> for clock-sampler and stage-claim tests. Scheduled
/// actions run when the clock is advanced, not in real time.
/// </summary>
internal sealed class ManualDelayScheduler : IDelayScheduler
{
    private sealed class Entry
    {
        public double DueMs;
        public required Func<Task> Action;
        public bool Cancelled;
    }

    private readonly List<Entry> _entries = new();
    private double _nowMs;

    /// <summary>Current logical time.</summary>
    public double NowMs => _nowMs;

    /// <summary>Number of live scheduled actions.</summary>
    public int PendingCount
    {
        get
        {
            _entries.RemoveAll(entry => entry.Cancelled);
            return _entries.Count;
        }
    }

    /// <inheritdoc />
    public IDisposable Schedule(TimeSpan delay, Func<Task> action)
    {
        ArgumentNullException.ThrowIfNull(action);
        var entry = new Entry
        {
            DueMs = _nowMs + delay.TotalMilliseconds,
            Action = action,
        };
        _entries.Add(entry);
        return new Subscription(entry);
    }

    /// <summary>Runs every action due within <paramref name="milliseconds"/> of the logical clock.</summary>
    public async Task AdvanceAsync(double milliseconds)
    {
        double target = _nowMs + milliseconds;
        while (true)
        {
            Entry? next = null;
            foreach (Entry entry in _entries)
            {
                if (entry.Cancelled || entry.DueMs > target)
                {
                    continue;
                }

                if (next is null || entry.DueMs < next.DueMs)
                {
                    next = entry;
                }
            }

            if (next is null)
            {
                break;
            }

            _entries.Remove(next);
            if (next.DueMs > _nowMs)
            {
                _nowMs = next.DueMs;
            }

            // Start the action without awaiting a pending ping/retry; the tests advance the logical
            // clock and resolve those completions explicitly.
            _ = next.Action();
            await Task.Yield();
        }

        _nowMs = target;
    }

    /// <summary>Polls a predicate until it is true or the timeout expires (for in-flight completions).</summary>
    public static async Task SpinUntilAsync(Func<bool> predicate, int timeoutMs = 2_000)
    {
        ArgumentNullException.ThrowIfNull(predicate);
        long deadline = Environment.TickCount64 + timeoutMs;
        while (!predicate())
        {
            if (Environment.TickCount64 > deadline)
            {
                throw new TimeoutException("Condition was not met before the test timeout.");
            }

            await Task.Delay(5);
        }
    }

    private sealed class Subscription(Entry entry) : IDisposable
    {
        private readonly Entry _entry = entry;

        public void Dispose() => _entry.Cancelled = true;
    }
}
