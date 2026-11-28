import { HUB_ERROR_CODES, type HubErrorDto, type JoinAck } from '../../lib/signalr/protocol';

/**
 * Slice 6a: a room has exactly one live stage. A second stage receives a failed `JoinAck` plus a
 * `HubError(StageAlreadyClaimed)` and is deliberately not a room member. The stage UI turns that
 * into a visible notice and keeps the local (no-room) demo stage usable.
 */

export type StageJoinOutcome = 'joined' | 'already-claimed' | 'failed';

export const STAGE_CLAIM_DENIED_MESSAGE = 'Another stage is already connected to this room.';

export function classifyStageJoinAck(
  ack: Pick<JoinAck, 'success' | 'reason'>,
): StageJoinOutcome {
  if (ack.success) {
    return 'joined';
  }

  return ack.reason === HUB_ERROR_CODES.StageAlreadyClaimed ? 'already-claimed' : 'failed';
}

export function isStageAlreadyClaimedError(error: Pick<HubErrorDto, 'code'>): boolean {
  return error.code === HUB_ERROR_CODES.StageAlreadyClaimed;
}

/**
 * Reconnect-denial recovery (Slice 6a follow-up). A stage that drops and reconnects gets a new
 * SignalR connection id; for roughly 30 s the server may still see its previous connection as the
 * room's live stage and deny the rejoin. A resync denial is therefore retried twice, ~30 s apart.
 * A fresh page join is never retried: a genuine second stage should just see the notice.
 */
export const STAGE_CLAIM_RETRY_DELAY_MS = 30_000;
export const STAGE_CLAIM_MAX_RETRIES = 2;

export interface StageClaimState {
  denied: boolean;
  /** True while waiting for, or performing, an automatic re-join attempt. */
  retrying: boolean;
  attempts: number;
}

export const IDLE_STAGE_CLAIM_STATE: StageClaimState = {
  denied: false,
  retrying: false,
  attempts: 0,
};

export interface StageClaimRetryController {
  /** A denial arrived. `wasLive` means this stage had already joined (resync/reconnect path). */
  denied(wasLive: boolean): void;
  /** The room membership was (re)established; clear the notice and cancel pending retries. */
  succeeded(): void;
  /** User dismissed the notice; cancel pending retries without retrying again. */
  dismiss(): void;
  /** Unmount cleanup; cancels timers without publishing another state. */
  cancel(): void;
  state(): StageClaimState;
}

export function createStageClaimRetry(
  retryJoin: () => Promise<boolean>,
  onChange: (state: StageClaimState) => void,
): StageClaimRetryController {
  let state: StageClaimState = { ...IDLE_STAGE_CLAIM_STATE };
  let timer: ReturnType<typeof setTimeout> | null = null;
  let generation = 0;
  let retryInFlight = false;

  function publish(next: StageClaimState): void {
    state = next;
    onChange(next);
  }

  function clearTimer(): void {
    if (timer !== null) {
      clearTimeout(timer);
      timer = null;
    }
  }

  function stop(): void {
    generation += 1;
    clearTimer();
    retryInFlight = false;
  }

  function succeeded(): void {
    stop();
    publish({ ...IDLE_STAGE_CLAIM_STATE });
  }

  function schedule(): void {
    clearTimer();
    if (state.attempts >= STAGE_CLAIM_MAX_RETRIES) {
      publish({ denied: true, retrying: false, attempts: state.attempts });
      return;
    }

    timer = setTimeout(() => {
      void runAttempt();
    }, STAGE_CLAIM_RETRY_DELAY_MS);
  }

  async function runAttempt(): Promise<void> {
    timer = null;
    if (!state.denied) {
      return;
    }

    const attempt = state.attempts + 1;
    const attemptGeneration = generation;
    retryInFlight = true;
    publish({ denied: true, retrying: true, attempts: attempt });

    let joined = false;
    try {
      joined = await retryJoin();
    } catch {
      joined = false;
    }
    retryInFlight = false;

    if (attemptGeneration !== generation) {
      // Dismissed, cancelled, or succeeded while the attempt was in flight.
      return;
    }

    if (joined) {
      succeeded();
      return;
    }

    if (attempt < STAGE_CLAIM_MAX_RETRIES) {
      schedule();
      return;
    }

    publish({ denied: true, retrying: false, attempts: attempt });
  }

  return {
    denied(wasLive: boolean): void {
      if (retryInFlight) {
        // The retry's JoinAck completion owns the next transition; ignore the matching HubError.
        return;
      }

      if (!wasLive && state.attempts === 0) {
        // Fresh page join: never auto-retry, and tolerate the HubError + failed JoinAck pair.
        publish({ denied: true, retrying: false, attempts: 0 });
        return;
      }

      if (state.denied && timer !== null) {
        // A retry is already queued; the duplicate HubError must not reset its countdown.
        return;
      }

      // Show the retrying state for the whole backoff, not just the in-flight attempt.
      publish({ denied: true, retrying: true, attempts: state.attempts });
      schedule();
    },
    succeeded,
    dismiss(): void {
      stop();
      publish({ ...IDLE_STAGE_CLAIM_STATE });
    },
    cancel(): void {
      stop();
    },
    state(): StageClaimState {
      return state;
    },
  };
}
