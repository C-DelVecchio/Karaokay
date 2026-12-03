import { apiUrl } from '../../lib/api/apiBaseUrl';
import {
  MediaSource,
  PlaybackStatus,
  type PlaybackStateDto,
} from '../../lib/signalr/protocol';
import { stageTestClock } from './WebAudioEngine';

/**
 * Pure video-mode decisions for the stage (docs/ARCHITECTURE.md §5.3).
 *
 * `MediaSource.YouTube` (1) on the authoritative `PlaybackStateDto.currentSong` is the single
 * signal that chooses `<video>` over the Web Audio stem mixer. Multitrack items never attach a
 * media element, so the demo-track flow stays byte-for-byte unchanged.
 */

export const HARD_NUDGE_MS = 120;
export const SOFT_NUDGE_MS = 40;
export const SOFT_NUDGE_RATE = 0.005;
/** A soft nudge may hold its rate this long before it must hand back to 1×. */
export const SOFT_NUDGE_RESET_MS = 5_000;

/** `HTMLMediaElement.NETWORK_NO_SOURCE`: resource selection finished with no usable source. */
export const NETWORK_NO_SOURCE = 3;

/** `MediaError.MEDIA_ERR_ABORTED`: a load superseded by a source change, not a failure. */
export const MEDIA_ERR_ABORTED = 1;

/**
 * A freshly assigned `src` reports `NETWORK_NO_SOURCE` + `readyState 0` synchronously, before the
 * fetch starts, so an immediate observation is not evidence of a failed download. Only a
 * code-less no-source state that persists this long is treated as a failure.
 */
export const NO_SOURCE_FAILURE_MS = 1_000;

export type StageVideoNoticeKind = 'unavailable' | 'autoplay-blocked';

export interface StageVideoNotice {
  kind: StageVideoNoticeKind;
  message: string;
}

/** Deliberately explicit: a failed cache download must never read as a silent black stage. */
export const VIDEO_UNAVAILABLE_MESSAGE = "Video unavailable — this song's download failed.";
export const VIDEO_AUTOPLAY_MESSAGE = 'Tap the stage to start the video.';

export interface MediaElementSnapshot {
  /** True while the element is the surface for an active YouTube playback item. */
  videoMode: boolean;
  /** `src` is only ever set for an active YouTube item (see `useStageVideo`). */
  hasSource: boolean;
  /** `video.error.code`, or null when the element reports no `MediaError`. */
  errorCode: number | null;
  networkState: number;
  readyState: number;
}

/** No `MediaError`, but resource selection has no usable source and nothing is buffered yet. */
export function isNoSourceStall(snapshot: MediaElementSnapshot): boolean {
  return snapshot.errorCode === null
    && snapshot.networkState === NETWORK_NO_SOURCE
    && snapshot.readyState === 0;
}

/**
 * Detects a source that cannot play at all. A 404 from `/api/songs/{id}/video` surfaces as a
 * `MediaError` (usually `MEDIA_ERR_SRC_NOT_SUPPORTED`), which is permanent for this `src` unlike
 * buffering (`NETWORK_LOADING`); `MEDIA_ERR_ABORTED` (1) only means a newer load superseded this
 * one and is ignored. The code-less no-source state only counts once it has persisted for
 * `NO_SOURCE_FAILURE_MS` (see `isNoSourceStall`).
 */
export function videoFailureNotice(
  snapshot: MediaElementSnapshot,
  noSourceStalledMs = 0,
): StageVideoNotice | null {
  if (!snapshot.videoMode || !snapshot.hasSource) {
    return null;
  }

  if (snapshot.errorCode !== null) {
    return snapshot.errorCode === MEDIA_ERR_ABORTED
      ? null
      : { kind: 'unavailable', message: VIDEO_UNAVAILABLE_MESSAGE };
  }

  const failed = isNoSourceStall(snapshot) && noSourceStalledMs >= NO_SOURCE_FAILURE_MS;
  return failed ? { kind: 'unavailable', message: VIDEO_UNAVAILABLE_MESSAGE } : null;
}

/**
 * A decoded source (or active playback) is definitive proof that an earlier "unavailable" verdict
 * was wrong. Autoplay-blocked notices are not source failures and are left to `retryPlayback`.
 */
export function videoLoadRecovered(snapshot: MediaElementSnapshot): boolean {
  return snapshot.videoMode
    && snapshot.hasSource
    && snapshot.errorCode === null
    && snapshot.readyState >= 1;
}

/**
 * Maps a rejected `HTMLMediaElement.play()` onto the two user-visible outcomes. Autoplay policy
 * (`NotAllowedError`) is recoverable with a tap; a missing/undecodable source is not.
 */
export function playRejectionNotice(
  errorName: string | null | undefined,
): StageVideoNotice | null {
  if (errorName === 'NotAllowedError') {
    return { kind: 'autoplay-blocked', message: VIDEO_AUTOPLAY_MESSAGE };
  }

  if (errorName === 'NotSupportedError' || errorName === 'NotReadableError') {
    return { kind: 'unavailable', message: VIDEO_UNAVAILABLE_MESSAGE };
  }

  // AbortError and friends come from a superseded load/play and are not user-visible failures.
  return null;
}

export interface VideoCorrection {
  /** Absolute media position the video should be at, in ms. */
  expectedMs: number;
  /** Signed drift: expected − actual. Positive means the video is behind. */
  driftMs: number;
  /** Hard seek target, or null when a seek is not needed. */
  seekMs: number | null;
  /** Playback-rate multiplier to apply for a gentle nudge, or 1. */
  rate: number;
}

export function isYouTubePlayback(
  playback: PlaybackStateDto | null | undefined,
): boolean {
  return Boolean(
    playback?.currentQueueItemId
    && playback.currentSong
    && playback.currentSong.source === MediaSource.YouTube,
  );
}

export function videoUrlForSong(songId: string): string {
  return apiUrl(`/api/songs/${encodeURIComponent(songId)}/video`);
}

/**
 * Authoritative position extrapolation: `PositionMs + (now − TimeAnchorUtc)` while Playing;
 * paused/idle positions are already folded into `PositionMs`.
 *
 * The stage test clock, when installed, is the expected media position directly so Playwright can
 * drive deterministic video checks exactly like it drives the lyric renderer.
 */
export function expectedPositionMs(
  playback: PlaybackStateDto | null | undefined,
  nowMs: number,
): number {
  const testClock = stageTestClock.positionMs();
  if (testClock !== null) {
    return Math.max(0, testClock);
  }

  if (!playback) {
    return 0;
  }

  const base = Math.max(0, Number(playback.positionMs) || 0);
  if (playback.status !== PlaybackStatus.Playing) {
    return base;
  }

  const anchorMs = Date.parse(playback.timeAnchorUtc);
  if (!Number.isFinite(anchorMs)) {
    return base;
  }

  return Math.max(0, base + Math.max(0, nowMs - anchorMs));
}

/** Computes the doc's hard-seek / soft-nudge correction for one sample. */
export function videoCorrection(
  playback: PlaybackStateDto | null | undefined,
  actualMs: number,
  nowMs: number,
): VideoCorrection {
  const expectedMs = expectedPositionMs(playback, nowMs);
  const driftMs = expectedMs - actualMs;

  if (Math.abs(driftMs) > HARD_NUDGE_MS) {
    return { expectedMs, driftMs, seekMs: expectedMs, rate: 1 };
  }

  if (Math.abs(driftMs) > SOFT_NUDGE_MS) {
    return {
      expectedMs,
      driftMs,
      seekMs: null,
      rate: driftMs > 0 ? 1 + SOFT_NUDGE_RATE : 1 - SOFT_NUDGE_RATE,
    };
  }

  return { expectedMs, driftMs, seekMs: null, rate: 1 };
}

/**
 * Soft-nudge latch (docs/ARCHITECTURE.md §5.3). The correction function is stateless, so a drift
 * that stays in the 40–120 ms band would otherwise restart the 5 s reset deadline on every tick and
 * never return to 1×. This state machine gives one nudge a bounded lifetime: entering the band arms
 * it, the held rate survives until the deadline, and after the reset the band must be left before a
 * new nudge is allowed.
 */
export interface SoftNudgeState {
  /** `performance.now()` deadline for the current nudge, or null when not nudging. */
  deadlineMs: number | null;
  /** True when a fresh band entry may start a nudge. */
  armed: boolean;
}

export const IDLE_SOFT_NUDGE: SoftNudgeState = { deadlineMs: null, armed: true };

export interface SoftNudgeDecision {
  state: SoftNudgeState;
  rate: number;
}

export function softNudgeDecision(
  state: SoftNudgeState,
  correction: Pick<VideoCorrection, 'seekMs' | 'rate'>,
  nowMs: number,
  playing: boolean,
): SoftNudgeDecision {
  // A hard seek (or a stopped/paused element) is a fresh correction context.
  if (!playing || correction.seekMs !== null) {
    return { state: { deadlineMs: null, armed: true }, rate: 1 };
  }

  // Inside the dead band: the nudge is over and the next band entry is armed.
  if (correction.rate === 1) {
    return { state: { deadlineMs: null, armed: true }, rate: 1 };
  }

  if (state.deadlineMs !== null) {
    if (nowMs < state.deadlineMs) {
      // Hold the nudge rate; do NOT extend the deadline on every in-band tick.
      return { state, rate: correction.rate };
    }

    // Deadline reached: return to 1× and wait for the drift to leave the band before nudging again.
    return { state: { deadlineMs: null, armed: false }, rate: 1 };
  }

  if (!state.armed) {
    return { state, rate: 1 };
  }

  return {
    state: { deadlineMs: nowMs + SOFT_NUDGE_RESET_MS, armed: true },
    rate: correction.rate,
  };
}
