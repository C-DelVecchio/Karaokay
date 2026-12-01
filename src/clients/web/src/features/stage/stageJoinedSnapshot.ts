import {
  applySnapshot,
  type RemoteRoomState,
} from '../../lib/signalr/roomState';
import type { PlaybackStateDto, RoomSnapshot } from '../../lib/signalr/protocol';
import type { StageClaimRetryController } from './stageClaim';

/**
 * A `JoinedRoom` snapshot is the single restore path for every membership source: the initial
 * join, a transport reconnect (`StageClient.resync`), and the claim retry controller's re-join.
 * Receiving one proves this connection is the room's registered stage, so an accepted snapshot
 * also resolves a prior reconnect denial: stop the retry controller (clearing its notice and any
 * queued timer) and return the UI to `live`.
 *
 * The finalized backend never sends a snapshot to a denied caller. A snapshot that arrives during
 * a fresh (non-retrying) denial is therefore stale and must not resurrect the room; the retry
 * controller marks its own attempts `retrying`, which keeps the snapshot that precedes a retry's
 * successful JoinAck acceptable.
 */
export interface StageJoinedSnapshotContext {
  /** Resolved lazily because the retry controller is created after the client handlers. */
  claim: () => StageClaimRetryController | null;
  isDisposed: () => boolean;
  notePlaybackAnchor: (playback: PlaybackStateDto | null | undefined) => void;
  setLive: () => void;
  setRoom: (updater: (current: RemoteRoomState) => RemoteRoomState) => void;
}

export function applyStageJoinedSnapshot(
  snapshot: RoomSnapshot,
  context: StageJoinedSnapshotContext,
): void {
  context.notePlaybackAnchor(snapshot.playback);

  const claim = context.claim();
  const claimState = claim?.state();
  if (claimState?.denied && !claimState.retrying) {
    return;
  }

  if (context.isDisposed()) {
    return;
  }

  claim?.succeeded();
  context.setLive();
  context.setRoom((current) => applySnapshot(current, snapshot));
}
