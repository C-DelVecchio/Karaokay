using Karaokay.Contracts.Hubs;
using Karaokay.Stage.Core.Sync;

namespace Karaokay.Stage.Tests;

/// <summary>Tests the bounded StageAlreadyClaimed retry state machine from <c>stageClaim.ts</c>.</summary>
public sealed class StageClaimTests
{
    [Fact]
    public void FreshJoinDenialIsShownWithoutRetrying()
    {
        var scheduler = new ManualDelayScheduler();
        var controller = new StageClaimRetryController(
            () => Task.FromResult(false),
            _ => { },
            scheduler);

        controller.Denied(wasLive: false);

        Assert.True(controller.State.Denied);
        Assert.False(controller.State.Retrying);
        Assert.Equal(0, controller.State.Attempts);
        Assert.Equal(0, scheduler.PendingCount);
    }

    [Fact]
    public async Task ReconnectDenialRetriesTwiceThenStops()
    {
        var scheduler = new ManualDelayScheduler();
        int retries = 0;
        var controller = new StageClaimRetryController(
            () =>
            {
                retries++;
                return Task.FromResult(false);
            },
            _ => { },
            scheduler);

        controller.Denied(wasLive: true);
        Assert.True(controller.State.Denied);
        Assert.True(controller.State.Retrying);
        Assert.Equal(1, scheduler.PendingCount);

        await scheduler.AdvanceAsync(StageClaimPolicy.RetryDelayMs - 1);
        Assert.Equal(0, retries);
        Assert.Equal(1, scheduler.PendingCount);

        await scheduler.AdvanceAsync(1);
        Assert.Equal(1, retries);
        Assert.Equal(1, controller.State.Attempts);
        Assert.Equal(1, scheduler.PendingCount);

        await scheduler.AdvanceAsync(StageClaimPolicy.RetryDelayMs);
        Assert.Equal(2, retries);
        Assert.Equal(2, controller.State.Attempts);
        Assert.False(controller.State.Retrying);
        Assert.Equal(0, scheduler.PendingCount);
    }

    [Fact]
    public async Task SuccessfulRetryClearsTheDenial()
    {
        var scheduler = new ManualDelayScheduler();
        var controller = new StageClaimRetryController(
            () => Task.FromResult(true),
            _ => { },
            scheduler);

        controller.Denied(wasLive: true);
        await scheduler.AdvanceAsync(StageClaimPolicy.RetryDelayMs);

        Assert.False(controller.State.Denied);
        Assert.False(controller.State.Retrying);
        Assert.Equal(0, controller.State.Attempts);
    }

    [Fact]
    public async Task DuplicateDenialDoesNotResetAQueuedRetry()
    {
        var scheduler = new ManualDelayScheduler();
        int retries = 0;
        var controller = new StageClaimRetryController(
            () =>
            {
                retries++;
                return Task.FromResult(false);
            },
            _ => { },
            scheduler);

        controller.Denied(wasLive: true);
        await scheduler.AdvanceAsync(10_000);
        controller.Denied(wasLive: true);
        await scheduler.AdvanceAsync(StageClaimPolicy.RetryDelayMs - 10_000);

        Assert.Equal(1, retries);
    }

    [Fact]
    public async Task DismissCancelsPendingRetries()
    {
        var scheduler = new ManualDelayScheduler();
        int retries = 0;
        var controller = new StageClaimRetryController(
            () =>
            {
                retries++;
                return Task.FromResult(false);
            },
            _ => { },
            scheduler);

        controller.Denied(wasLive: true);
        controller.Dismiss();
        await scheduler.AdvanceAsync(StageClaimPolicy.RetryDelayMs * 3);

        Assert.Equal(0, retries);
        Assert.False(controller.State.Denied);
        Assert.Equal(0, scheduler.PendingCount);
    }

    [Fact]
    public void ClassifiesJoinAcksAndHubErrors()
    {
        Assert.Equal(
            StageJoinOutcome.Joined,
            StageClaimPolicy.Classify(new JoinAck(true, "token", null)));
        Assert.Equal(
            StageJoinOutcome.AlreadyClaimed,
            StageClaimPolicy.Classify(new JoinAck(false, null, HubErrorCodes.StageAlreadyClaimed)));
        Assert.Equal(
            StageJoinOutcome.Failed,
            StageClaimPolicy.Classify(new JoinAck(false, null, HubErrorCodes.RoomNotFound)));
        Assert.True(StageClaimPolicy.IsAlreadyClaimed(
            new HubErrorDto(HubErrorCodes.StageAlreadyClaimed, "denied")));
        Assert.False(StageClaimPolicy.IsAlreadyClaimed(
            new HubErrorDto(HubErrorCodes.RoomNotFound, "missing")));
    }
}
