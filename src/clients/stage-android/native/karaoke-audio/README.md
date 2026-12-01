# karaoke-audio (Slice 7 native engine)

C++20 Oboe audio engine for the Android TV stage client (`libkaraoke-audio.so`).
It owns the USB-mic → HDMI output path, the stem decoder, the 3-bus mixer with a
Freeverb-class vocal reverb, and consumer-side clock-drift compensation.

Specification: `docs/ARCHITECTURE.md` §6.2 and §7 Slice 7, and
`docs/adr/002-android-oboe-hdmi-usb-drift.md`.

## Layout

```
engine/
  karaoke_audio.h      stable C ABI (P/Invoke surface), version/limits, DriftStats
  audio_streams.h      stream abstraction shared by Oboe and the fakes
  stream_oboe.cpp      real Oboe streams (Android/NDK flavor only)
  stream_fake.h/.cpp   deterministic simulated clocks + burst callbacks (desktop only)
  oboe_engine.h/.cpp   engine: callbacks, rings, source switching, telemetry
  spsc_ring.h          lock-free SPSC float ring (drop-oldest overrun policy)
  mixer.cpp/.h         3-bus mixer + dryMicGain routing
  schroeder.cpp/.h     Freeverb-class stereo reverb (48 kHz parameters)
  drift_compensator.*  ±1 sample correction, 100 ms rate limit, atomics telemetry
  decoder_amedia.*     Opus stem decoder → 48 kHz float stereo playback ring
  media_api.h          tiny AMediaExtractor/AMediaCodec facade
  media_ndk.cpp        real NDK codec implementation (Android flavor only)
  media_fake.h/.cpp    test harness serving ffmpeg-decoded PCM (desktop only)
  youtube_pcm_jni.cpp  ExoPlayer BaseAudioProcessor PCM → SPSC ring (JNI, Android)
  jni_bridge.cpp       C ABI exports + JNI glue
  rt_guard.h/.cpp      debug-only allocation/lock guard for the audio callbacks
tests/                 gtest suite (fake Oboe + fake MediaCodec)
```

## Desktop build and tests

No Android SDK is required: the desktop flavor substitutes fake streams and a
fake MediaCodec layer.

```
cmake -S . -B build/desktop -DKARAOKE_AUDIO_BUILD_TESTS=ON
cmake --build build/desktop
ctest --test-dir build/desktop --output-on-failure
```

or `cmake --preset desktop`, `cmake --build --preset desktop`,
`ctest --preset desktop`.

`decoder_tests` shells out to ffmpeg to decode the committed demo stems into
temporary reference PCM (no binary audio is committed). It skips with a clear
message when ffmpeg is unavailable. Override the binary with
`-DKARAOKE_AUDIO_FFMPEG=/path/to/ffmpeg` or `KARAOKE_FFMPEG_BIN`.

googletest is fetched by CMake at the pinned tag `v1.15.2`; Oboe is fetched only
for the Android flavor at the pinned tag `1.9.3`.

## Android/NDK build

```
cmake -S . -B build/android -G Ninja \
  -DCMAKE_TOOLCHAIN_FILE=$ANDROID_NDK/build/cmake/android.toolchain.cmake \
  -DANDROID_ABI=arm64-v8a -DANDROID_PLATFORM=android-29 \
  -DKARAOKE_AUDIO_RT_GUARD=OFF
cmake --build build/android
```

produces `build/android/native-libs/libkaraoke-audio.so` (the Android target sets
`LIBRARY_OUTPUT_DIRECTORY` so the client MSBuild target can package it
deterministically). The Android CMake branch sets
`CMAKE_POLICY_VERSION_MINIMUM=3.5` because pinned Oboe 1.9.3 predates CMake 4's
removal of `cmake_minimum_required(<3.5)` compatibility; the desktop flavor does
not fetch Oboe and is unaffected. The NDK sources (`stream_oboe.cpp`,
`media_ndk.cpp`) are
excluded from the desktop build; the desktop fakes are excluded from the NDK
build. The Android TV project drives this same CMake project through its
`_KaraokeAudioBuildNative` MSBuild target; see `../README.md`.

The realtime guard defaults **OFF**, so a release `.so` ships neither the
thread-local flag nor the global `operator new/delete` overrides. The desktop
test flavor forces it ON because the gtest harness is what exercises the guard.
The `decoder_tests` fake codec validates the demux → codec state machine →
float/48 kHz conversion → playback ring → position plumbing against an FFmpeg
reference; it does not validate on-device MediaCodec Opus decoding, which is
covered by the on-device checklist in `docs/tv-checklist.md`.

## Real-time rules

Both callbacks are allocation-free, lock-free and JNI-free. In debug builds
(`KARAOKE_AUDIO_RT_GUARD=ON`, the default) `RealtimeSection` arms a thread-local
flag; the replaceable global `operator new`/`operator delete` and `rt::Mutex`
record any violation. `realtime_guard_tests` drives the real callbacks through
the fake streams and asserts zero allocations and zero lock acquisitions.

## C ABI

See `engine/karaoke_audio.h`. `KaraokeDriftStats` carries ring fill, target fill,
correction totals, corrections in the last second, overruns, underruns, buffer
sizes and the media position for the Slice 7 debug overlay. The JNI class names
in `jni_bridge.cpp` / `youtube_pcm_jni.cpp` remain the stable Phase A names and
are reserved for the Slice 8 ExoPlayer processor.
