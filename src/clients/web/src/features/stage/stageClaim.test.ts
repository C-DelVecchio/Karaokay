import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import {
  IDLE_STAGE_CLAIM_STATE,
  STAGE_CLAIM_DENIED_MESSAGE,
  STAGE_CLAIM_RETRY_DELAY_MS,
  classifyStageJoinAck,
  createStageClaimRetry,
  isStageAlreadyClaimedError,
  type StageClaimState,
} from './stageClaim';

describe('stage claim state', () => {
  it('treats a successful JoinAck as joined', () => {
    expect(classifyStageJoinAck({ success: true, reason: null })).toBe('joined');
  });

  it('recognizes the StageAlreadyClaimed ack reason', () => {
    expect(classifyStageJoinAck({ success: false, reason: 'StageAlreadyClaimed' }))
      .toBe('already-claimed');
  });

  it('keeps other failed joins as generic failures', () => {
    expect(classifyStageJoinAck({ success: false, reason: 'RoomNotFound' })).toBe('failed');
    expect(classifyStageJoinAck({ success: false, reason: null })).toBe('failed');
  });

  it('recognizes the matching HubError code', () => {
    expect(isStageAlreadyClaimedError({ code: 'StageAlreadyClaimed' })).toBe(true);
    expect(isStageAlreadyClaimedError({ code: 'NotJoined' })).toBe(false);
  });

  it('has stable user-facing copy', () => {
    expect(STAGE_CLAIM_DENIED_MESSAGE).toBe('Another stage is already connected to this room.');
  });
});

describe('stage claim reconnect retry', () => {
  beforeEach(() => {
    vi.useFakeTimers();
  });

  afterEach(() => {
    vi.useRealTimers();
  });

  it('retries a resync denial after 30 s and clears the notice on success', async () => {
    const states: StageClaimState[] = [];
    const retryJoin = vi.fn(async () => true);
    const controller = createStageClaimRetry(retryJoin, (state) => states.push(state));

    controller.denied(true);
    expect(controller.state()).toEqual({ denied: true, retrying: true, attempts: 0 });
    expect(retryJoin).not.toHaveBeenCalled();

    await vi.advanceTimersByTimeAsync(STAGE_CLAIM_RETRY_DELAY_MS - 1);
    expect(retryJoin).not.toHaveBeenCalled();

    await vi.advanceTimersByTimeAsync(1);
    expect(retryJoin).toHaveBeenCalledTimes(1);
    expect(controller.state()).toEqual(IDLE_STAGE_CLAIM_STATE);
    expect(states).toContainEqual({ denied: true, retrying: true, attempts: 1 });
    expect(states.at(-1)).toEqual(IDLE_STAGE_CLAIM_STATE);
  });

  it('keeps the notice after two failed retries and stops scheduling', async () => {
    const retryJoin = vi.fn(async () => false);
    const controller = createStageClaimRetry(retryJoin, () => undefined);

    controller.denied(true);
    await vi.advanceTimersByTimeAsync(STAGE_CLAIM_RETRY_DELAY_MS);
    expect(retryJoin).toHaveBeenCalledTimes(1);
    expect(controller.state()).toEqual({ denied: true, retrying: true, attempts: 1 });

    await vi.advanceTimersByTimeAsync(STAGE_CLAIM_RETRY_DELAY_MS);
    expect(retryJoin).toHaveBeenCalledTimes(2);
    expect(controller.state()).toEqual({ denied: true, retrying: false, attempts: 2 });

    await vi.advanceTimersByTimeAsync(STAGE_CLAIM_RETRY_DELAY_MS * 3);
    expect(retryJoin).toHaveBeenCalledTimes(2);
    expect(controller.state()).toEqual({ denied: true, retrying: false, attempts: 2 });
  });

  it('clears the notice and cancels a queued retry when success is observed out of band', async () => {
    const retryJoin = vi.fn(async () => true);
    const controller = createStageClaimRetry(retryJoin, () => undefined);

    controller.denied(true);
    await vi.advanceTimersByTimeAsync(STAGE_CLAIM_RETRY_DELAY_MS / 2);

    // A reconnect resync can restore membership before the scheduled attempt fires.
    controller.succeeded();

    expect(controller.state()).toEqual(IDLE_STAGE_CLAIM_STATE);
    await vi.advanceTimersByTimeAsync(STAGE_CLAIM_RETRY_DELAY_MS * 3);
    expect(retryJoin).not.toHaveBeenCalled();
    expect(controller.state()).toEqual(IDLE_STAGE_CLAIM_STATE);
  });

  it('cancels a queued retry when the user dismisses the notice', async () => {
    const retryJoin = vi.fn(async () => true);
    const controller = createStageClaimRetry(retryJoin, () => undefined);

    controller.denied(true);
    await vi.advanceTimersByTimeAsync(STAGE_CLAIM_RETRY_DELAY_MS / 2);
    controller.dismiss();

    expect(controller.state()).toEqual(IDLE_STAGE_CLAIM_STATE);
    await vi.advanceTimersByTimeAsync(STAGE_CLAIM_RETRY_DELAY_MS * 3);
    expect(retryJoin).not.toHaveBeenCalled();
    expect(controller.state()).toEqual(IDLE_STAGE_CLAIM_STATE);
  });

  it('ignores an in-flight retry result after dismissal', async () => {
    let resolveRetry: (value: boolean) => void = () => undefined;
    const retryJoin = vi.fn(() => new Promise<boolean>((resolve) => {
      resolveRetry = resolve;
    }));
    const controller = createStageClaimRetry(retryJoin, () => undefined);

    controller.denied(true);
    await vi.advanceTimersByTimeAsync(STAGE_CLAIM_RETRY_DELAY_MS);
    expect(retryJoin).toHaveBeenCalledTimes(1);
    expect(controller.state()).toEqual({ denied: true, retrying: true, attempts: 1 });

    controller.dismiss();
    expect(controller.state()).toEqual(IDLE_STAGE_CLAIM_STATE);

    resolveRetry(true);
    await vi.advanceTimersByTimeAsync(0);
    expect(controller.state()).toEqual(IDLE_STAGE_CLAIM_STATE);

    await vi.advanceTimersByTimeAsync(STAGE_CLAIM_RETRY_DELAY_MS * 2);
    expect(retryJoin).toHaveBeenCalledTimes(1);
  });

  it('handles repeated StageAlreadyClaimed denials without resetting the retry budget', async () => {
    const retryJoin = vi.fn(async () => false);
    const controller = createStageClaimRetry(retryJoin, () => undefined);

    controller.denied(true);
    // A reconnect storm can deliver the HubError and the failed JoinAck, then another denial
    // before the queued retry fires. None of them may reset the attempt count or the countdown.
    controller.denied(true);
    controller.denied(true);
    await vi.advanceTimersByTimeAsync(STAGE_CLAIM_RETRY_DELAY_MS);
    expect(retryJoin).toHaveBeenCalledTimes(1);
    expect(controller.state()).toEqual({ denied: true, retrying: true, attempts: 1 });

    controller.denied(true);
    await vi.advanceTimersByTimeAsync(STAGE_CLAIM_RETRY_DELAY_MS);
    expect(retryJoin).toHaveBeenCalledTimes(2);
    expect(controller.state()).toEqual({ denied: true, retrying: false, attempts: 2 });

    // Exhausted: another reconnect denial keeps the notice but cannot schedule a third attempt.
    controller.denied(true);
    await vi.advanceTimersByTimeAsync(STAGE_CLAIM_RETRY_DELAY_MS * 3);
    expect(retryJoin).toHaveBeenCalledTimes(2);
    expect(controller.state()).toEqual({ denied: true, retrying: false, attempts: 2 });
  });

  it('never retries a fresh page join denial', async () => {
    const retryJoin = vi.fn(async () => true);
    const controller = createStageClaimRetry(retryJoin, () => undefined);

    // The HubError push and the failed JoinAck both report the fresh denial.
    controller.denied(false);
    controller.denied(false);

    expect(controller.state()).toEqual({ denied: true, retrying: false, attempts: 0 });
    await vi.advanceTimersByTimeAsync(STAGE_CLAIM_RETRY_DELAY_MS * 3);
    expect(retryJoin).not.toHaveBeenCalled();
    expect(controller.state()).toEqual({ denied: true, retrying: false, attempts: 0 });
  });
});
