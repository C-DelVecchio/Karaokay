/**
 * API origin resolution for deployments where the SPA (Azure Static Web Apps) and the API
 * (Container App) live on different origins.
 *
 * `VITE_API_BASE_URL` is optional. When it is empty or unset every helper returns the same
 * relative path it always has, so `npm run dev`, `vite preview`, the Vite proxy, and the offline
 * Playwright lane stay byte-identical. A trailing slash is tolerated; non-http(s) values are
 * ignored with a warning instead of producing a broken URL at runtime.
 *
 * Warning: setting it during `npm run dev` bypasses the Vite proxy entirely, so cross-origin fetch
 * and SignalR negotiate then depend on the API's CORS policy.
 */

function normalizeApiBaseUrl(raw: string | undefined): string {
  const trimmed = (raw ?? '').trim();
  if (trimmed.length === 0) {
    return '';
  }

  try {
    const parsed = new URL(trimmed);
    if (parsed.protocol !== 'http:' && parsed.protocol !== 'https:') {
      throw new Error(`unsupported protocol ${parsed.protocol}`);
    }
  } catch {
    console.warn(
      `[karaokay] Ignoring VITE_API_BASE_URL="${raw}": expected an absolute http(s) URL.`,
    );
    return '';
  }

  return trimmed.replace(/\/+$/, '');
}

export interface ApiUrlHelpers {
  /** Normalized base without a trailing slash; empty means same-origin. */
  readonly baseUrl: string;
  /** Joins an absolute API path such as `/api/songs` with the configured origin. */
  apiUrl(path: string): string;
  /** The SignalR stage hub endpoint (`/hubs/stage`). */
  hubUrl(): string;
}

/** Pure factory, exported so unit tests can exercise every base-URL shape without env mutation. */
export function createApiUrlHelpers(rawBaseUrl: string | undefined): ApiUrlHelpers {
  const baseUrl = normalizeApiBaseUrl(rawBaseUrl);

  const apiUrl = (path: string): string => {
    if (!path.startsWith('/') || path.startsWith('//')) {
      throw new TypeError(`API path must start with a single "/": ${path}`);
    }

    return baseUrl.length > 0 ? `${baseUrl}${path}` : path;
  };

  return {
    baseUrl,
    apiUrl,
    hubUrl: () => apiUrl('/hubs/stage'),
  };
}

const helpers = createApiUrlHelpers(import.meta.env.VITE_API_BASE_URL);

export const API_BASE_URL = helpers.baseUrl;
export const apiUrl = helpers.apiUrl;
export const hubUrl = helpers.hubUrl;
