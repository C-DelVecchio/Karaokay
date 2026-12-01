# ADR-014: Slice 7 native audio implementation — CMake/NDK wiring, fake-harness scope, drift and DSP deltas, and CI lanes

- **Status:** Accepted
- **Date:** 2026-12-01
- **Deciders:** Architect
- **Context level:** Slice 7 implementation / native audio, Android packaging, and CI
- **Related:** [ADR-002](002-android-oboe-hdmi-usb-drift.md) (full-duplex Oboe, USB→HDMI clock drift), [ADR-003](003-dual-mode-stage-web-vs-native.md) (dual-mode stage contract), [ARCHITECTURE.md §6.2](../ARCHITECTURE.md#62-android-c-audio-engine-pure-net-for-android--oboe) (audio blueprint), [ARCHITECTURE.md §7](../ARCHITECTURE.md#7-phased-vertical-slice-implementation-roadmap) (Slice 7 scope and DoD), [slice-7 review](../review/slice-7-review.md), [tv-checklist.md](../tv-checklist.md), [stage-android README](../../src/clients/stage-android/README.md)

## Context

ADR-002 fixed the *behaviour* of the Android audio engine: Oboe low-latency streams, a lock-free SPSC
ring between USB capture and HDMI playback, consumer-side ±1-sample drift correction, and media
decoding inside the engine. ARCHITECTURE.md §6.2 and §7 (Slice 7) turned that into a file list, a
test list, and a Definition of Done. Slice 7 has now implemented it: a standalone C++20 CMake project
under `src/clients/stage-android/native/karaoke-audio/`, a `.NET for Android` debug host that
packages it as `libkaraoke-audio.so`, a 44-case gtest suite on the desktop, and two CI jobs.

Several implementation choices were not settled by the blueprint and two of its planning assumptions
turned out to be wrong or unavailable:

1. **No CMake build action exists in .NET for Android.** The documented build items are
   `AndroidNativeLibrary`, `AndroidLibrary`, `AndroidGradleProject`, `AndroidMavenLibrary`, etc.
   ([build-items reference](https://learn.microsoft.com/en-us/dotnet/android/building-apps/build-items),
   checked 2026-12); the workload targets contain no CMake item. A planned `AndroidCmakeLibrary`
   build action does not exist.
2. **The desktop suite cannot exercise MediaCodec.** The tests run on Ubuntu, where
   `AMediaExtractor`/`AMediaCodec` do not exist. The suite can still prove the engine's own plumbing
   (demux calls, codec state machine, float/48 kHz conversion, ring, position) if the platform layer
   is substitutable.
3. **Concurrent stream opening is unproven.** §6.2/ADR-002 say the streams are opened
   "unordered/concurrent if the device supports it"; doing that blindly without the Onn 4K Pro makes
   failure modes hard to reason about.
4. **The drift actuator has a timing choice.** The blueprint says to inspect fill *after* reading a
   burst; applying the correction then is one callback late.
5. **Two DSP details affect level and capture quality.** Freeverb's eight combs at 0.84 feedback are
   not unity gain, and Android's input presets change the microphone signal.
6. **The real-time guard must not ship in release.** Overriding global `operator new`/`delete` and
   adding thread-local checks in a production `.so` is unnecessary risk if the guard is only needed
   by tests.
7. **The app build must be provable in CI without a TV.** The Android lane has to build the APK and
   assert the native library is inside it.

## Decision

### 1. A standalone CMake project with an `audio_streams.h` seam, and two build flavors

The engine lives in `src/clients/stage-android/native/karaoke-audio/` and builds two flavors from one
`CMakeLists.txt`:

- **Desktop** (static library + gtest): `stream_fake.cpp` replaces Oboe with deterministic simulated
  clocks and burst callbacks; `media_fake.cpp` replaces the NDK media APIs with a fake
  extractor/codec state machine that serves PCM decoded by `ffmpeg` at test time from the committed
  demo stems.
- **Android/NDK** (shared `libkaraoke-audio.so`): `stream_oboe.cpp` and `media_ndk.cpp` implement the
  same seams with real Oboe and `AMediaExtractor`/`AMediaCodec`; tests are not built.

`oboe_engine.cpp` only sees `AudioStream`/`OutputStream`/`InputStream`, a `FloatRing`, and a
`MediaDecoder`. That is what makes both the fake harness and the on-device build possible without
conditional code in the callback graph.

### 2. Desktop fake harness scope: prove the plumbing, not the platform codec

The fake Oboe layer simulates independent producer/consumer clocks (±80 ppm in the drift tests) and
burst callbacks. The fake MediaCodec layer opens the real Ogg/Opus container (it parses `OpusHead`),
runs the same `decoder_amedia.cpp` state machine, and serves PCM that the test decoded with FFmpeg
from `src/clients/web/public/demo-tracks/*/{instrumental,vocals}.opus`. No reference PCM is
committed (the repository's binary-media guard would reject it), and the test verifies sample-exact
agreement after an Opus priming alignment window.

This proves **demux → codec buffer handling → float/48 kHz conversion → playback ring → position
plumbing** against an FFmpeg reference. It does **not** prove on-device MediaCodec Opus decoding,
device-specific 16-bit/float output, or HAL behaviour; those are covered by the manual
[on-device checklist](../tv-checklist.md).

### 3. Sequential stream open with a timestamp probe; concurrent open deferred

`Engine::start` opens the output stream first (to learn the burst size), then the input, and after
both start it probes each stream: `getTimestamp(CLOCK_MONOTONIC)` for a hardware timestamp, with the
always-available `getFramesWritten()`/`getFramesRead()` counters as the fallback clock. On Android it
logs the outcome at `INFO` (`KaraokeAudio` tag); on desktop the probe is a no-op.

Opening the streams unordered/concurrently, as §6.2 permits "if the device supports it", is
**deferred to on-device validation** and will be recorded in the next ADR if adopted. The code
comment in `oboe_engine.cpp` names that deferral. This avoids shipping unverified parallel-open
plumbing that the desktop harness cannot model.

### 4. DSP and control-plane choices inside the unchanged §6.2 contract

- **The drift decision is taken pre-burst.** On every output callback the compensator reads the fill
  level before consuming the burst, then either duplicates the last sample (fill < 0.35 N) or drops
  one (fill > 0.65 N), at most once per 100 ms. Deciding after a whole burst has already been
  consumed makes the correction one callback stale; the thresholds, target N/2, ±1-sample
  granularity, and rate limit are unchanged.
- **Freeverb-class reverb includes Freeverb's 0.015 input scaling.** Eight combs at 0.84 feedback
  have a large DC gain; without the input scale the wet bus would clip, and the mixer's `wet = 0.25`
  would not be the only level control. The comb/allpass delays, feedback, damping, allpass gain,
  stereo ±11 offset, and wet default are exactly §6.2's.
- **Input preset is `InputPreset::Unprocessed`.** The engine captures singing, not speech
  recognition; `VoiceRecognition` invites HAL AGC/noise suppression that colours sustained notes.
- **`loadTrack`/`loadGuide` replace, and joining the old producer is mandatory.** A new track first
  joins and clears **both** current decoders (otherwise two decode threads would write one ring),
  then opens the new instrumental. Loading a track therefore clears the guide; reload it after a
  song switch. A failed load leaves the engine with no source (silent, media clock reset to 0).
- **SPSC payload cells are relaxed `std::atomic<float>`.** The ring is SPSC with acquire/release
  cursors; the consumer copies a range and then CAS-publishes the tail, retrying if the producer's
  drop-oldest path stole the range. Atomic cells make that discarded copy standards-clean under
  TSAN; the cursors still carry all synchronization. `reset()` drains by CAS-advancing the tail, so
  a control-plane decoder swap cannot move a cursor backwards.

### 5. The real-time guard is debug-only and tests force it on

`rt_guard.cpp` records allocations (global `operator new/delete`) and lock acquisitions by the
engine's `rt::Mutex` only while a thread is inside `rt::RealtimeSection`. CMake defaults
`KARAOKE_AUDIO_RT_GUARD` to **OFF**; the desktop tests flavor forces it **ON** because the gtest
binary is the harness that observes violations. Release `.so` builds carry neither the thread-local
flag nor the allocation overrides.

### 6. App packaging: a custom MSBuild target, because no CMake item exists

`Karaokay.Stage.csproj` drives the NDK build itself:

- `_KaraokeAudioBuildNative` runs `cmake` with the NDK toolchain file, `ANDROID_ABI` derived from
  the .NET RID, `ANDROID_PLATFORM=android-$(SupportedOSPlatformVersion)` (29), `ANDROID_STL=c++_static`,
  Release, tests off, guard off. The Android CMake flavor writes
  `native-libs/libkaraoke-audio.so` via `LIBRARY_OUTPUT_DIRECTORY`.
- `_KaraokeAudioNativeLibrary` adds that file to `@(AndroidNativeLibrary)` with `%(Abi)`, which is the
  documented packaging mechanism and produces `lib/arm64-v8a/libkaraoke-audio.so` in the APK.
- The target hooks `$(AndroidPrepareForBuildDependsOn)` and `_GenerateJavaStubs`, and is incremental
  over the engine sources.

The Android link covers Oboe, `log`, `android`, and **`mediandk`** (required by the NDK media APIs)
and uses `-Wl,--no-undefined` so a missing symbol fails the build instead of producing an unloadable
`.so`.

### 7. CI proves both halves

- **`native-audio`** (desktop): install FFmpeg, configure/build with tests, `ctest`, then a second
  Release build with tests off and the guard off. It additionally runs the guard binary directly and
  requires **4 passing tests and 0 skipped**, so a future `GTEST_SKIP` cannot hide a regression.
- **`android-native`**: install JDK 17 and the .NET Android workload, discover the runner's NDK (or
  install pinned r27c with r26d fallback), build the Debug arm64 APK driven by the csproj, and assert
  `unzip -l` contains `lib/arm64-v8a/libkaraoke-audio.so`.

## Consequences

**Positive**

- The engine is ordinary C++ with one seam, so it is testable on a developer laptop and buildable for
  the device from the same sources.
- The desktop suite executes the real callback graph and the real decoder state machine, not stubs of
  the engine.
- The drift actuator, reverb level, microphone path, and track replacement semantics are explicit and
  documented, with tests pinning each.
- The release library contains no debug instrumentation, and the tests still enforce DoD #4.
- The Android build is exercised by CI from the csproj, not by a parallel hand-run CMake command.

**Negative / Accepted risks**

- **The Android lane is CI-first.** This repository's development environment has no Android SDK/NDK,
  so the csproj/NDK path, the `mediandk` link, and the APK packaging are correct-by-construction and
  verified by the first CI run; they are not locally proven.
- **The fake codec is not MediaCodec.** Codec quirks (priming, 16-bit output, device-specific format
  changes) are covered by the manual checklist, not the gtest suite.
- **Concurrent/unordered stream open is not implemented.** The sequential path is the shipped
  behaviour; the §6.2-permitted optimization remains an on-device experiment.
- **Track replacement clears the guide.** Callers must reload the guide after switching tracks; this
  is documented in the C header, the stage README, and the managed XML doc.
- **A drift correction is ±1 sample.** At the 100 ms rate limit the instantaneous speed error is
  ≤0.1 %, inaudible; a polyphase resampler remains a future quality upgrade (ADR-002 already records
  that trade-off).

**Governance**

- ARCHITECTURE.md remains the specification; §6.2 is not rewritten. This ADR records implementation
  deltas and is linked from the Slice 7 roadmap row.
- ADR-002 is unchanged and remains the decision of record for the Oboe/drift architecture.
- Slice 8 owns the ExoPlayer `BaseAudioProcessor` C# side, the JNI class names
  (`AudioEngineNative`, `ExoPlayerPcmBridge`), and the unbound `engine_get_gains` /
  `engine_youtube_push_pcm` exports; the C ABI is stable.

## Alternatives considered

| Alternative | Why rejected |
|---|---|
| Wait for or assume an `AndroidCmakeLibrary` build action | It does not exist in the documented build items or workload targets; the build would fail on the first CI run. |
| Build the `.so` with a separate script and commit/copy the binary | Makes the app build depend on a machine-specific artifact, hides the NDK contract, and cannot be rebuilt by a reviewer. |
| Link only Oboe/log/android and leave `mediandk` to the runtime | `AMediaExtractor`/`AMediaCodec` symbols are unresolved; `--no-undefined` turns that into a build failure, which is the desired contract. |
| Let the desktop tests call fake versions of `decoder_amedia.cpp` | Then the demux/codec/ring/position plumbing under test is not the code that ships. The facade keeps the real decoder file in both flavors. |
| Commit reference PCM for the decoder test | Violates C2/the binary-media guard; FFmpeg regenerates it at test time. |
| Open both streams concurrently now | Unverifiable without the target device, and the failure modes (which stream wins the device, burst discovery) are hard to model in the fake harness. |
| Correct drift after the burst read, as literally worded | One-callback-stale decision every correction; the pre-burst read keeps the actuator responsive while preserving every threshold and the rate limit. |
| Leave Freeverb at raw comb gain | Eight 0.84-feedback combs have ~50× DC gain; the wet bus would clip at `wet = 0.25`. |
| Keep `InputPreset::VoiceRecognition` | AGC/noise suppression is tuned for speech and degrades sustained singing. |
| Ship the RT guard in release | Global allocation overrides and TLS checks are avoidable production risk; the tests are the only consumer. |
| Run the guard suite through ctest only | A skipped test keeps ctest green; the CI step asserts 4 passes and 0 skips directly. |

## Validation plan

- Desktop: 7 gtest binaries, **44 cases** — ring 9, drift 10, decoder 3, mixer 7, reverb 7, realtime
  guard 4, engine lifecycle 4. The ring suite includes a 1M-frame, 5-repeat concurrent overrun test
  with exact `delivered + dropped == produced` accounting, and the drift suite includes 10-repeat
  seqlock snapshots plus a forced future-frame exclusion. Stress: ring 50/50, drift 20/20, engine
  10/10.
- Decoder: output matches the FFmpeg reference decode of both committed demo stems (sample-exact
  after the Opus priming alignment window).
- Mixer/reverb: per-bus reference mix within 1e-6 and an independently derived Freeverb impulse
  response, including the wet-only vocal routing with `dryMicGain = 0`.
- CI: the two jobs above; the `native-audio` lane also builds the release/no-guard library, and the
  `android-native` lane asserts the native `.so` is inside the APK.
- On device (manual): [`docs/tv-checklist.md`](../tv-checklist.md) — drum-test latency screenshot,
  10-minute ±0.05 % drift graph, permission/unplug/reconnect paths, and full-duplex proof.
