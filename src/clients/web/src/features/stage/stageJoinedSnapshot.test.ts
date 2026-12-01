import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { PlaybackStatus } from '../../lib/signalr/protocol';
import type { RoomSnapshot } from '../../lib/signalr/protocol';
import { createEmptyRoomState, type RemoteRoomState } from '../../lib/signalr/roomState';
import {
  IDLE_STAGE_CLAIM_STATE,
  STAGE_CLAIM_RETRY_DELAY_MS,
  createStageClaimRetry,
  type StageClaimState,
} from './stageClaim';
import { applyStageJoinedSnapshot } from './stageJoinedSnapshot';

const snapshot: RoomSnapshot = {
  roomCode: 'ABCD',
  status: PlaybackStatus.Idle,
  playback: {
    status: PlaybackStatus.Idle,
    currentQueueItemId: null,
    currentSong: null,
    positionMs: 0,
    timeAnchorUtc: '2026-01-01T00:00:00.000Z',
    guideVocalVolume: 0.6,
    countdownRemainingBeats: null,
  },
  queue: [],
  guestCount: 0,
  queueSequence: 1,
};

function createHarness() {
  const states: StageClaimState[] = [];
  const retryJoin = vi.fn(async () => true);
  const controller = createStageClaimRetry(retryJoin, (state) => states.push(state));
  const setLive = vi.fn();
  const applied: RemoteRoomState[] = [];
  const setRoom = vi.fn((updater: (current: RemoteRoomState) => RemoteRoomState) => {
    applied.push(updater(createEmptyRoomState()));
  });
  const notePlaybackAnchor = vi.fn();

  const apply = () => applyStageJoinedSnapshot(snapshot, {
    claim: () => controller,
    isDisposed: () => false,
    notePlaybackAnchor,
    setLive,
    setRoom,
  });

  return { controller, states, retryJoin, setLive, setRoom, applied, notePlaybackAnchor, apply };
}

describe('applyStageJoinedSnapshot', () => {
  beforeEach(() => {
    vi.useFakeTimers();
  });

  afterEach(() => {
    vi.useRealTimers();
  });

  it('recovers a reconnect denial to live and cancels the queued retry', async () => {
    const harness = createHarness();

    // A resync denial marks the stage offline and queues a retry.
    harness.controller.denied(true);
    expect(harness.controller.state()).toEqual({ denied: true, retrying: true, attempts: 0 });

    // The old claim expires; the next JoinRoom pushes a snapshot before its JoinAck.
    harness.apply();

    expect(harness.setLive).toHaveBeenCalledTimes(1);
    expect(harness.setRoom).toHaveBeenCalledTimes(1);
    expect(harness.applied.at(-1)?.snapshot?.roomCode).toBe('ABCD');
    expect(harness.controller.state()).toEqual(IDLE_STAGE_CLAIM_STATE);
    expect(harness.states.at(-1)).toEqual(IDLE_STAGE_CLAIM_STATE);

    // The success hook stops the scheduled retry rather than waiting for it to fire.
    await vi.advanceTimersByTimeAsync(STAGE_CLAIM_RETRY_DELAY_MS * 3);
    expect(harness.retryJoin).not.toHaveBeenCalled();
  });

  it('keeps a genuine fresh denial offline and still schedules its retry behaviour', async () => {
    const harness = createHarness();

    // A first-time page join is never a reconnect: the controller shows the notice but must not
    // auto-retry. A stale/defensive snapshot must not resurrect the room.
    harness.controller.denied(false);
    harness.apply();

    expect(harness.setLive).not.toHaveBeenCalled();
    expect(harness.setRoom).not.toHaveBeenCalled();
    expect(harness.notePlaybackAnchor).toHaveBeenCalledTimes(1);
    expect(harness.controller.state()).toEqual({ denied: true, retrying: false, attempts: 0 });

    await vi.advanceTimersByTimeAsync(STAGE_CLAIM_RETRY_DELAY_MS * 3);
    expect(harness.retryJoin).not.toHaveBeenCalled();
    expect(harness.controller.state()).toEqual({ denied: true, retrying: false, attempts: 0 });
  });

  it('recovers to live on a later resync success after the notice was dismissed', async () => {
    const harness = createHarness();

    harness.controller.denied(true);
    harness.controller.dismiss();
    expect(harness.controller.state()).toEqual(IDLE_STAGE_CLAIM_STATE);

    // Dismissal only stops the retry controller. A transport reconnect can still resync later.
    harness.apply();

    expect(harness.setLive).toHaveBeenCalledTimes(1);
    expect(harness.setRoom).toHaveBeenCalledTimes(1);
    expect(harness.applied.at(-1)?.snapshot?.roomCode).toBe('ABCD');
    expect(harness.controller.state()).toEqual(IDLE_STAGE_CLAIM_STATE);
  });

  it('ignores a snapshot after the retry controller exhausted its attempts', async () => {
    const harness = createHarness();
    harness.retryJoin.mockResolvedValue(false);

    harness.controller.denied(true);
    await vi.advanceTimersByTimeAsync(STAGE_CLAIM_RETRY_DELAY_MS * 2);
    expect(harness.controller.state()).toEqual({ denied: true, retrying: false, attempts: 2 });

    // With no retry in flight this is indistinguishable from a fresh denial: keep the notice.
    harness.apply();
    expect(harness.setLive).not.toHaveBeenCalled();
    expect(harness.setRoom).not.toHaveBeenCalled();
  });
});
