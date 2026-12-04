# Slice 8 Review — Android TV Stage, Golden Parity Harness, Cross-Cutting Hardening & Portfolio

- **Date:** 2026-12-03
- **Scope:** the Slice 8 changeset `0d5a6ed..b9474c8` — the Android TV stage app and its plain
  `net10.0` `Karaokay.Stage.Core` decision/sync library, the 89-test golden parity harness, the
  backend/web hardening (absolute room GC, queue admission, reconnect/flap coverage, recruiter
  finale), and the README/ADR portfolio polish — reviewed against
  [ARCHITECTURE.md §4.3/§5.1/§5.3/§6.1/§7](../ARCHITECTURE.md#7-phased-vertical-slice-implementation-roadmap),
  [ADR-003](../adr/003-dual-mode-stage-web-vs-native.md),
  [ADR-014](../adr/014-slice-7-native-audio-implementation.md),
  [ADR-015](../adr/015-slice-8-android-stage-implementation.md), and
  [ADR-016](../adr/016-slice-8-cross-cutting-hardening.md).
- **Follow-up:** three independent audit rounds. Round 1 returned **BLOCK** on two majors
  (missing 48 kHz/channel conversion before `engine_youtube_push_pcm`; no mid-song start offset in
  the YouTube engine clock) plus seven should-fix and eight nit findings. Round 2 lifted the BLOCK
  to **SHIP-WITH-NITS** and listed nine residual items. Round 3 confirmed every residual item
  resolved and returned the final **SHIP-WITH-NITS**, with two remaining nits (one wording fix in
  ADR-015, one optional cross-client soft-nudge detail left as a recorded residual). The
  operator-gated CI/device items remain listed in §h.

## a) Scope, method, and caveats

The audit was read-only. It read the full diff, the shared contracts, the Stage.Core decision/sync
ports, the Android app's renderer/lobby/video/room paths, the backend GC/queue/hub code, the web
soft-nudge and finale specs, the ADRs, README, and the on-device checklist. It ran the locally
runnable suites and compared the native engine and both fixture trees against the base.

- **No Docker on the review machine.** The Testcontainers PostgreSQL/SQL Server integration tests
  skip locally. The Docker-gated room lifecycle (including max-age `RoomClosed`), queue-cap,
  flap/churn, claim-flap, provider-matrix, cloud-isolation, and AppHost-boot tests are exercised by
  CI, not by this review. Local integration totals therefore read 116 passed / 52 skipped.
- **At review time: no Android SDK/NDK/workload.** The Android APK was never built locally during
  the review. The app was correct-by-construction against verified binding metadata; the
  `android-native` CI lane (Debug arm64 APK + packaged `lib/arm64-v8a/libkaraoke-audio.so`) was the
  build proof, exactly like Slice 7. Since 2026-12-03 the implementer has also built the Debug arm64
  APK locally with a user-local SDK/JDK/NDK (ADR-015 Addendum 3); CI remains the independent
  confirmation. The implementer's CI-risk triage list is in ADR-015.
- **No TV device or USB microphone.** Lobby/QR, Skia sweep-fill, ExoPlayer video with no second
  AudioTrack, 44.1 kHz pitch/tempo, >2-channel rejection, hard-seek recovery, reconnect restore,
  and corner-QR behavior remain the operator checklist in
  [`docs/tv-checklist.md`](../tv-checklist.md).
- **The reviewer's sandbox could not execute the binary-media guard.** The implementer verified
  `.github/scripts/check-binary-media.sh` exits 0; no binary media was added to the tree.
- Numbers below are the Round-3 final matrix, with local-vs-CI provenance stated explicitly.

## b) Verdict

**SHIP-WITH-NITS.** Round 1's **BLOCK** was lifted in Round 2 after the two majors were fixed; the
final Round 3 review confirms all nine residual items are closed with tests and code evidence. The
remaining risks are environmental and already documented: the Android app build is CI-first, the
Docker-gated integration paths run in CI, the on-device checklist is manual, and the live Azure URL
is an operator-gated placeholder. The two remaining nits are a stale ADR-015 addendum phrase
(fixed in this documentation phase) and an optional soft-nudge tick-granularity difference between
the web and Android clients (both satisfy §5.3; recorded, not fixed).

## c) Definition-of-Done scorecard

| # | §7 Slice 8 clause | Status | Final proof / provenance |
|---:|---|---|---|
| 1 | Android TV app joins a room, shows lobby code + QR, and plays a multitrack song with SkiaSharp sweep-fill and countdown dots driven by the Oboe position; behavioral parity with the web renderer proven by shared golden fixtures | **MET on the locally testable half** | Stage.Tests 89/89 on Linux: 3 songs × 100 samples byte-parity for active line, every syllable fill, and every dot state; the app build remains CI-first (`android-native`) |
| 2 | YouTube video mode routes ExoPlayer PCM through `BaseAudioProcessor` into the engine ring so the mic still mixes, with pacing locked to the engine clock | **MET by review** | `VideoSurfaceView`/`PcmCaptureAudioSink`/`PcmResampler`/`VideoPacing` + resampler/pacing tests; no second AudioTrack by construction; device proof is the TV checklist |
| 3 | Room code + QR persists as a corner overlay during songs | **MET by review** | Lobby/Stage activity path and checklist §6.4; no local TV runtime |
| 4 | TV disconnect/reconnect mid-song restores the authority snapshot position | **MET by review** | `RoomConnectionService` snapshot rejoin, single-flight resync, ended-report tracker, and Stage.Core tests; device/checklist §6.5 |
| 5 | Final Playwright run passes end-to-end against the deployed Azure demo; README shows green CI badges, the live URL, and an architecture diagram | **PARTIALLY MET** | Finale stable locally (17/17 twice), README has the real CI badge, Mermaid diagram, ADR index, GIF generator; the live URL stays the documented operator placeholder until deployment |

Clauses 2–4 cannot become locally SATISFIED without a TV; they are proven by code review plus the
shared decision harness and are scoped explicitly to the checklist rather than hand-waved.

## d) Round 1 — findings and resolutions

### Majors (both fixed)

| # | Finding | Resolution |
|---:|---|---|
| M1 | Decoded YouTube PCM reached `engine_youtube_push_pcm` without channel/rate handling: a 44.1 kHz stream played fast, and more than two channels were silently dropped. ADR-015 then overstated the conversion. | New pure `Karaokay.Stage.Core.Video.PcmResampler` converts mono→stereo and any supported rate→48 kHz with linear interpolation and a one-frame streaming carry; >2 channels raises `PcmFormatException`, surfaced as a visible video error. `PcmResamplerTests` pin the carry and a two-chunk 44.1 kHz ramp. ADR-015 text corrected. |
| M2 | The YouTube engine clock had no mid-song start offset: `Prepare` sought ExoPlayer, then `BeginYoutube` reset the engine clock to zero, breaking pacing and end detection. | A `startMs` offset is threaded through the sink clock, pacing, and end detection; a `Func<long>` engine-position provider gives the offset path a live clock. Round 2 added hard-seek rebasing (`RebaseStartOffset`), pinned by `VideoPacingTests`. |

### Should-fix (all fixed)

| # | Finding | Resolution |
|---:|---|---|
| S1 | `BeginYoutube` ordering could start the engine clock before the sink/PCM path was ready. | Ordering corrected; the clock starts only after the bridge is configured. |
| S2 | The custom sink's `IsEnded` was never true, so end-of-stream/auto-advance could never fire. | EOS tracked via media3 `PlayToEndOfStream`; Round 2 removed the `Play()` resurrection path and Round 3 added the clear policy (`Configure`/`Flush`/`Reset`/new stream only). |
| S3 | Android resync used a bare boolean, so overlapping reconnect triggers could race and drop a needed rejoin. | New `core/Sync/SingleFlight` with tests; the web side already coalesces gap bursts and the Android port now matches. |
| S4 | The recruiter finale waited 90 s on the transient `ended` phase and flaked once. | Restructured to the durable `data-queue-item-id` auto-advance signal; the phase log is a soft annotation. Three green full-lane runs in Round 1 follow-up; 17/17 twice in Round 3 (finale 51.2 s / 50.6 s). |
| S5 | The 5 s soft-nudge reset was unreachable in both clients: every in-band tick restarted the deadline. | Bounded latch on both sides: enter → hold 5 s without extension → expire → re-arm on the next in-band tick with the current sign; hard-seek/pause/dead-band reset. Pinned by `VideoPacingTests` and Vitest. |
| S6 | Ended-report dedup was never cleared on restart/rewind, so a replayed song could not report its second end. | New `EndedReportTracker` with generation/reset semantics. |
| S7 | The 12 h max-age GC closed and evicted live rooms with no `RoomClosed` broadcast. | Collector injects typed `IHubContext<StageHub, IStageHubClient>` and broadcasts before eviction, with distinct max-age/idle reasons; the stage shows an alert banner and the phone returns to the join screen with the reason. Round 2/3 added broadcast-only try/catch so a failed send cannot block eviction. |

### Nits (all addressed)

| # | Finding | Resolution |
|---:|---|---|
| N1 | Skia typeface could be double-disposed. | Shared typeface disposal guarded. |
| N2 | Video processor could be double-disposed. | Single-owner disposal. |
| N3 | Queue tie-break was implicit. | Documented ordinal tie-break in ADR-015 §4. |
| N4 | Countdown event could be emitted after the countdown stopped. | Event emitted only when the tick is accepted. |
| N5 | `_forceReload` race could let one call clear another in-flight load. | Generation guard; Round 3 made `LoadSongAsync` return whether it completed, and only that call clears the flag. |
| N6 | Over-cap snapshot warning logged on every snapshot. | One-shot per over-cap episode on `RoomState`, re-armed when the queue drops back. |
| N7 | Storm-test naming overstated concurrency. | Renamed `RapidStageFlapAndGuestChurnConvergeOnTheAuthoritativeSnapshot`; comment says flaps/churn are serialized and the enqueue batch is the one concurrent phase. |
| N8 | ADR overstatements. | Round-1 and Round-2 dated addenda in ADR-015/016. |

What passed cleanly in Round 1: golden parity was honest and exact (3 songs × 100 samples,
active-line/syllable-fills/dot-states byte-parity against
`src/clients/web/fixtures/golden/stage-clock/*`); clock sync was a faithful port (window 8, minimum
2 samples, warmup, min-RTT best-of-window, receipt anchor); the stage-claim policy mirrored the web;
reducers mirrored `roomState.ts`; backend hardening was sound (12 h cap under the room lock with a
registry re-check; queue admission under the command lock with full snapshots retained); docs/README
were accurate; the C++ engine and both fixture trees were untouched.

## e) Round 2 — findings and resolutions

| # | Residual finding | Round-3-verified resolution |
|---:|---|---|
| R1 | M2 hard-seek did not rebase the start offset after seeking. | `VideoPacing.RebaseStartOffset(seekTarget, enginePosition)` is called from `VideoSurfaceView.SeekTo`; the provider-based sink clock then reads the target (`VideoPacing.cs:91-98`, `VideoSurfaceView.cs:112-120,383,398,437`), pinned by `VideoPacingTests`. |
| R2 | S5 semantics diverged: web required leaving the band, Android re-armed in-band. | Both now implement the same bounded window (web `videoSync.ts:226-250`, Android `VideoPacing.cs:114-154`): enter → hold 5 s without extension → expire → re-arm next in-band tick with the current sign; tests on both sides. |
| R3 | Resampler tests used constant signals, so carry/interpolation regressions could pass. | `PcmResamplerTests.cs:98-136` uses a two-chunk 44.1 kHz ramp with independently computed expectation `k · (44100/48000) · 0.001`, tolerance 1e-4; tight enough to fail carry or nearest-neighbour regressions. |
| R4 | EOS could be resurrected by a later `Play()` call. | `PcmCaptureAudioSink.Play()` no longer clears EOS; only `Configure`/`Flush`/`Reset`/a new stream clear it. |
| R5 | Declared output encoding did not match the PCM actually emitted. | `PcmCaptureProcessor.OnConfigure` declares the float encoding it emits, not the decoder input encoding. |
| R6 | Pause did not reset pacing, so a paused in-band nudge could survive. | `UpdateVideoPacing` resets the controller and pauses the player when the authoritative status is not `Playing`. |
| R7 | A `RoomClosed` broadcast failure could block eviction. | Only the broadcast is wrapped in try/catch and logged; persistence and eviction proceed. A throwing-double unit test pins it. |
| R8 | Idle-close reason had no unit coverage. | Unit test asserts the distinct `IdleClosedReason` broadcast alongside the existing max-age reason test. |
| R9 | `_forceReload` still had a cross-call clearing hazard after the Round-1 generation guard. | `LoadSongAsync` returns whether it completed for its generation; only that call clears `_forceReload`. |

## f) Round 3 — final verification

Round 3 resolves every residual item above with code and test evidence. Two nits remain:

1. **ADR-015 Addendum 2 said the web client “is being aligned.”** It is aligned in this tree. Fixed
   in this documentation phase (wording-only correction to the same-slice addendum; no decision
   history changed).
2. **Optional cross-client soft-nudge detail — recorded, not fixed.** During an active nudge window
   the web applies the current tick's correction rate, while Android holds the rate stored at window
   entry. Both satisfy §5.3; the difference is observable only if the drift flips sign *inside* the
   40–120 ms band without a dead-band sample. Left as a recorded residual because changing either
   side risks churn without a demonstrated user-visible defect.

## g) Verification matrix

| Lane | Command / scope | Result | Provenance |
|---|---|---|---|
| .NET build | `dotnet build karaokay.sln -c Release` | **0 warnings / 0 errors** | Round 3, local |
| Stage parity | `dotnet test karaokay.sln -c Release` | **89/89** | Round 3, local (Linux, no Android workload) |
| Unit | same | **253/253** | Round 3, local |
| Architecture | same | **13/13** | Round 3, local |
| Integration | same | **116 passed / 52 skipped** (168 total) | Round 3, local; the 52 are Docker-gated |
| Aggregate .NET | same | **471 passed, 52 skipped, 0 failed** | 89 + 253 + 13 + 116 passed; CI runs the 52 |
| Vitest | `npm --prefix src/clients/web test` | **200 tests / 22 files** | Round 3, local |
| Playwright default lane | `npm --prefix src/clients/web run test:e2e` | **17/17 twice** (59.5 s / 59.2 s; finale 51.2 s / 50.6 s) | Round 3, local; no flake |
| Native engine | diff vs base | **unchanged** | Round 3, local |
| Golden fixtures | diff vs base | **unchanged** | Round 3, local |
| Binary-media guard | `.github/scripts/check-binary-media.sh` | **exit 0** | Implementer-verified; reviewer sandbox denied execution |
| Android build | local Debug arm64 build; `android-native` CI | **built locally 2026-12-03; APK contains `lib/arm64-v8a/libkaraoke-audio.so`** | User-local SDK/JDK/NDK; CI remains the independent confirmation |

## h) Residual open items

1. **The Debug arm64 Android APK now builds locally and in `android-native` CI.** The local build
   (2026-12-03) produced `com.karaokay.stage-Signed.apk` with
   `lib/arm64-v8a/libkaraoke-audio.so`. CI remains the independent confirmation and will exercise the
   same csproj/NDK path; the build-time fixes it surfaced (Stage.Core double-Compile glob, SkiaSharp 4
   `SKFont` API, media3 nullability, `InputTypes` flag, CA2012/aliases) are recorded in ADR-015
   Addendum 3.
2. **The 52 Docker-gated integration tests run in CI**, including max-age `RoomClosed`, queue cap,
   rapid flap/churn, and claim-flap.
3. **The on-device TV checklist remains manual** ([`docs/tv-checklist.md`](../tv-checklist.md)):
   44.1 kHz pitch/tempo, stereo, >2-channel rejection notice, no double AudioTrack, mid-song
   join/reconnect, hard-seek recovery, EOS/auto-advance, corner QR, and `settings.json`.
4. **The live Azure URL remains the README's documented operator placeholder.** DoD #5's
   “deployed Azure demo” clause is met by the hermetic default lane plus the operator-gated live
   smoke convention, exactly as recorded for Slice 6a.

## i) Delivery status

**SHIP-WITH-NITS — ready to push.** The Slice 8 changeset is complete and reviewed three times. All
code findings are closed. The only remaining risks are operator-gated: the Docker-gated integration
lane, the device checklist, and the live deployment URL; the Android build is locally proven and
`android-native` remains the independent confirmation. The Android
TV stage is no longer a planned component; it is delivered and shares the web renderer's decision
contract through the golden fixtures.
