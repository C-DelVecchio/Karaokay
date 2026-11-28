import { useEffect, useState } from 'react';
import {
  coldStartLabel,
  createColdStartTimer,
  type ColdStartPhase,
} from '../lib/coldStart';

interface ColdStartVeilProps {
  /** True while the first boot-time request (room create, hub connect, or join) is pending. */
  active: boolean;
}

/**
 * Branded boot veil for the one request that may hit a scaled-to-zero API (and a paused SQL
 * database). Swaps copy after four seconds. It never blocks input (`pointer-events: none`), so the
 * audio gate and the join form stay usable, and it disappears as soon as the caller settles the
 * request and its normal error/success surfaces take over.
 */
export function ColdStartVeil({ active }: ColdStartVeilProps) {
  const [phase, setPhase] = useState<ColdStartPhase | null>(null);

  useEffect(() => {
    if (!active) {
      setPhase(null);
      return undefined;
    }

    const timer = createColdStartTimer(setPhase);
    timer.start();
    return () => timer.cancel();
  }, [active]);

  if (phase === null) {
    return null;
  }

  return (
    <div
      className="cold-start-veil"
      data-coldstart={phase}
      role="status"
      aria-live="polite"
    >
      <span className="cold-start-mark" aria-hidden="true" />
      <p className="cold-start-message">{coldStartLabel(phase)}</p>
      <span className="cold-start-hint">
        The first visit can take a moment while the server wakes up.
      </span>
    </div>
  );
}
