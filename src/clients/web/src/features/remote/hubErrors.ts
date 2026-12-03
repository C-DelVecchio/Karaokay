import { HUB_ERROR_CODES, type HubErrorDto } from '../../lib/signalr/protocol';

/**
 * Clear phone copy for the queue admission cap (Slice 8). The server's `QueueFull` code covers
 * both the YouTube pending-download cap and the total queue cap; the phone always shows one
 * actionable, transient notice instead of a generic "could not be added" or "not found" message.
 */
export const QUEUE_FULL_MESSAGE =
  'The queue is full. Wait for a song to finish, then try again.';

/** Message for a failed library enqueue ack, with the cap mapped to clear copy. */
export function describeEnqueueFailure(reason: string | null | undefined): string {
  return reason === HUB_ERROR_CODES.QueueFull
    ? QUEUE_FULL_MESSAGE
    : 'That song could not be added to the queue.';
}

/** Normalizes a pushed `HubError` for the existing LobbyView alert/banner. */
export function describeHubError(error: HubErrorDto): string {
  return error.code === HUB_ERROR_CODES.QueueFull ? QUEUE_FULL_MESSAGE : error.message;
}
