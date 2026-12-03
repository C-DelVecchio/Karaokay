import { useCallback, useEffect, useRef, useState } from 'react';
import { apiUrl } from '../../lib/api/apiBaseUrl';
import {
  ClockSyncSampler,
  receiptAnchorOffsetMs,
  serverNowMs,
} from '../../lib/signalr/clockSync';
import {
  isValidRoomCode,
  type CreateRoomResponse,
  type PlaybackStateDto,
} from '../../lib/signalr/protocol';
import {
  applyCountdownTick,
  applyDelta,
  applyDownloadFailed,
  applyDownloadProgress,
  applyGuestCount,
  applyPlayback,
  applyQueueItemState,
  applySongReady,
  createEmptyRoomState,
  type RemoteRoomState,
} from '../../lib/signalr/roomState';
import { StageClient } from '../../lib/signalr/stageClient';
import {
  classifyStageJoinAck,
  createStageClaimRetry,
  isStageAlreadyClaimedError,
  type StageClaimRetryController,
} from './stageClaim';
import { applyStageJoinedSnapshot } from './stageJoinedSnapshot';

declare global {
  interface Window {
    /**
     * Test-only: biases the estimated server clock. Playwright injects a small residual error to
     * model an 80 ms round trip without throttling the whole network stack.
     */
    __karaokayClockBiasMs?: number;
  }
}

export type StageRoomStatus = 'connecting' | 'live' | 'offline';

export interface StageRoomView {
  status: StageRoomStatus;
  room: RemoteRoomState;
  /** Best-of-window Ping/Pong offset in ms; 0 until at least two accepted samples exist. */
  clockOffsetMs: number;
  /** Local time corrected onto the server's wall clock (docs/ARCHITECTURE.md §5.3). */
  serverNow: () => number;
  /** Idempotent stage-only report; the server ignores duplicates for stale queue item ids. */
  reportSongEnded: (queueItemId: string) => Promise<void>;
  /** Stage-authoritative guide-vocal level; the server echoes it through `PlaybackChanged`. */
  setGuideVocalVolume: (volume: number) => Promise<void>;
  /** True when another stage already holds this room; this stage stays in local demo mode. */
  claimDenied: boolean;
  /** True while the notice is waiting for or performing an automatic reconnect re-join. */
  claimRetrying: boolean;
  dismissClaimDenied: () => void;
  /** Server reason after a lifecycle close (idle or max age), or null while the room is alive. */
  roomClosedReason: string | null;
  dismissRoomClosed: () => void;
}

function readRequestedCode(): string | null {
  if (typeof window === 'undefined') {
    return null;
  }

  const raw = new URLSearchParams(window.location.search).get('code') ?? '';
  const code = raw.trim().toUpperCase();
  return isValidRoomCode(code) ? code : null;
}

async function requestRoom(signal: AbortSignal): Promise<string | null> {
  const response = await fetch(apiUrl('/api/rooms'), { method: 'POST', signal });
  if (!response.ok) {
    return null;
  }

  const body = (await response.json()) as CreateRoomResponse;
  return typeof body.code === 'string' && isValidRoomCode(body.code) ? body.code : null;
}

/**
 * Optional live-room companion for the browser stage. One quiet attempt at mount: join `?code=`
 * when present, otherwise create a room. Any failure (API absent, hub unreachable) resolves to
 * `offline` and the Slice 2 local demo flow continues untouched.
 */
export function useStageRoom(): StageRoomView {
  const [room, setRoom] = useState<RemoteRoomState>(createEmptyRoomState);
  const [status, setStatus] = useState<StageRoomStatus>('connecting');
  const [clockOffsetMs, setClockOffsetMs] = useState(0);
  const [claimDenied, setClaimDenied] = useState(false);
  const [claimRetrying, setClaimRetrying] = useState(false);
  const [roomClosedReason, setRoomClosedReason] = useState<string | null>(null);
  const clientRef = useRef<StageClient | null>(null);
  const roomCodeRef = useRef<string | null>(null);
  const claimRetryRef = useRef<StageClaimRetryController | null>(null);
  const samplerRef = useRef<ClockSyncSampler | null>(null);
  const clockOffsetRef = useRef(0);
  const clockConfidentRef = useRef(false);
  /**
   * Receipt-anchored fallback for the first moments of a join: `anchorServerMs` is the server
   * timestamp of the last playback projection and `receivedAtLocalMs` is when this client saw it.
   * The difference is a one-way-delay-bounded clock offset that does not depend on the Ping/Pong
   * filter (see `receiptAnchorOffsetMs`).
   */
  const receiptAnchorRef = useRef<{
    anchorServerMs: number;
    receivedAtLocalMs: number;
  } | null>(null);
  const joinedRef = useRef(false);

  useEffect(() => {
    let disposed = false;
    const controller = new AbortController();

    const notePlaybackAnchor = (playback: PlaybackStateDto | null | undefined) => {
      const anchorServerMs = Date.parse(playback?.timeAnchorUtc ?? '');
      if (!Number.isFinite(anchorServerMs)) {
        return;
      }

      receiptAnchorRef.current = { anchorServerMs, receivedAtLocalMs: Date.now() };
    };

    const client = new StageClient({
      onJoinedRoom: (snapshot) => {
        // Every snapshot source converges here: initial join, reconnect resync, and a retry
        // controller re-join. An accepted snapshot resolves any prior denial so the stage does not
        // stay visibly offline after a reconnect-denial clears itself.
        setRoomClosedReason(null);
        applyStageJoinedSnapshot(snapshot, {
          claim: () => claimRetryRef.current,
          isDisposed: () => disposed,
          notePlaybackAnchor,
          setLive: () => setStatus('live'),
          setRoom,
        });
      },
      onQueueChanged: (delta) => {
        if (!disposed) {
          setRoom((current) => applyDelta(current, delta));
        }
      },
      onQueueItemStateChanged: (queueItemId, itemState) => {
        if (!disposed) {
          setRoom((current) => applyQueueItemState(current, queueItemId, itemState));
        }
      },
      onDownloadProgressChanged: (progress) => {
        if (!disposed) {
          setRoom((current) => applyDownloadProgress(current, progress));
        }
      },
      onSongReady: (ready) => {
        if (!disposed) {
          setRoom((current) => applySongReady(current, ready));
        }
      },
      onDownloadFailed: (failed) => {
        if (!disposed) {
          setRoom((current) => applyDownloadFailed(current, failed));
        }
      },
      onPlaybackChanged: (playback) => {
        notePlaybackAnchor(playback);
        if (!disposed) {
          setRoom((current) => applyPlayback(current, playback));
        }
      },
      onCountdownTicked: (tick) => {
        if (!disposed) {
          setRoom((current) => applyCountdownTick(current, tick));
        }
      },
      onParticipantJoined: (_displayName, guestCount) => {
        if (!disposed) {
          setRoom((current) => applyGuestCount(current, guestCount));
        }
      },
      onParticipantLeft: (_displayName, guestCount) => {
        if (!disposed) {
          setRoom((current) => applyGuestCount(current, guestCount));
        }
      },
      onHubError: (error) => {
        // A resync/reconnect denial arrives only as this push (the hub sends no snapshot). A fresh
        // page join also sees it before the failed JoinAck, but `joinedRef` is still false there,
        // so the controller treats that one as non-retryable.
        if (!disposed && isStageAlreadyClaimedError(error)) {
          claimRetryRef.current?.denied(joinedRef.current);
          samplerRef.current?.stop();
          setRoom(createEmptyRoomState());
          setStatus('offline');
        }
      },
      onRoomClosed: (reason) => {
        if (disposed) {
          return;
        }

        // The lifecycle sweep evicted the room (idle or the 12 h cap). Drop the stale snapshot and
        // show the close reason instead of waiting for the next command to fail.
        claimRetryRef.current?.cancel();
        samplerRef.current?.stop();
        setRoom(createEmptyRoomState());
        setStatus('offline');
        setClaimDenied(false);
        setClaimRetrying(false);
        setRoomClosedReason(reason || 'This room was closed. Create a new room to continue.');
      },
      // Clock sync is only useful on a live connection: stop the sampler while SignalR is
      // reconnecting/disconnected, and resume once a room membership is known again.
      onStatusChanged: (nextStatus) => {
        if (nextStatus === 'connected' && joinedRef.current) {
          samplerRef.current?.start();
        } else {
          samplerRef.current?.stop();
        }
      },
    });
    clientRef.current = client;

    const sampler = new ClockSyncSampler({
      ping: () => client.ping(),
      onChange: (offsetMs, confident) => {
        clockOffsetRef.current = offsetMs;
        clockConfidentRef.current = confident;
        if (!disposed) {
          setClockOffsetMs(offsetMs);
        }
      },
    });
    samplerRef.current = sampler;

    const claimRetry = createStageClaimRetry(
      async () => {
        const code = roomCodeRef.current;
        if (code === null || disposed) {
          return false;
        }

        try {
          const ack = await client.join(code, 'Stage', 'stage');
          if (classifyStageJoinAck(ack) !== 'joined') {
            return false;
          }

          joinedRef.current = true;
          sampler.start();
          if (!disposed) {
            setStatus('live');
          }
          return true;
        } catch {
          return false;
        }
      },
      (claimState) => {
        if (disposed) {
          return;
        }

        setClaimDenied(claimState.denied);
        setClaimRetrying(claimState.retrying);
      },
    );
    claimRetryRef.current = claimRetry;

    const connect = async () => {
      try {
        const code = readRequestedCode() ?? (await requestRoom(controller.signal));
        if (!code) {
          throw new Error('No room available');
        }

        roomCodeRef.current = code;
        const ack = await client.join(code, 'Stage', 'stage');
        const outcome = classifyStageJoinAck(ack);
        if (outcome === 'already-claimed') {
          if (!disposed) {
            // Fresh page join: never auto-retry. A genuine second stage just gets the notice and
            // keeps the local demo stage usable.
            claimRetry.denied(false);
            setRoom(createEmptyRoomState());
            setStatus('offline');
          }
          return;
        }

        if (outcome !== 'joined') {
          throw new Error(ack.reason ?? 'Join failed');
        }

        joinedRef.current = true;
        sampler.start();

        if (!disposed) {
          claimRetry.succeeded();
          setStatus('live');
        }
      } catch {
        if (!disposed) {
          setStatus('offline');
        }
      }
    };

    void connect();

    return () => {
      disposed = true;
      controller.abort();
      joinedRef.current = false;
      claimRetryRef.current?.cancel();
      claimRetryRef.current = null;
      roomCodeRef.current = null;
      sampler.stop();
      samplerRef.current = null;
      clientRef.current = null;
      void client.dispose();
    };
  }, []);

  const serverNow = useCallback(() => {
    const bias = typeof window !== 'undefined' && Number.isFinite(window.__karaokayClockBiasMs)
      ? window.__karaokayClockBiasMs ?? 0
      : 0;
    const localNow = Date.now();
    const anchor = receiptAnchorRef.current;
    const fallbackOffsetMs = anchor
      ? receiptAnchorOffsetMs(anchor.anchorServerMs, anchor.receivedAtLocalMs)
      : null;
    // Before the Ping/Pong filter is confident, extrapolate from the room-state anchor at the
    // local receipt instant instead of trusting a possibly stall-biased offset.
    const offsetMs = !clockConfidentRef.current && fallbackOffsetMs !== null
      ? fallbackOffsetMs
      : clockOffsetRef.current;
    return serverNowMs(localNow, offsetMs) + bias;
  }, []);

  const reportSongEnded = useCallback(async (queueItemId: string): Promise<void> => {
    try {
      await clientRef.current?.reportSongEnded(queueItemId);
    } catch {
      // The ended watchdog/next snapshot will converge; never surface a transient hub fault to
      // the video surface.
    }
  }, []);

  const setGuideVocalVolume = useCallback(async (volume: number): Promise<void> => {
    try {
      await clientRef.current?.setGuideVocalVolume(volume);
    } catch {
      // The next playback broadcast or snapshot carries the authoritative level.
    }
  }, []);

  const dismissClaimDenied = useCallback(() => {
    // Dismissing also cancels any queued/in-flight automatic reconnect retry.
    claimRetryRef.current?.dismiss();
    setClaimDenied(false);
    setClaimRetrying(false);
  }, []);

  const dismissRoomClosed = useCallback(() => setRoomClosedReason(null), []);

  return {
    status,
    room,
    clockOffsetMs,
    serverNow,
    reportSongEnded,
    setGuideVocalVolume,
    claimDenied,
    claimRetrying,
    dismissClaimDenied,
    roomClosedReason,
    dismissRoomClosed,
  };
}
