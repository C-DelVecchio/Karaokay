# Slice 8 Code Walkthrough — the Android TV stage, golden parity, and the final hardening

This is a guided read of Slice 8: the Android TV stage UI, the shared decision core that keeps it
behaviorally identical to the browser renderer, the ExoPlayer video path that feeds the native
engine, and the cross-cutting hardening that closed the last operational gaps. It is written for
the repo owner as a tour: terms are defined where they matter, every claim maps to a file, and the
final section is explicit about what was not run on this machine.

Read it beside:

- [`../ARCHITECTURE.md` §6.1](../ARCHITECTURE.md#61-lyrics-renderer-specification) — the renderer math
  both surfaces implement.
- [`../ARCHITECTURE.md` §7](../ARCHITECTURE.md#7-phased-vertical-slice-implementation-roadmap) —
  Slice 8's scope and Definition of Done.
- [`../adr/003-dual-mode-stage-web-vs-native.md`](../adr/003-dual-mode-stage-web-vs-native.md) — one
  renderer contract, two surfaces, decisions rather than pixels.
- [`../adr/014-slice-7-native-audio-implementation.md`](../adr/014-slice-7-native-audio-implementation.md)
  — the C++ engine this slice consumes.
- [`../adr/015-slice-8-android-stage-implementation.md`](../adr/015-slice-8-android-stage-implementation.md)
  — the Android app decisions, binding choices, and CI-risk triage.
- [`../adr/016-slice-8-cross-cutting-hardening.md`](../adr/016-slice-8-cross-cutting-hardening.md)
  — room GC, queue admission, reconnect/flap coverage, finale, and portfolio media.
- [`../review/slice-8-review.md`](../review/slice-8-review.md) — the three audit rounds and their
  fixes.
- [`../../src/clients/stage-android/README.md`](../../src/clients/stage-android/README.md) — the app
  project's operator README.
- [`../tv-checklist.md`](../tv-checklist.md) — the manual on-device acceptance procedure.

Counts quoted here are the final Round-3 totals: **Stage.Tests 89**, .NET **471 passed / 52
Docker-gated skipped**, Vitest **200**, Playwright **17/17**. The native engine is unchanged from
Slice 7 (**44 gtest cases**).

---

## 1. Why Slice 8 exists

Slices 1–7 built a browser stage, a room/queue backend, and a native audio engine. The missing piece
was the TV product surface:

- The browser renderer proved the lyric math, but the TV could not display it.
- The C++ engine could play stems and mix a microphone, but no app joined a room or showed lyrics.
- The backend had no hard bound on room lifetime or queue length, and reconnect behavior was only
  tested for one cycle.

Slice 8 closes the dual-mode contract. It does **not** reimplement the browser renderer; it ports
the *decisions* — which line is active, how much of each syllable is filled, which countdown dot is
lit — into a plain .NET library that runs on Linux. The SkiaSharp view consumes those decisions.
That distinction is the whole design (ADR-003, ADR-015): two graphics stacks may draw slightly
different pixels, but they must agree on what to draw.

## 2. Folder map

```text
src/clients/stage-android/
├── core/                         # plain net10.0, in karaokay.sln
│   ├── Karaokay.Stage.Core.csproj
│   ├── Decisions/                # decisions.ts port: lines, word chains, fills, dots
│   ├── Lyrics/                   # lyrics.json model + loader
│   ├── Layout/                   # layout.ts port with TextMeasurer delegate
│   ├── Sync/                     # clock filter, delta guard, single-flight resync, claim retry
│   ├── Room/                     # roomState.ts reducers over Karaokay.Contracts DTOs
│   ├── Video/                    # pacing + PCM resampler (no Android types)
│   └── RoomConnectionService.cs  # typed SignalR glue and snapshot rejoin
├── Karaokay.Stage.csproj         # net10.0-android app
├── LobbyActivity.cs              # create/join room, code + server QR PNG
├── StageActivity.cs              # stage loop, room commands, corner QR
├── KaraokeRenderer.cs           # SkiaSharp SKCanvasView port of §6.1
├── CountdownDots.cs              # DotState + server CountdownTicked
├── VideoSurfaceView.cs          # ExoPlayer + no-AudioTrack PCM capture
├── Audio/                        # C ABI bindings + PCM bridge
├── Assets/settings.json          # serverBaseUrl
└── native/karaoke-audio/         # Slice 7 C++ engine, untouched

src/tests/Karaokay.Stage.Tests/    # 89 tests: golden parity + decision/sync/video policies
docs/adr/015-*                    # Android app decisions
docs/adr/016-*                    # hardening decisions
docs/review/slice-8-review.md     # three audit rounds
```

The important boundary: `Karaokay.Stage.Core` has no Android dependency and references the shared
`Karaokay.Contracts` hub DTOs directly. That is why its tests run in the normal Linux CI lane.

## 3. Decision core and the golden parity harness

The browser exports golden fixtures to
`src/clients/web/fixtures/golden/stage-clock/*.json`: for each of the three demo songs, 100 sample
times with the expected active line, every syllable fill, and every dot state. Slice 2 created these
from the TypeScript renderer; they are read-only inputs.

`Karaokay.Stage.Tests` loads each fixture, loads the matching `lyrics.json`, replays every `tMs`
through the C# port, and asserts **exact equality** of `activeLineIndex`, every `SyllableFills`
element, and every `DotState` field. It also asserts `formatVersion == 1`, `sampleCount == 100`, and
that the sample times equal `BuildGoldenSampleTimes`.

This is what "byte-parity of decisions" means. It does not compare screenshots or Skia output. It
also does not allow a tolerance that could hide an operation-order drift: the fill sequence is
compared value by value. A mismatch is fixed in the port, never in the fixture.

The port includes the subtle JavaScript behavior that C# would otherwise change: `Math.round`
semantics, word-chain grouping, talky/connector handling, the clip-rect fill, the 0.85× upcoming
lines, the 300 ms previous-line fade, and the 1.15× active-syllable pulse.

## 4. Clock sync, stage claim, and sync policies

The stage needs three policies, all ported from the web and all testable without a browser:

- **Clock sync** (`Sync/ClockSync`: window 8, minimum 2 samples, warmup, min-RTT best-of-window).
  The Ping/Pong exchange produces an offset estimate; before the filter is confident, the client
  uses a receipt-anchored fallback so the first moments of a join do not render at the wrong time.
- **Stage claim** (`Sync/StageClaimRetry`): one live stage per room. A reconnecting stage may be
  denied for ~30 s while the server still sees the old connection; the controller retries twice,
  never retries a fresh page join, and cancels on success/dismissal.
- **Queue sequence + resync** (`Sync/SingleFlight`): deltas are accepted only while contiguous. A
  gap triggers an idempotent `JoinRoom`; overlapping triggers coalesce into one in-flight resync so
  a reconnect burst cannot queue a pile of rejoins.

The reducers mirror `roomState.ts`: snapshot is the source of truth, deltas merge by position,
download progress folds into a per-row badge, and a stale countdown event is ignored after the room
leaves `Countdown`.

## 5. RoomConnectionService and reconnect

`RoomConnectionService` is typed SignalR glue, not UI. It owns the reconnect ladder `[0, 1, 3, 5,
10]` seconds, the snapshot rejoin after `onreconnected`, the single-flight resync, Ping/Pong clock
samples, stage-claim retry, and ended-report deduplication (`EndedReportTracker`). A rejoin always
takes the same path as the first join: the server sends a full `JoinedRoom` snapshot; deltas are
never replayed.

The TV can be killed or disconnected mid-song. On return, the snapshot carries the authoritative
queue, sequence, playback status, current item, and position anchor. The stage reloads the track and
continues from that anchor rather than from zero. This is the same contract the browser stage uses;
the Android client simply renders it with Skia instead of Canvas.

## 6. The Android app

### 6.1 Lobby → stage

`LobbyActivity` is the leanback launcher. It shows the configured `serverBaseUrl`, creates a room via
`POST /api/rooms`, validates a typed code via `GET /api/rooms/{code}`, and displays the server's QR
PNG from `GET /api/rooms/{code}/qr`. Keeping QR generation server-side means one URL policy
(`PublicBaseUrl` precedence included), not a second native QR dependency.

**Start stage** opens `StageActivity` with the room code. The Slice 7 `MainActivity` audio debug host
remains reachable by explicit intent but is no longer a launcher entry.

### 6.2 SkiaSharp renderer

`KaraokeRenderer` is an `SKCanvasView` that consumes the same decisions as the web canvas: 1280×720,
margins and baselines from §6.1, `#f5f7ff`/`#525866` text, the clip-rect partial fill, the pulse,
dimmed upcoming lines, and italic talky text. `CountdownDots` draws both the in-song gap dots
(`DotState`) and the room's four-beat count-in from `CountdownTicked.remainingBeats`; it never
decrements the dots locally.

### 6.3 Video mode without a second AudioTrack

`VideoSurfaceView` hosts ExoPlayer on a `SurfaceView`. A `DefaultRenderersFactory` subclass replaces
the audio sink with a `ForwardingAudioSink` that:

- never forwards `Configure` to the wrapped `DefaultAudioSink`, so no `AudioTrack` is opened;
- captures decoded `ByteBuffer`s in a managed `BaseAudioProcessor` (`PcmCaptureProcessor`);
- converts the samples to float PCM and pushes them into the engine's YouTube ring through the
  stable C ABI (`engine_youtube_push_pcm`).

The engine remains the only audible path, so the live microphone still mixes over the video.

### 6.4 Resampling and the mid-song offset

Decoders do not all produce 48 kHz stereo float. `PcmResampler` converts mono→stereo and arbitrary
supported rates→48 kHz with linear interpolation and a one-frame carry between buffers. More than
two channels raises `PcmFormatException`, which surfaces as a visible video error; nothing is
silently dropped. This is the M1 fix from Round 1.

Seeking into the middle of a video creates a second clock problem: ExoPlayer's position is not the
engine's position. A `startMs` offset is threaded through the sink clock, pacing, and end detection.
A hard seek calls `RebaseStartOffset(seekTarget, enginePosition)` so the media clock reads the seek
target immediately and continues from there. The sink reads a provider function, so the offset stays
live without touching the native clock.

### 6.5 Pacing

`VideoPacing` is pure and tested. Drift beyond 120 ms triggers one hard seek; 40–120 ms applies a
1 ± 0.005 playback-rate nudge for at most 5 s, then returns to 1× and re-arms on the next in-band
tick with the current sign. A pause or dead-band sample resets the controller. Each 5 s window
corrects roughly 25 ms, so steady in-band drift converges in bounded steps instead of stalling. The
web latch now implements the same semantics.

## 7. Backend and web hardening

- **Absolute room age cap.** `RoomLifecycleOptions.MaxRoomAgeHours` defaults to 12 and a non-positive
  value disables it. A room older than the cap is closed even with live participants, under the room
  command lock with a registry-identity re-check. The collector broadcasts `RoomClosed(reason)` to
  the room group before eviction; max-age and idle closes use distinct reasons. The broadcast is
  wrapped in its own try/catch so a broken group can never block eviction. The stage shows an alert
  banner; the phone returns to the join screen with the reason.
- **Queue admission cap.** `QueueOptions.MaxQueueLength` defaults to 50. Library and YouTube enqueues
  are rejected with the existing `QueueFull` hub error once the queue is full. Snapshots stay
  complete: a legacy room above the cap is logged once and still returns every row, because display
  correctness matters more than payload size. The phone maps `QueueFull` to clear, actionable copy.
- **Reconnect/flap coverage.** Docker-gated tests cover rapid stage flaps, guest churn, a gap client
  that misses deltas, final snapshot convergence, and stage-claim deny/reclaim cycles ending with
  exactly one live claim. The one genuinely concurrent phase is the enqueue batch; the name says so.
- **Recruiter finale.** The default Playwright lane opens a room, joins from an emulated phone,
  enqueues two synthetic songs, and waits for the durable auto-advance signal
  (`data-queue-item-id` changes to the next song), not the transient `ended` phase. It also asserts
  sweep-fill canvas activity and live guide-vocal gain changes.
- **Portfolio.** README has the real CI badge, a Mermaid architecture diagram, the ADR index, and a
  generator-only GIF path (`capture-demo-gif.mjs` writes to git-ignored `artifacts/`). No binary
  media is committed.

## 8. The finale, precisely

The finale is deliberately not a screenshot test. It proves the *journey*:

1. open `/stage` in room mode and read the four-letter code;
2. join from a second browser context as a phone;
3. enqueue `Twinkle Variations` and `Countdown Canyon`;
4. Start, wait for `data-phase="playing"` and the first song title;
5. assert visible, changing canvas pixels during the first song;
6. move the guide-vocal slider and assert the Web Audio gain follows;
7. wait for the stage's `data-queue-item-id` to change to the second song, then assert
   `data-phase="playing"` and the second title.

The phase log is recorded with a `MutationObserver` and attached as a non-asserting annotation. That
is the S4 fix: the authority advances immediately after a natural end, so the `ended` frame can be
missed under parallel load; the cursor change is the durable evidence.

## 9. What is still unproven

- **The Android app has never been built locally.** This machine has no Android SDK/NDK/workload.
  The code is correct-by-construction against verified NuGet binding metadata; the `android-native`
  CI lane is the build proof. Expect possible build-time fixes on the first run, like Slice 7's
  first CI iteration. The triage list is in ADR-015: media3 binding names, `SimpleExoPlayer.Builder`,
  `ForwardingAudioSink` overrides, `BaseAudioProcessor` overrides, `ProgressBar` constructor,
  `EditText.Text`, pragma scope, and marshalling.
- **The 52 Docker-gated integration tests run in CI.** Locally they skip because Docker is
  unavailable. That includes max-age `RoomClosed`, queue cap, flap/churn convergence, and claim-flap.
- **The TV checklist is manual.** [`docs/tv-checklist.md`](../tv-checklist.md) covers 44.1 kHz
  pitch/tempo, stereo, >2-channel rejection, no double AudioTrack, mid-song join/reconnect,
  hard-seek recovery, EOS/auto-advance, corner QR, and `settings.json`.
- **The live Azure URL is still an operator placeholder.** The hermetic default lane plus the
  operator-gated weekly live smoke is the established convention (Slice 6a, ADR-012); no URL is
  invented before deployment.

Slice 8 is complete with those provenance caveats. The decision contract is proven locally; the TV
build, the device behavior, and the deployment remain operator-gated.
