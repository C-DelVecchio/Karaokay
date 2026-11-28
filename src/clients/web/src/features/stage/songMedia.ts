import { apiUrl } from '../../lib/api/apiBaseUrl';
import type { SongDto, SongSummaryDto } from '../../lib/signalr/protocol';
import { DEMO_TRACK_SLUGS, type DemoTrackSlug } from './DemoTrackPicker';
import type { LyricsDocument } from './lyrics';

/**
 * Library-song media resolution for authoritative room playback (docs/ARCHITECTURE.md §5.3).
 *
 * `PlaybackStateDto.currentSong` is the hub projection of a library song, so its `id` is what the
 * `/api/songs/{songId}/...` endpoints expect in database mode. The no-database fallback used by
 * `npm run dev` and Playwright keeps the Slice 2 directory slug as its REST id while the hub uses
 * the deterministic demo GUID. The catalog (`GET /api/songs`) exposes both, so one lookup bridges
 * the two representations without duplicating backend knowledge here.
 *
 * The three bundled demo songs are committed under `public/demo-tracks/<slug>/`. Resolving them to
 * those static assets (both catalog modes) means the cloud stage streams demo audio straight from
 * the Static Web App with zero media egress through the API.
 */

/**
 * RFC 4122 v5 ids produced by the backend's `Karaokay.Application.DemoSongIds` (the same
 * deterministic ids used by the database seeder and the no-database filesystem fallback).
 */
const DEMO_SONG_GUIDS: Readonly<Record<string, DemoTrackSlug>> = {
  'f00101c3-7ee3-5892-b4fc-63cc5cbe9d90': 'synth-twinkle-variations',
  '6c9b8d40-cf63-5bcb-b413-94d9b19da3f2': 'synth-spoken-telegram',
  'ce5db45b-074d-5672-a724-72e23e8818d4': 'synth-countdown-canyon',
};

/** Maps either representation (directory slug or deterministic GUID) to a demo slug. */
function demoSlugFromMediaId(mediaId: string | null | undefined): DemoTrackSlug | null {
  const normalized = (mediaId ?? '').trim().toLowerCase();
  if (normalized.length === 0) {
    return null;
  }

  if ((DEMO_TRACK_SLUGS as readonly string[]).includes(normalized)) {
    return normalized as DemoTrackSlug;
  }

  return DEMO_SONG_GUIDS[normalized] ?? null;
}

/**
 * Resolves a hub song id to its bundled demo slug, using the catalog only when the id itself is
 * not already a known slug/GUID. Catalog mode therefore never changes demo-track resolution.
 */
export function demoSlugForSong(
  songId: string,
  songs: readonly SongSummaryDto[],
): DemoTrackSlug | null {
  const direct = demoSlugFromMediaId(songId);
  if (direct) {
    return direct;
  }

  const match = songs.find(
    (entry) => entry.id === songId || (entry.enqueueId != null && entry.enqueueId === songId),
  );
  if (!match) {
    return null;
  }

  return demoSlugFromMediaId(match.id) ?? demoSlugFromMediaId(match.enqueueId);
}

export interface LibraryTrackSource {
  /** Id accepted by the `/api/songs/{songId}/...` media endpoints. */
  mediaId: string;
  instrumentalUrl: string;
  vocalsUrl: string;
  lyricsUrl: string;
}

/** Picks the REST id for a hub song from the catalog, falling back to the hub id. */
export function mediaIdFromCatalog(
  song: Pick<SongDto, 'id'>,
  songs: readonly SongSummaryDto[],
): string {
  const match = songs.find(
    (entry) => entry.id === song.id || (entry.enqueueId != null && entry.enqueueId === song.id),
  );
  const mediaId = typeof match?.id === 'string' ? match.id.trim() : '';
  return mediaId.length > 0 ? mediaId : song.id;
}

/** True when the catalog knows this hub song (either representation). */
function catalogHasSong(
  song: Pick<SongDto, 'id'>,
  songs: readonly SongSummaryDto[],
): boolean {
  return songs.some(
    (entry) => entry.id === song.id || (entry.enqueueId != null && entry.enqueueId === song.id),
  );
}

/** Static assets shipped with the SPA (never routed through the API origin). */
export function buildDemoTrackSource(slug: DemoTrackSlug): LibraryTrackSource {
  const base = `/demo-tracks/${slug}`;
  return {
    mediaId: slug,
    instrumentalUrl: `${base}/instrumental.opus`,
    vocalsUrl: `${base}/vocals.opus`,
    lyricsUrl: `${base}/lyrics.json`,
  };
}

export function buildTrackSource(mediaId: string): LibraryTrackSource {
  const base = apiUrl(`/api/songs/${encodeURIComponent(mediaId)}`);
  return {
    mediaId,
    instrumentalUrl: `${base}/instrumental`,
    vocalsUrl: `${base}/vocals`,
    lyricsUrl: `${base}/lyrics`,
  };
}

/** Builds static demo URLs for bundled songs and API media URLs for everything else. */
function buildSourceForMediaId(
  mediaId: string,
  songs: readonly SongSummaryDto[],
): LibraryTrackSource {
  const demoSlug = demoSlugForSong(mediaId, songs);
  return demoSlug ? buildDemoTrackSource(demoSlug) : buildTrackSource(mediaId);
}

/**
 * Catalog entries can appear after the stage's first load (a library song added or downloaded
 * while the room is live), so the cache cannot live forever. It is refreshed after this TTL, and
 * a lookup miss invalidates it immediately and retries once.
 */
export const SONG_CATALOG_TTL_MS = 30_000;

interface CatalogCache {
  promise: Promise<SongSummaryDto[]>;
  /** When the request was started; a slow response cannot keep the entry fresh forever. */
  fetchedAtMs: number;
}

let catalogCache: CatalogCache | null = null;

/** Test helper: forget the cached catalog between unit tests. */
export function resetSongCatalogCache(): void {
  catalogCache = null;
}

async function fetchCatalog(
  force: boolean,
): Promise<{ songs: SongSummaryDto[]; fromCache: boolean }> {
  const now = Date.now();
  if (!force && catalogCache && now - catalogCache.fetchedAtMs < SONG_CATALOG_TTL_MS) {
    return { songs: await catalogCache.promise, fromCache: true };
  }

  const promise = fetch(apiUrl('/api/songs'))
    .then(async (response) => {
      if (!response.ok) {
        throw new Error(`Failed to fetch song catalog (${response.status})`);
      }

      return (await response.json()) as SongSummaryDto[];
    })
    .catch((error: unknown) => {
      // A transient catalog failure must not poison every later room item.
      if (catalogCache?.promise === promise) {
        catalogCache = null;
      }

      throw error;
    });

  const entry: CatalogCache = { promise, fetchedAtMs: now };
  catalogCache = entry;
  return { songs: await promise, fromCache: false };
}

/** Resolves the media endpoint id for a hub song, tolerating an unavailable catalog. */
export async function resolveTrackSource(song: SongDto): Promise<LibraryTrackSource> {
  let catalog: { songs: SongSummaryDto[]; fromCache: boolean };
  try {
    catalog = await fetchCatalog(false);
  } catch {
    // No catalog (stage opened without the API): known demo ids still resolve to static assets;
    // the hub id remains the best fallback for everything else.
    return buildSourceForMediaId(song.id, []);
  }

  if (!catalogHasSong(song, catalog.songs) && catalog.fromCache) {
    // The cached snapshot predates this song. Invalidate and ask once; a song added since the
    // first load would otherwise keep resolving to the hub id forever.
    try {
      catalog = await fetchCatalog(true);
    } catch {
      // Keep the stale snapshot (and the hub-id fallback) when the refresh fails.
    }
  }

  return buildSourceForMediaId(mediaIdFromCatalog(song, catalog.songs), catalog.songs);
}

export async function loadLyricsDocument(source: LibraryTrackSource): Promise<LyricsDocument> {
  const response = await fetch(source.lyricsUrl);
  if (!response.ok) {
    throw new Error(`Failed to fetch lyrics (${response.status})`);
  }

  return (await response.json()) as LyricsDocument;
}

export interface LoadedLibraryTrack {
  source: LibraryTrackSource;
  lyrics: LyricsDocument;
}

export async function loadLibraryTrack(song: SongDto): Promise<LoadedLibraryTrack> {
  const source = await resolveTrackSource(song);
  const lyrics = await loadLyricsDocument(source);
  return { source, lyrics };
}
