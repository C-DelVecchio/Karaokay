import { describe, expect, it, vi } from 'vitest';
import { createSingleFlight, decideReconnectAction, shouldAcceptDelta } from './sync';

describe('shouldAcceptDelta', () => {
  it('accepts the first delta when no snapshot sequence is known', () => {
    expect(shouldAcceptDelta(null, 1)).toBe(true);
    expect(shouldAcceptDelta(null, 42)).toBe(true);
  });

  it('accepts a contiguous sequence', () => {
    expect(shouldAcceptDelta(0, 1)).toBe(true);
    expect(shouldAcceptDelta(5, 6)).toBe(true);
    expect(shouldAcceptDelta(999, 1000)).toBe(true);
  });

  it('rejects a gap so the caller re-syncs from a snapshot', () => {
    expect(shouldAcceptDelta(5, 7)).toBe(false);
    expect(shouldAcceptDelta(5, 100)).toBe(false);
  });

  it('rejects duplicates and out-of-order deltas', () => {
    expect(shouldAcceptDelta(5, 5)).toBe(false);
    expect(shouldAcceptDelta(5, 4)).toBe(false);
  });
});

describe('createSingleFlight', () => {
  it('coalesces a rapid sequence-gap burst into exactly one pending resync', async () => {
    let release: () => void = () => undefined;
    const run = vi.fn(() => new Promise<void>((resolve) => {
      release = resolve;
    }));
    const requestResync = createSingleFlight(run);

    // A storm delivers out-of-sequence deltas faster than the first JoinRoom can return.
    let lastSequence = 5;
    for (const sequence of [7, 9, 12, 3, 100, 101, 4]) {
      if (!shouldAcceptDelta(lastSequence, sequence)) {
        void requestResync();
      } else {
        lastSequence = sequence;
      }
    }

    expect(run).toHaveBeenCalledTimes(1);

    // A later gap after the in-flight resync settles starts a fresh attempt.
    release();
    await Promise.resolve();
    await Promise.resolve();
    void requestResync();
    expect(run).toHaveBeenCalledTimes(2);
  });

  it('shares the in-flight promise instead of running a second resync', async () => {
    let release: () => void = () => undefined;
    const run = vi.fn(() => new Promise<void>((resolve) => {
      release = resolve;
    }));
    const requestResync = createSingleFlight(run);

    const first = requestResync();
    const second = requestResync();

    expect(first).toBe(second);
    expect(run).toHaveBeenCalledTimes(1);
    release();
    await first;
  });
});

describe('decideReconnectAction', () => {
  it('re-joins after automatic reconnect when a room was joined', () => {
    expect(decideReconnectAction(true, 'connected')).toBe('rejoin');
  });

  it('does nothing without a joined room', () => {
    expect(decideReconnectAction(false, 'connected')).toBe('none');
  });

  it('waits for the connected state before re-joining', () => {
    expect(decideReconnectAction(true, 'reconnecting')).toBe('none');
    expect(decideReconnectAction(true, 'connecting')).toBe('none');
    expect(decideReconnectAction(true, 'disconnected')).toBe('none');
    expect(decideReconnectAction(true, 'idle')).toBe('none');
  });
});
