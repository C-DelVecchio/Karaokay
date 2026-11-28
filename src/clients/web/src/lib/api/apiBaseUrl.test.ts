import { afterEach, describe, expect, it, vi } from 'vitest';
import {
  API_BASE_URL,
  apiUrl,
  createApiUrlHelpers,
  hubUrl,
} from './apiBaseUrl';

describe('createApiUrlHelpers', () => {
  afterEach(() => {
    vi.restoreAllMocks();
  });

  it('keeps same-origin paths when the base is empty', () => {
    const helpers = createApiUrlHelpers('');
    expect(helpers.baseUrl).toBe('');
    expect(helpers.apiUrl('/api/songs')).toBe('/api/songs');
    expect(helpers.apiUrl('/api/rooms?x=1')).toBe('/api/rooms?x=1');
    expect(helpers.hubUrl()).toBe('/hubs/stage');
  });

  it('treats an unset base as same-origin', () => {
    const helpers = createApiUrlHelpers(undefined);
    expect(helpers.baseUrl).toBe('');
    expect(helpers.apiUrl('/api/youtube/search')).toBe('/api/youtube/search');
  });

  it('joins an absolute API origin without duplicating slashes', () => {
    for (const raw of ['https://api.example.com', 'https://api.example.com/', '  https://api.example.com//  ']) {
      const helpers = createApiUrlHelpers(raw);
      expect(helpers.baseUrl).toBe('https://api.example.com');
      expect(helpers.apiUrl('/api/songs')).toBe('https://api.example.com/api/songs');
      expect(helpers.hubUrl()).toBe('https://api.example.com/hubs/stage');
    }
  });

  it('preserves a deployment path prefix', () => {
    const helpers = createApiUrlHelpers('http://localhost:5255/karaokay/');
    expect(helpers.apiUrl('/api/rooms')).toBe('http://localhost:5255/karaokay/api/rooms');
  });

  it('ignores non-http(s) values and warns once at construction', () => {
    const warn = vi.spyOn(console, 'warn').mockImplementation(() => undefined);
    const helpers = createApiUrlHelpers('api.example.com');

    expect(helpers.baseUrl).toBe('');
    expect(helpers.apiUrl('/api/songs')).toBe('/api/songs');
    expect(warn).toHaveBeenCalledTimes(1);
  });

  it('rejects relative paths when building an API URL', () => {
    const helpers = createApiUrlHelpers('');
    expect(() => helpers.apiUrl('api/songs')).toThrow(TypeError);
    expect(() => helpers.apiUrl('//evil.example.com/api')).toThrow(TypeError);
  });
});

describe('module-level helpers', () => {
  it('defaults to same-origin in the dev/test environment', () => {
    expect(API_BASE_URL).toBe('');
    expect(apiUrl('/api/songs')).toBe('/api/songs');
    expect(hubUrl()).toBe('/hubs/stage');
  });
});
