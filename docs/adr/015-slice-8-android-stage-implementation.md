# ADR-015: Slice 8 Android stage implementation — shared decision core, Skia/ExoPlayer wiring, QR lobby and CI provenance

- **Status:** Accepted
- **Date:** 2026-12-03
- **Deciders:** Architect
- **Context level:** Slice 8 implementation / Android TV stage UI, renderer parity, video mode, and CI
- **Related:** [ADR-002](002-android-oboe-hdmi-usb-drift.md) (full-duplex Oboe engine), [ADR-003](003-dual-mode-stage-web-vs-native.md) (one renderer contract, two surfaces), [ADR-014](014-slice-7-native-audio-implementation.md) (Slice 7 native engine), [ADR-016](016-slice-8-cross-cutting-hardening.md) (companion Slice 8 hardening), [ARCHITECTURE.md §5.3](../ARCHITECTURE.md#53-clock-synchronisation-and-playback-alignment) (clock sync), [ARCHITECTURE.md §6.1](../ARCHITECTURE.md#61-lyrics-renderer-specification) (renderer math), [ARCHITECTURE.md §7](../ARCHITECTURE.md#7-phased-vertical-slice-implementation-roadmap) (Slice 8 scope and DoD), [tv-checklist.md](../tv-checklist.md), [stage-android README](../../src/clients/stage-android/README.md)

## Context

ADR-003 fixed the renderer contract: the browser canvas implementation and the native SkiaSharp
renderer must agree on **decisions** (active line, per-syllable fills, countdown dots), not pixels.
Slice 8 turned that contract into an Android TV stage UI. Several implementation choices were not
settled by the blueprint:

1. **Where the shared decision/sync logic lives.** The root `karaokay.sln` build and its test lane
   run on Linux without the .NET Android workload. Porting the renderer, clock filter, room reducers
   and SignalR glue directly into the `net10.0-android` app would make the golden-fixture proof
   impossible to run in that lane.
2. **How the golden fixtures are consumed.** The fixtures are authoritative JSON emitted by the
   TypeScript implementation. The native port must replay every sample and compare decisions without
   allowing a tolerance that could hide an operation-order drift.
3. **Whether to duplicate hub DTOs.** `Karaokay.Contracts/Hubs` is a BCL-only `net10.0` library that
   already defines the typed hub and DTO records. The web stage keeps a compile-checked TypeScript
   mirror; the Android client can reference the C# source of truth directly.
4. **QR generation.** The API already exposes `GET /api/rooms/{code}/qr` as a server-rendered PNG.
   Pulling a QR-generation dependency into the TV app would duplicate URL policy (including
   `PublicBaseUrl` precedence) and add a native/JVM surface for no benefit.
5. **ExoPlayer binding availability.** The project must decode a progressive MP4, capture decoded PCM
   before the audio sink, and avoid a second audible AudioTrack. The `Xamarin.AndroidX.Media3.*`
   bindings expose `androidx.media3.common.audio.BaseAudioProcessor` and
   `DefaultRenderersFactory.BuildAudioSink`, so a managed capture path is possible.
6. **C ABI versus JNI for the YouTube PCM bridge.** Slice 7 reserved the JNI class names and exports
   `Java_com_karaokay_stage_audio_ExoPlayerPcmBridge_nativePushPcm` /
   `_nativeBeginYoutube`, while also exposing the stable C ABI `engine_youtube_push_pcm` and
   `engine_set_source`.
7. **TV launcher semantics.** Slice 7's `MainActivity` was the leanback launcher. Slice 8 needs a
   lobby to choose a room before the stage starts, but the Slice 7 audio debug host must remain
   reachable by explicit intent.
8. **Server configuration and cleartext.** A TV app cannot use `localhost` to reach a developer
   machine, and self-hosted/dev APIs are commonly plain HTTP on the LAN. The app needs a bundled,
   user-editable base URL and an explicit Android cleartext policy for those deployments.
9. **Local build provenance.** This development machine has no Android SDK, NDK or .NET Android
   workload. The app is therefore correct-by-construction against verified binding metadata and is
   proven by the existing `android-native` CI lane, exactly as Slice 7 was.

## Decision

### 1. A plain `net10.0` `Karaokay.Stage.Core` library owns every testable decision

`src/clients/stage-android/core/Karaokay.Stage.Core.csproj` is a plain `net10.0` class library in
`karaokay.sln`. It contains:

- the literal port of `decisions.ts` (`KaraokeDecisions`, `StageDecisions`, `FlatSyllable`,
  `FlatLine`, `WordChain`, `DotState`, `SAMPLE_COUNT = 100`), including `buildGoldenSampleTimes`
  and a JavaScript-compatible `Math.round` helper;
- the `lyrics.json` model/loader;
- the `layout.ts` port with a `TextMeasurer` delegate;
- the `clockSync.ts`/`sync.ts`/`stageClaim.ts` policies, with an injectable `IDelayScheduler` so the
  startup burst, in-flight cancellation and retry backoff are deterministic in tests;
- the `roomState.ts` reducers over `Karaokay.Contracts` DTOs;
- `RoomConnectionService`, the SignalR client glue (reconnect ladder, snapshot rejoin, contiguous
  delta guard, stage-claim retry, Ping/Pong clock samples, `ReportSongEnded` dedup);
- the pure §5.3 video pacing decision (`VideoPacing`).

The only package is `Microsoft.AspNetCore.SignalR.Client` (already centrally pinned). No Android
types leak into this project.

### 2. Golden parity is exact and runs in the Linux CI lane

`src/tests/Karaokay.Stage.Tests` loads each committed `stage-clock/*.json`, loads the matching demo
`lyrics.json`, replays every `tMs`, and asserts exact equality of `activeLineIndex`, every
`SyllableFills` element, and every `DotState` field. It also asserts `formatVersion == 1`,
`sampleCount == 100`, and that the sample times equal `KaraokeDecisions.BuildGoldenSampleTimes`.
Fixtures are read-only inputs; a mismatch is fixed in the port, never in the fixture.

### 3. The Android client references `Karaokay.Contracts` directly

The hub method names, enum values and DTO shapes come from `Karaokay.Contracts.Hubs`. This avoids a
third hand-maintained contract copy. `Karaokay.Contracts` is plain `net10.0` and is referenced by the
Android app through `Stage.Core`, so the same records serialize on the server and the TV.

### 4. SkiaSharp renderer mirrors the canvas geometry and palette

`KaraokeRenderer` is an `SKCanvasView` subclass. It draws the 1280×720 stage with `MARGIN_X = 80`,
row baselines `[190, 330, 470, 610]`, `em = 48`, wrap threshold `1120 / 48` em, the id/7d8494 dot
row, `#f5f7ff`/`#525866` text, the 300 ms previous-line fade, 0.85× upcoming lines, italic talky
text, the clip-rect partial fill, and the `1 + 0.15·4·fill·(1−fill)` active-syllable pulse. The
word-chain and unit logic is a direct port so the visual seam matches the web renderer's decisions.
`CountdownDots` draws the in-song gap from `DotState` and the room count-in from the server's
`CountdownTicked.remainingBeats` (no local decrement).

Queue rows are sorted by position with an ordinal id tie-break, whereas the web uses
`localeCompare`. This is an intentional, deterministic delta: equal positions are transient because
the server renumbers the queue densely, and ordinal comparison is stable and culture-independent on
the TV.

### 5. The lobby uses the server's QR PNG

`LobbyActivity` is the leanback launcher. It shows the configured server, creates a room via
`POST /api/rooms`, validates a typed code via `GET /api/rooms/{code}`, and displays the big code plus
the PNG from `GET /api/rooms/{code}/qr` (decoded with `BitmapFactory`, no QR-generation dependency).
OK on **Start stage** opens `StageActivity` with the room code. `MainActivity` remains available by
explicit intent but loses its launcher intent filters.

### 6. ExoPlayer video mode captures PCM through a managed media3 audio sink

The Android app pins:

- `SkiaSharp` **4.159.0** and `SkiaSharp.Views` **4.159.0** (the Android `SKCanvasView` lives in
  `SkiaSharp.Views.Android.dll`);
- `Xamarin.AndroidX.Media3.Common` **1.11.1** and `Xamarin.AndroidX.Media3.ExoPlayer` **1.11.1**
  (which transitively brings DataSource, Extractor, Decoder and Container).

`VideoSurfaceView` builds a `SimpleExoPlayer` with a `DefaultRenderersFactory` subclass whose
`BuildAudioSink` returns a custom `ForwardingAudioSink`. The forwarding sink:

- overrides `Configure(AudioSinkConfig)` and never forwards it to the wrapped `DefaultAudioSink`, so
  no `AudioTrack` is opened;
- overrides `HandleBuffer` and feeds the decoded `ByteBuffer` to a managed `BaseAudioProcessor`
  subclass (`PcmCaptureProcessor`), which converts float or 16-bit PCM to interleaved floats and
  passes them through `Karaokay.Stage.Core.Video.PcmResampler` before calling the engine's YouTube
  ring. The resampler maps mono to stereo, passes stereo through, converts arbitrary rates (the hot
  path is 44.1 kHz AAC) to exactly 48 kHz, and rejects more than two input channels with a
  `PcmFormatException` that is surfaced as a visible video error event rather than a silent drop.
  The 48 kHz/stereo output is declared from `OnConfigure`, so the engine contract is explicit.
- reports the engine media clock plus the configured start offset from `GetCurrentPositionUs`, so a
  mid-song join/reconnect seek does not make pacing and end detection read ~0;
- tracks end-of-stream in `PlayToEndOfStream` and reports `IsEnded` once the last buffer has been
  consumed, so ExoPlayer can reach `STATE_ENDED` and report the song end.

`engine_set_source(YouTube)` is selected before `Prepare()` and restored to `SOURCE_STEMS` when the
stage returns to multitrack. Video pacing uses the stateful `VideoPacingController`: a one-time hard
seek when drift exceeds 120 ms; otherwise an in-band (40–120 ms) drift starts a 1 ± 0.005 nudge for a
5 s window. The rate is held for the window, returns to 1× for one tick when the window expires, and
starts a new nudge only if the drift is still/again in-band. Media position for pacing and end
detection is `engine.PositionMs + startOffsetMs`.

The app keeps a visible "Video unavailable" notice on player errors, mirroring the web card; it does
not fabricate a silent black viewport.

### 7. The PCM bridge uses the stable C ABI, not the JNI-named exports

`AudioEngineInterop` adds `[LibraryImport]` bindings for `engine_get_gains` and
`engine_youtube_push_pcm`, and `ExoPlayerPcmBridge` calls them through the existing `AudioEngine`
facade. The capture processor is managed C#; routing through
`Java_com_karaokay_stage_audio_ExoPlayerPcmBridge_nativePushPcm` would add a Java frame and require a
Java peer for no functional gain. The JNI exports from `youtube_pcm_jni.cpp` remain valid for another
client and are documented as such.

### 8. Server URL is a bundled `settings.json` asset

`Assets/settings.json` contains `serverBaseUrl` (default `http://localhost:5255`, the documented dev
URL). The README/tv-checklist tell the operator to replace it with the LAN or public URL. The
manifest enables `android:usesCleartextTraffic="true"` for self-hosted/dev HTTP deployments; a
production TLS deployment simply uses an `https://` base URL.

### 9. Local vs CI provenance is explicit

This repository's development machine has no Android SDK/NDK/workload, so the APK cannot be built
locally. The binding APIs were verified by reading the NuGet assemblies' metadata (not by compiling
the app): `BaseAudioProcessor.QueueInput` is abstract virtual, `ForwardingAudioSink` overrides are
virtual, `DefaultRenderersFactory.BuildAudioSink` is protected virtual, and `SimpleExoPlayer.Builder`
accepts an `IRenderersFactory`. The `android-native` CI lane remains the build proof; the manual
device checklist covers behavior the build cannot.

## Consequences

**Positive**

- The golden-fixture parity harness, clock filter, reducers and claim/retry policies run on Linux
  without the Android workload, so CI catches decision drift immediately.
- There is one C# contract source (`Karaokay.Contracts`), not a third hand-maintained mirror.
- QR URL policy stays server-side; no new QR dependency or native surface is introduced.
- The media3 capture path proves the §7 DoD #2 design without a second audible audio path.
- The stage remains a pure .NET for Android app; no MAUI/XAML is introduced.

**Negative / Accepted risks**

- **The Android app build is CI-first.** The code is correct-by-construction against verified
  binding metadata, but the first `android-native` run may surface binding-name or nullability
  details. Those are build-time fixes, not architectural changes.
- **The custom audio sink is a no-AudioTrack contract.** The wrapped `DefaultAudioSink` is
  constructed but never configured; its capabilities are still queried for format support. On-device
  validation must confirm no AudioTrack is opened and that the engine remains the only audible path.
- **Video mode drives ExoPlayer's clock from `engine_get_position_ms()`.** This is intentional (the
  engine is ground truth) but couples the player to a wait-free native call; the on-device checklist
  covers seeking, rate nudges and end-of-song.
- **Cleartext is enabled globally.** It is required for the documented self-hosted HTTP flow; a TLS
  deployment should use an `https://` base URL. The manifest can be tightened in a later hardening
  slice if the product drops plain-HTTP dev support.
- **Lyrics are downloaded to the app cache.** A failed media download shows a notice and keeps the
  stage alive; it does not fall back to a different renderer.

## Alternatives considered

| Alternative | Why rejected |
|---|---|
| Port the renderer/sync logic directly into `Karaokay.Stage.csproj` | CI on Linux cannot build the Android TFM, so the golden-fixture proof would not run. |
| Keep a hand-written C# mirror of the TS DTOs | `Karaokay.Contracts` is already the canonical, BCL-only contract; a third copy can drift. |
| Generate the QR on the TV with a native/JVM QR library | Duplicates server URL policy and adds a dependency for an already-served PNG. |
| Use the Slice 7 JNI exports for decoded PCM | The capture processor is managed C#; the C ABI is simpler and the native functions already exist. |
| Open a silent AudioTrack and mute it | Still occupies the audio device and risks a second audio path; the sink override avoids it entirely. |
| Skip `BaseAudioProcessor` and push PCM from a custom `RenderersFactory` directly | The processor is the documented seam; it keeps format conversion and future DSP in one place. |
| Keep `MainActivity` as the launcher and add room selection inside it | Mixes a debug host with the product lobby and makes the Slice 8 flow hard to discover on a TV. |
| Hard-code the server URL | A TV cannot use `localhost`; the operator needs a bundled, editable value. |
| Wait for a local Android SDK before shipping | The repository's CI-first Android lane is already the established proof (ADR-014). |

## Validation plan

- `dotnet build karaokay.sln -c Release` — zero warnings; includes `Karaokay.Stage.Core`,
  `Karaokay.Stage.Tests`, and the unchanged server/test projects.
- `dotnet test src/tests/Karaokay.Stage.Tests/Karaokay.Stage.Tests.csproj -c Release` — golden
  decision parity for all three demo songs plus decision/layout/clock/sync/claim/reducer tests.
- `dotnet test karaokay.sln -c Release` — full suite; Docker-gated integration tests skip locally.
- `android-native` CI: install the .NET Android workload and NDK, build the Debug arm64 APK from
  `Karaokay.Stage.csproj`, assert `lib/arm64-v8a/libkaraoke-audio.so` is packaged.
- On device (manual): [`docs/tv-checklist.md`](../tv-checklist.md) — lobby/QR join, Skia sweep-fill
  and countdown dots vs the browser stage, YouTube video + mic mixing with no double audio, corner
  QR, mid-song reconnect position restore, `settings.json` server URL, and drift overlay spot checks.

## Addendum — 2026-12-03 audit fixes

The independent Slice-8 audit found two blockers and several correctness issues in the first
implementation. They are resolved without changing the C++ engine or its stable ABI:

- **M1 (48 kHz / channels):** the first cut forwarded the decoder's native rate and channel count to
  `engine_youtube_push_pcm`, which plays 44.1 kHz fast and silently drops >2 channels. The managed
  `PcmResampler` now lives in `Karaokay.Stage.Core.Video`, maps mono to stereo, passes stereo
  through, linearly resamples arbitrary rates to 48 kHz with a one-frame carry, and rejects more than
  two channels with a `PcmFormatException` surfaced through the video error event. `OnConfigure`
  declares the 48 kHz stereo output. Pure tests cover passthrough, mono upmix, 44.1/96 kHz frame
  counts, and rejection.
- **M2 (mid-song video clock):** the engine's YouTube clock starts at 0 when `BeginYoutube` runs, so a
  mid-song `Prepare(startMs)` made pacing and end detection read ~0. The sink now reports
  `engine.PositionMs + startOffsetMs`; the video surface exposes the same media position and both
  `VideoPacingController` and song-end detection use it. Pure `VideoPacing.MediaPositionMs` /
  `ReachedEnd` tests cover the arithmetic.
- **S1:** `BeginYoutube()` now runs before `Prepare()`/`Play()`, so no buffer is pushed before the
  source switch.
- **S2:** the sink tracks EOS in `PlayToEndOfStream` and reports `IsEnded`, allowing ExoPlayer to
  reach `STATE_ENDED` and emit the video end event.
- **S3:** resync is a `SingleFlight` latch over the shared in-flight task; concurrent SignalR
  handlers coalesce, and a faulted flight releases the latch. `SingleFlightTests` covers sharing,
  synchronous completion, and fault recovery.
- **S5:** `VideoPacingController` holds a soft nudge for a finite 5 s window, returns to 1× for one
  tick at the deadline, and starts a new nudge only if the drift is still/again in-band. Tests pin
  the hold/reset/re-arm and direction.
- **S6:** `EndedReportTracker` re-arms the current item on a countdown re-entry or position reset, so
  a restarted song's later end is still reported. `EndedReportTrackerTests` cover it.
- **N1/N2/N4/N5:** guarded the shared `SKTypeface` disposal, gave the processor a single disposal
  owner, only raise `CountdownTicked` when the reducer accepts, and only clear the reconnect reload
  flag when no newer load superseded it.
- **N3:** the ordinal queue tie-break is documented in §4 as an intentional deterministic delta.

## Addendum 2 — 2026-12-03 re-audit nits

The second audit verdict was SHIP-WITH-NITS. The Android-side items are closed without changing the
C++ engine:

- **Hard-seek offset rebase (M2 residual):** `VideoSurfaceView.SeekTo` now calls
  `VideoPacing.RebaseStartOffset(targetMs, AudioEngine.PositionMs)` and stores
  `offset = seekTarget − enginePosition`. The sink reads the offset through a provider, so the media
  clock reads exactly the seek target immediately after the seek and keeps tracking from there.
  `VideoPacingTests` pin the rebase arithmetic and the resulting media position.
- **EOS clear policy:** `PcmCaptureAudioSink.Play()` no longer clears `_ended`; only
  `Configure`/`Flush`/`Reset`/a new stream clear it. `StageActivity`'s per-tick `_video.Play()` can
  no longer resurrect a finished video.
- **Declared output encoding:** `PcmCaptureProcessor.OnConfigure` declares the float encoding it
  actually emits (the custom sink bypasses media3's output pipeline), not the decoder input encoding.
- **Pacing while paused:** `UpdateVideoPacing` resets the controller and pauses the player when the
  authoritative status is not `Playing`; a paused in-band nudge cannot resume stale.
- **Reload-flag race:** `LoadSongAsync` now returns whether it completed the load for its generation;
  only that call clears `_forceReload`, so a non-loading call cannot clear another in-flight load's
  flag.
- **S5 convergence:** the Android `VideoPacingController` keeps the bounded 5 s window, returns to 1×
  for one tick at expiry, and re-arms only while the drift is still/again in-band (`VideoPacing.cs`
  re-arm branch). This is the shipped behavior; the web client in this tree implements the same
  convergent-bounded-window semantics (`videoSync.ts` soft-nudge latch), and both sides' tests pin
  the hold/expiry/re-arm sequence.
- **Resampler test strength:** `PcmResamplerTests` adds a two-chunk 44.1 kHz ramp whose expected
  output is independently computed as `k · (44100/48000) · 0.001`, so interpolation and the
  cross-buffer carry are both exercised rather than only frame counts.

## Addendum 3 — 2026-12-03 local Android build proof

The Slice 8 caveat "the Android app is CI-first / never built locally" is now closed. The Debug
arm64 APK was built on this machine with a fully user-local toolchain (no root):

- **.NET SDK 10.0.115** at `~/toolchains/dotnet` (official linux-x64 tarball). The machine's system
  `dotnet` is a root-owned snap under `/var/snap/dotnet`, so a user-local SDK was required to install
  workloads.
- **Temurin JDK 17.0.21.1** at `~/toolchains/jdk17`.
- **Android SDK** at `~/Android/Sdk`: cmdline-tools 12.0, platform-tools 37.0.3, platform
  `android-36`, build-tools `36.0.0`, CMake `3.22.1`, NDK `27.2.12479018` (r27c); license hash files
  written directly.
- **.NET Android workload** installed user-mode: `Microsoft.Android.Sdk.Linux` `36.1.118`
  (manifest `microsoft.net.sdk.android` `36.1.118`).
- `CMAKE_GENERATOR=Ninja` is required on this machine because it has no `make`; the SDK CMake package
  ships Ninja. The native target otherwise uses the repository's existing CMake/NDK wiring.

Proof: `dotnet build src/clients/stage-android/Karaokay.Stage.csproj -c Debug
-p:AndroidBuildApplicationPackage=true` completed with **0 warnings / 0 errors**, produced
`bin/Debug/net10.0-android/com.karaokay.stage-Signed.apk`, and the APK contains
`lib/arm64-v8a/libkaraoke-audio.so` (plus `assets/settings.json`, SkiaSharp, Media3 and SignalR).

The local build surfaced five real compile issues that CI would also have hit; all are fixed:

- **Double compile of Stage.Core (CI blocker):** the Android SDK's default Compile glob pulled
  `core/**/*.cs` into the app assembly in addition to the project reference, producing duplicate
  types and duplicate assembly attributes. `Karaokay.Stage.csproj` now removes `core/**/*.cs`,
  `bin/**/*.cs` and `obj/**/*.cs` from its Compile set.
- **SkiaSharp 4 text API:** `SKPaint.TextSize/Typeface/FontMetrics/MeasureText` were removed; the
  renderer now uses `SKFont` (typeface/size/metrics/measure) and
  `DrawText(..., SKTextAlign.Left, font, paint)`.
- **media3 binding nullability:** the overrides and player construction needed the binding's
  nullable annotations (`PlaybackException?`, `ByteBuffer?`, `AudioSinkAudioSinkConfig?`, `Context?`)
  and a null-safe `SimpleExoPlayer.Builder(...).Build()` result.
- **Android input flag:** `InputTypes.TextCapCharacters` is not exposed; the lobby uses the raw
  `TYPE_TEXT_FLAG_CAP_CHARACTERS` (`0x00001000`) value and the `Gravity` property instead of the
  missing `SetGravity`.
- **Analyzer hygiene:** `System.OperationCanceledException`/`System.IO.Path` aliases resolve
  `Android.OS`/`Android.Graphics` ambiguities, and the room disposal is awaited through a helper
  instead of discarding a `ValueTask` (CA2012).

This closes the *local build* caveat only. On-device behavior (pitch/tempo, stereo, >2-channel
rejection, no double AudioTrack, reconnect, hard-seek recovery, EOS/auto-advance, corner QR) remains
the manual [`tv-checklist`](../tv-checklist.md), and `android-native` remains the independent CI
confirmation.



