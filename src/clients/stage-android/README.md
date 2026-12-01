# Karaokay Stage (Android TV client)

The Android TV stage client is a **pure .NET for Android** app (no MAUI, no XAML).
This initial project is the Slice 7 debug host: it loads `libkaraoke-audio.so`,
starts the USB-mic → HDMI engine, and shows the live drift/telemetry overlay.
The SkiaSharp stage renderer, lobby, room connection and ExoPlayer video mode are
Slice 8.

## Prerequisites

- .NET 10 SDK with the Android workload: `dotnet workload install android`
- Android SDK with platform tools (minSdk 29 / Android 10; target device is the
  Onn 4K Pro on Android 12+)
- Android NDK (r26 or newer), reachable through `ANDROID_NDK_HOME`,
  `ANDROID_NDK_ROOT`, or `-p:AndroidNdkDirectory=<path>`
- `cmake` (3.22+) and a C++20 toolchain from the NDK, both on `PATH`

## Build

```
dotnet workload install android
dotnet build src/clients/stage-android/Karaokay.Stage.csproj -c Debug
```

The project pins `RuntimeIdentifiers=android-arm64` (the TV box is arm64-v8a).
For an x86_64 emulator add `-p:RuntimeIdentifiers=android-x64`; the native target
maps the RID to the NDK ABI automatically (`arm64-v8a`, `armeabi-v7a`,
`x86_64`).

To get a signed, self-contained APK for `adb install` without a connected
device:

```
dotnet build src/clients/stage-android/Karaokay.Stage.csproj -c Debug \
  -p:AndroidBuildApplicationPackage=true
adb install -r src/clients/stage-android/bin/Debug/net10.0-android/android-arm64/com.karaokay.stage-Signed.apk
```

Debug builds sign with the debug keystore and exercise exactly the same native
CMake wiring as Release, which is why CI builds Debug.

## How the native engine is built and packaged

.NET for Android has no CMake build action. The documented build items are
`AndroidNativeLibrary`, `AndroidLibrary`, `AndroidGradleProject`, etc.
([build items reference](https://learn.microsoft.com/en-us/dotnet/android/building-apps/build-items),
checked 2026-12); a search of the workload targets finds no CMake item either.
The project therefore uses the supported fallback:

1. `_KaraokeAudioBuildNative` (in `Karaokay.Stage.csproj`) runs `cmake` with
   `$ANDROID_NDK/build/cmake/android.toolchain.cmake`, the ABI derived from the
   runtime identifier, `ANDROID_PLATFORM=android-$(SupportedOSPlatformVersion)`,
   `ANDROID_STL=c++_static`, Release, tests off and the realtime guard off. The
   output lands in `obj/native/<abi>/native-libs/libkaraoke-audio.so` (the
   Android CMake flavor sets `LIBRARY_OUTPUT_DIRECTORY`).
2. `_KaraokeAudioNativeLibrary` adds that file to `@(AndroidNativeLibrary)` with
   `%(Abi)` metadata, so the APK contains
   `lib/<abi>/libkaraoke-audio.so` and `JavaSystem.LoadLibrary("karaoke-audio")`
   resolves it.

The target is incremental over `native/karaoke-audio/engine/**` and
`CMakeLists.txt`, and hooks `$(AndroidPrepareForBuildDependsOn)` so it runs
before packaging. Oboe (1.9.3) arrives through the native project's pinned
`FetchContent`, so the first Android build needs network access.

`Audio/AudioEngineInterop.cs` declares the `[LibraryImport]` surface with
`StringMarshalling = StringMarshalling.Utf8`, `CallConvCdecl`, and a
`KaraokeDriftStats` struct that mirrors `engine/karaoke_audio.h` field for
field. Defaults are `dryMicGain = 0` (HDMI slapback prevention) and
`reverbWet = 0.25` (vocals monitored through the reverb bus).

The provisional JNI class names (`AudioEngineNative`, `ExoPlayerPcmBridge`) and
the not-yet-bound `engine_get_gains` / `engine_youtube_push_pcm` exports are
Slice 8 wiring; the C ABI in `karaoke_audio.h` is stable.

**Load lifecycle:** `engine_load_track` replaces the current song. The native
engine joins and clears **both** current decoders (music and guide) before
opening the new instrumental, so reload the guide after switching tracks. A
failed load leaves the engine with no source (silent, media clock reset to 0).

## Debug overlay

`MainActivity` requests `RECORD_AUDIO`, enumerates USB devices for the log, and
hosts `Stage/DriftStatsOverlay.cs`. The overlay polls the wait-free
`engine_get_drift_stats` getter at 10 Hz and draws:

- the mic ring fill with the 35 % / 65 % marks and the 50 % target (green inside
  the band, amber outside),
- corrections/second, total, duplicate inserts and dropped samples,
- overruns, underruns, input/output callback counts and callback size,
- the ground-truth media clock and sample rate.

Toggle it with **OK / D-pad center / ENTER / MENU**. This is the DoD #3 proof
that full-duplex USB-in → HDMI-out is running; see `docs/tv-checklist.md` for the
on-device procedure.

USB audio capture is mediated by the Android audio HAL (Oboe/AAudio), so no
`UsbManager` permission prompt is required for the microphone; USB devices are
enumerated only so the debug log names the attached hardware.

## Desktop native tests

The engine's fake-Oboe / fake-MediaCodec gtest suite runs on Linux without any
Android SDK:

```
cmake -S src/clients/stage-android/native/karaoke-audio \
  -B build/native-desktop \
  -DKARAOKE_AUDIO_BUILD_TESTS=ON \
  -DCMAKE_BUILD_TYPE=RelWithDebInfo
cmake --build build/native-desktop --parallel
ctest --test-dir build/native-desktop --output-on-failure
```

`decoder_tests` needs `ffmpeg` (with Opus support) and decodes the committed demo
stems at test time; no reference PCM is committed. The tests flavor forces
`KARAOKE_AUDIO_RT_GUARD=ON`; release builds default it OFF, so production pays
nothing for the guard.

## Troubleshooting

- `Android NDK not found`: set `ANDROID_NDK_HOME` or pass
  `-p:AndroidNdkDirectory=/path/to/ndk`.
- `cmake: command not found`: install CMake 3.22+ and put it on `PATH`, or pass
  `-p:KaraokeAudioCmake=/path/to/cmake`.
- Oboe download failure: the native CMake project fetches the pinned Oboe tag
  with `FetchContent`; restore network access or pre-populate the CMake cache.
- `engine_start failed: -5`: no output device or the streams could not be
  opened; check `adb logcat -s KaraokayStage` and the audio HAL state.
