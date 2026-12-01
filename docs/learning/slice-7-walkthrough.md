# Slice 7 Code Walkthrough — the native Oboe audio engine

This is a guided read of Slice 7: the C++20 audio engine that turns a USB microphone and an HDMI TV
into a low-latency karaoke mixer on Android, plus the `.NET for Android` host and the CI harness that
prove as much of it as a Linux machine can. It is written for the repo owner as a tour: terms are
defined where they matter, every claim maps to a file, and the last section is honest about what was
not run.

Read it beside:

- [`../ARCHITECTURE.md` §6.2](../ARCHITECTURE.md#62-android-c-audio-engine-pure-net-for-android--oboe)
  — the audio blueprint this implements.
- [`../adr/002-android-oboe-hdmi-usb-drift.md`](../adr/002-android-oboe-hdmi-usb-drift.md) — why Oboe
  and why the app owns drift correction.
- [`../adr/014-slice-7-native-audio-implementation.md`](../adr/014-slice-7-native-audio-implementation.md)
  — the implementation decisions recorded after this build.
- [`../review/slice-7-review.md`](../review/slice-7-review.md) — the two audit rounds and their fixes.
- [`../../src/clients/stage-android/README.md`](../../src/clients/stage-android/README.md) — the
  operator README for the app project.
- [`../tv-checklist.md`](../tv-checklist.md) — the on-device acceptance procedure.
- [`slice-6-walkthrough.md`](slice-6-walkthrough.md) — the deployment slice that made the API
  reachable; this slice is the Android client side.

Counts quoted here come from [`../PROJECT_STATE.md`](../PROJECT_STATE.md) and the review: **7 native
test binaries, 44 gtest cases**.

---

## 1. Why write native audio at all?

A browser can already mix karaoke in Web Audio. The TV stage is different in three specific ways, and
they are the whole reason Slice 7 exists ([ADR-002](../adr/002-android-oboe-hdmi-usb-drift.md)):

1. **Latency.** A singer hears their own voice through the TV. The Java `AudioRecord`/`AudioTrack`
   APIs and high-level media stacks commonly add 100–300 ms round trip — unusable for singing.
   Google's **Oboe** library (AAudio with an OpenSL ES fallback) reaches roughly 10–40 ms on capable
   devices by requesting low-latency, exclusive streams.
2. **Clock drift.** The USB microphone's ADC and the HDMI output's DAC run on **independent
   crystals**. A typical mismatch is ~50 ppm. At 48 kHz that is

   ```text
   48,000 samples/s × 50 × 10⁻⁶ = 2.4 samples/s
   ```

   so a ring buffer between them silently overruns (or underruns) by a few samples every second.
   Android provides no cross-device resampler for arbitrary USB microphones, so the app must correct
   drift itself.
3. **The mix is not a browser graph.** The party TV has a USB mic in and HDMI out; the engine must
   monitor the singer without speech-jamming slapback (the TV's DSP adds 30–100 ms), keep the
   instrumental and guide-vocal stems independently controllable, and decode Opus stems without ever
   touching compressed data inside the audio callback.

Everything else in this walkthrough is in service of those three problems.

### 1.1 The shape in one picture

```text
  USB microphone                       Android audio HAL                       HDMI / TV
        │                                      │                                   ▲
        ▼                                      ▼                                   │
  Oboe input stream  ──mono float 48k──▶  SPSC ring (8192 frames)  ──▶  Oboe output stream (stereo)
        │                                      │                                   │
        │                            drift compensator                             │
        │                         (±1 sample / 100 ms)                             │
        │                                      ▼                                   │
        └──────────────────────────────▶ 3-bus mixer ──▶ Schroeder reverb ─────────┘
                                             ▲
        instrumental.opus ──▶ AMediaCodec ───┤
        vocals.opus      ──▶ AMediaCodec ────┘
```

Two threads run the engine. The **input callback** (producer) writes microphone samples into the
ring. The **output callback** (consumer) reads the ring, mixes three buses, applies reverb, and writes
the HDMI buffer. Neither callback takes a lock, allocates, or calls JNI.

---

## 2. Folder map

```text
src/clients/stage-android/
├── Karaokay.Stage.csproj          # net10.0-android debug host + NDK CMake target
├── Audio/AudioEngineInterop.cs    # [LibraryImport] ABI + KaraokeDriftStats mirror
├── Stage/DriftStatsOverlay.cs     # 10 Hz ring-fill / corrections overlay
├── Platforms/Android/
│   ├── MainActivity.cs            # leanback host: permissions, USB log, lifecycle
│   └── AndroidManifest.xml        # leanback, RECORD_AUDIO, mic/USB features
├── Resources/                     # vector-only banner/icon + theme/strings
└── native/karaoke-audio/
    ├── CMakeLists.txt             # desktop flavor + Android .so flavor
    ├── engine/
    │   ├── karaoke_audio.h        # the stable C ABI
    │   ├── audio_streams.h        # stream seam shared by Oboe and fakes
    │   ├── stream_oboe.cpp        # real Oboe streams (NDK only)
    │   ├── stream_fake.*          # simulated clocks/bursts (desktop only)
    │   ├── oboe_engine.*          # callbacks, rings, source switching, telemetry
    │   ├── spsc_ring.h            # lock-free float ring
    │   ├── mixer.*                # 3-bus mixer + dryMicGain routing
    │   ├── schroeder.*            # Freeverb-class stereo reverb
    │   ├── drift_compensator.*    # ±1 sample, 100 ms limit, seqlock telemetry
    │   ├── decoder_amedia.*       # Opus → 48 kHz float playback ring
    │   ├── media_api.h            # tiny AMediaExtractor/AMediaCodec facade
    │   ├── media_ndk.cpp          # real NDK codec (Android only)
    │   ├── media_fake.*           # fake extractor/codec serving FFmpeg PCM (desktop)
    │   ├── youtube_pcm_jni.cpp    # ExoPlayer PCM → ring (Slice 8 caller)
    │   ├── jni_bridge.cpp         # C ABI exports + JNI glue
    │   └── rt_guard.*             # debug-only allocation/lock guard
    └── tests/                     # 7 gtest binaries, 44 cases
```

The long version of every file is in the native README; this walkthrough follows the signal.

---

## 3. The seam: one engine, two build flavors

`engine/audio_streams.h` defines the only audio interfaces `oboe_engine.cpp` sees:

```cpp
class AudioStream { open, close, start, stop, framesPerBurst, setBufferSizeInFrames, ... };
class OutputStream : public AudioStream { setCallback(OutputCallback, void*); };
class InputStream  : public AudioStream { setCallback(InputCallback,  void*); };
class StreamFactory { createOutputStream(); createInputStream(); };
```

Callbacks are raw function pointers plus an opaque `void*`, because setting them is control-plane
work and must not allocate a closure. Everything above this seam is identical on a desktop and on a
phone.

`CMakeLists.txt` chooses the implementation:

| Flavor | Streams | Media | Output |
|---|---|---|---|
| Desktop (this machine) | `stream_fake.cpp` | `media_fake.cpp` | static library + gtest |
| Android/NDK | `stream_oboe.cpp` | `media_ndk.cpp` | `libkaraoke-audio.so` |

The desktop fake is not a mock of the engine. It is a substitute for *Oboe* and *MediaCodec* only;
the callback graph, mixer, reverb, drift compensator, ring, and decoder state machine are the same
code that ships. That is what makes the test suite meaningful.

---

## 4. The callback graph, step by step

### 4.1 Opening the streams

`Engine::start` (in `oboe_engine.cpp`):

1. Asks the factory for the output stream, opens it **Float / stereo / 48 kHz**, requests
   `PerformanceMode::LowLatency`, `Usage::Game`, `ContentType::Music`, and `SharingMode::Exclusive`
   with an explicit `Shared` retry in `stream_oboe.cpp`.
2. Reads the discovered `framesPerBurst()` and calls
   `setBufferSizeInFrames(burst * 2)` (a caller-supplied hint overrides it).
3. Opens the input stream **Float / mono / 48 kHz**, low-latency, exclusive-with-shared-fallback,
   `InputPreset::Unprocessed`, writing burst-sized callbacks.
4. Probes both streams with `getTimestamp(CLOCK_MONOTONIC)` and falls back to
   `getFramesWritten()/getFramesRead()`. The outcome is logged on Android (`KaraokeAudio` tag) and is
   a no-op on desktop. Streams are opened **sequentially**; concurrent/unordered opening is deferred
   to on-device validation (ADR-014).
5. A missing microphone is not fatal: the output stream still starts, music plays, and the mic bus is
   silent.

### 4.2 Input callback → ring

```cpp
void Engine::onInput(const float* mono, int32_t frames) {
    rt::RealtimeSection realtime;          // guard: allocation/lock tripwire in debug
    micRing_.push(mono, frames);           // producer never blocks
    inputCallbacks_.fetch_add(1, relaxed);
}
```

`push` drops the **oldest** samples if the ring is full and counts the drop; that is the policy the
blueprint requires. The producer never waits, because an audio callback cannot.

### 4.3 Output callback → mix

```cpp
void Engine::onOutput(float* out, int32_t frames) {
    rt::RealtimeSection realtime;
    // process in chunks of at most KARAOKE_AUDIO_MAX_CALLBACK_FRAMES (1024)
    ...
}
```

Per chunk (`processChunk`):

1. **Music/guide buses.** Stem mode pops the decoded instrumental and guide rings. YouTube mode pops
   the ExoPlayer ring and ignores the stems. Empty rings become silence.
2. **Mic bus.** If the input stream is active, `drift_compensator_.read(micRing_, scratch, frames)`
   reads exactly one callback worth of samples, possibly inserting or dropping one sample.
3. **Mix + reverb.** `mixer_.process(...)` computes, for sample `t`:

   ```text
   out[t] = musicGain*music[t] + guideGain*guide[t]
          + micGain*(dryMicGain*mic[t] + reverbWet*schroeder(mic[t]))
   ```

   `dryMicGain` defaults to **0**; the singer is heard through the reverb bus (`wet = 0.25`). That is
   the HDMI slapback fix: a dry replica of the voice 30–100 ms late is speech-jamming, while a wet
   ambience is not.
4. `playedFrames_` advances; `engine_get_position_ms()` is `offsetMs + playedFrames*1000/48000`.

The output callback therefore contains only arithmetic, ring operations, and atomics.

---

## 5. The SPSC ring: why every rule exists

`spsc_ring.h` is a single-producer/single-consumer ring of **8192 frames** (170.7 ms at 48 kHz). One
preallocated block, power-of-two capacity, no locks.

### 5.1 Cursors

`head` (write index) is owned by the producer; `tail` (read index) is owned by the consumer. Both are
monotonic `size_t` counters masked into the storage. The producer loads `tail` with **acquire** and
publishes `head` with **release**; the consumer does the reverse. That ordering is what guarantees
the sample bytes are visible before the index that exposes them.

### 5.2 Payload cells are atomics

The payload is `std::atomic<float>[]`, accessed **relaxed**. The cursors carry all ordering, so the
atomics cost a plain load/store on ARM and x86 (`is_always_lock_free` is asserted). Why bother?

The consumer does a copy-then-CAS publish: it copies a range, then tries to advance `tail` with a
compare-exchange. If the producer's overrun path has already advanced `tail` (stealing the range to
drop old samples), the CAS fails and the copied data is discarded and retried from the new cursor.
Those discarded cells may be overwritten concurrently; relaxed atomics make that a defined race
rather than undefined behaviour, and ThreadSanitizer stays quiet.

### 5.3 Producer overrun policy

```text
if a burst does not fit:
    advance tail (CAS) by the number of oldest samples that must go
    count the dropped samples and one overrun
    write the new samples at head
```

A burst larger than the whole ring keeps its newest part. The producer is the only writer of `head`;
the only time it touches `tail` is this deliberate drop, and it uses compare-exchange because the
consumer may be advancing `tail` concurrently.

### 5.4 Consumer read

```text
tail = load(acquire)
head = load(acquire)
used = min(head - tail, capacity)         // defensive clamp for a torn reset read
n    = min(requested, used)
copy cells [tail, tail+n) with relaxed loads
CAS tail -> tail+n (strong); on failure retry from the new tail (bounded)
```

`compare_exchange_strong` matters: a spurious weak-CAS failure would just burn a retry and could
zero-fill a callback under unlucky LL/SC behaviour. The tail is monotonic, so strong is the right
primitive.

`reset()` (control plane, e.g. a decoder swap) **drains** by CAS-advancing `tail` to `head`. It never
zeroes cursors, so a stale consumer cannot store a smaller tail and make `head - tail` underflow.
`fillLevel()` also clamps a torn read across that reset to empty.

### 5.5 The one million-frame test

`ring_tests` covers: FIFO under random push/pop, full/empty edges, a burst larger than capacity, exact
overrun accounting, a gapless three-run concurrent transfer, and a sustained-overrun test:

- 5 repeats × 1,000,000 frames;
- producer writes 4×-capacity bursts with no backpressure, so overrun is guaranteed;
- consumer verifies delivered values never repeat or go backwards (gaps are expected from drops);
- `delivered + droppedSamples == 1,000,000` exactly, per repeat;
- at least 10 % is delivered while the producer is still running;
- `fillLevel() <= capacity` throughout, and the ring is empty at the end.

The 500 µs pacing in that test is deliberate: pure spinning sometimes let the consumer keep up and
prove nothing. The pacing keeps both properties — genuine overrun and genuine concurrent delivery.

---

## 6. Drift compensation: the actuator and the telemetry

### 6.1 The control law

Target fill is `N/2 = 4096` frames. Low/high marks are **0.35 N = 2867** and **0.65 N = 5325**.

```text
read the fill BEFORE consuming this callback's burst
if fill < low  and rate limit open: duplicate the last mic sample (insert time)
if fill > high and rate limit open: drop one mic sample (remove time)
at most one correction per 4800 frames (100 ms)
```

At ±1 sample per 100 ms the correction can absorb up to **10 samples/s**, comfortably more than the
3.84 samples/s produced by an 80 ppm mismatch at 48 kHz. The rate limit bounds the instantaneous
speed error to 0.1 %, which is inaudible and prevents hunting.

The decision is taken **pre-burst**: reading the fill after consuming a whole burst makes every
correction one callback stale. The thresholds, target, ±1 granularity, and rate limit are exactly the
blueprint's.

### 6.2 Telemetry and the seqlock

`engine_get_drift_stats` reports fill, target, corrections total, corrections in the last second,
duplicates, drops, overruns, underruns, callback counts, and position. Most fields are monotonic
atomics. The "corrections in the last second" window lives in a circular history written by the audio
thread. A plain array would be a data race; a mutex is forbidden. The implementation uses a
**single-writer seqlock**:

- the writer bumps a sequence to an odd value, updates atomic timestamps/count/next, and bumps it to
  even;
- the reader samples the sequence, computes the window from the consistent fields, then checks the
  sequence again; a change means retry (bounded);
- the clock is read inside the retry, so a correction published after an earlier read is never counted
  as a negative age; future-dated entries are excluded;
- if every retry loses, the snapshot reports **zero** for that call and the next one catches up
  (documented, not hidden).

The seqlock has a test seam (`KARAOKE_AUDIO_TESTING`) that publishes a future-frame correction so a
test can prove the exclusion, and a 10-repeat concurrent reader/writer test.

### 6.3 The ±80 ppm test

`drift_tests` simulates producer and consumer clocks in software with ±80 ppm, starts just outside
the band, and runs 65 simulated seconds. It asserts:

- the fill reaches the 35–65 % band within 5 s;
- it stays there (with a documented two-burst ≈0.6 % transient allowance at the actuator boundary);
- no two corrections are closer than 4800 frames;
- no underruns.

The rest of the suite covers dead-zone no-op, a duplicate at the low mark, a drop at the high mark, and
the seqlock behaviours.

---

## 7. The reverb: Freeverb-class, with real numbers

`schroeder.h/.cpp` implements the §6.2 network at 48 kHz:

```text
8 parallel combs:   1557, 1617, 1491, 1422, 1277, 1356, 1188, 1116 samples
feedback:           0.84
damping:            0.2   (one-pole lowpass inside each comb)
4 serial allpasses: 225, 556, 441, 341 samples, gain 0.5
stereo:             right-channel comb delays +11, left -11
wet default:        0.25  (applied by the mixer)
input scaling:      0.015 (Freeverb's normalization)
```

Each comb is:

```text
delayed = buffer[i]
store   = delayed*(1 - damping) + store*damping
buffer[i] = input + store*feedback
```

Each allpass is:

```text
buffered = buffer[i]
buffer[i] = input + buffered*gain
out = buffered - input
```

Why the 0.015? Eight combs at 0.84 feedback have a large DC gain (roughly 8 × 1/(1−0.84) ≈ 50). Without
the input scale the wet bus clips at `wet = 0.25`; with it, the mixer's wet knob is the only level
control. The test reference implements the same network independently and the impulse response matches
within 1e-6. A long-run test checks finite, bounded output and asserts denormal tails are flushed to
zero.

The stereo trick is simple and effective: feeding the same mono mic into two comb banks whose delays
differ by ±11 samples decorrelates the two channels enough to sound wide without a stereo source.

---

## 8. Decoding Opus into rings, and what the fake harness proves

`decoder_amedia.cpp` runs on its own thread (control plane):

1. Open the container with `media::open_extractor`; select the audio track.
2. Create `media::create_decoder_codec("audio/opus")`, configure, start.
3. Loop: dequeue an input buffer, read a compressed sample, queue it; dequeue output buffers and
   convert them to **interleaved stereo float at 48 kHz**, pushing into a caller-owned ring.
4. Respect the platform's buffer metadata: `AMediaCodecBufferInfo.offset` and `.size` define the valid
   range. The NDK codec implementation returns exactly that range; the decoder converts only
   `buffer.size` bytes. (The first review found this missing: without it, every device buffer fed
   padding into the ring, while the desktop fake looked perfect because it returned exact lengths.)
5. Stop on EOS or when `close()` sets the stop flag; `close()` joins the thread.

Opus-in-Ogg is always 48 kHz, so the pre-format-change rate check is safe. The decoder handles both
float and 16-bit PCM output encodings, because MediaCodec devices differ.

### 8.1 The desktop fake media layer

On desktop `media_fake.cpp` implements the same facade:

- The **fake extractor** opens the real `.opus` file, finds `OpusHead`, and reports channels, rate,
  and duration from the registered reference decode.
- The **fake codec** serves the PCM that the test decoded with FFmpeg from the committed demo stems,
  in 960-frame packets (20 ms Opus frames), with a format-changed event and EOS.
- `decoder_tests` registers that PCM, runs the **real** `decoder_amedia.cpp`, drains the ring, and
  compares it with the FFmpeg output. Alignment allows up to 80 ms of Opus priming; after alignment
  the samples match exactly.

What this proves: **demux → codec buffer handling → conversion → ring → position plumbing** against a
trusted reference. What it cannot prove: the device's MediaCodec decoder, its priming/format quirks,
or HAL behaviour. That is the on-device checklist, not the gtest suite.

---

## 9. The YouTube path (and its Slice 8 boundary)

`youtube_pcm_jni.cpp` exposes a JNI entry that copies a Java `float[]` into the engine's dedicated
YouTube SPSC ring. The samples are 48 kHz float, mono or stereo; the ring holds stereo, so mono is
duplicated. The copy happens on the ExoPlayer thread, never in an audio callback. The caller
(ExoPlayer's `BaseAudioProcessor`, Slice 8) is responsible for pacing against
`engine_get_position_ms()`. `engine_set_source(YouTube)` switches the mixer away from the stem rings.

Two details worth knowing:

- The JNI entry clamps the array length as `frames * channels`, so a short stereo array cannot be
  over-read; channel counts other than 1 or 2 return 0.
- The JNI class names (`AudioEngineNative`, `ExoPlayerPcmBridge`) and the not-yet-bound
  `engine_get_gains`/`engine_youtube_push_pcm` exports are intentionally left stable for Slice 8. The
  C ABI will not need to move.

---

## 10. The C ABI and the managed bridge

`engine/karaoke_audio.h` is the contract:

```c
int32_t engine_start(int32_t buffer_size_hint);
void    engine_stop(void);
int32_t engine_load_track(const char* path, double offset_ms);
int32_t engine_load_guide(const char* path);
void    engine_set_gains(float music, float guide, float mic, float dry, float wet);
double  engine_get_position_ms(void);
int32_t engine_get_drift_stats(KaraokeDriftStats* out_stats);
```

plus version/limit getters, the implemented `engine_set_source`, and the Slice-8-reserved
`engine_get_gains` and `engine_youtube_push_pcm`. `KaraokeDriftStats` is a plain 72-byte POD;
`struct_size` is the versioning handshake.

`Audio/AudioEngineInterop.cs` mirrors it:

- `[LibraryImport]` with `StringMarshalling = StringMarshalling.Utf8` and `CallConvCdecl`,
  `EntryPoint = "engine_*"` so C# naming rules do not leak into the ABI;
- `KaraokeDriftStats` field-for-field (the managed facade rejects a size mismatch);
- `JavaSystem.LoadLibrary("karaoke-audio")`, then ABI/sample-rate/limit sanity checks;
- defaults `dryMicGain = 0` and `reverbWet = 0.25` on start.

The load lifecycle is documented in all three places (C header, stage README, managed XML doc):
loading a track joins and clears **both** current decoders first, so reload the guide after switching
tracks; a failed load leaves no source and resets the media clock to 0.

---

## 11. Packaging: MSBuild → CMake → NDK

This is the part that most often goes wrong, so it is worth stating exactly.

**There is no `AndroidCmakeLibrary` build action in .NET for Android.** The documented build items are
`AndroidNativeLibrary`, `AndroidLibrary`, `AndroidGradleProject`, `AndroidMavenLibrary`, and friends;
the workload targets contain no CMake item. `Karaokay.Stage.csproj` therefore does the packaging itself:

1. `_KaraokeAudioBuildNative` (incremental over `engine/**` and `CMakeLists.txt`) runs CMake with the
   NDK toolchain file, `ANDROID_ABI` derived from the .NET RID (`android-arm64` → `arm64-v8a`),
   `ANDROID_PLATFORM=android-$(SupportedOSPlatformVersion)` (29), `ANDROID_STL=c++_static`, Release,
   tests off, guard off.
2. The Android CMake flavor writes `native-libs/libkaraoke-audio.so`.
3. `_KaraokeAudioNativeLibrary` adds that file to `@(AndroidNativeLibrary)` with `%(Abi)`, the
   documented way to put a `.so` under `lib/<abi>/` in the APK.
4. The target hooks `$(AndroidPrepareForBuildDependsOn)` and `_GenerateJavaStubs`; the managed
   `JavaSystem.LoadLibrary` call then finds it.

The Android link includes Oboe, `log`, `android`, and **`mediandk`** (AMediaExtractor/AMediaCodec live
there), and uses `-Wl,--no-undefined` so a missing symbol fails the build instead of producing an
unloadable library. `RuntimeIdentifiers=android-arm64` keeps the default CI build lean; x64 is a
property override for emulator work.

The project is deliberately **not** in `karaokay.sln`: a root `dotnet build` stays independent of the
Android workload.

---

## 12. The real-time guard: how "no allocation, no lock" is tested

The claim in DoD #4 is not a code review note; it is executable. `rt_guard.h/.cpp` provide:

- `rt::RealtimeSection`, which sets a **thread-local** depth flag for the duration of a callback;
- global replacements for `operator new/new[]` and `delete/delete[]` that increment an allocation
  counter when the current thread is inside a section;
- `rt::Mutex`, the engine's control-plane mutex, which increments a lock counter when locked from a
  section.

Release builds compile all of that to an empty inline object; CMake defaults the option **OFF**. The
desktop **tests** flavor forces it ON, because tests are the only consumer. `realtime_guard_tests`
drives the actual engine callbacks through the fake streams and an oversized 4096-frame callback
(exercising the chunking path), then asserts:

- zero allocations and zero deallocations during both callbacks;
- zero lock acquisitions;
- section entries occurred (the guard was actually armed);
- a **negative control** that allocates and locks inside a section and observes the counters rise,
  proving the instrumentation is real.

CI runs that binary directly and requires **4 passed, 0 skipped**, so a future `GTEST_SKIP` cannot make
the guarantee vacuous.

---

## 13. The test suite: seven binaries, 44 cases

| Binary | Cases | What it pins |
|---|---:|---|
| `ring_tests` | 9 | FIFO, edges, overrun accounting, 1M-frame concurrent transfer, sustained overrun with exact accounting |
| `drift_tests` | 10 | ±80 ppm recovery, band stability, rate limit, duplicate/drop, seqlock concurrency, future-frame exclusion |
| `decoder_tests` | 3 | Real decoder state machine vs FFmpeg reference for both committed stems, missing/unregistered container errors |
| `mixer_tests` | 7 | Per-bus reference mix within 1e-6, `dryMicGain = 0` routing, wet-only vocals, stem and YouTube ring paths |
| `reverb_tests` | 7 | Impulse response vs independent reference, decay/damping, stereo decorrelation, long-run stability, reset |
| `realtime_guard_tests` | 4 | Zero allocations/locks in both callbacks, negative control, oversized-callback chunking |
| `engine_tests` | 4 | Track+guide active, guide cleared/reloadable on track swap, sequential tracks, failed load leaves no source |

Stress runs recorded during the review: ring 50/50, drift 20/20, engine 10/10. The desktop recipe:

```bash
cmake -S src/clients/stage-android/native/karaoke-audio \
  -B build/native-desktop \
  -DKARAOKE_AUDIO_BUILD_TESTS=ON \
  -DCMAKE_BUILD_TYPE=RelWithDebInfo
cmake --build build/native-desktop --parallel
ctest --test-dir build/native-desktop --output-on-failure
```

`decoder_tests` needs `ffmpeg` with Opus support; it regenerates reference PCM in a temp directory and
skips with a clear message when ffmpeg is missing. No reference PCM is committed.

---

## 14. CI: two jobs that cover the two halves

`.github/workflows/ci.yml` gained:

- **`native-audio`** (desktop): install FFmpeg, configure/build with tests, `ctest`, then a second
  Release build with tests off and `KARAOKE_AUDIO_RT_GUARD=OFF`. It also runs the guard binary
  directly and asserts 4 passes / 0 skips. Fast — it needs no Android tooling.
- **`android-native`**: set up .NET 10 and JDK 17, install the Android workload, discover the runner's
  NDK (or install pinned r27c with an r26d fallback), build the Debug `arm64-v8a` APK through the
  csproj (`AndroidBuildApplicationPackage=true`), and assert `unzip -l` contains
  `lib/arm64-v8a/libkaraoke-audio.so`.

Debug is deliberate: it signs with the debug keystore and runs exactly the same csproj→CMake→NDK
wiring as Release without paying for AOT/trimming. The `.so`-in-APK assertion is the part that proves
packaging, not just compilation.

---

## 15. Running it yourself

Desktop (Linux, no Android SDK needed):

```bash
cmake -S src/clients/stage-android/native/karaoke-audio \
  -B build/native-desktop \
  -DKARAOKE_AUDIO_BUILD_TESTS=ON \
  -DCMAKE_BUILD_TYPE=RelWithDebInfo
cmake --build build/native-desktop --parallel
ctest --test-dir build/native-desktop --output-on-failure
```

Android (requires the .NET 10 Android workload, an Android SDK, and an NDK):

```bash
dotnet workload install android
dotnet build src/clients/stage-android/Karaokay.Stage.csproj -c Debug \
  -p:AndroidBuildApplicationPackage=true
adb install -r src/clients/stage-android/bin/Debug/net10.0-android/android-arm64/com.karaokay.stage-Signed.apk
```

Set `ANDROID_NDK_HOME` or pass `-p:AndroidNdkDirectory=<path>` if the NDK is not discovered. The
stage README carries the troubleshooting list (NDK not found, CMake missing, Oboe fetch failure,
`engine_start` failure).

On the TV: grant `RECORD_AUDIO`, plug in the USB mic, press **OK/MENU** to show the overlay, and follow
[`docs/tv-checklist.md`](../tv-checklist.md). The overlay shows ring fill against the 35/65 % marks,
corrections per second, over/underruns, and the media clock.

---

## 16. What is still unproven

This is the honest part.

- **The Android lane ran green on the slice-7 PR, not on this machine.** There is no Android SDK/NDK
  here, so the csproj, the `mediandk` link, `--no-undefined`, and APK packaging were correct-by-
  construction locally; the CI run built the Debug arm64 APK and asserted the packaged `.so`. The
  workload/SDK/NDK discoveries and four fix iterations are recorded in the review addendum.
- **The on-device numbers are manual.** Drum-test latency (target ≤150 ms end-to-end including TV DSP)
  and the 10-minute ±0.05 % drift graph need the Onn 4K Pro and a USB mic.
- **The fake codec is not MediaCodec.** Priming, 16-bit output, format-change timing, and HAL quirks
  are device behaviour; the checklist covers them.
- **Concurrent stream opening is not implemented.** Sequential open plus timestamp probes ships now;
  the ADR-002/§6.2 optimization is deferred to on-device validation and a future ADR.
- **Slice 8 is not here.** The SkiaSharp stage, lobby, ExoPlayer video mode, room connection, and the
  ExoPlayer `BaseAudioProcessor` are the next slice. The engine's YouTube ring and the C ABI's
  reserved exports are ready for them.

If this walkthrough and [`PROJECT_STATE.md` §2.8](../PROJECT_STATE.md#28-slice-7--android-c-oboe-audio-engine)
disagree, the code and that snapshot win; fix this file.
