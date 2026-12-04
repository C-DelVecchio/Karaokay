# Karaokay — Project State After Slice 8

This is a guided tour of **what Karaokay is, what exists today, how the pieces fit together, and how to run it**. It assumes you can read a file and follow a command, but not that you have met terms like *Minimal API*, *Web Audio*, *ETag*, or *vertical slice*. Terms are defined where they matter for understanding that section, and there is a [Glossary](#9-glossary) near the end.

- **Snapshot date:** 2026-12-03
- **Completed:** all nine roadmap entries. Slice 1, Slice 2, Slice 3, Slice 4, the documented Slice
  5 YouTube ingestion (landed early in the mislabeled Slice 4 commit `324da8a`), **Slice 6a**
  (Azure zero-cost deployment, cloud isolation, stage claim + room lifecycle, deploy workflows),
  **Slice 6b** (self-hosted Proxmox LXC deployment, API-served SPA, forwarded headers, and the
  dev-LAN phone flow), **Slice 7** (the native C++ Oboe audio engine, its desktop
  fake-Oboe/fake-MediaCodec harness, the `.NET for Android` debug host, and the drift overlay), and
  **Slice 8** (the Android TV stage UI, the shared decision/parity harness, ExoPlayer video mode,
  and the cross-cutting hardening).
- **Slice 3 verdict:** SHIP-WITH-NITS; M1 (queue reorder skipping songs) is fixed. **M4**
  (cold-start rehydration) and **M5** (stage playback wiring) were closed by Slice 4; **M2**
  (client-declared stage role) and **M3** (rooms never collected) are **CLOSED by Slice 6a**
  ([ADR-011](adr/011-stage-claim-and-room-lifecycle.md)).
- **Slice 4 status:** **COMPLETE.** `PlaybackAuthority` + duration watchdog, the authority-owned
  count-in, duplicate-end idempotency, authoritative stage playback, cold-start rehydration, and
  the §5.3 clock offset are all live. See
  [ADR-008](adr/008-slice-4-playback-authority-decisions.md).
- **Slice 6a status:** **COMPLETE, deploy-ready but not yet deployed.** Provider switch + separate
  SQL Server migrations assembly, Azure SQL retry tuning, the `cloud` profile, one-stage-per-room
  claim, idle-room GC + creation rate limit + code reuse, `VITE_API_BASE_URL`, cold-start states,
  static demo-track resolution, the live smoke, bicep/Dockerfile, and the deploy workflows all
  landed. The live URL stays a README placeholder until an operator supplies the documented
  secrets; see [ADR-012](adr/012-slice-6a-cloud-persistence-and-deployment.md).
- **Slice 6b status:** **COMPLETE (2026-11-30).** The LXC create/provision scripts, hardened
  systemd unit, deploy script, `appsettings.selfhost.json`, API-served SPA with a segment-aware
  fallback, gated forwarded headers, `dev:lan` flow, and the hermetic self-host Playwright spec
  all landed. Build/tests/scripts are green; clean-host LXC creation, NPM/TLS, and the phone
  acceptance flow remain the operator's manual checklist in
  [`docs/self-hosting.md` §11](self-hosting.md#11-acceptance-checklist). Review verdict:
  SHIP-WITH-NITS ([`slice-6b`](review/slice-6b-review.md)).
- **Slice 7 status:** **COMPLETE (2026-12-01), with CI-first Android and manual on-device proof.**
  The standalone CMake C++20 engine (`libkaraoke-audio.so`), the desktop fake-Oboe/fake-MediaCodec
  gtest harness (**7 binaries, 44 cases**), the `net10.0-android` debug host with the live drift
  overlay, the custom MSBuild→CMake→NDK packaging target, and two CI jobs all landed. The Android
  build is proven green on the slice-7 PR: the `android-native` job installed the workload and NDK,
  built the Debug arm64 APK through the csproj, and asserted `lib/arm64-v8a/libkaraoke-audio.so` is
  packaged. The drum-test latency and 10-minute ±0.05 % drift graph remain the operator checklist
  in [`docs/tv-checklist.md`](tv-checklist.md). Review
  verdict: SHIP-WITH-NITS ([`slice-7`](review/slice-7-review.md)); decisions in
  [ADR-014](adr/014-slice-7-native-audio-implementation.md).
- **Slice 8 status:** **COMPLETE (2026-12-03), final verdict SHIP-WITH-NITS after three audit
  rounds.** The Android TV app, lobby/QR, SkiaSharp renderer, corner QR, ExoPlayer video mode, and
  room connection landed, backed by a plain `net10.0` `Karaokay.Stage.Core` decision/sync library
  and an **89-test** golden parity harness. Cross-cutting hardening added the 12 h absolute room cap
  with `RoomClosed` broadcast, the queue admission cap, reconnect/flap coverage, and the stable
  recruiter finale. Decisions:
  [ADR-015](adr/015-slice-8-android-stage-implementation.md),
  [ADR-016](adr/016-slice-8-cross-cutting-hardening.md); review:
  [`slice-8`](review/slice-8-review.md).
- **Next up:** the roadmap is complete. What remains is operator-gated: deploy the live Azure URL,
  run the `android-native` and Docker-gated CI lanes, and execute the on-device
  [`tv-checklist`](tv-checklist.md).
- **Master blueprint:** [`docs/ARCHITECTURE.md`](ARCHITECTURE.md) v1.8
- **Slice 1 beginner guide:** [`docs/learning/slice-1-walkthrough.md`](learning/slice-1-walkthrough.md)
- **Slice 2 learning snapshot:**
  [`docs/learning/slice-2-walkthrough.md`](learning/slice-2-walkthrough.md)
- **Slice 3 deep guide:** [`docs/learning/slice-3-walkthrough.md`](learning/slice-3-walkthrough.md)
- **Slice 4 deep guide:** [`docs/learning/slice-4-walkthrough.md`](learning/slice-4-walkthrough.md)
- **Slice 5 deep guide:** [`docs/learning/slice-5-walkthrough.md`](learning/slice-5-walkthrough.md)
- **Slice 6 deep guide:** [`docs/learning/slice-6-walkthrough.md`](learning/slice-6-walkthrough.md)
- **Slice 7 deep guide:** [`docs/learning/slice-7-walkthrough.md`](learning/slice-7-walkthrough.md)
- **Slice 8 deep guide:** [`docs/learning/slice-8-walkthrough.md`](learning/slice-8-walkthrough.md)
- **Reviews:** [`slice-1`](review/slice-1-review.md) · [`slice-2`](review/slice-2-review.md) · [`slice-3`](review/slice-3-review.md) · [`slice-4`](review/slice-4-review.md) · [`slice-6a`](review/slice-6a-review.md) · [`slice-6b`](review/slice-6b-review.md) · [`slice-7`](review/slice-7-review.md) · [`slice-8`](review/slice-8-review.md)

---

## Table of Contents

1. [What is Karaokay?](#1-what-is-karaokay)
2. [Current state: what exists, what does not](#2-current-state-what-exists-what-does-not)
3. [Folder-by-folder tour of the repository root](#3-folder-by-folder-tour-of-the-repository-root)
4. [The source tree under `src/`](#4-the-source-tree-under-src)
5. [End-to-end data flow](#5-end-to-end-data-flow)
6. [How to build and run everything](#6-how-to-build-and-run-everything)
7. [Where the project goes next](#7-where-the-project-goes-next)
8. [Frequently confusing points](#8-frequently-confusing-points)
9. [Glossary](#9-glossary)
10. [Further reading](#10-further-reading)

---

## 1. What is Karaokay?

**Karaokay** is a self-hosted, multi-client party karaoke web app. A browser "stage" shows lyrics, a server delivers songs, and phones act as remotes. It turns MIDI charts plus separated audio tracks into playable songs and paints synchronized lyrics in the browser.

Three rules shape everything:

1. **$0/month, permanently.** Every tool, library, runner, and host must fit a free tier or a home server. No expiring trials, no paid APIs. The architecture document calls this constraint **C1**.
2. **No copyrighted media in Git.** A generator produces public-domain demo songs; an importer lets users process their own files locally. That is **C2**.
3. **Two clients, one contract.** The browser stage and the Android TV stage must agree on lyric timing. They share a JSON timeline and a set of reference "decision" fixtures; the TV app consumes the same fixtures through `Karaokay.Stage.Core`.

### What "vertical slice" means

A **vertical slice** is a small, complete feature that cuts through every layer — data, server, and UI — rather than finishing one layer at a time. Each slice ends with something you can run, demo, and test. The roadmap has nine entries because Slice 6 is split into 6a (Azure) and 6b (self-host):

| Slice | Theme | Status |
|---:|---|---|
| 1 | MIDI → `lyrics.json`, synthetic demos, importer CLI (incl. encrypted-DLC pre-stage), room codes | ✅ Complete |
| 2 | HTTP media endpoints + browser stage with Web Audio and Canvas | ✅ Complete |
| 3 | SignalR rooms, queue, EF Core database, phone remote | ✅ Complete (SHIP-WITH-NITS; M1 fixed) |
| 4 | Playback authority, clock sync, browser video mode | ✅ Complete |
| 5 | Zero-key YouTube search and `yt-dlp` downloads | ✅ Complete early (in `324da8a`); hardening landed in follow-up |
| 6a | Azure free-tier deployment and CI/CD | ✅ Complete (deploy-ready) |
| 6b | Self-hosted Proxmox LXC, systemd, NPM reverse proxy + dev-LAN phone flow | ✅ Complete (deployment artifacts + automation delivered; clean-host acceptance is the operator's manual checklist) |
| 7 | Android C++ Oboe audio engine | ✅ Complete (build lanes ran green on this slice's PR — workload + NDK Debug build, APK contains `lib/arm64-v8a/libkaraoke-audio.so`; on-device smoke is the operator checklist) |
| 8 | Android TV SkiaSharp stage and hardening | ✅ Complete (SHIP-WITH-NITS; Android APK built locally and by `android-native`; on-device checklist manual) |

Slices 1–5 are **complete**, with Slice 5 delivered early out of order. Commit `324da8a` is titled
"slice-4" but implemented the Slice 5 YouTube pipeline, so the number in the commit title does not
describe its contents; [ADR-007](adr/007-slice-4-5-deliverable-ordering.md) kept the original
roadmap unchanged, and the documented Slice 4 was completed afterwards. **Slice 6a is now also
complete and deploy-ready** (the live URL is a placeholder until an operator runs the deploy
workflow), **Slice 6b is complete** with its clean-host acceptance left as the operator's manual
checklist, **Slice 7 is complete** with the desktop lane proven locally and the Android build
proven green on its PR (workload + NDK Debug build; APK contains
`lib/arm64-v8a/libkaraoke-audio.so`), and **Slice 8 is complete** with the golden parity harness and
web lane proven locally, the Android Debug arm64 APK built locally against a user-local SDK/NDK/JDK
and independently confirmed by the `android-native` CI lane, the on-device checklist manual, and the
live URL operator-gated. The unit and Vitest lanes pass
locally; the Testcontainers PostgreSQL **and** SQL Server integration tests are exercised in CI and
skip locally when Docker is unavailable. The Slice 3 review's M4 (cold-start rehydration) and M5
(stage playback wiring) were closed by Slice 4, **M2 (stage-role trust) and M3 (room GC) are closed
by Slice 6a**, and **M6 (committed Postgres dev password) is closed by Slice 6b**. The Slice 4
review's hardening majors and its completion backlog have **landed** in follow-up changes.

### The blueprint and ADRs

[`docs/ARCHITECTURE.md`](ARCHITECTURE.md) (v1.8) is the master blueprint: goals, contracts, state machines, rendering math, and the full roadmap. If this page and the blueprint disagree, the blueprint wins and one of them should be fixed.

An **ADR** (Architecture Decision Record) is a short numbered note capturing one important decision: context, options, choice, consequences. ADRs are never rewritten; a later one may supersede an earlier one.

---

## 2. Current state: what exists, what does not

### 2.1 Slice 1 — content without copyright

Slice 1 answered: *where do songs come from before there is a database or a user?*

- **MIDI parser** (`MidiLyricsParser`) converts a Rock Band-style vocal chart into a `lyrics.json` timeline. A **MIDI file** is not audio; it is a list of events (note on/off, tempo, text). The parser turns those events into millisecond timings.
- **Synthetic generator** (`Karaokay.SyntheticGen`) composes three deterministic demo songs from a seed: MIDI, instrumental and vocal stems, and `lyrics.json`.
- **Importer CLI** (`Karaokay.Importer`) with `scan`, `import`, and `verify`, accepting extracted Rock Band folders (`song.ini`, `notes.mid`, `*.ogg` stems) — later extended to accept encrypted store DLC by detecting containers by content and extracting them through Onyx ([ADR-010](adr/010-onyx-subprocess-dlc-extraction.md)).
- **Room-code generator** (`RoomCodeGenerator`): four letters from a 23-letter alphabet, so **23⁴ = 279,841** codes. `I`, `O`, and `Q` are omitted because they are easy to misread.
- **45 .NET tests** at the end of the slice: 29 unit, 5 integration, eleven architecture tests.

The deep walkthrough of this slice is [`docs/learning/slice-1-walkthrough.md`](learning/slice-1-walkthrough.md).

### 2.2 Slice 2 — media over HTTP and a browser stage

Slice 2 answered: *how does a browser fetch a song and paint synchronized lyrics?*

- **Media endpoints** on the API: `GET /api/songs`, and `GET /api/songs/{songId}/{instrumental|vocals|lyrics}`. They support **HTTP range requests** and send **ETag** validators plus `Cache-Control: public, max-age=86400, immutable`.
- **Browser stage** in **React 19 + TypeScript**, built with **Vite**: a landing page at `/`, the stage at `/stage`, a hand-written pathname router, a phase machine (`picking → countdown → playing → ended`), a Web Audio engine, and a Canvas lyrics renderer.
- **Tests:** 40 **Vitest** unit tests in 7 files; 7 **Playwright** end-to-end tests in 4 specs; the .NET suite grew from 45 to **69** (34 unit, 24 integration, eleven architecture tests) after Slice 2's media endpoint tests. Numbers measured 2026-11-24.
- **CI on GitHub Actions** builds and tests both stacks, runs Playwright headless, and checks that generated golden fixtures have not drifted.

### 2.3 Slice 3 — rooms, a real queue, and phones

Slice 3 answered: *how does a party join one room and change a shared queue in real time?*

- **Real-time hub.** `StageHub` at `/hubs/stage` implements every method in the §4.3 contract:
  join, ping, enqueue (library and YouTube), move, remove, start/pause/resume,
  skip, restart, report-ended, guide-vocal volume, and stage capabilities. Clients receive
  `JoinedRoom` snapshots, sequence-numbered `QueueChanged` deltas, `PlaybackChanged`,
  `QueueItemStateChanged`, and structured `HubError` messages.
- **Rooms.** `POST /api/rooms` reserves a four-letter code in the singleton `RoomRegistry` and,
  when a database is configured, persists a `PartyRoom` row; the database unique index is the
  collision backstop. Without a connection string the room is in-memory only.
  `GET /api/rooms/{code}` returns a full snapshot and `GET /api/rooms/{code}/qr` renders the phone
  join URL as a PNG.
- **Persistence.** EF Core entities (`Song`, `PartyRoom`, `QueueItem`) and Npgsql migrations.
  (`DownloadJob` and its table arrived early with the Slice 5 work in `324da8a`; see §2.4.)
  When a connection string is configured the API migrates and syncs the demo songs at startup; when
  it is absent, the Slice 2 filesystem scan remains a graceful fallback for tests and a bare
  `dotnet run`.
- **Queue engine.** `QueueService` serializes mutations per room with a command lock, persists
  before broadcasting (memory mutates first, so a persistence failure can leave memory ahead of the
  database — review minor #9), renumbers dense positions, and emits one monotonic sequence per
  change.
  Playback at the end of Slice 3 was a deliberately small subset of §5.1: start, pause, resume,
  skip, restart, and an idempotent stage end report; Slice 4 later moved these transitions behind
  `PlaybackAuthority` and added the count-in, watchdog, and rehydration (§2.5). Reordering is
  forward-only — the playing song and ended history are the cursor and cannot be moved.
- **Phone remote.** `/remote?code=XXXX` (also `/remote` with a manual code) has a join screen, a
  lobby with the room code, a library tab, a queue tab with reorder/remove, and playback controls.
  The stage at `/stage` creates a room, shows its code and QR in a corner overlay, and renders the
  shared queue. At the end of Slice 3 its library audio still came from the local `DemoTrackPicker`;
  Slice 4 replaced that with authoritative room playback (§2.5).
- **Tests.** The .NET suite had **84 tests** at the reviewed commit: eleven architecture, 38 unit, and
  35 integration (29 passed + 6 Testcontainers tests skipped without Docker), for 78 passed / 6
  skipped. The M1 fix added 8 unit and 3 integration tests. After the early Slice 5 work, the
  follow-up hardening, Slice 4, the post-review backend fixes, and the restart-guard fix, the tree at
  that point had **197 unit + eleven architecture + 31 integration passing** (239 passed of 267
  total), with **28 Docker-gated integration tests skipped locally**; Vitest was at **133 specs in
  16 files**. The Playwright lane landed with the parallel web-client clock-sync alignment fix and
  is now **green (13/13)**. Numbers measured 2026-11-25; the current totals are in
  §4.5.

The Slice 3 review is [`docs/review/slice-3-review.md`](review/slice-3-review.md). Its M1 finding —
a guest reorder could skip a song or end the room early — is fixed; **M4 and M5 were closed by the
Slice 4 work**, and **M2 and M3 were closed by Slice 6a** (see §2.6 and
[ADR-011](adr/011-stage-claim-and-room-lifecycle.md)).

### 2.4 Slice 5 — YouTube ingestion (completed early)

Commit `324da8a` is labeled `feat(slice-4)`, but its contents implement the roadmap's **Slice 5**
scope. The project owner accepted that work as the Slice 5 deliverable and recorded the ordering
in [ADR-007](adr/007-slice-4-5-deliverable-ordering.md); the Slice 4 specification was not
rewritten.

What landed:

- **Search.** `IYouTubeService` and a CliWrap-only `YtDlpClient` search with
  `ytsearch{N}:` / `--flat-playlist --dump-single-json --skip-download --no-playlist`, sanitize the
  query, and enforce a timeout. Results map to typed DTOs.
- **Validation and cache identity.** `VideoIdValidator` enforces `^[A-Za-z0-9_-]{11}$` at every
  entry point. A filtered unique index on `Song.VideoId` deduplicates songs, and a cache hit by
  `videoId` short-circuits the download and returns `Ready`.
- **Download worker.** A bounded `Channel<DownloadJob>` (capacity 4, `BoundedChannelFullMode.Wait`)
  feeds `MediaDownloadWorker`, which moves jobs through `Queued → Resolving → Downloading →
  Transcoding → Completed/Failed`, coalesces single-flight downloads per `videoId`, retries twice
  with backoff, writes into a staging directory, and atomically moves the result under the trusted
  cache root. Progress is broadcast as `DownloadProgressChanged`; `SongReady`/`DownloadFailed`
  notify the room.
- **API and hub.** `GET/POST /api/youtube` and a range-enabled `GET /api/songs/{id}/video` exist.
  The hub implements `SearchYouTube` and `EnqueueYouTubeSong`; the contracts carry 15 client→server
  and 14 server→client methods.
- **Persistence.** `DownloadJob` and its `AddDownloadJobs` migration are live; `DownloadStage` now
  describes persisted job rows rather than existing on its own.
- **Guest UI.** `YouTubeTab` provides debounced search and enqueue; queue rows show live badges
  (`Queued`, percentage, `Ready`/cached, `Failed` + retry) driven by the room-state reducers.
- **Stage video surface.** `StageShell` renders a `<video>` element routed through the existing
  `WebAudioEngine` via one post-unlock `createMediaElementSource`, with clean audio↔video
  transitions. It consumes `PlaybackStateDto` and derives its expected position from the §5.3
  server-synchronized `serverNow` (Ping/Pong min-RTT best-of-window offset), not the raw local wall clock. Slice 4
  then made this part of the authoritative path: room playback drives the stage's library stems and
  the video surface, and the stage calibrates once against its own audio clock.
- **Stage video failure surface (2026-11-26).** A YouTube song whose cached MP4 never arrived no
  longer renders as a silent black stage: `useStageVideo` classifies media-source and play errors,
  and `StageShell` shows a visible "Video unavailable" card with Retry/Dismiss. Covered by
  `videoSync` unit tests and the `youtube-video-failure` Playwright spec.
- **Queue titles (2026-11-26).** `QueueItemDto` now carries the song title in queue broadcasts and
  snapshots, so phone/stage queue rows resolve the DTO title first, then the library join, and only
  then the `Song {id}` placeholder. Enqueue also repairs stale dedup/cache-hit rows from the real
  search-result title (a fallback title never overwrites a real one); no schema change because
  `Song.Title` already existed.
- **Stage false-unavailable fix (2026-11-26).** A transient `NETWORK_NO_SOURCE`/`readyState 0`
  window immediately after `src` assignment no longer flashes the "Video unavailable" card: the
  code-less no-source state must persist for 1 s, and a later decoded source self-heals the notice.
  The happy-path `youtube.spec.ts` e2e now records any transient card mount.
- **Tests.** Unit coverage for video-id validation, yt-dlp JSON/progress parsing, argument arrays,
  coalescing, worker transitions, and temp cleanup; integration coverage with a deterministic
  `FakeYouTubeService` (search, dedup, SignalR progress/`SongReady`, 206 range serving); Vitest for
  reducers; and a deterministic yt-dlp-shim Playwright spec.
- **FFmpeg merge fix (2026-11-26).** yt-dlp treats `--ffmpeg-location` as a literal path, so the
  development value `ffmpeg` made it warn that ffmpeg did not exist and skip the merge, leaving
  `{videoId}.fNNN.*` fragments that `FindDownloadedFile` correctly refused to promote. Bare names
  are now resolved through `PATH` (or the flag is omitted so yt-dlp does its own lookup) before the
  invocation. When a download still produces nothing, the failure message now carries the staged
  filenames plus truncated yt-dlp stderr/stdout tails, with a distinct message when only `.part`
  files remain.

The feature is complete in scope, with review majors **landed** in a follow-up change:
unsynchronized wall-clock video sync (Ping/Pong offset filter), bounded-channel backpressure on
request paths, unauthenticated/unthrottled `yt-dlp` spawning, strict H.264/AAC enforcement,
machine-specific development paths, the CI requires-Docker gate, and DTO field-parity contract
tests. The verdict and open backlog are in
[`docs/review/slice-4-review.md`](review/slice-4-review.md). The deep walkthrough is
[`docs/learning/slice-5-walkthrough.md`](learning/slice-5-walkthrough.md).

### 2.5 Slice 4 — playback authority, clock sync, authoritative stage playback

Slice 4 answered: *who is allowed to move playback, and how does every screen converge on the same position?*

- **Single writer.** `PlaybackAuthority` (`Features/PlaybackAuthority.cs`) is a `BackgroundService`
  and the only component that drives room playback. It owns a bounded `Channel` of capacity **256**
  (`BoundedChannelFullMode.Wait`, single reader) whose envelope is a `RoomCommand` plus a
  `TaskCompletionSource`. Hub methods — `StartPlayback`, `PausePlayback`, `ResumePlayback`,
  `SkipSong`, `RestartSong`, `ReportSongEnded`, and `SetGuideVocalVolume` — await that completion,
  so a phone observes the persisted-then-broadcast state on return (**read-your-writes**). The
  consume loop applies every durable transition under the room `CommandLock` and persists before
  broadcasting (§5.1 rule 6); playback + queue writes for one transition share a single
  `SaveChanges` transaction. The count-in tick is the one non-persisting broadcast: it sends
  `CountdownTicked` after releasing the command lock so a slow client can never block Pause/Skip.
  Enqueue/move stay on their direct path; removal is authority-owned because deleting the current
  item also resets playback.
- **Authority-owned count-in.** Start puts the room in `Countdown` with an anchor of "now" and four
  remaining beats. The authority broadcasts `CountdownTicked(queueItemId, remainingBeats, beatMs:
  500)` per beat (4 → 1) over a 2 s window, then auto-transitions to `Playing` with a **fresh**
  `PlaybackStartedAtUtc` anchor. `Features/PlaybackTiming.cs` pins `CountdownBeats = 4` and
  `CountdownBeatMs = 500`. Pause during the count-in is supported and parks at `Paused`/position 0
  (the phone remote enables the Pause button during the count-in in parallel); Resume starts a fresh
  anchor; Skip cancels and advances; Restart re-enters the count-in; a duplicate Start is ignored.
  The count-in is **start-only**: the advance path (song ended / skip) goes straight to `Playing`
  with a fresh anchor and never re-enters `Countdown`. The beat is deliberately fixed and
  server-authoritative: `CountdownTicked` drives the phone ring, which animates locally per tick. In
  room mode `StageShell` shows the fixed four-beat count-in carried by the Start broadcast; it does
  not decrement its dots per beat. Only the database-less local `DemoTrackPicker` derives dots from
  `lyrics.json` gaps. A hard restart mid-count-in resumes at the next due beat instead of
  replaying beats the previous process already broadcast.
- **AwaitingDownload auto-start.** Starting the room while the only candidate is still
  `Downloading` parks it in `AwaitingDownload` (§5.1 rule 3). The authority's tick loop watches the
  cursor item and begins the count-in by itself when it becomes `Ready`, guarded on the room still
  awaiting that exact item; a failed awaited download returns the room to `Idle`.
- **Duration watchdog.** A 100 ms tick considers only `Playing` rooms and fires at
  `PlaybackStartedAtUtc + Song.DurationMs + 5 s`, advancing through the **same guarded end path** as
  a stage report.
- **Duplicate-end idempotency.** One shared guard under `CommandLock` — `queueItemId ==
  CurrentQueueItemId` — means a duplicate stage report, or the watchdog firing after that report,
  can never double-advance the queue.
- **Clock sync.** `StageHub.Ping` echoes `t1` with `t2` stamped at the server, and
  `lib/signalr/clockSync.ts` keeps the last **8 samples** and publishes the **min-RTT
  best-of-window** offset plus `serverNow`. Samples slower than 250 ms are rejected before they
  enter the window; the offset is only trusted after **two** accepted samples, otherwise callers
  fall back to the receipt-time anchor. The stage uses that estimate for video position and for
  joining mid-song.
- **Authoritative stage playback.** `features/stage/playbackController.ts` (`StagePlaybackController`
  + `useStagePlayback`) subscribes to `PlaybackChanged`, loads library stems and lyrics through
  `songMedia.ts` (`/api/songs/{id}/instrumental|vocals|lyrics`, with GUID→slug catalog mapping for
  the no-DB fallback), and performs the §5.3 Layer-2 start alignment **once**:
  `seekOffset = expectedMs − audioPositionMs`. Audio is ground truth and is never re-slaved
  mid-song; a stage joining mid-song aligns to the authoritative position. Pause/resume/skip/restart
  and ended are steered from the room, with deduped `reportSongEnded`.
- **Stage UI.** Room playback takes over `StageShell`'s library mode; the local `DemoTrackPicker`
  remains an explicit fallback when room playback is idle or absent, so `npm run dev` and
  database-less Playwright still work. The guide-vocal slider routes through the hub
  (`SetGuideVocalVolume`) when a room is present. New test attributes `data-room`, `data-song-id`,
  `data-queue-item-id`, and a unified `data-phase` (including `paused`) make the takeover
  assertable. `WebAudioEngine.pause()` preserves the media position, reuses decoded buffers, and
  does not fire `onEnded`.
- **Phone remote.** `CountdownTicked` feeds `roomState.applyCountdownTick`, which renders an SVG
  countdown ring in `PlaybackControls.tsx` (§5.1 rule 5 mini progress ring). `useStageRoom` exposes
  `setGuideVocalVolume` and a test-only `window.__karaokayClockBiasMs` bias.
- **Cold-start rehydration.** `Features/RoomRehydrator.cs` plus the pure
  `Features/RoomStateMapper.cs` run in `Program.ApplyDatabaseStartupAsync` after demo seeding when a
  database is configured. One `AsNoTracking` query loads open rooms with their ordered queue and
  joined songs; positions are re-densified, playback fields and anchors restored (a `Playing` room
  keeps flowing), a dangling cursor resets to `Idle`, and stale duplicate `Playing` rows are
  demoted. `PartyRoom.QueueSequence` is now persisted with **write-ahead minting** (the sequence is
  minted before the row is written) through migration `20261125160000_AddRoomQueueSequence`
  (`Rooms.QueueSequence bigint NOT NULL DEFAULT 0`) and restored via
  `RoomRegistry.RestoreQueueSequence`. Without a connection string rehydration is a no-op, so
  no-database mode is unchanged.
- **Testability.** `QueueService` takes an injectable `TimeProvider` so tests can drive anchors;
  `PlaybackAuthority` has the same internal seam plus a tick-interval override. `QueueOrdering` also
  protects the count-in cursor item from moves.
- **Tests.** At Slice 4 completion the tree had **197 unit + eleven architecture + 31 integration
  passing** (239 passed of 267), with **28 Docker-gated integration tests skipped locally** (CI runs
  them). The Slice 4
  coverage includes the five Docker-gated integration tests (two-phase Start broadcast and tick
  contract, ±30 ms pause/resume, the watchdog, duplicate-end, cold-restart rehydration) plus new
  authority unit tests for `AwaitingDownload` auto-start, the `AwaitingDownload` restart guard,
  cold-restart count-in resume, and the
  command-channel write timeout. Vitest was at **133 specs in 16 files**. The Playwright lane landed
  with the parallel web-client clock-sync alignment fix; its specs (including
  `e2e/playback-authority.spec.ts` for phone-driven Start/Pause/Resume/Skip convergence and the
  +300 ms `injectDrift` hard-nudge in `e2e/youtube.spec.ts`) are now **green (13/13)**. These
  backend fixes plus that alignment fix are what make the E2E lane reproducible. The current totals
  are in §4.5.

The implementation choices and the two blueprint filename corrections are recorded in
[ADR-008](adr/008-slice-4-playback-authority-decisions.md); the completion follow-up is in the
[Slice 4 review](review/slice-4-review.md). The deep walkthrough is
[`docs/learning/slice-4-walkthrough.md`](learning/slice-4-walkthrough.md).

### 2.6 Slice 6a — Azure zero-cost demo, cloud isolation, stage claim & room lifecycle

Slice 6a answered: *how does this same codebase run publicly on permanent free tiers without
becoming a different application?*

- **Provider switch.** `Database:Provider` selects Npgsql (unset or `postgres`, the existing
  default) or `Microsoft.EntityFrameworkCore.SqlServer` (`sqlserver`, the cloud profile). The SQL
  Server migration set lives in its own project, `src/core/Karaokay.Migrations.SqlServer`, because
  EF Core discovers migrations by context type, not folder: two sets in one assembly collide. A
  typo in the provider name fails startup when a database is configured.
- **Azure SQL wake resilience.** `SqlServerResilience` configures `EnableRetryOnFailure` with
  **9 retries capped at 10 s** each, a minimum cumulative window of **61 s** — just past the free
  tier's documented 60 s auto-pause wake. `SqlServerResilienceTests` pin the arithmetic.
- **Cloud profile.** `ASPNETCORE_ENVIRONMENT=cloud` loads `appsettings.cloud.json`: SQL Server,
  `MediaRoot=demo-tracks`, YouTube ingestion off, **all four media routes off**
  (`EnableMediaEndpoints=false`), and the documented room lifecycle defaults. The app **fails fast
  at startup if `ConnectionStrings:Karaokay` is empty**, so a misconfigured deployment cannot
  silently run as a database-less demo.
- **M2 — one live stage per room.** The first `Role == "stage"` join claims the room by connection
  id; disconnects free the claim and rehydrated rooms start unclaimed. A second stage gets
  `JoinAck { success: false, sessionToken: null, reason: "StageAlreadyClaimed" }` plus
  `HubError(StageAlreadyClaimed)`, **no snapshot, no membership, no group subscription**, and every
  later command fails `NotJoined`. A former guest that changes to a denied stage is removed from
  the group and announced with `ParticipantLeft`. The web stage retries only a reconnect/resync
  denial (twice, 30 s apart, dismissible) to survive its own stale claim during the server's ~30 s
  disconnect-detection window; a fresh page join never retries.
- **M3 — room lifecycle.** `RoomGarbageCollector` sweeps every 60 s and closes participant-less
  rooms idle for 120 minutes (or 30 minutes if they never had a participant). It persists
  `ClosedAtUtc`, then evicts; the unique index on `PartyRoom.Code` becomes filtered to open rooms,
  so codes are reusable after close and the finite 279,841-code space stops leaking. `POST
  /api/rooms` is limited to **6 rooms per 10 minutes per IP** (`RoomRateLimit`, configurable;
  `PermitLimit <= 0` disables the policy, which the Playwright lane uses).
- **Web client for two origins.** `VITE_API_BASE_URL` is an optional absolute API origin; when
  unset, every helper returns the same relative path as before, so dev, preview, and the offline
  Playwright lane are unchanged. When set during deployment, REST and SignalR go cross-origin to
  the Container App, with the API's CORS allow-list pointing at the Static Web App.
- **Cold-start UX.** `coldStart.ts` shows **"waking the stage…"** immediately and switches to
  **"Waking database…"** after four seconds, so a recruiter sees a branded wait through both Azure
  cold layers. `stageClaim.ts` owns the denial notice and bounded retry.
- **Zero media egress.** The cloud API serves no song bytes. The stage resolves the three demo-song
  GUIDs to `/demo-tracks/<slug>/...` on the Static Web App and loads audio/lyrics from there. The
  API image still contains `/app/demo-tracks` only so the startup seeder can populate the `Songs`
  table. `CloudIsolationIntegrationTests` assert the four media routes 404; the live smoke asserts
  no `/api/songs/{id}/(instrumental|vocals|lyrics)` request during playback.
- **Deployment artifacts.** `infra/azure/main.bicep` (Log Analytics 5 GB/month free grant with a
  ~0.16 GB/day hard cap, Azure SQL free
  offer `GP_S_Gen5_2` with `AutoPause`, Container Apps Consumption `minReplicas: 0`,
  `maxReplicas: 1`, sticky sessions, a 310 s `/healthz` startup budget, and Static Web Apps Free),
  `infra/azure/api.Dockerfile` with a non-root user and the in-image demo tracks, root
  `.dockerignore`, and `src/clients/web/public/staticwebapp.config.json` (immutable demo-asset
  caching, SPA fallback excluding `/api`/`/hubs`, `.opus → audio/ogg`).
- **Workflows.** `deploy-demo.yml` is manual (`workflow_dispatch`) and runs checkout → Azure login →
  resource group → GHCR image (`sha-<short>` + `latest`) → bicep deployment → SWA token → Node 24
  build with `VITE_API_BASE_URL` → `static-web-apps-deploy@v1` with `skip_app_build: true` → a
  summary with both URLs. `live-smoke.yml` runs weekly and is a green no-op until `LIVE_DEMO_URL`
  exists; then it runs the 90 s-budget Playwright live spec and uploads the report on failure.
- **Deploy-ready, not deployed.** No live URL is committed. The README carries a clearly marked
  placeholder and the badge slug placeholder; the operator fills both after the first deploy.
- **Tests at Slice 6a completion.** .NET: **350 passed + 47 skipped locally** (242 unit + 13 architecture + 95 integration),
  and **397 passed with Docker** (CI runs the 47 Docker-gated tests). The new coverage includes
  the provider matrix (PostgreSQL + SQL Server), cloud isolation, retry simulation, the stage
  claim/denial contract, room GC, and the room-creation rate limit. Web: **186 Vitest tests in 20
  files**; the default Playwright lane is **13/13**, and `test:e2e:live` is the separately gated
  live smoke.
- **Decisions.** [ADR-011](adr/011-stage-claim-and-room-lifecycle.md) records the claim and
  lifecycle rules; [ADR-012](adr/012-slice-6a-cloud-persistence-and-deployment.md) records the
  provider split, retry budget, zero-egress media path, direct-origin SignalR, GHCR choice, and the
  `staticwebapp.config.json` filename reconciliation.

### 2.7 Slice 6b — self-hosted deployment, API-served SPA, and the dev-LAN phone flow

Slice 6b answered: *how does the same codebase run as the real self-hosted product at home, and how
does a developer test a real phone before deploying?*

- **LXC creation and provisioning.** `scripts/proxmox/create-karaokay-lxc.sh` runs on the Proxmox
  VE host, prompts for CTID/hostname/IP/gateway/DNS/root password (plus sizing/storage/template and
  PublicBaseUrl/NPM-IP), creates an **unprivileged** Debian 12/13 container, pushes the provisioner,
  and runs it. Re-running against an existing CTID skips creation. It forwards
  `PUBLIC_BASE_URL`/`NPM_LXC_IP` only for non-blank answers, so blanks keep the values stored in the
  container; the NPM IP is required on the first run.
  `scripts/proxmox/provision-karaokay.sh` is idempotent: apt FFmpeg/PostgreSQL/Python+venv/ufw, the
  Microsoft repo + `aspnetcore-runtime-10.0`, a Deno ≥2.3 gate, the `karaokay` user,
  `/opt/karaokay/{app,media/library,ytdlp-cache,yt-dlp}`, and a yt-dlp venv created as `karaokay`
  (never `pip` as root). It generates the Postgres password **once** and reuses it from
  `/etc/karaokay/karaokay.env` on re-runs, aligns the role/database, writes the env file (`0640`,
  `root:karaokay`) with exactly the §6 keys, keeps PostgreSQL loopback-only, allows `5255/tcp` only
  from the NPM IP (plus the optional Proxmox-host health rule), and installs + **enables** the unit
  without starting it.
- **Hardened unit.** `scripts/proxmox/karaokay-api.service` runs as `karaokay` from
  `/opt/karaokay/app`, loads `EnvironmentFile=/etc/karaokay/karaokay.env`, and carries
  `NoNewPrivileges`, `PrivateTmp`, `ProtectSystem=strict`, `ProtectHome`, writable media/cache
  paths, the kernel/control-group protections, `RestrictSUIDSGID`, and `LockPersonality`
  ([ARCHITECTURE.md §7](ARCHITECTURE.md#slice-6b--self-hosted-deployment-proxmox-lxc-bare-metal-systemd-reverse-proxied-public-access)).
- **Deploy and update.** `scripts/deploy-selfhost.sh root@<lxc-ip>` publishes the API in Release,
  runs `npm ci` + `npm run build`, rsyncs the app root **without** `--delete` and `wwwroot` **with**
  `--delete`, chowns to `karaokay`, restarts the unit, and polls `/healthz` for 120 s (dumping
  `journalctl` on failure). EF migrations apply at API startup, so restart is the migrate step.
- **API-served SPA.** When `<contentRoot>/wwwroot/index.html` exists, the API enables default/static
  files and maps a **custom** fallback. It returns 404 for `/api` and
  `/hubs` on segment boundaries (so `/apifoo` and `/hubsX` still serve the shell), 405 for
  non-GET/HEAD, `index.html` for unknown extensionless paths, and 404 for unknown paths that contain
  a dot (the framework fallback pattern is `{*path:nonfile}`). Without a `wwwroot`, dev/test/cloud
  behavior is exactly as before.
- **Forwarded headers.** `UseForwardedHeaders` is registered first and only when
  `ForwardedHeaders:KnownProxies` is non-empty. The trust lists are cleared through
  `KnownIPNetworks.Clear()` + `KnownProxies.Clear()` (net10 has no single-call clear method;
  `KnownNetworks` is obsolete), then the configured IPs are parsed into `KnownProxies` for
  `XForwardedFor | XForwardedProto | XForwardedHost`. A malformed IP fails startup by design.
- **Self-host configuration.** `src/apps/Karaokay.Api/appsettings.selfhost.json` pins the non-secret
  defaults: `Database:Provider=postgres`, YouTube on, `PublicBaseUrl=https://karaokay.delvserv.duckdns.org`,
  `MediaRoot=/opt/karaokay/media/library`, and the yt-dlp paths. Its CORS array is
  `[localhost:5173, 127.0.0.1:5173, the public origin]`; the env file overrides only index `__0`,
  replacing `http://localhost:5173` with the public origin (which also appears at `__2`), so the
  effective list is `[public, http://127.0.0.1:5173, public]` — one loopback origin remains;
  harmless, and documented in
  [self-hosting.md §6](self-hosting.md#6-configuration).
- **M6 closed.** The AppHost now uses `AddParameter("postgres-password", secret: true)` with **no**
  literal (a source-scan test pins it), and both AppHost and Api project files carry
  `UserSecretsId`s. Developers set the value once:

  ```bash
  dotnet user-secrets set "Parameters:postgres-password" "<value>" --project src/apps/Karaokay.AppHost
  ```

  Dashboard-entered parameters now persist via user secrets (previously the Noop manager). The
  persisted `karaokay-postgres-data` volume keeps old credentials, so switching from the committed
  literal requires a **one-time** `docker volume rm karaokay-postgres-data`. A Docker-gated
  `Aspire.Hosting.Testing` test boots the AppHost with the supplied password and asserts the API is
  healthy and migrated; it skips locally (~1 min) without Docker and hard-fails in CI, which starts
  a real Postgres container.
- **Dev-LAN flow.** `package.json` gains `"dev:lan": "vite --host 0.0.0.0"` (plain `dev` stays
  loopback). The shared Vite proxy for `/api` and `/hubs` uses `changeOrigin: false`, so a stage
  loaded at `http://<dev-LAN-IP>:5173/stage` derives that host in the QR
  (`http://<dev-LAN-IP>:5173/remote?code=…`); `PublicBaseUrl` still wins when set. Preview's proxied
  `Host` changes too, which no spec asserts (the new self-host spec does not use the proxy).
- **Self-host e2e.** `e2e/selfhost-production.spec.ts` is hermetic: it builds the real bundle into a
  temporary content root's `wwwroot`, boots a DB-less `selfhost`-environment API on an ephemeral
  port with `PublicBaseUrl` set, asserts `/stage` serves the SPA shell, decodes the QR PNG
  (`jsqr` + `pngjs`) to exactly the https public URL, and joins `/remote?code=` from a second
  context to queue a song the stage observes over SignalR.
- **Tests and CI (at the Slice 6b snapshot; current totals are in §2.9).** .NET: **371 passed / 48 skipped** locally (242 unit, 13 architecture, 116
  integration + 48 Docker-gated), with a 0-warning build. Vitest: **191 tests in 21 files**. The
  default Playwright lane is **16/16** including the three self-host tests, green twice with no
  strays. `shellcheck` + `bash -n` are clean on all scripts, and `ci.yml` gained a shellcheck step.
  `systemd-analyze verify` is clean against a `/bin/true` `ExecStart` copy; the real unit only fails
  on a box whose `dotnet` is a snap install (the LXC path is `/usr/bin/dotnet`).
- **Decisions.** [ADR-009](adr/009-self-hosted-lxc-behind-reverse-proxy.md) records the topology:
  one unprivileged LXC, bare-metal systemd, NPM-owned TLS, one same-origin upstream, loopback-only
  PostgreSQL, and locked-down forwarded headers.

### 2.8 Slice 7 — Android C++ Oboe audio engine

Slice 7 answered: *how does a TV box with a USB microphone and an HDMI output become a low-latency
karaoke mixer, given independent clocks and no cross-device resampler?* The answer is a native Oboe
engine, wrapped in a `.NET for Android` debug host and proven as far as a Linux machine can prove it.

**Native engine (`src/clients/stage-android/native/karaoke-audio/`).**

- **One seam, two flavors.** `audio_streams.h` is the only audio interface `oboe_engine.cpp` sees.
  `stream_oboe.cpp` + `media_ndk.cpp` implement it for the NDK; `stream_fake.cpp` +
  `media_fake.cpp` implement it for the desktop gtest harness. The engine, decoder state machine,
  mixer, reverb, ring, and drift compensator are the same code in both.
- **Callback graph.** The input callback (Float/mono/48 kHz, low-latency, Exclusive→Shared) writes
  an 8192-frame SPSC ring; the output callback (Float/stereo/48 kHz, Usage::Game, ContentType::Music,
  buffer = burst × 2) reads the ring, runs the 3-bus mixer, applies the reverb wet bus, and corrects
  drift. No locks, no allocations, no JNI in either callback.
- **SPSC ring.** 8192 frames (~171 ms), power-of-two, one preallocated block. Payload cells are
  relaxed `std::atomic<float>`; head/tail carry acquire/release. The producer never blocks and drops
  the oldest samples on overrun (counted); the consumer copy-then-CAS-publishes its tail and retries
  if a drop stole the range. `reset()` drains via CAS, so a decoder swap cannot move a cursor
  backwards.
- **Mixer.** `out[t] = musicGain*music[t] + guideGain*guide[t] +
  micGain*(dryMicGain*mic[t] + reverbWet*schroeder(mic[t]))`. `dryMicGain` defaults to **0**;
  `reverbWet` to **0.25**, so live vocals are monitored through the reverb bus (HDMI slapback
  prevention).
- **Schroeder reverb.** 8 combs (1557/1617/1491/1422/1277/1356/1188/1116), feedback 0.84, damping
  0.2, 4 allpasses (225/556/441/341) with gain 0.5, stereo combs offset by ±11 samples, plus
  Freeverb's 0.015 input scaling so the wet knob is the only level control.
- **Drift compensation.** Target 4096 frames; low/high marks 0.35 N / 0.65 N; duplicate or drop one
  sample, at most once per 100 ms (4800 frames). The decision is taken pre-burst so the correction is
  not one callback stale. Telemetry is published through atomics plus a single-writer seqlock for the
  "corrections in the last second" window.
- **Decoder.** `decoder_amedia.cpp` runs AMediaExtractor + AMediaCodec on a control-plane thread,
  converts 16-bit or float codec output to interleaved stereo float at 48 kHz, honours
  `AMediaCodecBufferInfo.offset/size`, and feeds an 8192-frame playback ring. Opus-in-Ogg is always
  48 kHz, so the pre-format-change check is safe. The desktop fake extractor parses the real
  `OpusHead`; the fake codec serves PCM decoded by FFmpeg from the committed demo stems, proving
  demux→codec-state-machine→conversion→ring→position plumbing against a reference (not on-device
  MediaCodec behaviour).
- **YouTube path.** `youtube_pcm_jni.cpp` receives ExoPlayer PCM into a dedicated stereo SPSC ring
  (mono duplicated; channel counts other than 1/2 rejected), replacing the stem buses when
  `engine_set_source(YouTube)` is selected. `engine_get_position_ms()` is the pacing clock; the C#
  `BaseAudioProcessor` is Slice 8.
- **C ABI.** `engine_start/stop/load_track/load_guide/set_gains/get_position_ms/get_drift_stats`,
  plus `set_source` (implemented and bound), while `get_gains` and `youtube_push_pcm` remain reserved
  for Slice 8. `KaraokeDriftStats` is a 72-byte POD with a `struct_size` version handshake. Loading a
  track joins and clears **both** decoders first (reload the guide after a song switch); a failed load
  leaves no source and resets the media clock.
- **Real-time guard.** Debug-only `rt_guard` records global `operator new/delete` calls and
  `rt::Mutex` acquisitions inside either callback. The option defaults **OFF**; the tests flavor
  forces it ON. The guard suite drives the real callbacks and includes a negative control; CI runs it
  directly and requires 4 passes / 0 skips.

**Tests and stress.** The desktop suite is **7 binaries and 44 gtest cases**: ring 9, drift 10,
decoder 3, mixer 7, reverb 7, realtime guard 4, engine lifecycle 4. Highlights: a 1M-frame,
5-repeat concurrent overrun test with exact `delivered + dropped == produced` accounting; ±80 ppm
drift recovery with a 100 ms correction bound; 10-repeat seqlock snapshots plus a forced
future-frame exclusion; an FFmpeg reference decode of both committed stems; and four decoder
lifecycle tests. Stress runs: ring 50/50, drift 20/20, engine 10/10.

**App side (`src/clients/stage-android/`).**

- **Project.** `Karaokay.Stage.csproj` targets `net10.0-android`, `SupportedOSPlatformVersion=29`
  (MediaCodec Opus needs Android 10+; the device is Android 12+), `RuntimeIdentifiers=android-arm64`.
  It is deliberately **not** in `karaokay.sln`, so a root `dotnet build` never needs the Android
  workload.
- **Native packaging.** .NET for Android has **no `AndroidCmakeLibrary` build action** — the
  documented items are `AndroidNativeLibrary`, `AndroidLibrary`, `AndroidGradleProject`, etc., and
  the workload targets contain no CMake item. The csproj therefore runs the NDK CMake toolchain in an
  incremental MSBuild target (`_KaraokeAudioBuildNative`), writes
  `native-libs/libkaraoke-audio.so`, and feeds it to `@(AndroidNativeLibrary)` with `%(Abi)`. The
  Android link adds `mediandk` (for AMediaExtractor/AMediaCodec) and `-Wl,--no-undefined`.
- **Managed bridge.** `Audio/AudioEngineInterop.cs` uses `[LibraryImport]` with UTF-8 string
  marshalling and the C calling convention, mirrors `KaraokeDriftStats` field-for-field, validates the
  72-byte size and ABI version, and loads `libkaraoke-audio.so` with
  `JavaSystem.LoadLibrary("karaoke-audio")`. Defaults are `dryMicGain = 0`, `reverbWet = 0.25`.
- **Debug host.** `Platforms/Android/MainActivity.cs` is a leanback activity that requests
  `RECORD_AUDIO`, enumerates USB devices for the log, starts/stops the engine with the activity
  lifecycle, and toggles the overlay with OK/MENU. `Stage/DriftStatsOverlay.cs` polls
  `engine_get_drift_stats` at 10 Hz and draws ring fill against the 35/65 % marks and 50 % target,
  corrections/sec, over/underruns, callback counts, and position. The manifest declares leanback,
  `RECORD_AUDIO`, optional microphone and USB-host features; all images are vector XML.
- **CI and checklist.** `native-audio` runs the desktop suite plus the release/no-guard build and the
  strict guard gate. `android-native` installs the workload and JDK 17, discovers/installs the NDK,
  builds the Debug arm64 APK from the csproj, and asserts `lib/arm64-v8a/libkaraoke-audio.so` is
  inside it. The on-device procedure is [`docs/tv-checklist.md`](tv-checklist.md).

**Review history.** The first independent audit returned **BLOCK** on three majors: the Android link
was missing `mediandk`; the NDK codec ignored `bufferInfo.offset/size` (feeding padding into the PCM
ring); and a song swap started the new decoder before joining the old one (two producers on one
ring). Six should-fix and ten nit findings accompanied them. All were fixed. The re-audit found nine
more: the SPSC failed-CAS copy was a formal data race (payload cells became relaxed atomics), the
overrun and seqlock tests were too weak (now exact/accounted and repeated), the load lifecycle was
undocumented (now in the header/README/XML doc and covered by four engine tests), and the guard
default/honesty/CI issues were corrected. Final verdict: **SHIP-WITH-NITS**
([`slice-7`](review/slice-7-review.md)). Implementation decisions are in
[ADR-014](adr/014-slice-7-native-audio-implementation.md).

**Honest caveats.** This machine has no Android SDK/NDK, so the csproj/NDK path, the `mediandk` link,
and APK packaging are correct-by-construction and proven by the first `android-native` CI run. The
desktop fake codec cannot prove device MediaCodec behaviour. Drum-test latency and the 10-minute
±0.05 % drift graph are the manual [`tv-checklist`](tv-checklist.md). The §6.2-permitted
concurrent/unordered stream open is deferred to on-device validation; sequential open plus the
timestamp probe shipped.

### 2.9 Slice 8 — Android TV stage, decision parity, and final hardening

Slice 8 answered: *how does the TV become the flagship stage without forking the renderer contract,
and what keeps a live party from leaking rooms, queues, or connections?*

**The decision core.** Instead of porting the renderer into `net10.0-android` (where the Linux CI
lane cannot build it), Slice 8 puts every testable decision in a plain `net10.0`
`Karaokay.Stage.Core` project: the `decisions.ts` port (active line, word chains, syllable fills,
dot states), `lyrics.json` loading, the `layout.ts` port with an injectable `TextMeasurer`, the
clock-sync/stage-claim/delta policies, the `roomState.ts` reducers over `Karaokay.Contracts`, the
pure video-pacing decision, and `RoomConnectionService` (reconnect ladder, snapshot rejoin,
single-flight resync, Ping/Pong samples, ended-report dedup). It references the canonical C# hub
contracts directly, so there is no third hand-maintained DTO copy.

**Golden parity, honestly.** The web exporter owns the fixtures in
`src/clients/web/fixtures/golden/stage-clock/*.json`. `Karaokay.Stage.Tests` replays each of the
three demo songs at 100 sample times and asserts exact equality of `activeLineIndex`, every
`SyllableFills` element, and every `DotState` field, plus format version and sample-time
derivation. This proves *decision parity* on Linux without the Android workload; it does not claim
pixel parity.

**The app tour.**
- `LobbyActivity` is the leanback launcher: it shows the configured server, creates or validates a
  room, and displays the server-rendered QR PNG from `GET /api/rooms/{code}/qr`; **Start stage**
  opens `StageActivity`. The Slice 7 `MainActivity` debug host remains reachable by explicit intent.
- `KaraokeRenderer` is an `SKCanvasView` port of §6.1: 1280×720, the clip-rect sweep, word chains,
  talky italics, dim/fade, and the 1.15× pulse. `CountdownDots` draws in-song gap dots and the
  server's four-beat room count-in (never decremented locally).
- `VideoSurfaceView` plays YouTube video on a `SurfaceView`. A `DefaultRenderersFactory` subclass
  substitutes a forwarding audio sink; a managed `BaseAudioProcessor` captures float PCM and pushes
  it into the engine's YouTube ring through `engine_youtube_push_pcm`. No `AudioTrack` is opened, so
  the engine is the only audible path and the live mic still mixes over the video.
- `PcmResampler` converts mono→stereo and arbitrary supported rates→48 kHz with linear
  interpolation and a one-frame carry; more than two channels raises a visible error rather than
  dropping audio. A `startMs` offset plus `RebaseStartOffset(seekTarget, enginePosition)` keeps the
  engine/media clock correct mid-song and after hard seeks. `VideoPacing` hard-seeks beyond 120 ms
  and applies the bounded 1 ± 0.005 nudge in the 40–120 ms band.
- The corner QR overlay persists during songs; `Assets/settings.json` holds the editable
  `serverBaseUrl`; the manifest enables cleartext for dev/self-host HTTP.

**Cross-cutting hardening.** The collector now enforces an absolute 12 h room-age cap in addition
to the idle budgets, closes even rooms with live participants, and broadcasts `RoomClosed` with a
distinct max-age/idle reason before eviction (a failed broadcast cannot block collection). The queue
has an admission cap (`Queue:MaxQueueLength`, default 50) returning `QueueFull` for both library and
YouTube enqueues while snapshots stay complete; the phone maps it to clear copy. Reconnect coverage
now includes rapid stage flaps, guest churn, missed deltas, and claim deny/reclaim cycles, and the
recruiter finale waits for the durable next-queue-item signal rather than the transient `ended`
phase. README gained a real CI badge, a Mermaid diagram, an ADR index, and a generator-only GIF path
(no committed binary media).

**Test totals.** Stage.Tests **89/89** (including golden parity); .NET **471 passed / 52
Docker-gated skipped** (Unit 253, Architecture 13, Integration 116 passed); Vitest **200** in 22
files; Playwright **17/17** twice (finale 51.2 s / 50.6 s); the native engine stays at 44 gtest
cases. The three-round audit ended at **SHIP-WITH-NITS**
([`slice-8`](review/slice-8-review.md)); decisions are in
[ADR-015](adr/015-slice-8-android-stage-implementation.md) and
[ADR-016](adr/016-slice-8-cross-cutting-hardening.md).

**Honest caveats.** The Android app is **locally buildable and was built locally on 2026-12-03** with
a user-local toolchain (SDK 10.0.115, Temurin JDK 17, platform 36, build-tools 36.0.0, CMake 3.22.1,
NDK 27.2.12479018, `Microsoft.Android.Sdk.Linux` 36.1.118). The Debug arm64 APK was produced with
0 warnings/0 errors and contains `lib/arm64-v8a/libkaraoke-audio.so`; `android-native` remains the
independent CI confirmation. The 52 Docker-gated integration tests run in CI. The on-device behavior
(44.1 kHz pitch/tempo, stereo, >2-channel rejection, no double AudioTrack, reconnect, hard-seek
recovery, EOS/auto-advance, corner QR) is the [`tv-checklist`](tv-checklist.md). The live Azure URL
remains the README's operator placeholder.

### 2.10 What is NOT built yet

The roadmap itself is complete: every product component is built. What remains is **operator-gated
provenance**, not missing code.

- **Docker Compose server image (secondary home-server path).** No
  `infra/docker/server.Dockerfile` or Compose stack exists; only the Azure demo image from Slice 6a
  does. The delivered self-host path is the bare-metal systemd deployment in §2.7.
- **A locally built Android APK and on-device TV proof.** The Slice 8 app and its Stage.Core parity
  harness are delivered, and the Debug arm64 APK has now been built locally (user-local SDK/JDK/NDK;
  see [ADR-015](adr/015-slice-8-android-stage-implementation.md) Addendum 3). `android-native` remains
  the independent CI confirmation; the on-device behavior is the
  [`tv-checklist`](tv-checklist.md).
- **A deployed live Azure URL.** The demo remains deploy-ready; the README URL and live badge are
  explicit placeholders until an operator supplies the documented secrets and runs the deploy
  workflow.
- **Docker-gated integration proof on this machine.** The 52 Testcontainers PostgreSQL/SQL Server
  tests skip locally without Docker and run in CI.

Authoritative playback, phone-driven stage library audio, cold-start rehydration, the browser API
client for library audio, YouTube ingestion, room lifecycle, stage trust, the self-hosted deployment,
the native audio engine, and the Android TV stage are all built — see §2.4–§2.9.

`src/clients/web/src/features/remote/` is no longer a placeholder: it is the phone remote.

### 2.11 Code-level backlog from the 2026-11-30 re-audit

Known nits from the independent Slice 6a/6b re-audit. None blocks shipping; recorded so they are
not rediscovered.

- **N-a — order-dependent lifecycle assertion.** `RoomLifecycleIntegrationTests.cs:64` asserts
  `CollectAsync()` over the whole registry; it becomes order-dependent the moment a second test
  joins that fixture. Scope the assertion to the room it created.
- **N-b — duplicate `JoinRoom` invokes.** The `useStageRoom` retry controller and
  `StageClient.resync` can issue two concurrent `JoinRoom` invokes. Noisy but harmless (the hub is
  idempotent for an existing participant); dedupe if it ever shows up in logs.
- **N-c — systemd hardening follow-ups.** Add `PrivateDevices`, `RestrictAddressFamilies`,
  `SystemCallFilter`, `MemoryMax`, and redirect `DENO_DIR` out of the read-only home
  (`ProtectSystem=strict`) into a `ReadWritePaths` cache directory for yt-dlp's Deno challenge.
- **N-d — secrets on a short-lived local command line.** `create-karaokay-lxc.sh:154` passes the
  root password on the `pct create` command line, and `provision-karaokay.sh:193-195` puts the DB
  password in `psql` argv. Local and short-lived; accept, or move to stdin/env later.
- **N-e — bare template fallback.** `create-karaokay-lxc.sh:125-127` falls back to the bare name
  `debian-12-standard` when `pveam available` is empty, producing a less actionable downstream
  error; fail with the `pveam update` hint instead.
- **N-f — self-host deploy has no rollback.** `deploy-selfhost.sh` leaves the new build in place
  with `Restart=always` when the post-restart health check fails. Consider keeping the previous
  publish directory and swapping back on failure.
- **N-g — unsupported Playwright invocation.** `npx --prefix src/clients/web playwright test` runs
  from the repo root without config and executes Vitest files inside Playwright. The supported lane
  is `npm --prefix src/clients/web run test:e2e`.
- **N-h — inconsistent DB fixture lifetime.** `PostgresApiFixture` is per-class, so its four
  consumer classes each pay for one container, while SQL Server uses a collection fixture.
  Consider a PostgreSQL collection to cut container churn and startup time.
- **N-i — three design-time connection-string literals.** `KaraokayDbContext` plus the two
  design-time factories now carry three literals, widening the drift surface noted in the 6a
  review. Consolidate into shared design-time constants.

---

## 3. Folder-by-folder tour of the repository root

Generated folders (`bin/`, `obj/`, `node_modules/`, `dist/`) are omitted:

```text
karaokay/
├── .editorconfig / .gitignore / .dockerignore
├── .github/
│   ├── scripts/check-binary-media.sh
│   └── workflows/{ci,deploy-demo,live-smoke}.yml
├── Directory.Build.props
├── Directory.Packages.props
├── karaokay.sln
├── opencode.json
├── infra/
│   └── azure/{main.bicep,api.Dockerfile}
├── scripts/
│   ├── proxmox/{create-karaokay-lxc.sh,provision-karaokay.sh,karaokay-api.service}
│   └── deploy-selfhost.sh      # publish + web build + rsync + restart + health poll
├── docs/
│   ├── ARCHITECTURE.md
│   ├── PROJECT_STATE.md      # living snapshot (this file)
│   ├── self-hosting.md       # delivered Slice 6b operator guide
│   ├── tv-checklist.md       # Slice 7 on-device smoke checklist
│   ├── adr/                  # 001–014
│   ├── learning/
│   │   ├── slice-1-walkthrough.md
│   │   ├── slice-2-walkthrough.md
│   │   ├── slice-3-walkthrough.md
│   │   ├── slice-4-walkthrough.md
│   │   ├── slice-5-walkthrough.md
│   │   ├── slice-6-walkthrough.md
│   │   └── slice-7-walkthrough.md
│   └── review/{slice-1,slice-2,slice-3,slice-4,slice-6a,slice-6b,slice-7}-review.md
└── src/
    ├── apps/  core/  tools/  tests/
    └── clients/
        ├── web/                 # React 19 stage + phone remote
        └── stage-android/       # .NET for Android debug host (deliberately not in the .sln)
            ├── Audio/ Stage/ Platforms/Android/ Resources/
            └── native/karaoke-audio/   # C++20 engine + desktop fake harness + gtest
```

### 3.1 `.github/`

- **`.github/workflows/ci.yml`** is the **CI** (Continuous Integration) recipe GitHub runs on every push and pull request to `main`: install FFmpeg and .NET, build, run .NET tests, install Node, run Vitest, build the web app, install Chromium, run Playwright, regenerate golden fixtures, and fail if they changed. It also installs **shellcheck** and lints `scripts/proxmox/*.sh`, `scripts/deploy-selfhost.sh`, and `.github/scripts/*.sh`. Two Slice 7 jobs join it: **`native-audio`** builds and runs the C++ gtest suite on the desktop, then rebuilds the library Release with the realtime guard off, and asserts the guard suite runs 4 tests with 0 skips; **`android-native`** installs the .NET Android workload and JDK 17, discovers/installs the NDK, builds the Debug `arm64-v8a` APK through the csproj, and asserts `lib/arm64-v8a/libkaraoke-audio.so` is inside it.
- **`.github/workflows/deploy-demo.yml`** is the manual Azure deployment (Slice 6a): it logs in with `AZURE_CREDENTIALS`, pushes the API image to GHCR, deploys `infra/azure/main.bicep`, builds the SPA with the deployed API URL, and uploads `dist/` to Static Web Apps. It never runs on push by default.
- **`.github/workflows/live-smoke.yml`** runs the live Playwright smoke weekly. It exits green without doing anything until the `LIVE_DEMO_URL` secret is set, then exercises the real cold boot, room join, playback, and zero-egress media path.
- **`.github/scripts/check-binary-media.sh`** enforces C2. It inspects tracked files only (`git ls-files`) and their committed sizes (`git cat-file -s`). Any audio, video, or image file larger than **100 KiB** outside `public/demo-tracks/` fails CI. The demo tracks are allowed because they are generated public-domain content.

### 3.2 `.editorconfig`

**EditorConfig** tells editors how to format files: UTF-8, LF line endings, final newline, trimmed trailing whitespace, 4-space C# and 2-space JSON/YAML/project files. These are style suggestions, not build failures: `EnforceCodeStyleInBuild` is off, so only compiler/analyzer settings in `Directory.Build.props` gate CI.

### 3.3 `.gitignore`

The standard .NET ignore list plus `node_modules/`, `dist/`, `playwright-report/`, `test-results/`, `media/` (local libraries), and `*.mp4`/`*.mkv`/`*.webm` as a second guard against committing downloads.

### 3.4 `Directory.Build.props` — one build configuration for all projects

**MSBuild** is the build engine behind `dotnet build`. A `Directory.Build.props` file is imported automatically by every project beneath it, so shared settings live in one place.

| Setting | Meaning |
|---|---|
| `TargetFramework=net10.0` | Compile against **.NET 10**; a target framework (TFM) is the version/flavour of .NET a project runs on. |
| `LangVersion=latest` | Use the newest C# features — for example collection expressions, introduced in C# 12 — compiled as C# 14 because `latest` on .NET 10 selects it. |
| `Nullable=enable` | Nullable reference types on; the compiler warns when something may be `null`, making "absent" explicit. |
| `ImplicitUsings=enable` | Common `using` lines are added automatically. |
| `AnalysisLevel=latest-recommended` | Enable the recommended code-quality analyzer rules (`CAxxxx`). |
| `TreatWarningsAsErrors=true` | Any warning fails the build; green means zero warnings. |
| `InvariantGlobalization=true` | Skip culture-specific data (ICU/NLS) so casing, sorting, and number formatting do not depend on the machine's locale. Essential for byte-exact fixtures. `Karaokay.Api` and `Karaokay.IntegrationTests` override it to `false` because `Microsoft.Data.SqlClient` rejects invariant mode; everything else stays invariant (see [ADR-013](adr/013-sqlclient-invariant-globalization-override.md)). |

Invariant globalization is the default, not a one-way door. The two processes that open a SQL Server
connection — `Karaokay.Api` and the integration testhost — set `<InvariantGlobalization>false</InvariantGlobalization>`
in their project files, because SqlClient requires culture data; the repo-wide `true` still governs
every other project, so the byte-exact fixtures keep their determinism. A future translated UI would
still need per-project culture configuration, but the forcing function turned out to be a database
driver, not localization. See [ADR-013](adr/013-sqlclient-invariant-globalization-override.md).

### 3.5 `Directory.Packages.props` — central package management

**Central Package Management** (CPM) declares every NuGet version once here, and projects reference packages without a version (`<PackageReference Include="CliWrap" />`). **NuGet** is the .NET package manager; a package is a downloadable library. Why CPM? "Which version are we on?" becomes a one-file question, and two projects cannot silently use different versions. Pinned here: xUnit, the test SDK, `Microsoft.AspNetCore.Mvc.Testing`, `Melanchall.DryWetMidi` (MIDI), and `CliWrap` (running external processes). There is no lock file; exact pins are the reproducibility mechanism.

### 3.6 `karaokay.sln` — the solution file

A **solution file** groups related projects so tools can build and test them together. It is a manifest, not code. This one contains the apps, core libraries, tools, the plain `net10.0` `Karaokay.Stage.Core` parity library, and four test projects. A **project** (`.csproj`) is one compilable unit producing a `.dll` or an executable. `dotnet build` at the root builds the solution; `dotnet test` discovers the test projects. The Android TV app (`src/clients/stage-android/Karaokay.Stage.csproj`) is deliberately **not** in the solution, so a root build never requires the Android workload; it is built explicitly against its own project.

### 3.7 `opencode.json` — AI agent routing

This project was partly built with an AI coding assistant, **OpenCode**. This file routes work: `orchestrator` plans and verifies but cannot edit files or run arbitrary shell commands; `coder` implements .NET code; `native-coder` handles Android/C++; `reviewer` audits and runs builds; `explore` searches. It does not affect the app at runtime, but it explains why some docs mention agent roles.

### 3.8 `docs/` — the written memory of the project

- **`ARCHITECTURE.md`** — the master blueprint: constraints, system diagram, folder layout, the `lyrics.json` contract, EF Core entities, SignalR contracts, the room state machine, sweep-fill math, the Android audio plan, and all nine slices (including the 6a/6b split) with Definition-of-Done prompts.
- **`adr/`** — sixteen Architecture Decision Records:

| ADR | Decision in one line |
|---|---|
| [001](adr/001-single-replica-signalr-azure.md) | Run SignalR on one scale-to-zero Azure Container App replica with sticky sessions, avoiding paid SignalR/Redis. |
| [002](adr/002-android-oboe-hdmi-usb-drift.md) | Build a full-duplex Oboe engine for USB mic → HDMI, with manual clock-drift compensation. |
| [003](adr/003-dual-mode-stage-web-vs-native.md) | Ship web and native stages that share one decision-level renderer contract. |
| [004](adr/004-dual-source-media-pipeline.md) | Support Rock Band multitracks and YouTube downloads through one queue/stage, with cloud ingestion disabled. |
| [005](adr/005-slice-1-blueprint-reconciliations.md) | Correct the blueprint after Slice 1: 23-letter codes / 279,841 combinations, reflection-based rules, code-level validation. |
| [006](adr/006-line-wrapping-ownership.md) | The renderer owns glyph-measured wrapping; the importer stores only explicit line breaks. |
| [007](adr/007-slice-4-5-deliverable-ordering.md) | Slice 5 YouTube ingestion landed early in a commit labeled Slice 4; the original Slice 4 scope stays open. |
| [008](adr/008-slice-4-playback-authority-decisions.md) | Slice 4 completion: bounded command-channel authority, fixed 500 ms count-in beat, persisted queue sequence, injectable clock, and blueprint filename reconciliation. |
| [009](adr/009-self-hosted-lxc-behind-reverse-proxy.md) | Self-hosted production runs as bare-metal systemd services in an unprivileged Proxmox LXC behind the operator's NPM, with one same-origin upstream and forwarded headers. |
| [010](adr/010-onyx-subprocess-dlc-extraction.md) | Decrypt Rock Band DLC by invoking the GPL Onyx toolkit as an external subprocess (never bundled), keeping decryption code/keys out of the importer. |
| [011](adr/011-stage-claim-and-room-lifecycle.md) | One live stage per room claimed by connection, total denial semantics, idle-room GC with reusable codes, and a per-IP room-creation limit (closes slice-3 M2/M3). |
| [012](adr/012-slice-6a-cloud-persistence-and-deployment.md) | Config-driven EF provider + separate SQL Server migrations assembly, 61 s retry budget, zero-egress demo media, direct-origin SignalR, public GHCR image, and the `staticwebapp.config.json` filename fix. |
| [013](adr/013-sqlclient-invariant-globalization-override.md) | Keep repo-wide invariant globalization, but override it to `false` in `Karaokay.Api` and `Karaokay.IntegrationTests` because SqlClient rejects invariant mode. |
| [014](adr/014-slice-7-native-audio-implementation.md) | Slice 7 implementation: custom MSBuild→CMake→NDK packaging because no CMake build action exists, fake-harness scope, sequential open + timestamp probe, pre-burst drift, Freeverb scaling, `Unprocessed` input, load replacement semantics, debug-only guard, and the two CI lanes. |
| [015](adr/015-slice-8-android-stage-implementation.md) | Slice 8 Android stage: a plain `net10.0` decision/sync core for Linux parity, SkiaSharp renderer, server QR lobby, no-AudioTrack ExoPlayer PCM capture through the C ABI, `settings.json`, and the locally proven + CI-confirmed build provenance. |
| [016](adr/016-slice-8-cross-cutting-hardening.md) | Slice 8 hardening: absolute 12 h room cap with `RoomClosed`, queue admission cap with full snapshots, rapid-flap/reconnect coverage, durable finale signal, and generator-only portfolio media. |

- **`learning/slice-1-walkthrough.md`** — a long beginner guide to Slice 1: MIDI, tick math, lyric encoding, FFmpeg mixing, LUFS, and the tests.
- **`learning/slice-2-walkthrough.md`** — the preserved "Project State After Slice 2" snapshot (commit `ebc3e95`), kept as a learning walkthrough with links fixed for its new home.
- **`learning/slice-3-walkthrough.md`** — the deep Slice 3 guide: SignalR hubs and groups, the room registry and queue engine, EF Core persistence, the M1 reorder bug, the phone remote, and the review backlog.
- **`learning/slice-4-walkthrough.md`** — the deep Slice 4 guide: the single-writer `PlaybackAuthority`, the count-in and duration watchdog, Ping/Pong clock sync, authoritative stage playback, and cold-start rehydration.
- **`learning/slice-5-walkthrough.md`** — the deep Slice 5 guide: zero-key `yt-dlp` search, the bounded download worker and cache, the guest `YouTubeTab`, and the stage `<video>` surface.
- **`learning/slice-6-walkthrough.md`** — the deep Slice 6 guide: the provider split, zero-egress cloud media, the stage claim and idle-room GC, and the self-hosted LXC/systemd/NPM install.
- **`learning/slice-7-walkthrough.md`** — the deep Slice 7 guide: why native audio, the stream seam and two build flavors, the callback graph and SPSC ring, ±ppm drift math, the Schroeder network, the decoder/fake-media harness, the C ABI, MSBuild→CMake→NDK packaging, and the real-time guard.
- **`learning/slice-8-walkthrough.md`** — the deep Slice 8 guide: the decision-core split and golden parity, clock/claim/sync policies, room reconnect, the Android lobby/renderer/ExoPlayer path, resampling and the mid-song offset, backend hardening, and the finale.
- **`tv-checklist.md`** — the on-device acceptance procedure: Slice 7 build/install, full-duplex, drum-test latency, drift, plus Slice 8 lobby/QR, Skia parity, video/mic mixing, corner QR, reconnect, `settings.json`, and audio-format checks.
- **`self-hosting.md`** — the delivered Slice 6b operator guide: Proxmox LXC creation and provisioning, Nginx Proxy Manager/TLS, configuration, deploy/update, backups, troubleshooting, acceptance checklist, and the $0 cost table.
- **`review/slice-1-review.md`**, **`review/slice-2-review.md`**, **`review/slice-3-review.md`**,
  **`review/slice-4-review.md`**, **`review/slice-6a-review.md`**, **`review/slice-6b-review.md`**,
  **`review/slice-7-review.md`**, **`review/slice-8-review.md`** — internal reviews with verdicts,
  fixed defects, and carry-forward backlogs. The Slice 3 record fixes M1 and schedules M2–M5
  (M4/M5 closed by Slice 4; M2/M3 closed by Slice 6a); the Slice 4 record resolves the scope
  mislabel and records the authority/watchdog/rehydration work; the Slice 6a record covers the
  backend and web audits, the fixes applied, and the remaining nits; the Slice 6b record covers the
  deployment/SPA/forwarded-header/dev-LAN change and closes M6; the Slice 7 record covers the two
  native-audio audit rounds (BLOCK → SHIP-WITH-NITS), the DoD scorecard, and the CI-first/on-device
  caveats; the Slice 8 record covers the three audit rounds (BLOCK → SHIP-WITH-NITS → confirmed
  SHIP-WITH-NITS), the DoD scorecard, the exact verification matrix, and the operator-gated items.

---

## 4. The source tree under `src/`

```text
src/
├── apps/
│   ├── Karaokay.Api/            ← ASP.NET Core HTTP server + SignalR hub
│   ├── Karaokay.AppHost/        ← .NET Aspire orchestrator (API + PostgreSQL)
│   └── Karaokay.ServiceDefaults/← telemetry, health checks, resilience
├── core/
│   ├── Karaokay.Contracts/      ← wire shapes + lyrics.json serializer
│   ├── Karaokay.Domain/         ← entities and enums (PartyRoom, QueueItem, Song)
│   ├── Karaokay.Application/    ← use cases (room codes)
│   └── Karaokay.Infrastructure/ ← adapters (MIDI, FFmpeg, EF Core, file names)
├── tools/
│   ├── Karaokay.Importer/       ← CLI for real song folders + encrypted DLC (via Onyx)
│   └── Karaokay.SyntheticGen/   ← deterministic demo generator
├── clients/web/                 ← React 19 + TypeScript stage and phone remote
├── clients/stage-android/       ← .NET for Android debug host (not in the .sln)
│   ├── Audio/AudioEngineInterop.cs
│   ├── Stage/DriftStatsOverlay.cs
│   ├── Platforms/Android/{MainActivity.cs,AndroidManifest.xml}
│   └── native/karaoke-audio/    ← C++20 CMake project (engine + fakes + gtest)
└── tests/
    ├── Karaokay.UnitTests/
    ├── Karaokay.IntegrationTests/
    └── Karaokay.ArchitectureTests/
```

### 4.1 `src/apps/Karaokay.Api` — the HTTP and SignalR server

**ASP.NET Core** is Microsoft's web framework for .NET; it handles sockets, routing, dependency injection, logging, and HTTP. This project writes only the interesting parts.

#### `Program.cs`

The entry point wires the slice together:

1. Register the media library, song catalog, room registry, room service, queue service, YouTube
   ingestion, the `PlaybackAuthority` hosted service, the room rehydrator, SignalR, OpenAPI, CORS,
   and — when `ConnectionStrings:Karaokay` exists — EF Core with the provider selected by
   `Database:Provider` (Npgsql by default, SQL Server in the cloud profile).
2. Map `/healthz` through `MapHealthChecks` (plain-text probe output; the Slice 2 JSON body was
   replaced in Slice 3 — a review nit), `/openapi`, the song/media/room endpoints, and
   `/hubs/stage`.
3. When a database is configured, apply migrations, seed the demo songs, and rehydrate open rooms
   into the registry before serving.

**Dependency injection** (DI) means a class asks for what it needs as constructor parameters; a container builds and shares instances. `AddSingleton` means one shared instance per process, which suits the room registry, queue service, and library scan cache.

A **Minimal API** is ASP.NET Core's low-ceremony style: lambdas mapped directly to routes instead of controller classes. The trailing `public partial class Program { }` lets integration tests boot the real host with `WebApplicationFactory<Program>`.

#### `Endpoints/SongsEndpoints.cs`

`GET /api/songs` asks DI for `SongCatalog`, which reads the `Songs` table when a database is configured and falls back to the Slice 2 filesystem scan otherwise. Items are `SongSummaryDto` records from `Karaokay.Contracts`: `id`, `title`, `artist`, `durationMs`, `source`, `hasGuideVocals`, and `enqueueId`. The same wire shape survived the move from folder scan to table.

#### `Endpoints/MediaEndpoints.cs`

Four routes under `/api/songs/{songId}` serve `instrumental`, `vocals`, `lyrics`, and `video` via `Results.File(..., enableRangeProcessing: true)`.

A **range request** asks for part of a file: the client sends `Range: bytes=1048576-` and a range-capable server replies `206 Partial Content` with just those bytes plus `Accept-Ranges: bytes`. A music player needs this to start before the whole file arrives, to seek without re-downloading, and to resume after a dropped connection.

The endpoint sets `Cache-Control: public, max-age=86400, immutable` (the bytes for a song id never change, so a browser may keep them for a day), `Accept-Ranges: bytes`, and a strong **ETag** built from file length plus last-write time.

An **ETag** (entity tag) is an opaque fingerprint for one version of a resource. Clients return it in `If-None-Match`; a match can yield `304 Not Modified` with no body. "Strong" means the bytes are guaranteed identical, not merely equivalent. Unknown ids and missing files return structured 404 `ProblemDetails`.

#### `Features/MediaLibrary.cs`

A "song" is an immediate subdirectory containing `instrumental.opus` and a `lyrics.json` that both deserializes and passes `LyricsJson.Validate`. `vocals.opus` is optional and sets `hasGuideVocals`. Invalid folders are skipped with a warning instead of crashing the API.

Two details matter:

- **One-second scan cache.** Range reads arrive in bursts; re-parsing every `lyrics.json` per chunk would be wasteful. A 1,000 ms snapshot keeps reads cheap while noticing edits within a second.
- **Song-id whitelist and path-traversal protection.** The URL's `{songId}` is never concatenated into a path. The library records directory names as ids and looks the input up with an exact ordinal comparison; unknown ids are 404s.

**Path traversal** is an attack where input like `../../etc/passwd` escapes an intended folder. If code did `Path.Combine(root, songId)`, that input could read files outside the library. The whitelist makes traversal impossible by construction.

#### `Features/MediaLibraryOptions.cs`

One property, `MediaRoot`. `appsettings.json` uses `media/library`; `appsettings.Development.json` points at `../../clients/web/public/demo-tracks`, so Development serves the demo songs with no copying.

#### `Endpoints/RoomsEndpoints.cs`

`POST /api/rooms` reserves a code and, when a database is configured, persists a `PartyRoom`; without
one the room is in-memory only. `GET /api/rooms/{code}` returns the same `RoomSnapshot` shape the hub
sends; `GET /api/rooms/{code}/qr` renders the phone join URL as a PNG with `QRCoder`. The QR URL
prefers a configured `PublicBaseUrl` and otherwise trusts the request scheme/host — the
reverse-proxy caveat recorded in the review. Slice 6b added `UseForwardedHeaders` (only when
`ForwardedHeaders:KnownProxies` is configured) and pinned both the forwarded-host and
`PublicBaseUrl` precedence in `QrJoinUrlTests`; self-host production runs behind NPM with that
trust list limited to the proxy IP. For local dev, Slice 6b also flipped the Vite proxy to
`changeOrigin: false` (with a new `npm run dev:lan`), so a stage loaded via
`http://<dev-LAN-IP>:5173/stage` derives that host automatically instead of needing
`PublicBaseUrl`; under plain `npm run dev` the QR correctly derives `localhost:5173`.

#### `Hubs/StageHub.cs`

`StageHub` is a **typed hub**: `Hub<IStageHubClient>` implements `IStageHub`, so client and server
method names are compile-checked C# instead of strings. A hub instance exists only per invocation,
so connection→room membership lives in the singleton `RoomRegistry`. `JoinRoom` always returns a
fresh session token and sends a full `JoinedRoom` snapshot; `OnDisconnectedAsync` broadcasts
`ParticipantLeft`. `RequireRoomAsync` rejects commands before a join, and `RequireStageAsync` gates
`ReportSongEnded`/`UpdateStageCapabilities` on `Role == "stage"`.

That stage gate trusts the role only after the room's one-stage claim accepts it (Slice 6a, review M2
closed): the first `"stage"` connection claims the room, a second gets
`StageAlreadyClaimed` with no snapshot or membership, and the claim is freed on disconnect. The
playback methods do not mutate room state directly: each builds a `RoomCommand` and awaits
`PlaybackAuthority`, which persists and broadcasts before completing the caller.
`ReportSongEnded` is idempotent in the authority: anything but the current queue item is ignored
under the command lock, and the watchdog shares the same guard, so a duplicate stage report cannot
double-advance.

#### `Features/RoomRegistry.cs` and `RoomService.cs`

`RoomState` is the hot in-memory room: a command semaphore (single-writer shape), a sync root for
snapshot reads, playback fields, participants by connection, a single stage claim, activity
timestamps, and a monotonic queue sequence. `RoomRegistry` holds live rooms and connection
memberships in concurrent dictionaries. `RoomService.CreateRoomAsync` retries code generation
against both the registry and the database unique index, releasing the in-memory reservation if
persistence collides. `RoomGarbageCollector` closes idle participant-less rooms and
`RoomRateLimitOptions` bounds creation; see §2.6 and [ADR-011](adr/011-stage-claim-and-room-lifecycle.md).

#### `Features/QueueService.cs` and `QueueOrdering.cs`

Every queue mutation takes the room command lock, mutates memory, persists via a fresh EF Core
scope, then broadcasts a `QueueChanged` delta with the next sequence. The mutation is memory-first:
a persistence failure can leave memory ahead of the database (review minor #9). Tracked properties
are dense positions plus states; `RenumberLocked` keeps zero-based ordering after removes.

`QueueOrdering` holds the pure cursor rules fixed in the Slice 3 review: only upcoming rows may
move, a target above the playing row clamps to the first upcoming slot, and advance selects the
next playable row after the cursor with a fallback to a playable row behind it. This prevents a
guest reorder from skipping a song or forcing `Idle` while songs remain. It also protects the
count-in cursor item. Playback transitions no longer live here: they are applied by
`PlaybackAuthority` through the command channel, while `QueueService` supplies the shared
persist-then-broadcast transition bodies and an injectable `TimeProvider` for position anchors.

#### `Features/PlaybackAuthority.cs` and `PlaybackTiming.cs`

The single writer for room playback. Hub playback calls enqueue a `RoomCommand` with a
`TaskCompletionSource` on a bounded channel (256, wait, single reader); the consume loop takes the
room command lock, persists, broadcasts, and completes the caller. The same service owns the 2 s
authority count-in (`PlaybackTiming`, four 500 ms beats with `CountdownTicked`) and the 100 ms
duration watchdog, which ends a stalled `Playing` room at `PlaybackStartedAtUtc + DurationMs + 5 s`
through the same guarded advance path as a stage report. One `queueItemId == CurrentQueueItemId`
guard makes stage reports and watchdog firings idempotent together.

#### `Features/SongCatalog.cs` and EF Core persistence

`SongCatalog` is the read side used by both HTTP and the hub. With a connection string it queries
`KaraokayDbContext`; without one it maps deterministic demo GUIDs back to the filesystem scan.
Entities (`Song`, `PartyRoom`, `QueueItem`) and Npgsql migrations live in
`Karaokay.Infrastructure/Persistence`; `DownloadJob` arrived with the early Slice 5 work.
`DemoSongSeeder` syncs the scanned demo library into the songs table at startup (insert missing
rows, update existing ones, then save), rather than seeding only an empty database.

Persistence is no longer write-only: `RoomRehydrator` rebuilds open rooms from Postgres at startup
(one `AsNoTracking` query with the ordered queue and joined songs), and `RoomStateMapper` restores
positions, playback anchors, guide-vocal level, and the persisted `PartyRoom.QueueSequence` that
write-ahead minting keeps monotonic across restarts. A dangling cursor becomes `Idle`, and stale
duplicate `Playing` rows are demoted. Migration `AddRoomQueueSequence` adds the stored sequence
column; without a connection string rehydration is a no-op.

#### `Karaokay.AppHost` and `Karaokay.ServiceDefaults`

`.NET Aspire` orchestrates multi-service local development. `AppHost` starts a PostgreSQL
container with a persisted data volume and the API with a `Karaokay` connection string; the API
applies migrations and syncs demo songs on startup. The Postgres password is a secret parameter
with no committed value: `dotnet user-secrets set "Parameters:postgres-password" "<value>"
--project src/apps/Karaokay.AppHost` (dashboard-entered values persist too). `ServiceDefaults`
supplies shared telemetry, health checks (`/healthz`), and HTTP resilience. Both are real
dependencies of the Slice 3 experience, not placeholders.

### 4.2 `src/core/` — the domain layers

These four projects follow **Clean Architecture**: business rules in the center, with outer layers (HTTP, files, FFmpeg) depending inward, never the reverse. The direction is enforced by tests, not just convention.

```text
Karaokay.Domain        (leaf: no project references)
Karaokay.Contracts     (leaf: wire shapes + lyrics serializer)
        ▲
Karaokay.Application ──▶ Domain
Karaokay.Infrastructure ──▶ Application, Contracts
```

#### `Karaokay.Contracts`

- **`LyricsSchema.cs`** — plain C# classes mirroring `lyrics.json`: document, tempo entries, vocal parts, phrases, lines, syllables, gaps. `[JsonPropertyName]` and `[JsonPropertyOrder]` pin names and order.
- **`LyricsJson.cs`** — the **single deterministic serializer**. Same document, same bytes: two-space indentation, LF newlines, UTF-8 without BOM, relaxed escaping, fixed property order. `Validate()` is a hand-written structural check returning one message per violation.
- **`SongDtos.cs`** — HTTP response shapes such as `SongSummaryDto`.
- **`Hubs/`** — the SignalR contract: `IStageHub` (client→server), `IStageHubClient`
  (server→client), shared DTO records (`RoomSnapshot`, `QueueDelta`, `PlaybackStateDto`,
  `HubErrorDto`), the `QueueItemState`/`PlaybackStatus` wire enums, and `RoomCommand` — now the
  payload carried on `PlaybackAuthority`'s command channel.

Why one serializer? The generator, importer, golden tests, and `verify` all compare bytes. Separate JSON options would create false failures and hide real ones.

#### `Karaokay.Domain`

The persistence entities and enums: `Song`, `PartyRoom`, `QueueItem`, `DownloadJob`, plus
`MediaSource`, `QueueItemState`, `PlaybackStatus`, and `DownloadStage`. The wire mirrors live in
Contracts because Contracts cannot reference Domain. `SignalRContractTests` checks the hub method
names, the `RoomCommand`/`HubErrorCodes` constants, and each mirrored DTO's field count and camelCase
name set; enum names/values are not compared yet (slice-3 review minor #14), so renumbering one copy
is still a silent wire break. Name-only parity remains for field types and optionality.

#### `Karaokay.Application`

`RoomCodeGenerator` uses `ABCDEFGHJKLMNPRSTUVWXYZ` (23 letters, no `I`/`O`/`Q`), builds four-character codes (`23⁴ = 279,841`), accepts an injectable `Random` for replayable tests, reserves each code with `HashSet.Add`, and retries at most 100 times before throwing. The database filtered unique index on open `PartyRoom.Code` rows is the collision backstop used by `RoomService`; closed rooms release their code (Slice 6a).

#### `Karaokay.Infrastructure/` — adapters to real formats and a database

`Persistence/KaraokayDbContext.cs`, entity configurations, and the Npgsql migrations implement the
Slice 3 storage path. `DatabaseProviders` selects Npgsql or SQL Server from
`Database:Provider`; the SQL Server migration set is the separate `Karaokay.Migrations.SqlServer`
project, because EF Core filters migrations by context type (Slice 6a, ADR-012). The
provider-specific filtered unique indexes on `Song.VideoId` and open `PartyRoom.Code` are codified
in the model, and the DB is the cold-restart target: Slice 4's rehydrator rebuilds rooms and their
queue sequence from it at startup.

`MediaIngest/` contains the Slice 1 adapters:

- **`MidiLyricsParser.cs`** — finds `PART VOCALS`/`HARM1–3`, walks events once, follows the tempo map, groups phrases (explicit marker notes 105/106 first, 1,500 ms gap fallback second), splits lines, derives countdown gaps, and applies the global offset.
- **`MidiFileNameDiscovery.cs`** — checks `notes.mid`, `notes.midi`, `song.mid`, `song.midi`, `chart.mid` case-insensitively, which matters on Linux.
- **`SongIniReader.cs`** — forgiving metadata reader for `name`, `artist`, `delay`, `charter`, `song_id`: case-insensitive keys, comments, optional `[song]` header, unparseable values fall back to zero.
- **`SongFolderProbe.cs`** — the shared stem/importability rule used by the importer, `scan`, and `StemMixer`: accepts `.ogg`/`.oga`/`.opus`, groups instrumental/vocal/crowd stems, prefers Vorbis when a basename exists in both formats, and defines "importable" as `song.ini` + a chart MIDI + at least one instrumental stem.
- **`StemMixer.cs`** — shells out to **FFmpeg** via `CliWrap`: selects instrumental stems (everything except `crowd*` and `vocals*`), mixes with `amix`, and normalizes to **−16 LUFS**. It selects `vocals*` stems or writes one second of silence when no guide vocal exists.

**LUFS** (Loudness Units relative to Full Scale) estimates *perceived* loudness, not peaks, using ITU-R BS.1770 / EBU R128. Targeting −16 LUFS makes a synthetic demo and a real recording feel equally loud beside a YouTube video. The mixer uses two-pass `loudnorm`: measure first, then apply one constant gain, which avoids the pumping of single-pass adaptive normalization.

### 4.3 `src/tools/` — two console applications

#### `Karaokay.Importer`

A CLI (command-line interface) that turns one extracted song folder — or an encrypted Rock Band DLC
container — into the canonical three-file layout (`instrumental.opus`, `vocals.opus`,
`lyrics.json`):

```bash
dotnet run --project src/tools/Karaokay.Importer -- scan /path/to/library
dotnet run --project src/tools/Karaokay.Importer -- import /path/to/song --out /path/to/library
dotnet run --project src/tools/Karaokay.Importer -- import "/path/to/dlc/a-ha - Take on Me" --out /path/to/library
dotnet run --project src/tools/Karaokay.Importer -- import /path/to/rb-ingest --out /path/to/library --onyx /path/to/onyx
dotnet run --project src/tools/Karaokay.Importer -- verify /path/to/library/song-id
```

`scan` lists candidate folders and classifies encrypted containers it cannot import directly: a root
holding two DLC files prints `. | requires Onyx — 2 encrypted containers (STFS CON x2)` instead of
`no songs found`. A folder is advertised only when it has `song.ini`, a chart MIDI, and at least one
instrumental stem; vocals-only folders are no longer listed.

`import` has two paths:

- **Plain folder** — parses the MIDI, reads `song.ini`, bakes stems with FFmpeg, probes the encoded
  duration, writes `lyrics.json`, and prints sizes plus measured LUFS. This path is unchanged from
  Slice 1 and never looks for Onyx; a directory that contains `song.ini` always takes it.
- **Encrypted DLC** — when the input has no `song.ini`, or is a single file, `DlcContainerDetector`
  sniffs the content (STFS `CON `/`LIVE`/`PIRS`, PS3 `.pkg`/`.edat`, bare MOGG, unpacked ARK
  markers; extensionless filenames and `:Zone.Identifier`-style sidecars are handled). When
  containers are found, `OnyxLocator` resolves Onyx in this order: `--onyx <path>`,
  `KARAOKAY_ONYX_PATH`, `PATH`, then the repository-local
  `.tools/squashfs-root/usr/bin/onyx` / `.tools/onyx.AppImage`. `OnyxDlcExtractor` then runs Onyx
  twice per container — `onyx import <file> --to <temp project>`, injects a `ps` target into
  `song.yml` (`game: ps`, `audio-format: ogg`), and runs
  `onyx build <project>/song.yml --target ps --to <temp out>` — after which every produced Phase
  Shift folder goes through the same import pipeline. Each container/song is reported separately;
  one failure does not abort the rest. After the per-song imports it prints
  `import summary: imported N of M songs from '<input>'` (before any final aggregate error, and only
  when at least one folder was produced), and exits 1 if anything failed.
  `KARAOKAY_ONYX_TIMEOUT` (a `TimeSpan` such as `00:30:00`) overrides the 15-minute per-input budget
  covering both Onyx steps.

  If Onyx is missing, the command fails with an actionable message naming the detected containers,
  the paths it searched, the install URL, the Linux notes (the AppImage needs `libfuse2`; without
  FUSE, extract it and run `squashfs-root/usr/bin/onyx`, copying `libpangoxft-1.0.so.0`/`libXft.so.2`
  into `squashfs-root/usr/lib` if needed), and the RAP-file caveat for PS3 `.pkg` input (Xbox
  `CON`/`LIVE` needs none). The tested release is **Onyx 20261111**; its CLI is undocumented and may
  drift, which is why the invocation lives in one class.

`verify` checks the three files exist, that `lyrics.json` deserializes and validates, and that
re-serializing reproduces the bytes exactly. Exit codes: **0** success, **1** failure, **2** usage
error.

Onyx is never bundled: it is a GPL program invoked as a separate process, so the importer stays
outside its licence; no decryption code, keys, or Onyx-derived container logic live here (the
detector only identifies container magic bytes). See
[ADR-010](adr/010-onyx-subprocess-dlc-extraction.md) and
[`docs/specs/rb-dlc-onyx-prestage.md`](specs/rb-dlc-onyx-prestage.md). Importing writes files only;
see [§6.2.1](#621-importing-your-own-songs-and-why-they-may-not-appear) for how to make them show up
in the running app.

#### `Karaokay.SyntheticGen`

Generates three demo songs from a seed (default 42) into `demo-tracks` (default). Each song gets `song.mid`, `instrumental.opus`, `vocals.opus`, and `lyrics.json`. Timing, layout, and lyrics do not depend on the seed; only pitch and vocal detune do, using independent RNG streams per song. It prints each file's size and SHA-256, the quickest way to see whether two runs agree.

**Why synthetic data matters for a $0 project:** real karaoke recordings are copyrighted and cannot be committed, but CI, demos, and recruiters need something that plays. Synthesized public-domain songs are legally distributable, small, reproducible, and exercise the full pipeline. They also keep tests honest: a golden test can re-parse a committed MIDI rather than comparing hand-written JSON to hand-written JSON.

### 4.4 `src/clients/web` — the browser stage and phone remote

#### Tooling: `package.json`, Vite, TypeScript

- **`package.json`** lists dependencies and scripts. Runtime dependencies are React 19, React DOM, and the SignalR client (`@microsoft/signalr`); everything else is a dev dependency.
- **Vite** is the dev server and **bundler** — a tool that turns many TypeScript/CSS files into a few browser-ready files. Config: dev on port 5173, preview on 4173, Vitest tests in a Node environment because the renderer tests are pure math. `/api` and `/hubs` proxy to the API on port 5255.
- **TypeScript** is JavaScript plus static types. A **transpiler** strips types and modern syntax; Vite does this during dev and build. `tsconfig.json` enables `strict`, `noUnusedLocals`, and `noUnusedParameters`, so unused code fails.
- **Vitest** is the unit test runner for Vite projects.

There is deliberately **no `react-router`**. `src/App.tsx` has a hand-rolled pathname router: `resolveRoute()` normalizes trailing slashes and maps `/` to landing, `/stage` to the stage, `/remote` to the phone remote, and everything else to 404. It listens for `popstate` so the back button works. Three routes still do not justify a dependency.

#### `features/remote/` — the phone remote

`RemoteApp` owns the `useStageClient` hook: it builds the SignalR connection, joins with the room
code from `?code=`, applies the `RoomSnapshot`, then folds `QueueChanged` deltas by sequence and
rejoins for a full snapshot when a gap appears. `JoinScreen` collects code and display name;
`LobbyView` hosts the code, library, queue, and controls; `LibraryTab` enqueues library songs;
`QueueList` reorders/removes; `PlaybackControls` calls start/pause/resume/skip/restart.

`QueueList` uses `queueOrdering.ts` to disable move buttons for `Playing`/`Ended` rows and for the
first upcoming row's up-button. That mirrors the server rule (review M1): the playing song and
ended history are the cursor and cannot be reordered.

The room code is not persisted client-side yet, so a page reload requires joining again (review
minor #3). Playback controls change authoritative room state, and the stage now renders it: the
phone's Start/Pause/Resume/Skip reach the same audio the stage plays. During the authority count-in,
`PlaybackControls` renders the SVG countdown ring fed by `CountdownTicked`; the guide-vocal slider
routes through `SetGuideVocalVolume` when a room is present.

#### `StageShell.tsx` — the phase machine

```text
picking ──pick──▶ countdown ──lead-in ends + audio ready──▶ playing ──source ends──▶ ended
   ▲                                                                                 │
   └──────────────────────────── pick another song ─────────────────────────────────┘
```

On a pick, `engine.loadSong()` fetches and decodes both stems while a countdown animation runs from the lead-in gap. `Promise.all` waits for both, then `engine.start(leadInOffsetMs)` starts both sources and seeks past the lead-in so audio and lyrics agree. When the source ends, the phase becomes `ended` and the picker returns.

Separately from audio, the stage calls `POST /api/rooms` on load, shows the returned code and QR in a
corner overlay, connects to the hub as `"stage"`, and renders the shared queue. When a room is
present, **room playback takes over**: `useStagePlayback` loads the current library song through the
media API, aligns once to the authoritative anchor, and steers pause/resume/skip/restart from the
hub. The local `DemoTrackPicker` remains an explicit fallback when room playback is idle or absent,
which keeps the database-less dev and Playwright paths working. The unified `data-phase` attribute
covers the room phases, including `paused`. Guide-vocal volume routes through the hub when a room is
present. The authoritative layer is `playbackController.ts` (next section).

**Why the gesture gate?** Browsers block audio until the user interacts, so a page cannot surprise a visitor with sound. An `AudioContext` created before a click starts suspended. The stage shows **"Click to Enable Stage Audio"**; only that click calls `engine.unlock()`. Nothing in the playback path — no source creation, decode, or media-element routing — happens before it. The Playwright audio-gate test asserts exactly that through `window.__karaokayAudioLog`.

#### `features/stage/playbackController.ts` and `songMedia.ts` — authoritative playback on the stage

`StagePlaybackController` (bound with `useStagePlayback`) subscribes to `PlaybackChanged` and turns
room state into stage audio. It loads the song's stems and `lyrics.json` through `songMedia.ts`
(`/api/songs/{id}/instrumental|vocals|lyrics`), mapping demo GUIDs back to slugs for the no-DB
catalog. Loading stays gesture-gated: nothing is fetched or decoded before the audio unlock.

The §5.3 Layer-2 calibration happens **once** per song:
`seekOffsetMs = expectedMs − audioPositionMs`, where `expectedMs` comes from the playback
anchor plus the synchronized server clock. Audio is ground truth: the stage does not re-slave the
audio to the server mid-song. A stage that joins mid-song applies the same one-time alignment to
the authoritative position, so it starts at the right lyric line. Pause/resume/skip/restart and
song-ended are steered from `PlaybackChanged`; `reportSongEnded` is deduped per queue item. The
`<video>` surface remains the video-mode path, while this controller owns library audio.

#### `WebAudioEngine.ts` — two stems, three buses

The **Web Audio API** is the browser's audio graph: create nodes, connect them, and the browser mixes in real time.

```text
instrumental buffer ──▶ instrumental GainNode ──┐
                                                 ├──▶ master GainNode ──▶ speakers
vocals buffer ────────▶ guide GainNode ─────────┘
```

A **GainNode** is a volume control. Three buses allow independent instrumental, guide-vocal, and master volume. `setGuideVocalVolume()` ramps the guide bus over 45 ms, so there is no click or dropout and sources are never recreated.

`unlock()` is idempotent and must be called from a user gesture; on failure it rolls back so the next click retries. `pause()` stops both sources while preserving the media position, reuses the decoded buffers, and does **not** fire `onEnded`, so a room pause is not mistaken for a song end. A **test clock** (`stageTestClock`) overrides `positionMs()`, letting Playwright pin an exact millisecond and screenshot the canvas deterministically. `positionMs()` otherwise reads `AudioContext.currentTime` — the audio hardware clock — because what the user hears is the ground truth.

Slice 2 does **not** use `createMediaElementSource` or `<audio>`. The early Slice 5 video surface
adds one post-unlock `createMediaElementSource` path for `<video>`; tests still assert that the
Slice 2 audio path never calls it.

#### `useStageClock.ts` — animation without React re-renders

**`requestAnimationFrame`** (rAF) calls a function before the next repaint, typically ~60 times per second, and pauses when the tab is hidden. The stage clock runs one rAF loop and notifies subscribers with the current audio position. It does **not** call `setState` per frame; that would re-render the whole component tree 60 times per second. The canvas subscribes directly and draws imperatively. React re-renders only when a phase or control changes. The loop starts with the first subscriber and stops with the last.

#### `renderer/CanvasLyricsRenderer.ts` — drawing without allocations

**Canvas rendering** means drawing pixels through a 2D context. The stage is 1280×720 logical pixels, scaled by device pixel ratio.

The rule: **`load()` may measure and allocate; `render(T)` may not.** `load()` measures every syllable once, caches widths, lays out rows, builds fill "units" (a syllable or a connected word group), and precomputes dot centers in `Float64Array`s. `render(T)` only reads numbers, mutates scratch fields, sets canvas state, and draws. No `measureText`, array copies, or object literals per frame — that is what keeps it at 60 fps.

The sweep works by drawing the row twice: the filled color inside a clip rectangle whose width is the fill progress, then the unfilled color over the whole row. Connected syllables fill as one word; **talky** (spoken) syllables switch instantly. The active row pulses on the current syllable, and the previous row fades over 300 ms.

#### `renderer/layout.ts` — glyph-measured line wrapping

`layoutLines()` takes lines plus a `measure(text)` function and produces rows up to a maximum width (default 30 em). An **em** is the current font size; at 48 px, 30 em is 1,440 px, which exceeds both the 1,280 px stage and its 1,120 px usable width after the 80 px side margins. The 30-em cap is therefore an upper bound rather than a target: in practice glyph-measured wrapping and the short generated lines keep rows inside the usable width. Spacing encodes pronunciation: no gap inside a `connectsToNext` chain, two character-widths after a chain, one between standalone words. Overflow flushes the row; `lineBreakAfter` forces a break.

This is ADR-006: the importer has no fonts and cannot measure glyphs, so the **renderer** owns wrapping. JSON stores only explicit semantic breaks.

#### `renderer/decisions.ts` — the pure layer and golden fixtures

This module has no DOM or React. Given `lyrics.json` and a time `T`, it computes the active line, the 0-to-1 fill of every syllable, and countdown-dot states.

It also builds a deterministic set of **100 sample timestamps** per song: an even grid snapped to nearby decision boundaries (syllable edges, gap edges, dot beats), deduplicated, then split until exactly 100 unique integer milliseconds remain.

A **golden fixture** is a file produced by the real implementation, committed, and compared exactly. "Golden" means it is the reference: intentional changes regenerate it and review the diff. Here `fixtures/golden/stage-clock/*.json` records those 100 decisions per song. It serves two purposes:

1. Vitest checks the current TypeScript decisions still match the committed file.
2. The **Slice 8 SkiaSharp renderer's decision core** is tested against the same JSON by `Karaokay.Stage.Tests`, proving *decision parity* (same active line, same fill values) without requiring pixel-identical output across two graphics stacks.

`scripts/generate-golden-fixtures.ts` regenerates them. CI runs it and then `git diff --exit-code`, so accidental drift fails the build.

#### `public/demo-tracks/` — the bundled songs

Three directories (`synth-countdown-canyon`, `synth-spoken-telegram`, `synth-twinkle-variations`), each with `instrumental.opus`, `vocals.opus`, `song.mid`, and `lyrics.json`. `DemoTrackPicker.tsx` fetches each `lyrics.json` on load and shows title, artist, and duration. Audio URLs are `/demo-tracks/<slug>/instrumental.opus` and `/demo-tracks/<slug>/vocals.opus`.

The three songs are a test harness, not a library: one has explicit phrase markers and tempo changes, one is entirely spoken-word, and one has long instrumental breaks with countdowns.

#### `scripts/` and `e2e/`

**`scripts/generate-golden-fixtures.ts`** regenerates the fixtures. Node 24 runs it directly because the decision module uses only erasable TypeScript syntax. **`scripts/run-e2e.mjs`** is a thin Playwright launcher: if fallback browser libraries were extracted to a known temp path, it prepends them to `LD_LIBRARY_PATH` for the child process; it is a no-op on healthy machines and CI, and passes arguments through (`npm run test:e2e -- --grep gate`).

**Playwright** drives a real Chromium browser. **End-to-end** (E2E) means the test starts at the UI and exercises the built app.

| Spec | What it proves |
|---|---|
| `smoke.spec.ts` | The landing page boots with the right title/heading/link; unknown routes show 404. |
| `audio-gate.spec.ts` | No playback path runs before the unlock click; decode happens during countdown and `start` only after the lead-in; the unlock survives across songs; media-element routing is never used. |
| `canvas-pixels.spec.ts` | At 0, 1,250, and 9,000 ms the canvas produces stable, distinct frames with visible glyph pixels, driven by the test clock. |
| `gain-slider.spec.ts` | Moving guide vocals to 0 and 1 changes the gain bus without recreating sources; crossfades are ≤ 50 ms. |
| `rooms.spec.ts` | Two browser contexts (stage + phone): the stage auto-creates a room and shows a valid code, the phone joins, enqueue/reorder/remove propagate to both, and a phone reload converges from a fresh snapshot. |
| `playback-authority.spec.ts` | Phone Start/Pause/Resume/Skip converge on the stage's audio; a mid-song stage join aligns under a +40 ms clock bias standing in for RTT/2. |
| `youtube.spec.ts` | The deterministic yt-dlp shim drives search/download/progress into the queue, and a +300 ms `injectDrift` on the video surface is hard-nudged back within the §5.3 threshold. |
| `selfhost-production.spec.ts` | Builds a real bundle into a temp `wwwroot`, boots a DB-less `selfhost` API, serves `/stage` from the SPA fallback, decodes the QR to the configured https URL, and queues a song from a second context over SignalR. |
| `recruiter-finale.spec.ts` | Full room journey: stage + emulated phone, two synthetic songs, Countdown → Playing, canvas motion, guide-vocal gain, and auto-advance to the next queue item via the durable cursor signal. |

The default lane is **17 specs** across those files and runs entirely against the built `dist/` and a
local shimmed API; `playwright.config.ts` serves `dist/` on port 4173 and launches with
`--mute-audio` and `--autoplay-policy=user-gesture-required`, so the gate is enforced even in tests.
`e2e/live-demo-smoke.spec.ts` is deliberately **outside** the default lane (`testIgnore`) and runs
only through `playwright.live.config.ts` / `npm run test:e2e:live`, gated on `LIVE_DEMO_URL`; it
targets the real Azure deployment with no `webServer` and a 90 s cold-boot budget.

### 4.5 `src/tests/` — the safety net

- **`Karaokay.UnitTests` (253 tests).** A **unit test** checks one small piece in isolation: a pure function, parser, or validator. The project uses **xUnit**, where `[Fact]` is one test and `[Theory]` runs one test with several data rows. Coverage includes tempo math, talky/connector handling, phrase grouping by markers versus gaps, countdown math, golden `lyrics.json` byte comparisons, room codes, generator determinism, SignalR method-name parity, the Slice 3 queue-service rules, the early Slice 5 video-id, yt-dlp parsing, coordinator, and worker paths, the Slice 4 authority, and the Slice 6a claim/lifecycle/retry rules. `PlaybackAuthorityTests` drives an injected clock through the two-phase Start/tick contract, pause/resume position preservation (the ±30 ms bound itself is asserted by the Docker-gated integration suite), watchdog, duplicate-end protection, the count-in interactions, `AwaitingDownload` auto-start, cold-restart count-in resume, and the command-channel write timeout; `RoomStateMapperTests` and `RoomRehydrationQueryTests` cover cold-start mapping and the query shape via `RoomTestHarness`. `StageHubJoinTests` cover the one-stage claim, the no-snapshot/no-membership denial, `NotJoined` after denial, and claim release; `RoomGarbageCollectorTests` drive the injected clock through the 120/30-minute budgets; `SqlServerResilienceTests` pin the 61 s retry window. `YouTubeIngestionServiceTests` covers channel and per-room admission caps, the coalescing bypass, queue-full cleanup of coalesced targets, and session-token resolution against an in-memory harness with no database. `QueueServiceTests` runs the real service against in-memory rooms with a hub recorder and no database: reorder clamping/rejection, advance ordering, the countdown reset on removal, and Start/Pause/Resume/Skip/Idle transitions.
- **`Karaokay.IntegrationTests` (116 integration tests pass; the 52 Docker-gated tests skip locally, so the whole .NET suite is 471 passed + 52 skipped locally, 523 when Docker is available: 89 Stage, 253 Unit, 13 Architecture, 116 Integration).** An **integration test** checks several real components working together, usually including I/O. The media-endpoint tests boot the real API through `WebApplicationFactory`; they assert range responses (`206` with `Content-Range`/`Accept-Ranges`), ETag presence and strength, content types, 404 `ProblemDetails`, path-traversal 404s, invalid-folder skipping, and the library listing. The room-hub tests also boot the real host, but against a **Testcontainers PostgreSQL** container: room-code uniqueness, snapshot join/rejoin, monotonic deltas, reorder/advance regressions, the playback lifecycle, stage-role rejection, and five Slice 4 tests (two-phase Start broadcast and tick contract, ±30 ms pause/resume, watchdog, duplicate-end, cold-restart rehydration). The Slice 6a suite adds the **provider matrix** (the same seed/query assertions against PostgreSQL and a Testcontainers SQL Server, including the filtered-index syntax), **cloud isolation** (cloud profile, the four media routes 404, YouTube disabled, missing-connection fail-fast), **room lifecycle** (close/persist/evict and code reuse), the **room-creation rate limit** (`429` + `Retry-After`, plus the disabled-policy switch), and the **retry simulation** (`40613`/`40197` interceptor succeeds inside the 61 s window). The Slice 6b suite adds **forwarded-header QR** cases (trusted proxy produces the public URL; `PublicBaseUrl` wins; an untrusted proxy is ignored), the **selfhost SPA fallback** (shell for `/stage` and `/apifoo`/`/hubsX`, 404 for `/api`/`/hubs` paths) with the public-origin-only CORS preflight, the AppHost password **source scan**, the provisioner↔unit **heredoc parity** check, and the **Docker-gated Aspire boot** that starts Postgres and asserts a healthy, migrated API. The early Slice 5 suite adds deterministic `FakeYouTubeService` coverage for search, dedup, SignalR progress/`SongReady`, and video range serving, plus session-token binding, the anonymous malformed-token fallback, and a per-IP enqueue rate-limit `429` with `Retry-After` (the fixture assigns a simulated remote IP). `PostgresApiFixture`/`SqlServerApiFixture` record a skip reason when Docker is unavailable, so laptops stay green while CI runs the real persistence paths. The importer integration tests do not boot the API: they run against a temporary fake Rock Band folder with real FFmpeg-generated audio, assert stem selection and the filter graph, and check LUFS within ±1 LU. `FfmpegGuard` skips FFmpeg-dependent tests with a clear message when the tools are missing. The Onyx pre-stage adds fake-Onyx detector/locator/extractor tests that run everywhere, plus a skip-guarded real-file round trip (needs Onyx and the gitignored `media/rb-ingest` files).
- **`Karaokay.Stage.Tests` (89 tests).** The parity harness for the Android stage's decision core: golden JSON replay (3 songs × 100 samples, exact active line/fills/dots), layout, clock-sync and claim/retry policies, reducers, resampler, and video pacing. It runs on Linux without the Android workload; the APK build is separately proven locally and in the `android-native` lane.
- **`Karaokay.ArchitectureTests` (13 tests).** These enforce layering. **Reflection** is .NET's ability to inspect assemblies and types at runtime. The tests use `Assembly.GetReferencedAssemblies()` to assert, for example, that `Contracts` never references Domain/Application/Infrastructure/DryWetMidi/CliWrap/EF Core, that `Application` never references `Infrastructure`, that CLI tools never reference the apps, that `Domain` is a leaf, and that the SQL Server migrations assembly references only EF Core/migrations. **Positive controls** assert the probe really sees a known reference, so a broken helper cannot make every rule pass vacuously. The source comment explains why reflection replaced `NetArchTest.Rules`, which misreported dependencies on .NET 10.

---

## 5. End-to-end data flow

### 5.1 Content pipeline (Slices 1–2)

```text
  SOURCE FILES                 TOOLS                        LIBRARY ON DISK
  song.ini  notes.mid  *.ogg
       │         │        │
       ▼         ▼        ▼
   SongIni    MidiLyrics  StemMixer
   Reader     Parser      (FFmpeg)
       │         │            │
       └────┬────┘            │
            ▼                 ▼
       lyrics.json    instrumental.opus
                      vocals.opus
            │                 │
            └────────┬────────┘
                     ▼
            <library>/<song-id>/
                     │
                     ▼
          ┌──────────────────────┐
          │ Karaokay.Api         │
          │ MediaLibrary /       │
          │ SongCatalog          │
          │ /api/songs           │
          │ /api/songs/{id}/...  │ ← range + ETag
          └──────────┬───────────┘
                     │ HTTP
                     ▼
          ┌──────────────────────┐
          │ Browser stage        │
          │ fetch stems + JSON   │
          │ Web Audio playback   │
          │ rAF clock → Canvas   │
          └──────────────────────┘
```

1. **Input.** Run `SyntheticGen` for three generated songs, or point the Importer at an extracted Rock Band folder you legally own.
2. **Parse.** `SongIniReader` reads metadata and the `delay` offset. `MidiLyricsParser` follows the tempo map and flattens phrases, lines, syllables, and gaps into milliseconds.
3. **Prepare audio.** `StemMixer` mixes non-vocal stems with `amix`, normalizes to −16 LUFS, encodes the vocal stem, and writes one second of silence if no vocal exists.
4. **Write the contract.** `LyricsJson.Serialize` writes deterministic JSON; `ffprobe` records the real encoded duration.
5. **Library layout.** One directory per song, named by a stable id, with exactly the expected files.
6. **Serve.** `SongCatalog` reads the songs table when a database is configured, or falls back to the `MediaLibrary` scan. `/api/songs` returns summaries; media routes return bytes with ranges, cache headers, and ETags.
7. **Play (Slice 2 path).** The stage fetches the same three files from its static `public/demo-tracks/` copies. `loadSong` fetches both stems, waits for unlock, decodes them, and starts two sources through the gain buses. `positionMs()` reads the audio clock.
8. **Draw.** `useStageClock` pushes positions over rAF. The renderer picks the active row, clips the filled color, draws the unfilled color, and paints countdown dots. No React re-render happens.

### 5.2 Party loop (Slice 3)

```text
  PHONE (/remote?code=ABCD)          API + HUB                     STAGE (/stage)
        │                               │                              │
        │ JoinRoom {code,name,role} ───▶ RoomRegistry                  │
        │◀──── JoinedRoom(snapshot) ────┤                              │
        │                               │◀──── JoinRoom {role:stage} ──┤
        │                               │──── JoinedRoom(snapshot) ───▶│
        │ EnqueueLibrarySong(songId) ──▶ QueueService                 │
        │                               │  lock → mutate → persist     │
        │                               │  EF Core ──▶ PostgreSQL      │
        │◀──── QueueChanged {seq} ──────┤──── QueueChanged ───────────▶│
        │ Start / Pause / Skip ────────▶│  PlaybackAuthority channel  │
        │                               │  lock → persist → broadcast  │
        │◀──── PlaybackChanged ─────────┤──── PlaybackChanged ────────▶│
```

1. **Join.** A phone or stage calls `JoinRoom`; the hub binds the connection to a `RoomState` in the singleton registry, adds it to the SignalR group, and returns a full snapshot plus a session token. Rejoin uses the same path.
2. **Queue.** Enqueue/move/remove take the room command lock, mutate the in-memory queue, persist through EF Core (when configured), then broadcast a `QueueChanged` delta carrying the next monotonic sequence. A client that sees a gap re-joins for a snapshot rather than replaying deltas.
3. **Playback.** Start/Pause/Resume/Skip/Restart/`ReportSongEnded`/`SetGuideVocalVolume` enqueue a
   `RoomCommand` on the authority's bounded channel and await completion; the single-writer
   `PlaybackAuthority` applies each durable transition under the room lock, persists, and broadcasts
   `PlaybackChanged`. During the count-in it also broadcasts `CountdownTicked` per beat without a DB
   write, and it sends those ticks after releasing the command lock. The watchdog ends a stalled
   `Playing` room through the same guarded path. Reordering remains forward-only: `Playing`/`Ended`
   rows are the cursor and cannot be moved, which is the M1 fix from the Slice 3 review.
4. **Stage convergence.** The stage loads the current song's stems/lyrics and aligns once to the
   authoritative anchor, then keeps its own audio clock as ground truth; a mid-song join aligns to
   the authoritative position. Phone Start/Pause/Resume/Skip therefore drive stage sound. A room
   started on a still-downloading head parks in `AwaitingDownload` and the authority starts the
   count-in by itself when the item becomes `Ready` (§5.1 rule 3). The stage role is no longer
   merely client-declared: the first `"stage"` connection claims the room, a second receives `JoinAck
   { success: false, sessionToken: null, reason: "StageAlreadyClaimed" }` plus
   `HubError(StageAlreadyClaimed)` with no membership or snapshot (later commands fail `NotJoined`),
   and the web stage retries a reconnect/resync denial twice, ~30 s apart, because a transport
   reconnect gets a new connection id while the old one may still look live. M2 is closed by Slice
   6a ([ADR-011](adr/011-stage-claim-and-room-lifecycle.md)).
5. **YouTube path.** A guest searches and enqueues through `/api/youtube` (the guest UI is REST-only);
   the worker downloads, broadcasts progress, and marks the queue row `Ready`. The stage renders the
   resulting video through its `<video>` surface, steered by the §5.3 server-clock offset, and the
   same `PlaybackAuthority` owns the room's playback state for video songs too.

---

## 6. How to build and run everything

### 6.1 Prerequisites

**.NET 10 SDK** (`dotnet --version` reports 10.x), **Node.js 24** with npm, and **FFmpeg/ffprobe** on `PATH` for import, mixing, and audio tests (`sudo apt-get install ffmpeg` or `brew install ffmpeg`). Optional: `npx playwright install chromium` (CI uses `--with-deps` for system libraries). The Slice 7 native desktop tests additionally need **CMake 3.22+** and a C++20 compiler (gcc/clang); the Android TV client needs the **.NET Android workload**, an Android SDK (API 29+), and an **NDK r26+**, but none of that is required for the root build or the desktop suite.

### 6.2 .NET commands

From the repository root:

```bash
dotnet build          # restore + compile all thirteen projects; warnings are errors
dotnet test           # 471 passed + 52 skipped locally as of 2026-12-03 (89 stage + 253 unit + 13 architecture + 116 integration); 523 when Docker is available
dotnet user-secrets set "Parameters:postgres-password" "<value>" --project src/apps/Karaokay.AppHost  # once, before the AppHost
dotnet run --project src/apps/Karaokay.Api     # Development profile: http://localhost:5255
dotnet run --project src/apps/Karaokay.AppHost # optional: API + PostgreSQL via Aspire
```

`dotnet build` reads `karaokay.sln`, restores NuGet packages, and compiles everything. Because warnings are errors, a green build is a strong signal. `dotnet test` builds if needed, then runs xUnit; FFmpeg-dependent integration tests are skipped by a guard if the tools are missing, and the Testcontainers PostgreSQL **and** SQL Server suites skip with an actionable message when Docker is unavailable. As of 2026-12-03 the tree is **471 passed / 52 skipped** on a Docker-less machine (89 stage, 253 unit, 13 architecture, 116 integration); with Docker available the full suite is **523 passed / 0 skipped**, and CI runs the Docker-gated tests against real containers.

The `AppHost` profile starts PostgreSQL with a persisted data volume and passes a `Karaokay`
connection string to the API, which applies migrations and syncs the demo songs. The Postgres
password has no committed literal: set it once with the `dotnet user-secrets` command above (or
enter it in the Aspire dashboard, which now persists it), then start the AppHost. If the machine
previously ran the old committed literal, delete the persisted volume **once** with
`docker volume rm karaokay-postgres-data`; the old cluster credentials otherwise survive and
startup migrations fail authentication. Without a connection string the API runs the filesystem
fallback used by bare `dotnet run` and most tests.

In Development, the API serves the web demo tracks because `MediaRoot` points there. Try:

```bash
curl http://localhost:5255/healthz
curl http://localhost:5255/api/songs
curl -X POST http://localhost:5255/api/rooms
curl -I http://localhost:5255/api/songs/synth-twinkle-variations/instrumental
curl -H "Range: bytes=0-1023" \
     http://localhost:5255/api/songs/synth-twinkle-variations/instrumental -o /tmp/chunk.opus
```

The `-I` call shows the ETag and cache headers; the ranged call should return `206 Partial Content` with exactly 1,024 bytes.

### 6.2.1 Importing your own songs (and why they may not appear)

`import --out <library>` writes files and nothing else: it does not notify, seed, or copy anything
into a running app. The API serves whatever its `MediaRoot` resolves to.

- The **Development** profile sets `MediaRoot` to `../../clients/web/public/demo-tracks` in
  `appsettings.Development.json` — **not** `media/library`. Freshly imported songs are therefore
  missing from `/api/songs` until the server is pointed somewhere else.
- To serve your imports, stop the API/AppHost and restart it with `MediaRoot` set to an **absolute**
  path to the library you imported into. Relative values resolve against the API content root, not
  your shell's working directory:

  ```bash
  MediaRoot=/absolute/path/to/library dotnet run --project src/apps/Karaokay.Api
  ```

- With a database (the AppHost supplies a `Karaokay` connection string) the song table is queried and
  seeded only at startup, so **each new import needs an API restart** before it appears.
- A bare `dotnet run --project src/apps/Karaokay.Api` **without** a database uses the filesystem
  fallback, which rescans `MediaRoot` with a one-second cache — new song folders appear without a
  restart once the stage or remote reloads the library.
- **Never import real or copyrighted songs into `src/clients/web/public/demo-tracks`.** That folder
  is git-tracked, so a committed file would violate C2; the 100 KiB media guard **exempts**
  `demo-tracks/`, so CI would not catch it — the protection there is convention and review. Keep
  real libraries under the gitignored `media/` tree (or outside the repository).

### 6.3 Web commands

From `src/clients/web`:

```bash
npm ci                    # install exact versions from package-lock.json
npm run dev               # Vite dev server with hot reload at http://localhost:5173
npm run dev:lan           # same, bound to 0.0.0.0 for a phone on the LAN
npm test                  # Vitest once (200 tests in 22 files)
npm run build             # type-check with tsc, then bundle into dist/
npm run test:e2e          # build, serve dist/, run Playwright (17 specs)
npm run test:e2e:ci       # Playwright against an existing build
npm run test:e2e:live     # live smoke; requires LIVE_DEMO_URL (no-op/skip otherwise)
npm run fixtures:generate # regenerate the shared golden decision fixtures
```

- **`npm ci`** is `dotnet restore` for JavaScript: exact, reproducible install.
- **`npm run dev`** recompiles on save. Open `/` for landing, `/stage` for the stage, and `/remote` for the phone remote.
- **`npm test`** runs Vitest once; `npm run test:watch` keeps it running.
- **`npm run build`** runs `tsc --noEmit` (types only) and `vite build` (bundle). Type errors fail even though types do not exist at runtime.
- **`npm run test:e2e`** builds first, then `scripts/run-e2e.mjs` starts Playwright, which launches `vite preview` on 4173 itself.
- **`npm run test:e2e:live`** runs the separately gated live spec through `playwright.live.config.ts` against `LIVE_DEMO_URL`; with no URL the spec skips, so the command is safe locally.
- **`npm run fixtures:generate`** runs the TypeScript generator directly on Node 24. Only regenerate when a decision change is intentional, and review the diff.

### 6.4 Generate the demo tracks

```bash
dotnet run --project src/tools/Karaokay.SyntheticGen -- --seed 42 --out demo-tracks
```

This writes three song folders with four files each and prints every file's size and SHA-256. Run it twice to check determinism: the pure-.NET artifacts (`song.mid`, `lyrics.json`) are identical, and under the same FFmpeg/libopus build the Opus bytes are too. Different FFmpeg versions may legitimately produce different lossy bytes; tests compare only what is portable.

To refresh the web copies, generate into a temp directory and copy the three folders into `src/clients/web/public/demo-tracks/`. Never commit copyrighted audio there: the folder is git-tracked, and the 100 KiB media guard explicitly exempts `demo-tracks/`, so review is the protection (the guard only fails large media outside it).

### 6.5 What CI runs

`.github/workflows/ci.yml` runs three jobs on `ubuntu-latest` for pushes and pull requests to `main`:

1. Checkout.
2. Run the binary-media guard.
3. Install **shellcheck** and lint `scripts/proxmox/*.sh`, `scripts/deploy-selfhost.sh`, and
   `.github/scripts/*.sh`.
4. Install FFmpeg.
5. Set up .NET 10.
6. `dotnet restore`.
7. `dotnet build --configuration Release --no-restore`.
8. `dotnet test --configuration Release --no-build` (tests cannot silently rebuild). GitHub's
   ubuntu runner has Docker, so the Testcontainers PostgreSQL **and** SQL Server suites run here
   instead of skipping, including the provider matrix, cloud isolation, lifecycle, rate-limit,
   retry-simulation, and AppHost boot tests.
9. Set up Node 24 with npm caching keyed on `package-lock.json`.
10. `npm ci`.
11. `npm run gen:api` — regenerate `schema.d.ts` from the `openapi.json` produced by the .NET build.
12. `git diff --exit-code -- src/clients/web/openapi.json src/clients/web/src/lib/api/schema.d.ts` —
    fail if generated OpenAPI artifacts drifted.
13. `npm test` (Vitest).
14. `npm run build`.
15. Install Playwright Chromium with system dependencies.
16. `npm run test:e2e:ci`.
17. `npm run fixtures:generate`.
18. `git diff --exit-code -- src/clients/web/fixtures/golden/` — fail on drift.
19. Upload Playwright reports on failure.

The other two jobs cover Slice 7 and need no Docker:

- **`native-audio`** installs FFmpeg, configures the CMake project with tests ON in
  `RelWithDebInfo`, builds it, and runs `ctest --output-on-failure` (7 binaries, 44 cases). It then
  configures and builds a second Release library with `KARAOKE_AUDIO_BUILD_TESTS=OFF` and
  `KARAOKE_AUDIO_RT_GUARD=OFF` to prove the shipping/no-guard path compiles. Finally it runs the
  guard binary directly and fails unless it reports **4 passed tests and 0 skipped**, so a future
  `GTEST_SKIP` cannot hide the real-time guarantee.
- **`android-native`** sets up .NET 10 and JDK 17, installs the Android workload, locates the
  runner's NDK (or installs pinned r27c with an r26d fallback), builds the Debug `arm64-v8a` APK
  through `Karaokay.Stage.csproj`, and asserts with `unzip -l` that
  `lib/arm64-v8a/libkaraoke-audio.so` is packaged.

`ci.yml` is the only workflow that runs on every push/PR. The Slice 6a workflows are deliberately
separate:

- **`deploy-demo.yml`** is manual (`workflow_dispatch`) because it creates real Azure resources and
  needs the operator's `AZURE_CREDENTIALS`, `SQL_ADMIN_LOGIN`, and `SQL_ADMIN_PASSWORD` secrets. It
  builds and pushes the API image to GHCR, deploys `infra/azure/main.bicep`, reads the `apiUrl` and
  `swaUrl` outputs, fetches the Static Web Apps deployment token, builds the SPA with
  `VITE_API_BASE_URL=<apiUrl>`, and uploads the prebuilt `dist/` with `skip_app_build: true`. A
  comment documents how to add push-to-main later.
- **`live-smoke.yml`** runs weekly (Mondays 12:00 UTC) and on manual dispatch. It exits green
  without running anything until the `LIVE_DEMO_URL` repository secret is set; after that it runs
  `npm run test:e2e:live` against the deployed SWA + cross-origin Container App with the 90 s
  cold-boot budget, enforces the zero-egress media probe, and uploads the Playwright report on
  failure.

CI does **not** run the live smoke: it must stay `LIVE_DEMO_URL`-gated so forks and pre-deployment
checkouts remain green. The self-hosted Proxmox LXC path, its systemd unit, and
`scripts/deploy-selfhost.sh` are delivered under `scripts/` and documented in
[`docs/self-hosting.md`](self-hosting.md); CI lints them but does not deploy them. The Android lane
is CI-only by design: it needs the SDK/NDK/workload, which developers without a TV toolchain should
not have to install for the rest of the repository.

### 6.6 Native desktop audio tests (Slice 7)

The engine's fake-Oboe/fake-MediaCodec suite runs on Linux with no Android SDK. It needs CMake 3.22+,
a C++20 compiler, and FFmpeg with Opus support (the decoder test regenerates reference PCM at test
time and skips with a clear message if FFmpeg is missing):

```bash
cmake -S src/clients/stage-android/native/karaoke-audio \
  -B build/native-desktop \
  -DKARAOKE_AUDIO_BUILD_TESTS=ON \
  -DCMAKE_BUILD_TYPE=RelWithDebInfo
cmake --build build/native-desktop --parallel
ctest --test-dir build/native-desktop --output-on-failure
```

Expect **7 test binaries and 44 gtest cases** (ring 9, drift 10, decoder 3, mixer 7, reverb 7,
realtime guard 4, engine lifecycle 4). The tests flavor forces `KARAOKE_AUDIO_RT_GUARD=ON`; a
library-only Release build with tests OFF and the guard OFF is the shipping path and is also built in
CI. For the concurrency stress runs used during review:

```bash
ctest --test-dir build/native-desktop -R ring_tests --repeat until-fail:50 --output-on-failure
ctest --test-dir build/native-desktop -R drift_tests --repeat until-fail:20 --output-on-failure
```

### 6.7 Android TV client (Slice 7 debug host)

The TV client is a `.NET for Android` application, deliberately outside `karaokay.sln`. It needs the
.NET 10 SDK, the Android workload, an Android SDK with API 29+ platform/build tools, an NDK r26+, and
CMake on `PATH`:

```bash
dotnet workload install android
export ANDROID_NDK_HOME=/path/to/android-ndk    # or pass -p:AndroidNdkDirectory=<path>
dotnet build src/clients/stage-android/Karaokay.Stage.csproj -c Debug \
  -p:AndroidBuildApplicationPackage=true
adb install -r src/clients/stage-android/bin/Debug/net10.0-android/android-arm64/com.karaokay.stage-Signed.apk
```

The csproj runs the NDK CMake toolchain in `_KaraokeAudioBuildNative` and packages the resulting
`libkaraoke-audio.so` via `@(AndroidNativeLibrary)`; there is no CMake build action in .NET for
Android (ADR-014). `RuntimeIdentifiers=android-arm64` matches the Onn 4K Pro; pass
`-p:RuntimeIdentifiers=android-x64` for an emulator. On the TV, grant `RECORD_AUDIO`, plug in the USB
mic, and press **OK/MENU** to toggle the drift overlay; follow [`docs/tv-checklist.md`](tv-checklist.md)
for the full-duplex, latency, and 10-minute drift checks.

---

## 7. Where the project goes next

### Slice 8 — Android TV stage and hardening (COMPLETE 2026-12-03)

Slice 8 delivered the flagship TV stage on top of the Slice 7 engine:

- **Stage UI.** `StageActivity` drives a `SkiaSharp.Views.Android` `SKCanvasView` running
  `KaraokeRenderer` — the §6.1 sweep-fill math ported through the shared decision core — plus
  `CountdownDots`, a persistent corner QR overlay, and `LobbyActivity` with the room code and
  server-rendered QR.
- **Room connection.** `RoomConnectionService` (typed SignalR with reconnect ladder, snapshot rejoin,
  single-flight gap resync, claim retry, Ping/Pong clock samples, and ended-report dedup) and
  `Assets/settings.json` for the server URL.
- **Video mode.** `VideoSurfaceView` renders ExoPlayer to a `SurfaceView`; a custom forwarding audio
  sink and managed `BaseAudioProcessor` capture decoded PCM, the `PcmResampler` converts it to
  48 kHz stereo, and the engine's YouTube ring receives it through the stable C ABI. No AudioTrack is
  opened, so the live mic still mixes over the video. Pacing follows the engine clock with a
  mid-song offset and hard-seek rebase.
- **Parity proof.** `Karaokay.Stage.Core` + `Karaokay.Stage.Tests` replay the shared golden fixtures
  on Linux and assert exact decision parity (active line, every fill, every dot state), not pixels.
- **Hardening and polish.** Absolute 12 h room cap with `RoomClosed` broadcast, queue admission cap,
  rapid-flap/reconnect coverage, stable recruiter finale, ARCHITECTURE v1.8, README CI badge/Mermaid
  diagram/ADR index/GIF generator, and ADR-015/016.

The three-round audit ended at **SHIP-WITH-NITS**
([`slice-8`](review/slice-8-review.md)). The roadmap is complete; the remaining work is
operator-gated: deploy the live Azure URL, run the `android-native` and Docker-gated CI lanes, and
execute the on-device [`tv-checklist`](tv-checklist.md).

### Slice 7 — Android C++ Oboe audio engine (COMPLETE 2026-12-01)

Slice 7 delivered the native engine, the desktop fake-Oboe/fake-MediaCodec harness, the
`.NET for Android` debug host with the live drift overlay, the custom MSBuild→CMake→NDK packaging
target, and the two CI lanes. See §2.8 for what landed and
[ADR-014](adr/014-slice-7-native-audio-implementation.md) for the implementation decisions. The
desktop lane is proven locally (**44 gtest cases**); the Android build is the `android-native` CI
job's first-run proof; the drum-test latency and 10-minute ±0.05 % drift graph are the operator
checklist in [`docs/tv-checklist.md`](tv-checklist.md). Review verdict: SHIP-WITH-NITS
([`slice-7`](review/slice-7-review.md)).

The sections below record earlier completed slices and the backlog carried with them; they are kept
as the living history of the roadmap.

### Slice 4 — playback authority, clock sync, and browser video mode

**Status: COMPLETE (2026-11-25).** Commit `324da8a` was labeled "slice-4" but delivered the
documented Slice 5; [ADR-007](adr/007-slice-4-5-deliverable-ordering.md) kept the original Slice 4
scope open, and the documented work landed afterwards. The implementation choices are recorded in
[ADR-008](adr/008-slice-4-playback-authority-decisions.md).

**What shipped**

- **Single writer.** `Features/PlaybackAuthority.cs` is a `BackgroundService` consuming a bounded
  `Channel` (capacity 256, wait, single reader) of `RoomCommand` + `TaskCompletionSource` envelopes.
  Hub playback methods await persist→broadcast completion (read-your-writes); every durable
  transition runs under the room command lock. A full/stalled channel fails the invocation after a
  2 s write timeout instead of hanging it.
- **Count-in.** `Features/PlaybackTiming.cs` pins four 500 ms beats; `CountdownTicked` runs 4 → 1,
  then `Playing` starts with a fresh anchor. It is start-only: advance/skip go straight to `Playing`.
  Pause during the count-in is supported (parked at position 0; the phone button is enabled in
  parallel); Skip cancels; Restart re-enters; duplicate Start is ignored. Room mode shows the fixed
  four-beat count-in from the Start broadcast in `StageShell`; only the no-DB picker uses
  `lyrics.json` gaps. A hard restart
  mid-count-in resumes at the next due beat instead of replaying beats already sent.
- **AwaitingDownload.** Start on a still-`Downloading` head parks the room instead of reporting
  `Idle`; the authority starts the count-in by itself when that exact cursor item becomes `Ready`
  (§5.1 rule 3), and a failed awaited download returns the room to `Idle`.
- **Watchdog and idempotency.** A 100 ms tick ends a `Playing` room at `PlaybackStartedAtUtc +
  DurationMs + 5 s` through the same guarded end path as a stage report. One
  `queueItemId == CurrentQueueItemId` guard makes duplicate reports and watchdog firings
  non-double-advancing.
- **Clock sync.** `StageHub.Ping` plus `lib/signalr/clockSync.ts`: 8-sample min-RTT
  best-of-window offset (250 ms RTT rejection, ≥2-sample confidence gate, receipt-anchor fallback)
  and `serverNow`.
- **Authoritative stage playback.** `features/stage/playbackController.ts` + `songMedia.ts` load
  stems/lyrics, align once with `seekOffset = expectedMs − audioPositionMs`, keep audio as
  ground truth, and steer pause/resume/skip/restart/ended. Room playback takes over `StageShell`;
  the local picker is an explicit idle fallback. `WebAudioEngine.pause()` preserves position.
- **Phone count-in ring.** `CountdownTicked` feeds `roomState.applyCountdownTick` and the SVG ring in
  `PlaybackControls.tsx`; the guide-vocal slider routes through `SetGuideVocalVolume`.
- **Cold-start rehydration.** `Features/RoomRehydrator.cs` + `Features/RoomStateMapper.cs` restore
  open rooms, re-densify positions, reset a dangling cursor to `Idle`, and demote stale duplicate
  `Playing` rows. `PartyRoom.QueueSequence` is persisted with write-ahead minting
  (`20261125160000_AddRoomQueueSequence`) and restored via `RoomRegistry.RestoreQueueSequence`.
  No database means no-op, so no-DB mode is unchanged.

**Definition-of-done checklist**

- [x] `PlaybackAuthority` single-writer hosted service + duration watchdog. **Landed in
      `Features/PlaybackAuthority.cs`; the 100 ms watchdog shares the guarded end path.**
- [x] Authoritative `AwaitingDownload` start (§5.1 rule 3). **Landed: `StartPlaybackAsync` parks on
      a downloading head and the authority's tick begins the count-in when the cursor item becomes
      `Ready`; a failed awaited download returns to `Idle`.**
- [x] `Ping`/`Pong` clock sync and the 8-sample min-RTT best-of-window client offset filter (250 ms
      RTT rejection, ≥2-sample confidence gate, receipt-anchor fallback), applied to the web
      stage video path (`StageHub.Ping` stamps `t2` at entry; `useStageVideo` passes `serverNow` into
      `expectedPositionMs`). **Landed; the authoritative stage audio start alignment and the phone
      countdown ring (`CountdownTicked`) also landed in `playbackController.ts` and
      `PlaybackControls.tsx`.**
- [x] Authoritative stage playback wiring (Slice 3 review M5); room playback now drives stage
      library audio, with `DemoTrackPicker` only as an idle fallback. **Landed in
      `playbackController.ts` / `StageShell.tsx`; M5 closed.**
- [x] Cold-start rehydration of playing rooms from Postgres (Slice 3 review M4). **Landed in
      `RoomRehydrator.cs` + `RoomStateMapper.cs`, invoked from `ApplyDatabaseStartupAsync`; M4
      closed.**
- [x] Duplicate `ReportSongEnded` idempotency against the watchdog race. **Landed: one shared
      `queueItemId == CurrentQueueItemId` guard under the command lock.**
- [x] The Slice 4 integration/Playwright matrix below (authoritative position, ±300 ms
      self-correction, watchdog, duplicate-end protection). **Backend matrix landed: five Docker-gated
      integration tests plus the authority unit tests. The Playwright specs
      (`e2e/playback-authority.spec.ts` and the `e2e/youtube.spec.ts` drift assertion) landed with
      the parallel web-lane clock-sync alignment fix and are now green (13/13).**

**Original scope, for the record**

Slice 3 had a queue and a small playback state machine. Slice 4 made playback authoritative and
synchronized, and closed the gap between what phones control and what the stage renders:
single-writer transitions persisted before broadcast; `Ping`/`Pong` with a min-RTT best-of-window
offset; one-time audio-anchor calibration; a duration watchdog; a duplicate-end guard; and rehydration of rooms,
queue sequence, and anchors from Postgres. What remains from the original planning is not Slice 4
scope but the Slice 3 review's M2/M3 — both **closed by Slice 6a** — and the ADR-005 governance gap
— see the next section.

### Carried forward from the Slice 3 review

These were scheduled, not optional polish; M2–M5 are now closed, and the minor/nit backlog remains.

- **M2 — stage role is client-declared.** Any guest with the code could join as `"stage"`, so
  `RequireStageAsync` trusted a self-declared role. **Status: CLOSED by Slice 6a.** The first stage
  connection now claims the room; a second stage gets `JoinAck { success: false, sessionToken: null,
  reason: "StageAlreadyClaimed" }` plus `HubError(StageAlreadyClaimed)` with no snapshot, no
  membership, and `NotJoined` on later commands. The claim is freed on disconnect, rehydrated rooms
  start unclaimed, and the web stage retries a reconnect/resync denial twice (~30 s apart) to survive
  its own stale claim. See [ADR-011](adr/011-stage-claim-and-room-lifecycle.md).
- **M3 — rooms are never collected.** Every `/stage` load created a room with no GC, close path, or
  rate limit, consuming the finite 279,841-code space. **Status: CLOSED by Slice 6a.**
  `RoomGarbageCollector` closes participant-less rooms after 120 minutes (30 if never joined) on a
  60 s sweep, persists `ClosedAtUtc`, then evicts; a filtered unique index on open codes makes codes
  reusable; `POST /api/rooms` is limited to 6 per 10 minutes per IP (configurable, disabled by a
  non-positive `PermitLimit`). See [ADR-011](adr/011-stage-claim-and-room-lifecycle.md).
- **M4 — persistence is write-only.** **Status: CLOSED by Slice 4.**
  `RoomRehydrator`/`RoomStateMapper` restore open rooms, playback anchors, and the persisted queue
  sequence at startup when a database is configured.
- **M5 — phones mutate playback the stage ignores.** **Status: CLOSED by Slice 4.** Room playback
  takes over the stage: `playbackController.ts` loads library stems through the media API and
  follows the authority; `DemoTrackPicker` is only an idle fallback.
- **Minor backlog.** The 15 minors and 11 nits in
  [`docs/review/slice-3-review.md`](review/slice-3-review.md) (missing `QueueItemStateChanged` for
  the new playing item, no move/remove ownership checks, no reload auto-rejoin, duplicate
  `ParticipantJoined`, `IsSyntheticDemo` seeding, whole-queue persistence, `/healthz` format, enum
  parity, fresh token per rejoin, and the rest) remain carried forward; Slice 4 addressed the
  playback-related ones (`QueueItemStateChanged` now fires on the authority-driven current item, and
  whole-room state is persisted for rehydration), while the rest stay in the review backlog.
- **ADR-005 governance gap.** No Slice 3 ADR was written, and §4.3/§5.2 still disagree on whether
  `JoinRequest` carries a session token. Settle the token/reconnect contract (and record the
  Slice 3 decisions) before building identity-dependent features.
- **M6 — Postgres dev password is a committed literal. Status: CLOSED by Slice 6b.**
  `src/apps/Karaokay.AppHost/Program.cs` used to pin `postgres-password` to a hardcoded dev value so
  the persisted `karaokay-postgres-data` volume's credentials survived restarts (without this,
  AddPostgres regenerates a random password each run and the api's startup migrations fail auth —
  the "api Finished in Aspire" bug). Fine for localhost-only dev, but Slice 6b is the slice that
  exposes PostgreSQL beyond localhost in self-host mode, so it closed M6 with both halves:
  (a) the provisioner generates a unique password once into `/etc/karaokay/karaokay.env` (mode
  `0640`, `root:karaokay`) and reuses it on re-runs; and (b) the AppHost literal is now
  `AddParameter("postgres-password", secret: true)` with no value, backed by the new
  `<UserSecretsId>`s on the AppHost and Api projects and supplied through
  `dotnet user-secrets set "Parameters:postgres-password" "<value>" --project src/apps/Karaokay.AppHost`
  (dashboard input persists too), with
  `docker volume rm karaokay-postgres-data` a one-time step for machines that ran the old literal.
  A source-scan test pins the absence of a committed literal, and a Docker-gated
  `Aspire.Hosting.Testing` test boots the AppHost with the supplied password and asserts a healthy,
  migrated API (it skips locally without Docker and hard-fails in CI). The Slice 6a Azure deploy
  uses Azure SQL, not Postgres, so it does not carry this risk.

### Slice 5 — zero-key YouTube search and `yt-dlp` downloads (completed early)

**Status: COMPLETE IN SCOPE, landed early in `324da8a`.** Search, VideoId validation, the bounded
download worker, cache hits, retries, progress streaming, persistence, REST/hub enqueue, the guest
`YouTubeTab`, and the stage video surface are present. Review majors M3–M5 and strict H.264/AAC
enforcement, the development-path cleanup, the CI requires-Docker gate, and DTO field-parity
contract tests have **landed** in a follow-up change. See §2.4 and the
[Slice 4 review](review/slice-4-review.md).

### Later slices

Slice 6a deployed the public demo to Azure free tiers, and Slice 6b delivered the real self-hosted
deployment: one unprivileged Debian LXC on Proxmox VE running bare-metal systemd services behind
the operator's existing Nginx Proxy Manager (TLS via Let's Encrypt + DuckDNS), with the API serving
the built SPA from `wwwroot`; it also added the first-class dev-mode LAN phone flow (`npm run
dev:lan` plus `changeOrigin: false`). The operator guide is
[`docs/self-hosting.md`](self-hosting.md). Slice 7 then delivered the Android C++ Oboe engine and its
debug host (§2.8). **Slice 8 is complete** (§2.9): it built the Android TV stage UI — SkiaSharp
renderer, lobby/QR, ExoPlayer video mode with the mic-over-video JNI path, and room connection —
consuming the same golden decision fixtures as the web stage.

For full file lists, tests, and Definition-of-Done prompts, read [`docs/ARCHITECTURE.md` §7](ARCHITECTURE.md#7-phased-vertical-slice-implementation-roadmap). For the deep Slice 1 explanation, read [`docs/learning/slice-1-walkthrough.md`](learning/slice-1-walkthrough.md); for Slice 3, read [`docs/learning/slice-3-walkthrough.md`](learning/slice-3-walkthrough.md).

---

## 8. Frequently confusing points

**Why two stems instead of one mixed track?** Karaoke needs a guide-vocal slider. Two files let the browser crossfade the vocal bus from 0 to 1 without re-encoding or restarting. A single mix would bake the vocal in permanently. The live microphone bus ships in the Slice 7 Android engine (§2.8); the browser stage still has no microphone input.

**Why not just use `<audio src="song.opus">`?** An `<audio>` element gives one volume control and no sample-accurate multi-bus mixing. The stage needs independent instrumental and guide buses, a master bus, a testable clock, and a `<video>` routed into the same graph (now provided by the early Slice 5 video surface). Web Audio provides that graph.

**What is an `.opus` file?** Opus is an open, royalty-free audio codec for speech and music over the internet. It gives good quality at low bitrates and is supported by modern browsers. These files are 48 kHz stereo, encoded by FFmpeg's `libopus`.

**Why range requests if the demo songs are small?** Real imported songs are minutes long. Ranges let playback start early, seeking avoid re-downloading, and dropped connections resume. Building it now keeps the API contract stable when real libraries arrive.

**Why ETag and `immutable` caching?** A song id always maps to the same bytes because imports are not edited in place. Caching avoids re-downloading megabytes on every visit. The ETag is the correctness backstop: if length or modification time changes, the fingerprint changes.

**Why does the stage still bundle demo tracks?** Room playback does call the API: when a room is
present, `playbackController.ts` loads library stems and lyrics through `songMedia.ts`
(`/api/songs/{id}/instrumental|vocals|lyrics`). The bundled `public/demo-tracks/` copies remain for
the idle `DemoTrackPicker` fallback, which keeps `npm run dev` usable with one server and lets the
database-less Playwright specs run without a seeded library. Room playback is authoritative; the
local picker is explicitly what happens when there is no room playback to follow.

**Why was Slice 4 completed after a `slice-4` commit had already landed?** Commit `324da8a` is
titled "slice-4" but contains the documented Slice 5 YouTube pipeline. [ADR-007](adr/007-slice-4-5-deliverable-ordering.md)
kept the original roadmap unchanged and credited YouTube as completed early, leaving the documented
Slice 4 open. The authority, watchdog, authoritative stage playback, cold-start rehydration, and
duplicate-end idempotency then landed, with the implementation choices in
[ADR-008](adr/008-slice-4-playback-authority-decisions.md). Slice 4 is now complete; Slice 3 review
M2 (client-declared stage role) and M3 (no room GC) were later closed by Slice 6a's one-stage claim
and room lifecycle ([ADR-011](adr/011-stage-claim-and-room-lifecycle.md)).

**Why no `react-router`?** Three routes do not justify a dependency. `App.tsx` normalizes the pathname, switches, and listens for `popstate`. A router may become worthwhile when the remote adds more screens.

**Why golden fixtures instead of screenshots?** Screenshots are brittle across fonts, anti-aliasing, and GPUs. The fixtures compare *decisions* — active line, fill values, dot states — at 100 instants, which are identical on any platform. Playwright separately checks that pixels are drawn and that frames differ over time, catching a blank canvas without depending on exact pixels.

**Why is there still a folder-scan fallback when there is a database?** Slice 2 needed a hermetic
library without SQL, and that fallback still earns its keep: bare `dotnet run`, media endpoint
tests, and the Docker-less half of the suite work with no container. With a connection string, the
songs table is authoritative and the scan is only the demo-seed source. The fallback is read-only;
the queue and rooms always use the database when one is configured.

**Why can't I move the playing song?** The playing song and the ended history are the playback
cursor, not ordinary queue rows. Allowing them to move made "put this song on top" land above the
playing row, so the next advance started after the cursor and skipped songs — or moved the cursor
past everything and ended the room early. The server now rejects moves of `Playing`/`Ended` rows and
clamps an upcoming item's target to the first slot after the current one, so "on top" means "plays
next". The phone UI disables the buttons for the same reason; the regression is pinned by
`QueueServiceTests` and the hub integration suite.

**Why is `InvariantGlobalization` worth it?** Golden tests compare JSON bytes across machines. Locale-dependent number formatting or casing could produce different bytes in CI and locally. Invariant mode removes that variable for the projects that generate and compare fixtures. It is no longer applied repo-wide without exception: `Karaokay.Api` and `Karaokay.IntegrationTests` set it to `false` because `Microsoft.Data.SqlClient` throws `NotSupportedException` in invariant mode, and those two hosts are the only ones that open a SQL Server connection. Everything else stays invariant ([ADR-013](adr/013-sqlclient-invariant-globalization-override.md)).

---

## 9. Glossary

| Term | Meaning |
|---|---|
| **ADR** | Architecture Decision Record: a short, numbered note capturing one decision and its consequences. |
| **Aspire / AppHost** | .NET's local orchestrator for multi-service development; the AppHost starts PostgreSQL and the API together. |
| **Bundler** | A tool that combines many source files into a few browser-ready files. Vite is the bundler. |
| **Canvas** | An HTML element with a JavaScript-controlled pixel drawing surface. |
| **CI** | Continuous Integration: automatically building and testing every change. |
| **Clean Architecture** | Layering pattern where business rules sit in the center and outer layers depend inward. |
| **CPM** | Central Package Management: one file declares all NuGet versions. |
| **Dependency injection** | Classes receive dependencies as parameters; a container builds and supplies them. |
| **EF Core** | Entity Framework Core, Microsoft's ORM for .NET. Used since Slice 3 for songs, rooms, and queues; download jobs arrived with the early Slice 5 work. |
| **ETag** | An opaque fingerprint of a resource version, used for conditional HTTP requests and caching. |
| **FFmpeg / ffprobe** | Command-line tools for encoding, decoding, mixing, and inspecting media. |
| **Golden fixture** | A reference output produced by the real implementation, committed, and compared exactly. |
| **Hub** | A SignalR server endpoint clients connect to for real-time messages. |
| **Integration test** | A test exercising several real components together, often including I/O. |
| **Invariant globalization** | .NET mode avoiding locale data so behavior is identical everywhere. Repo-wide default here; `Karaokay.Api` and `Karaokay.IntegrationTests` opt out because SqlClient requires culture data. |
| **LUFS** | Loudness Units relative to Full Scale; a perceived-loudness measure (ITU-R BS.1770 / EBU R128). |
| **MIDI** | A file of musical events (notes, tempo, text), not audio samples. |
| **Minimal API** | ASP.NET Core style mapping lambdas directly to routes instead of controllers. |
| **MSBuild** | The build engine behind `dotnet build`; `.props` and `.csproj` configure it. |
| **NuGet** | The .NET package manager. |
| **ORM** | Object-Relational Mapper: maps database rows to language objects. |
| **Opus** | An open, royalty-free audio codec used for the stems. |
| **Path traversal** | An attack using `..` in input to escape an intended directory. |
| **NDK** | Android Native Development Kit: the C/C++ toolchain and platform libraries (Oboe, AMediaCodec) used to build `libkaraoke-audio.so`. |
| **Oboe** | Google's C++ audio library over AAudio (with an OpenSL ES fallback), used for low-latency USB capture and HDMI playback. |
| **ppm** | Parts per million: a clock-error ratio. 50 ppm at 48 kHz is 2.4 samples per second. |
| **SPSC ring** | Single-producer/single-consumer buffer: one writer and one reader share a fixed block with atomic cursors instead of a lock. |
| **Drift compensation** | Inserting or dropping one sample occasionally so a USB capture clock and an HDMI playback clock do not slowly overrun or underrun the ring. |
| **ABI** | Application Binary Interface: the C function signatures and struct layout `[LibraryImport]` calls into. |
| **Playwright** | A browser automation framework used for end-to-end tests. |
| **Range request** | An HTTP request for part of a file (`Range: bytes=...`), answered with `206 Partial Content`. |
| **rAF** | `requestAnimationFrame`, a browser API running a callback before each repaint (~60 fps). |
| **Reflection** | .NET's ability to inspect assemblies and types at runtime. |
| **SignalR** | ASP.NET Core's library for pushing real-time messages over persistent connections. |
| **Slice (vertical)** | A small end-to-end feature cutting through all layers, ending in something demoable. |
| **Solution file** | A `.sln` manifest grouping related .NET projects for build/test tools. |
| **Stem** | One isolated audio track from a multitrack recording (e.g. instrumental, vocals). |
| **Transpiler** | A tool converting source from one language/version to another, e.g. TypeScript to JavaScript. |
| **TypeScript** | JavaScript with static types, checked at build time and erased before running. |
| **Unit test** | A fast, isolated test of one small piece of logic. |
| **Vite** | A JavaScript dev server and bundler; also hosts Vitest. |
| **Vitest** | A unit test runner designed for Vite projects. |
| **Web Audio API** | The browser API for building and mixing an audio graph (`AudioContext`, `GainNode`, etc.). |
| **xUnit** | A .NET test framework using `[Fact]` and `[Theory]`. |

---

## 10. Further reading

- [`docs/ARCHITECTURE.md`](ARCHITECTURE.md) — the blueprint, v1.8. Start with §7 for the roadmap or §4.1 for the `lyrics.json` contract.
- [`docs/learning/slice-1-walkthrough.md`](learning/slice-1-walkthrough.md) — the deep beginner guide to MIDI, tempo maps, phrase markers, FFmpeg, LUFS, and the tests.
- [`docs/learning/slice-2-walkthrough.md`](learning/slice-2-walkthrough.md) — the preserved post-Slice-2 project tour, now a learning snapshot with relocated links.
- [`docs/learning/slice-3-walkthrough.md`](learning/slice-3-walkthrough.md) — the deep Slice 3 guide: rooms, the queue engine, EF Core, the M1 story, and the phone remote.
- [`docs/learning/slice-4-walkthrough.md`](learning/slice-4-walkthrough.md) — the deep Slice 4 guide: the playback authority, count-in and watchdog, clock sync, authoritative stage playback, and rehydration.
- [`docs/learning/slice-5-walkthrough.md`](learning/slice-5-walkthrough.md) — the deep Slice 5 guide: zero-key yt-dlp search, the download worker and cache, the guest YouTube tab, and the stage video surface.
- [`docs/learning/slice-6-walkthrough.md`](learning/slice-6-walkthrough.md) — the deep Slice 6 guide: the configuration-selected SQL Server/PostgreSQL split, zero-egress cloud media, the stage claim and idle-room GC, and the self-hosted LXC/systemd/NPM install.
- [`docs/learning/slice-7-walkthrough.md`](learning/slice-7-walkthrough.md) — the deep Slice 7 guide: native Oboe and drift, the stream seam and two build flavors, the callbacks and SPSC ring, the reverb network, the decoder/fake harness, the C ABI, and MSBuild→CMake→NDK packaging.
- [`docs/learning/slice-8-walkthrough.md`](learning/slice-8-walkthrough.md) — the deep Slice 8 guide: decision parity, clock/claim/sync policies, reconnect, the Android lobby/renderer/video path, resampling, pacing, backend hardening, and the finale.
- [`docs/review/slice-7-review.md`](review/slice-7-review.md) — the two native-audio audit rounds (BLOCK → SHIP-WITH-NITS), the DoD scorecard, and the CI-first/on-device caveats.
- [`docs/review/slice-8-review.md`](review/slice-8-review.md) — the three Slice 8 audit rounds (BLOCK → SHIP-WITH-NITS → confirmed), the DoD scorecard, and the operator-gated tail.
- [`docs/tv-checklist.md`](tv-checklist.md) — the on-device acceptance procedure: Slice 7 latency/drift/full-duplex plus the Slice 8 lobby, Skia parity, video/mic, corner QR, and reconnect checks.
- [`docs/review/slice-1-review.md`](review/slice-1-review.md) — how Slice 1 was reviewed and fixed.
- [`docs/review/slice-2-review.md`](review/slice-2-review.md) — the browser-stage review and its nit backlog.
- [`docs/review/slice-3-review.md`](review/slice-3-review.md) — the rooms/queue/remote review, the M1 fix, and the M2–M5 closure trail.
- [`docs/review/slice-4-review.md`](review/slice-4-review.md) — the early-YouTube/partial-Slice-4 review, the fixes that landed in its follow-ups, and the Slice 4 completion record.
- [`docs/review/slice-6a-review.md`](review/slice-6a-review.md) — the cloud-deployment review: backend and web audit verdicts, the fixes applied, the Docker-gated caveat, and the residual backlog.
- [`docs/adr/011-stage-claim-and-room-lifecycle.md`](adr/011-stage-claim-and-room-lifecycle.md) — the one-stage claim, denial contract, room GC, code reuse, and creation limit.
- [`docs/adr/012-slice-6a-cloud-persistence-and-deployment.md`](adr/012-slice-6a-cloud-persistence-and-deployment.md) — the provider split, retry budget, zero-egress media, direct-origin SignalR, and deployment shape.
- [`docs/adr/014-slice-7-native-audio-implementation.md`](adr/014-slice-7-native-audio-implementation.md) — the Slice 7 implementation decisions (packaging, fake-harness scope, stream probe, DSP deltas, guard, CI).
- [`docs/adr/015-slice-8-android-stage-implementation.md`](adr/015-slice-8-android-stage-implementation.md) — the Slice 8 Android app decisions (decision core, Skia/ExoPlayer wiring, lobby/QR, CI provenance).
- [`docs/adr/016-slice-8-cross-cutting-hardening.md`](adr/016-slice-8-cross-cutting-hardening.md) — the Slice 8 hardening decisions (room cap, queue admission, flap coverage, finale, media policy).
- [`docs/adr/`](adr/) — the sixteen decision records summarized in [§3.8](#38-docs--the-written-memory-of-the-project).
- [`src/apps/Karaokay.Api/Program.cs`](../src/apps/Karaokay.Api/Program.cs) — the smallest entry point; a good first read.
- [`src/apps/Karaokay.Api/Hubs/StageHub.cs`](../src/apps/Karaokay.Api/Hubs/StageHub.cs) — the real-time entry point; read beside the TypeScript `useStageClient`.
- [`src/clients/web/src/features/stage/StageShell.tsx`](../src/clients/web/src/features/stage/StageShell.tsx) — the phase machine tying UI, audio, and renderer together.

A good first afternoon: run `dotnet build` and `dotnet test`, then `npm ci && npm test` in the web client. Start the API and the web dev server, open `/stage`, click the gate, and watch Twinkle Variations sweep by. Then open `/remote` with the stage's room code in a phone-sized window, queue a song, and watch both surfaces update. Trace one pick through `StageShell.tsx`; that path touches almost every idea in this document, and the queue path touches the rest.
