using Karaokay.Stage.Core.Sync;

namespace Karaokay.Stage.Tests;

/// <summary>Tests the single-flight resync latch (Slice 8 audit S3).</summary>
public sealed class SingleFlightTests
{
    [Fact]
    public async Task ConcurrentTriggersShareOneInFlightTask()
    {
        var flight = new SingleFlight();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int starts = 0;

        Task Work()
        {
            Interlocked.Increment(ref starts);
            return gate.Task;
        }

        Task first = flight.RunAsync(Work);
        Task second = flight.RunAsync(Work);

        Assert.Same(first, second);
        Assert.Equal(1, Volatile.Read(ref starts));

        gate.SetResult();
        await first;
        await second;
    }

    [Fact]
    public async Task SynchronouslyCompletedTaskDoesNotStickTheLatch()
    {
        var flight = new SingleFlight();
        int starts = 0;

        Task Work()
        {
            Interlocked.Increment(ref starts);
            return Task.CompletedTask;
        }

        await flight.RunAsync(Work);
        await flight.RunAsync(Work);

        Assert.Equal(2, Volatile.Read(ref starts));
    }

    [Fact]
    public async Task FaultedFlightClearsForTheNextTrigger()
    {
        var flight = new SingleFlight();
        int starts = 0;

        Task Work()
        {
            int attempt = Interlocked.Increment(ref starts);
            return attempt == 1
                ? Task.FromException(new InvalidOperationException("boom"))
                : Task.CompletedTask;
        }

        await Assert.ThrowsAsync<InvalidOperationException>(() => flight.RunAsync(Work));
        await flight.RunAsync(Work);

        Assert.Equal(2, Volatile.Read(ref starts));
    }
}
