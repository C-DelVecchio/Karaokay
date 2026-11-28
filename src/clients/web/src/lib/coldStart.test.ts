import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import {
  COLD_START_DATABASE_AFTER_MS,
  coldStartLabel,
  createColdStartTimer,
} from './coldStart';

describe('cold start timer', () => {
  beforeEach(() => {
    vi.useFakeTimers();
  });

  afterEach(() => {
    vi.useRealTimers();
  });

  it('starts on the stage phase and swaps to the database phase after four seconds', () => {
    const phases: Array<string | null> = [];
    const timer = createColdStartTimer((phase) => phases.push(phase));

    timer.start();
    expect(timer.phase()).toBe('waking-stage');
    expect(phases).toEqual(['waking-stage']);

    vi.advanceTimersByTime(COLD_START_DATABASE_AFTER_MS - 1);
    expect(timer.phase()).toBe('waking-stage');
    expect(phases).toEqual(['waking-stage']);

    vi.advanceTimersByTime(1);
    expect(timer.phase()).toBe('waking-database');
    expect(phases).toEqual(['waking-stage', 'waking-database']);
  });

  it('clears the pending swap and reports null when the boot settles', () => {
    const onChange = vi.fn();
    const timer = createColdStartTimer(onChange);

    timer.start();
    vi.advanceTimersByTime(1_500);
    timer.settle();

    expect(timer.phase()).toBeNull();
    expect(onChange).toHaveBeenLastCalledWith(null);

    const callsAfterSettle = onChange.mock.calls.length;
    vi.advanceTimersByTime(COLD_START_DATABASE_AFTER_MS * 2);
    expect(onChange).toHaveBeenCalledTimes(callsAfterSettle);
  });

  it('cancels silently for unmount cleanup', () => {
    const onChange = vi.fn();
    const timer = createColdStartTimer(onChange);

    timer.start();
    timer.cancel();
    expect(timer.phase()).toBeNull();

    const callsAfterCancel = onChange.mock.calls.length;
    vi.advanceTimersByTime(COLD_START_DATABASE_AFTER_MS * 2);
    expect(onChange).toHaveBeenCalledTimes(callsAfterCancel);
  });

  it('restarting resets the database boundary', () => {
    const phases: Array<string | null> = [];
    const timer = createColdStartTimer((phase) => phases.push(phase));

    timer.start();
    vi.advanceTimersByTime(2_000);
    timer.start();

    vi.advanceTimersByTime(COLD_START_DATABASE_AFTER_MS - 1);
    expect(timer.phase()).toBe('waking-stage');

    vi.advanceTimersByTime(1);
    expect(timer.phase()).toBe('waking-database');
    expect(phases).toEqual([
      'waking-stage',
      'waking-stage',
      'waking-database',
    ]);
  });

  it('exposes the branded copy for both phases', () => {
    expect(coldStartLabel('waking-stage')).toBe('waking the stage…');
    expect(coldStartLabel('waking-database')).toBe('Waking database…');
  });
});
