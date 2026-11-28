/**
 * Two-phase cold-start copy (Slice 6a). Azure Static Web Apps boots instantly, but the API may be
 * scaled to zero and SQL may be auto-paused. Four seconds on the first request is the practical
 * boundary: below it the stage is simply waking; above it the database wake is the honest reason.
 */

export type ColdStartPhase = 'waking-stage' | 'waking-database';

export const COLD_START_DATABASE_AFTER_MS = 4_000;

export const COLD_START_LABELS: Readonly<Record<ColdStartPhase, string>> = {
  'waking-stage': 'waking the stage…',
  'waking-database': 'Waking database…',
};

export function coldStartLabel(phase: ColdStartPhase): string {
  return COLD_START_LABELS[phase];
}

export interface ColdStartTimer {
  /** Emits `waking-stage` immediately and schedules the database phase. */
  start(): void;
  /** Stops timers without emitting another phase (safe in an unmount cleanup). */
  cancel(): void;
  /** Stops timers and emits `null` because the boot request settled. */
  settle(): void;
  /** Current phase, or null before `start`/after `cancel`/`settle`. */
  phase(): ColdStartPhase | null;
}

/**
 * Tiny timer controller shared by the veil component and its unit tests. React state updates stay
 * in the component; this object only owns the transition and its cleanup.
 */
export function createColdStartTimer(
  onChange: (phase: ColdStartPhase | null) => void,
  databaseAfterMs = COLD_START_DATABASE_AFTER_MS,
): ColdStartTimer {
  let timer: ReturnType<typeof setTimeout> | null = null;
  let current: ColdStartPhase | null = null;

  const clear = () => {
    if (timer !== null) {
      clearTimeout(timer);
      timer = null;
    }
  };

  return {
    start() {
      clear();
      current = 'waking-stage';
      onChange(current);

      timer = setTimeout(() => {
        timer = null;
        current = 'waking-database';
        onChange(current);
      }, Math.max(0, databaseAfterMs));
    },
    cancel() {
      clear();
      current = null;
    },
    settle() {
      clear();
      current = null;
      onChange(null);
    },
    phase() {
      return current;
    },
  };
}
