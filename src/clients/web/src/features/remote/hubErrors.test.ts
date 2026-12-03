import { describe, expect, it } from 'vitest';
import { QUEUE_FULL_MESSAGE, describeEnqueueFailure, describeHubError } from './hubErrors';

describe('queue-full phone copy', () => {
  it('maps a rejected library enqueue at the admission cap to clear copy', () => {
    expect(describeEnqueueFailure('QueueFull')).toBe(QUEUE_FULL_MESSAGE);
    expect(QUEUE_FULL_MESSAGE).toContain('queue is full');
    expect(QUEUE_FULL_MESSAGE).not.toContain('not found');
  });

  it('keeps the existing generic copy for other enqueue failures', () => {
    expect(describeEnqueueFailure('NotFound')).toBe('That song could not be added to the queue.');
    expect(describeEnqueueFailure(null)).toBe('That song could not be added to the queue.');
  });

  it('normalizes a pushed HubError without swallowing other server messages', () => {
    expect(describeHubError({ code: 'QueueFull', message: 'ignored' })).toBe(QUEUE_FULL_MESSAGE);
    expect(describeHubError({ code: 'RoomNotFound', message: 'That room is gone.' }))
      .toBe('That room is gone.');
  });
});
