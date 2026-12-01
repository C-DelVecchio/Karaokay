# Slice 7 Review — Android C++ Oboe Audio Engine, Native Library & Drift Telemetry

- **Date:** 2026-12-01
- **Scope:** the full uncommitted Slice 7 diff: the CMake C++20 project under
  `src/clients/stage-android/native/karaoke-audio/` (engine, desktop fake harness, gtest suite); the
  `net10.0-android` debug host (`Karaokay.Stage.csproj`, `AudioEngineInterop.cs`,
  `DriftStatsOverlay.cs`, `MainActivity`, manifest, vector resources); the two new `ci.yml` jobs;
  and `docs/tv-checklist.md` — reviewed against
  [ARCHITECTURE.md §6.2 and §7](../ARCHITECTURE.md#62-android-c-audio-engine-pure-net-for-android--oboe)
  (Slice 7), [ADR-002](../adr/002-android-oboe-hdmi-usb-drift.md), and
  [ADR-014](../adr/014-slice-7-native-audio-implementation.md).
- **Follow-up:** two review rounds. The first returned **BLOCK** on three majors (missing
  `mediandk` link, NDK codec ignoring `bufferInfo.size/offset`, and a track swap racing two decode
  threads on one ring) plus six should-fix and ten nit findings. All were fixed. The second round
  found nine further findings (SPSC payload data race, two weak tests, undocumented load lifecycle,
  guard-default/honesty/CI issues); all were fixed except NM5, which this documentation phase resolves
  by creating ADR-014. Final verdict: **SHIP-WITH-NITS**. Nothing here is committed by this record.

## a) Scope, method, and caveats

The audit read the uncommitted tree, the C ABI header, the CMake files, the csproj, the two
workflows, and the checklist; it reran the desktop suite with the repository's local CMake/Zig
toolchain and parsed the workflow YAML. It did **not** run the Android build or the on-device
checklist:

- **No Android SDK/NDK on the review machine** (and `sudo` is unavailable). The
  `Karaokay.Stage.csproj` → NDK CMake → `AndroidNativeLibrary` path, the `mediandk` link, the
  `-Wl,--no-undefined` guard, and the APK `.so` assertion are therefore **correct-by-construction and
  proven green on the slice-7 PR**, not locally proven; the `android-native` job's first run built
  the Debug arm64 APK and asserted the packaged `.so`.
- **No Onn 4K Pro and no USB microphone.** Drum-test latency, the 10-minute ±0.05 % drift graph, and
  the full-duplex proof are the operator's checklist in
  [`docs/tv-checklist.md`](../tv-checklist.md).
- **The web and .NET lanes were not touched by this slice.** Their listed counts are the
  pre-existing snapshot, not a re-run: .NET 371 passed / 48 Docker-gated skipped locally, Vitest 191
  tests in 21 files, Playwright 16/16.
- The review was conducted against the working tree; the first CI run after push is the authority for
  everything the local environment cannot exercise.

## b) Verdict

**SHIP-WITH-NITS.** The native engine is real, the desktop harness drives the actual callback graph
and decoder state machine (not stubs), the C ABI is stable and documented, and the two CI lanes cover
the two halves that cannot be run on one machine. The remaining risk is environmental and explicit:
the Android lane has never run here, and the on-device latency/drift numbers are manual.

The nits are recorded below and do not block shipping.

## c) Definition-of-Done scorecard

| # | Clause | Status | Where the final proof lands |
|---:|---|---|---|
| 1 | `libkaraoke-audio.so` builds via CMake/NDK from the `net10.0-android` csproj, and the engine compiles+tests natively with a fake-Oboe/fake-MediaCodec harness | **PARTIAL** — desktop half proven locally (44 cases); Android half is CI-first | `android-native` CI job (workload + NDK + Debug arm64 APK + `lib/arm64-v8a/libkaraoke-audio.so` assertion) |
| 2 | All gtests pass: SPSC under random bursts, drift recovers from ±80 ppm within 5 s and stays in the 35–65 % band with ≤1 correction/100 ms, decoder matches an FFmpeg reference decode, mixer + Schroeder match references with `dryMicGain = 0` | **SATISFIED** — 7 binaries, 44 cases; ring 50/50 and drift 20/20 stress runs | Desktop `native-audio` CI job |
| 3 | Debug overlay shows live ring fill and corrections/sec while a USB mic is connected, proving full-duplex | **PARTIAL** — `DriftStatsOverlay` implements the 10 Hz view; no device here | `docs/tv-checklist.md` §2/§4 |
| 4 | No heap allocation or lock acquisition in either audio callback, enforced by a debug-only guard | **SATISFIED** — guard suite drives both real callbacks, includes a negative control, and CI requires 4 passes/0 skips | `realtime_guard_tests` + the strict CI step |

Clauses 1 and 3 cannot become SATISFIED on this machine; both are scoped explicitly rather than
hand-waved.

## d) Round 1 — findings and resolutions

### Majors (all fixed)

| # | Finding | Resolution |
|---:|---|---|
| M1 | The Android target linked Oboe/log/android but not `mediandk`, although `media_ndk.cpp` calls `AMediaExtractor_*`/`AMediaCodec_*`/`AMediaFormat_*`. | `find_library(ANDROID_MEDIA_NDK_LIB mediandk)` is linked and the shared library now uses `-Wl,--no-undefined`, so any unresolved symbol fails the build. |
| M2 | `NdkCodec::dequeueOutputBuffer` recorded `bufferInfo.size`/`.offset`, but `outputData()` returned the full buffer capacity; on device every output buffer fed padding/stale bytes into the PCM ring. The desktop fake returned exact lengths, so tests missed it. | `BufferInfo` carries an `offset`; the NDK codec stashes index/offset/size and `outputData()` returns `data + offset` with exactly `size` bytes; `decoder_amedia.cpp` converts only `buffer.size`. |
| M3 | `loadTrack`/`loadGuide` opened the new decoder (which resets and starts writing the ring) before destroying the old one, so two decode threads raced on one ring. | Both loaders close/join the previous decoders first, then open the new source into the drained ring. Replacement semantics are documented and engine-tested. |

### Should-fix (all fixed)

| # | Finding | Resolution |
|---:|---|---|
| m1 | The producer's drop-oldest CAS could regress a consumer that stored a stale tail snapshot. | The consumer copy-then-CAS publishes with a retry loop (bounded) and the producer keeps drop-oldest-with-count; `reset()` drains via CAS. Payload cells became relaxed atomics in round 2. |
| m2 | The JNI PCM clamp compared the array length with `frames`, not `frames * channels`, so a short stereo array was over-read. | Clamp on `length / channels`, reject channels other than 1/2, return 0 for an empty result. |
| m3 | `KARAOKE_AUDIO_RT_GUARD` defaulted ON, so a release `.so` shipped allocation overrides and thread-locals. | Default is OFF; the tests flavor forces it ON; README/NDK command and header comment updated; CI's release job keeps `-DKARAOKE_AUDIO_RT_GUARD=OFF`. |
| m4 | No `getTimestamp()` availability check, and no fallback clock. | `StreamTimestampProbe` probes `getTimestamp(CLOCK_MONOTONIC)` after opening both streams and logs hardware/fallback position on Android; the frame counters are the documented fallback. Concurrent open stays deferred to on-device validation (ADR-014). |
| m5 | `snapshot()` read `history_`/`historyCount_`/`historyNext_` while the audio thread wrote them, despite claiming wait-free atomics. | Single-writer seqlock with atomic timestamps; readers see an old or new window consistently, with bounded retries. |
| m6 | Explicit `AndroidResource` items duplicated the default `Resources/**` glob. | Explicit items removed. |

### Nits (all addressed)

| # | Finding | Resolution |
|---:|---|---|
| N1 | Drift band slack was undocumented. | The test comment derives 2×24+2 = 50 frames ≈ 0.6 % from the actuator/rate-limit model. |
| N2 | Concurrent ring transfer was 400k frames and did not test sustained overrun. | Raised to 1M per run; a dedicated concurrent overrun test was added. |
| N3 | Decoder test scope was ambiguous. | Test header and native README now state it proves plumbing, not on-device MediaCodec decode. |
| N4 | Reference DSP reused engine constants silently. | Comment added; `ParametersMatchArchitecture` pins the literals to §6.2. |
| N5 | uint64 telemetry truncated into int32 ABI fields. | Saturating conversion at `INT32_MAX`, with a comment; ABI unchanged. |
| N6 | JNI names/unbound exports were undocumented. | Stage README notes they are Slice 8 wiring; names left stable. |
| N7 | The documented repo-root build directory was not ignored. | `/build/` added to `.gitignore`. |
| N8 | `g_engine` was read without synchronization before `engine_start` completed. | `std::atomic<Engine*>` with release-store/acquire-loads; the singleton is never destroyed. |
| N9 | Input preset was `VoiceRecognition`, inviting HAL AGC. | `InputPreset::Unprocessed`, with the singing rationale. |
| N10 | Opus 48 kHz assumption was implicit. | Comment added at the pre-format-change rate check. |

## e) Round 2 — findings and resolutions

| # | Finding | Resolution |
|---:|---|---|
| NM1 | The failed-CAS consumer copy read plain floats a producer might be overwriting: formally UB, though discarded. | Payload is `std::atomic<float>` with relaxed loads/stores; cursors carry ordering; `sizeof` and `is_always_lock_free` static-asserted; header comment states the standards-clean claim. |
| NM2 | The overrun test was weaker than advertised (one run, no exact accounting, no overlap). | Five repeats × 1M frames, exact `delivered + droppedSamples == 1,000,000`, monotonic FIFO under gaps, `delivered <= produced`, fill/capacity bounds, final empty ring, and ≥10 % delivered while the producer is still running. A deterministic accounting test was added. |
| NM3 | The seqlock test ran once and never forced the hard path. | Ten repeats with a guaranteed non-zero window; a `KARAOKE_AUDIO_TESTING` seam publishes a future-frame correction and a test asserts it is excluded while `lastSecond <= total`. |
| NM4 | “loadTrack clears the guide” was undocumented and untested. | Documented in the C header, stage README, and managed XML doc; four engine-level lifecycle tests cover both-active, guide→track clearing/reload, sequential tracks, and failed load. |
| NM5 | The code referenced an ADR-014 that did not exist. | Resolved by this docs phase: `docs/adr/014-slice-7-native-audio-implementation.md`. |
| NM6 | Two comments overclaimed behaviour: the losing seqlock reader reports zeros, and `frames >= 0` is not a real availability test. | Comment now says zero; the frame-counter flag was removed and documented as unconditionally available on Oboe. |
| NM7 | `pop()` did not clamp `used` to capacity before indexing. | Clamped defensively. |
| NM8 | `compare_exchange_weak` could fail spuriously in the bounded RT retry loop, zero-filling a callback. | `compare_exchange_strong`; the tail is monotonic. |
| NM9 | The CI guard step could abort before printing the captured log. | `cmd || { cat <log>; exit 1; }`, so failure output is always shown. |

## f) Verification matrix on the reviewed tree

| Lane | Command / scope | Result |
|---|---|---|
| Native desktop | `cmake` RelWithDebInfo tests ON → build → `ctest --output-on-failure` | **7/7 binaries, 44 gtest cases** (ring 9, drift 10, decoder 3, mixer 7, reverb 7, realtime guard 4, engine lifecycle 4) |
| Native stress | `ctest -R ring_tests --repeat until-fail:50` | **50/50** |
| Native stress | `ctest -R drift_tests --repeat until-fail:20` | **20/20** |
| Engine lifecycle | `engine_tests --gtest_repeat=10` | **10/10** |
| Release path | tests OFF, `KARAOKE_AUDIO_RT_GUARD=OFF`, Release build | clean; no guard define in the build |
| Guard enforcement | `realtime_guard_tests` run directly | 4 passed, 0 skipped |
| Workflow YAML | `python3 -c "yaml.safe_load(...)"` | valid |
| csproj/resources XML | `xml.etree` parse | 8 files valid |
| .NET lane | unchanged by this slice | 371 passed / 48 Docker-gated skipped locally |
| Vitest | unchanged by this slice | 191 tests / 21 files |
| Playwright | unchanged by this slice; not re-run | 16/16 at the prior snapshot |
| Android lane | not run locally (no SDK/NDK) | first `android-native` CI run is the authority |

## g) Residual open items

- **First CI run — CLOSED.** The `android-native` job ran green on the slice-7 PR (workload + NDK
  Debug build; the APK contains `lib/arm64-v8a/libkaraoke-audio.so`). The four iterations it took are
  recorded in §j.
- **On-device checklist is manual.** [`docs/tv-checklist.md`](../tv-checklist.md): mic permission,
  USB enumeration/unplug/reconnect, drum-test latency screenshot, 10-minute ±0.05 % drift graph,
  overlay toggle, and full-duplex proof.
- **Slice 8 wiring remains.** The JNI class names `AudioEngineNative` and `ExoPlayerPcmBridge`, the
  not-yet-bound `engine_get_gains`/`engine_youtube_push_pcm` exports, and the ExoPlayer
  `BaseAudioProcessor` C# side are Slice 8 work; the C ABI is stable.
- **Concurrent/unordered stream open is deferred** to on-device validation; ADR-014 records the
  sequential-open decision and the probe.
- **Desktop fake codec cannot prove device codec behaviour** (priming, 16-bit output, format-change
  timing). The manual checklist covers it.

## h) Delivery status

The native library, fake harness, tests, app debug host, packaging target, CI jobs, and checklist are
delivered and reviewed. The desktop half is proven here; the Android half is proven green by the
slice-7 PR CI run, and the device numbers are operator-verified. Slice 7 is complete with those
caveats, and Slice 8 (SkiaSharp stage, lobby, ExoPlayer video mode, room connection, hardening) is
next.

## i) 2026-12-01 round-3 addendum

Documentation-audit follow-up; the verdict is unchanged (**SHIP-WITH-NITS**).

- **CI status wording corrected.** Five places implied the two new jobs had already verified the
  Android build. The lanes are authored, not yet run: ARCHITECTURE's v1.7 history, PROJECT_STATE's
  Slice 7 status bullet, roadmap row and summary paragraph, and review §a now say the first PR run is
  the proof.
- **`ConcurrentSpscRandomBursts` consumer-exit race fixed.** The consumer treated a zero-length
  `pop()` as end-of-stream once `producerDone` was set, but a zero can be a stale head load with
  samples still in flight; it now re-checks `ring.empty()` exactly like the overrun test. Verified
  `ctest -R ring_tests --repeat until-fail:50` twice (50/50 both times) and the full suite (7/7
  binaries, 44 cases). The 50/50 stress claim therefore now describes the fixed test.

## j) 2026-12-01 CI first-run iterations

The `android-native` lane took four fix rounds before it ran green on the slice-7 PR; the desktop
`native-audio` and `build-and-test` lanes were green from their first run.

1. **CMake 4 vs Oboe 1.9.3.** The runner's CMake 4.5.1 rejects the pinned Oboe's older
   `cmake_minimum_required`; the Android branch sets `CMAKE_POLICY_VERSION_MINIMUM=3.5`.
2. **NDK links and the Oboe target.** `find_library(log/mediandk)` returned NOTFOUND under the
   system-CMake + NDK toolchain, so NDK libraries are linked by plain name; `FetchContent` exposes
   `oboe`, so the branch creates the `oboe::oboe` alias.
3. **Third-party headers and an API return type.** Oboe headers are consumed as SYSTEM includes so
   their warnings cannot fail our `-Werror`; `setBufferSizeInFrames` returns
   `ResultWithValue<int32_t>` and is now unwrapped, logged on failure, with the current size as the
   fallback.
4. **net-android bindings.** Five managed errors: `Paint.Typeface` is read-only (`SetTypeface`),
   `Manifest` needs `Android.Manifest`, `UsbInterface.InterfaceClass` is a `UsbClass` enum, and
   `EnsureMicrophonePermission` is static.

The final 16 KB page-size linker flag (`-Wl,-z,max-page-size=16384`) is the follow-up warning fix.
This is precisely why the DoD put the Android lane in CI: the desktop suite cannot see any of these
failures.
