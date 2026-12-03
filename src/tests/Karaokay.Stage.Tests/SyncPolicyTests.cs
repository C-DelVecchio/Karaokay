using Karaokay.Contracts.Hubs;
using Karaokay.Stage.Core.Sync;

namespace Karaokay.Stage.Tests;

/// <summary>Mirrors the web <c>sync.test.ts</c> and the storm/re-sync policy proof.</summary>
public sealed class SyncPolicyTests
{
    [Fact]
    public void AcceptsTheFirstDeltaWhenNoSnapshotSequenceIsKnown()
    {
        Assert.True(SyncPolicy.ShouldAcceptDelta(null, 1));
        Assert.True(SyncPolicy.ShouldAcceptDelta(null, 42));
    }

    [Fact]
    public void AcceptsAContiguousSequence()
    {
        Assert.True(SyncPolicy.ShouldAcceptDelta(0, 1));
        Assert.True(SyncPolicy.ShouldAcceptDelta(5, 6));
        Assert.True(SyncPolicy.ShouldAcceptDelta(999, 1000));
    }

    [Fact]
    public void RejectsGapsDuplicatesAndOutOfOrderDeltas()
    {
        Assert.False(SyncPolicy.ShouldAcceptDelta(5, 7));
        Assert.False(SyncPolicy.ShouldAcceptDelta(5, 100));
        Assert.False(SyncPolicy.ShouldAcceptDelta(5, 5));
        Assert.False(SyncPolicy.ShouldAcceptDelta(5, 4));
    }

    [Fact]
    public void RejoinsAfterAutomaticReconnectOnlyWhenARoomWasJoined()
    {
        Assert.Equal(ReconnectAction.Rejoin, SyncPolicy.DecideReconnectAction(true, StageConnectionStatus.Connected));
        Assert.Equal(ReconnectAction.None, SyncPolicy.DecideReconnectAction(false, StageConnectionStatus.Connected));
        Assert.Equal(ReconnectAction.None, SyncPolicy.DecideReconnectAction(true, StageConnectionStatus.Reconnecting));
        Assert.Equal(ReconnectAction.None, SyncPolicy.DecideReconnectAction(true, StageConnectionStatus.Connecting));
        Assert.Equal(ReconnectAction.None, SyncPolicy.DecideReconnectAction(true, StageConnectionStatus.Disconnected));
        Assert.Equal(ReconnectAction.None, SyncPolicy.DecideReconnectAction(true, StageConnectionStatus.Idle));
    }

    [Fact]
    public void ExactlyOneResyncIsRequiredForEachSequenceGap()
    {
        long? sequence = null;
        int resyncs = 0;

        foreach (long incoming in new long[] { 5, 6, 9, 10, 11 })
        {
            if (!SyncPolicy.ShouldAcceptDelta(sequence, incoming))
            {
                resyncs++;
                // The snapshot re-seeds the sequence; the follow-up deltas are contiguous again.
                sequence = incoming;
            }
            else
            {
                sequence = incoming;
            }
        }

        Assert.Equal(1, resyncs);
        Assert.Equal(11, sequence);
    }

    [Fact]
    public void RapidStatusFlappingProducesExactlyOneResyncPerGap()
    {
        // Simulates a reconnect storm where snapshots re-seed the sequence between two gaps.
        long? sequence = null;
        int resyncs = 0;
        long[] arrivals = [1, 2, 4, 5, 6, 8, 9, 3, 4];

        foreach (long incoming in arrivals)
        {
            if (!SyncPolicy.ShouldAcceptDelta(sequence, incoming))
            {
                resyncs++;
            }

            // Every rejected delta triggers a snapshot; the observed sequence becomes the truth.
            sequence = incoming;
        }

        // Gaps at 4 (skips 3), 8 (skips 7) and 3 (backwards from 9) each produce one resync.
        Assert.Equal(3, resyncs);
    }
}
