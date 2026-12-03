using Karaokay.Contracts.Hubs;
using Karaokay.Stage.Core.Sync;

namespace Karaokay.Stage.Tests;

/// <summary>Mirrors the essential cases of the web <c>clockSync.test.ts</c>.</summary>
public sealed class ClockSyncTests
{
    private static Pong Pong(double t1, double t2) => new((long)t1, (long)t2);

    [Fact]
    public void ComputeClockSampleUsesTheDocumentedFormula()
    {
        ClockSample? sample = ClockSync.ComputeClockSample(1_000, Pong(1_000, 5_100), 1_100);

        Assert.Equal(new ClockSample(4_050, 100), sample);
    }

    [Fact]
    public void ComputeClockSampleRejectsMismatchedEchoesNonFiniteValuesAndImplausibleRtts()
    {
        Assert.Null(ClockSync.ComputeClockSample(1_000, Pong(999, 5_100), 1_100));
        Assert.Null(ClockSync.ComputeClockSample(1_000, null, 1_100));
        Assert.Null(ClockSync.ComputeClockSample(1_000, Pong(1_000, 5_100), 900));
        Assert.Null(ClockSync.ComputeClockSample(1_000, Pong(1_000, 5_100), 100_000));
    }

    [Fact]
    public void MedianAveragesTheTwoMiddleValuesAndReturnsZeroForEmpty()
    {
        Assert.Equal(35.0, ClockSync.Median([0, 10, 20, 30, 40, 50, 60, 70]));
        Assert.Equal(5.0, ClockSync.Median([5, 1, 9]));
        Assert.Equal(0.0, ClockSync.Median([]));
    }

    [Fact]
    public void FilterReportsZeroUntilTwoSamplesHaveBeenCollected()
    {
        var filter = new ClockOffsetFilter();

        Assert.False(filter.Confident);
        Assert.Equal(0.0, filter.OffsetMs);
        Assert.True(filter.Add(new ClockSample(9_000, 20)));
        Assert.False(filter.Confident);
        Assert.Equal(0.0, filter.OffsetMs);
        filter.Add(new ClockSample(9_100, 20));
        Assert.True(filter.Confident);
        Assert.Equal(9_100.0, filter.OffsetMs);
    }

    [Fact]
    public void FilterIgnoresNullAndStalledSamples()
    {
        var filter = new ClockOffsetFilter();
        filter.Add(new ClockSample(100, 20));

        Assert.False(filter.Add(null));
        Assert.False(filter.Add(new ClockSample(1_750, 3_500)));
        Assert.Equal(1, filter.Count);
        Assert.Equal(0.0, filter.OffsetMs);
    }

    [Fact]
    public void FilterKeepsTheLastEightSamplesAndSelectsTheLowestRtt()
    {
        var filter = new ClockOffsetFilter();
        for (int index = 1; index <= 10; index++)
        {
            filter.Add(new ClockSample(index, index == 8 ? 5 : 20));
        }

        Assert.Equal(ClockSync.SampleCount, filter.Count);
        Assert.Equal([3.0, 4.0, 5.0, 6.0, 7.0, 8.0, 9.0, 10.0], filter.Window.Select(sample => sample.OffsetMs));
        Assert.Equal(8.0, filter.OffsetMs);
    }

    [Fact]
    public void FilterPrefersTheMinimumRttOverAFastButNoisyWindow()
    {
        var filter = new ClockOffsetFilter();
        filter.Add(new ClockSample(1_000, 120));
        filter.Add(new ClockSample(40, 6));
        filter.Add(new ClockSample(2_000, 200));

        Assert.Equal(40.0, filter.OffsetMs);
    }

    [Fact]
    public void ReceiptAnchorOffsetSurvivesAStallAfterTheAnchorWasReceived()
    {
        double anchorServerMs = DateTimeOffset.Parse("2026-11-25T12:00:10.000Z").ToUnixTimeMilliseconds();
        double receivedAtLocalMs = anchorServerMs;

        Assert.Equal(0.0, ClockSync.ReceiptAnchorOffsetMs(anchorServerMs, receivedAtLocalMs));
        Assert.Equal(250.0, ClockSync.ReceiptAnchorOffsetMs(anchorServerMs, receivedAtLocalMs - 250));
        Assert.Null(ClockSync.ReceiptAnchorOffsetMs(double.NaN, receivedAtLocalMs));
    }

    [Fact]
    public async Task SampleOnceComputesAnOffsetFromOneExchange()
    {
        double now = 10_000;
        var sampler = new ClockSyncSampler(new ClockSyncSamplerOptions
        {
            Ping = () =>
            {
                double t1 = now;
                now += 40;
                return Task.FromResult<Pong?>(Pong(t1, t1 + 20 + 250));
            },
            Now = () => now,
        });

        ClockSample? sample = await sampler.SampleOnceAsync();

        Assert.Equal(new ClockSample(250, 40), sample);
    }

    [Fact]
    public async Task SamplerRunsAStartupBurstThenSettlesToTheFiveSecondCadence()
    {
        var scheduler = new ManualDelayScheduler();
        int pings = 0;
        var sampler = new ClockSyncSampler(new ClockSyncSamplerOptions
        {
            Ping = () =>
            {
                pings++;
                return Task.FromResult<Pong?>(Pong(1_000, 1_100));
            },
            Now = () => 1_000,
            Scheduler = scheduler,
        });

        sampler.Start();
        await scheduler.AdvanceAsync(0);
        Assert.Equal(1, pings);

        await scheduler.AdvanceAsync(ClockSync.WarmupSpacingMs - 1);
        Assert.Equal(1, pings);
        await scheduler.AdvanceAsync(1);
        Assert.Equal(2, pings);

        await scheduler.AdvanceAsync(ClockSync.WarmupSpacingMs * (ClockSync.WarmupSamples - 2));
        Assert.Equal(ClockSync.WarmupSamples, pings);
        Assert.Equal(100.0, sampler.OffsetMs);

        await scheduler.AdvanceAsync(ClockSync.IntervalMs - 1);
        Assert.Equal(ClockSync.WarmupSamples, pings);
        await scheduler.AdvanceAsync(1);
        Assert.Equal(ClockSync.WarmupSamples + 1, pings);

        sampler.Stop();
    }

    [Fact]
    public async Task SamplerKeepsTheOffsetUntrustedWhileStallBiasedSamplesAreRejected()
    {
        var scheduler = new ManualDelayScheduler();
        double now = 10_000;
        int pings = 0;
        int changes = 0;
        var sampler = new ClockSyncSampler(new ClockSyncSamplerOptions
        {
            Ping = () =>
            {
                pings++;
                double t1 = now;
                if (pings == 1)
                {
                    now += 3_500;
                    return Task.FromResult<Pong?>(Pong(t1, t1 + 1_750));
                }

                now += 20;
                return Task.FromResult<Pong?>(Pong(t1, t1 + 10 + 40));
            },
            Now = () => now,
            Scheduler = scheduler,
            OnChange = (_, _) => changes++,
        });

        sampler.Start();
        await scheduler.AdvanceAsync(0);

        Assert.Equal(0, sampler.Filter.Count);
        Assert.False(sampler.Confident);
        Assert.Equal(0.0, sampler.OffsetMs);
        Assert.Equal(0, changes);

        await scheduler.AdvanceAsync(ClockSync.WarmupSpacingMs);
        Assert.Equal(1, sampler.Filter.Count);
        Assert.False(sampler.Confident);

        await scheduler.AdvanceAsync(ClockSync.WarmupSpacingMs);
        Assert.Equal(2, sampler.Filter.Count);
        Assert.True(sampler.Confident);
        Assert.Equal(40.0, sampler.OffsetMs);

        sampler.Stop();
    }

    [Fact]
    public async Task SamplerDiscardsAnInFlightSampleAfterStop()
    {
        var scheduler = new ManualDelayScheduler();
        var pending = new TaskCompletionSource<Pong?>(TaskCreationOptions.RunContinuationsAsynchronously);
        int changes = 0;
        var sampler = new ClockSyncSampler(new ClockSyncSamplerOptions
        {
            Ping = () => pending.Task,
            Now = () => 1_000,
            Scheduler = scheduler,
            OnChange = (_, _) => changes++,
        });

        sampler.Start();
        await scheduler.AdvanceAsync(0);
        sampler.Stop();
        pending.SetResult(Pong(1_000, 9_000));

        await ManualDelayScheduler.SpinUntilAsync(() => sampler.Filter.Count == 0, 100);
        Assert.Equal(0, sampler.Filter.Count);
        Assert.Equal(0, changes);
    }

    [Fact]
    public async Task SamplerResumesWhenRestartedWhileAPingIsStillInFlight()
    {
        var scheduler = new ManualDelayScheduler();
        var resolvers = new List<TaskCompletionSource<Pong?>>();
        var sampler = new ClockSyncSampler(new ClockSyncSamplerOptions
        {
            Ping = () =>
            {
                var pending = new TaskCompletionSource<Pong?>(TaskCreationOptions.RunContinuationsAsynchronously);
                resolvers.Add(pending);
                return pending.Task;
            },
            Now = () => 1_000,
            Scheduler = scheduler,
        });

        sampler.Start();
        await scheduler.AdvanceAsync(0);
        Assert.Single(resolvers);

        // A reconnect status flap stops and immediately restarts the sampler.
        sampler.Stop();
        sampler.Start();
        await scheduler.AdvanceAsync(0);
        Assert.Equal(2, resolvers.Count);

        // The pre-stop exchange is stale and must not be installed.
        resolvers[0].SetResult(Pong(1_000, 9_000));
        await Task.Delay(20);
        Assert.Equal(0, sampler.Filter.Count);

        // The post-restart exchange lands normally.
        resolvers[1].SetResult(Pong(1_000, 1_100));
        await ManualDelayScheduler.SpinUntilAsync(() => sampler.Filter.Count == 1);
        Assert.Equal(1, sampler.Filter.Count);

        sampler.Stop();
    }

    [Fact]
    public async Task SamplerBacksOffToTheSteadyCadenceAfterAFailedInvocation()
    {
        var scheduler = new ManualDelayScheduler();
        int pings = 0;
        var sampler = new ClockSyncSampler(new ClockSyncSamplerOptions
        {
            Ping = () =>
            {
                pings++;
                return Task.FromException<Pong?>(new InvalidOperationException("connection down"));
            },
            Now = () => 1_000,
            Scheduler = scheduler,
        });

        sampler.Start();
        await scheduler.AdvanceAsync(0);
        Assert.Equal(1, pings);

        await scheduler.AdvanceAsync(ClockSync.WarmupSpacingMs);
        Assert.Equal(1, pings);

        await scheduler.AdvanceAsync(ClockSync.IntervalMs - ClockSync.WarmupSpacingMs);
        Assert.Equal(2, pings);

        sampler.Stop();
    }

    [Fact]
    public async Task RapidFlapStormRestartsCleanlyAndAcceptsExactlyOneSample()
    {
        var scheduler = new ManualDelayScheduler();
        var resolvers = new List<TaskCompletionSource<Pong?>>();
        var sampler = new ClockSyncSampler(new ClockSyncSamplerOptions
        {
            Ping = () =>
            {
                var pending = new TaskCompletionSource<Pong?>(TaskCreationOptions.RunContinuationsAsynchronously);
                resolvers.Add(pending);
                return pending.Task;
            },
            Now = () => 1_000,
            Scheduler = scheduler,
        });

        sampler.Start();
        await scheduler.AdvanceAsync(0);

        for (int flap = 0; flap < 10; flap++)
        {
            sampler.Stop();
            sampler.Start();
            await scheduler.AdvanceAsync(0);
        }

        Assert.Equal(11, resolvers.Count);

        // Resolve every stale exchange with a wrong offset; only the last generation may install.
        for (int index = 0; index < resolvers.Count - 1; index++)
        {
            resolvers[index].SetResult(Pong(1_000, 9_000));
        }

        resolvers[^1].SetResult(Pong(1_000, 1_100));
        await ManualDelayScheduler.SpinUntilAsync(() => sampler.Filter.Count == 1);

        Assert.Equal(1, sampler.Filter.Count);
        Assert.Equal(100.0, sampler.Filter.BestSample!.Value.OffsetMs);
        Assert.Equal(0.0, sampler.OffsetMs);
        sampler.Stop();
    }
}
