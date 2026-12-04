# Karaokay Stage (Android TV client)

The Android TV stage client is a **pure .NET for Android** app (no MAUI, no XAML). Slice 7 built the
native Oboe engine host (`libkaraoke-audio.so`, USB-mic → HDMI, live drift telemetry). Slice 8 adds
the product UI: a leanback lobby with a room code and the server's QR PNG, a SkiaSharp sweep-fill
lyrics renderer driven by the engine clock, countdown dots, dual-mode playback (multitrack stems or
YouTube video with PCM routed into the engine), a persistent corner QR, and snapshot-based
disconnect/reconnect.

The renderer/clock/room logic lives in the plain `net10.0` `core/Karaokay.Stage.Core` project so the
shared golden-clock fixtures run in CI on Linux without the Android workload.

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

On a machine without a system JDK/SDK/NDK, use a user-local toolchain (this is how the
2026-12-03 local build was proven):

```
export JAVA_HOME=$HOME/toolchains/jdk17
export ANDROID_HOME=$HOME/Android/Sdk
export ANDROID_SDK_ROOT=$ANDROID_HOME
export ANDROID_NDK_HOME=$ANDROID_HOME/ndk/27.2.12479018
export CMAKE_GENERATOR=Ninja   # when the machine has no make
export PATH=$ANDROID_HOME/cmake/3.22.1/bin:$JAVA_HOME/bin:$HOME/toolchains/dotnet:$PATH

dotnet build src/clients/stage-android/Karaokay.Stage.csproj -c Debug \
  -p:AndroidBuildApplicationPackage=true \
  -p:AndroidSdkDirectory=$ANDROID_HOME \
  -p:AndroidNdkDirectory=$ANDROID_NDK_HOME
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
adb install -r src/clients/stage-android/bin/Debug/net10.0-android/com.karaokay.stage-Signed.apk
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

The reserved JNI names (`AudioEngineNative`, `ExoPlayerPcmBridge`) and the
`engine_get_gains` / `engine_youtube_push_pcm` exports are now wired. The managed
app calls the stable C ABI directly (`Audio/AudioEngineInterop.cs` and
`Audio/ExoPlayerPcmBridge.cs`); the JNI-named exports remain available to another
client. See `docs/adr/015-slice-8-android-stage-implementation.md`.

**Load lifecycle:** `engine_load_track` replaces the current song. The native
engine joins and clears **both** current decoders (music and guide) before
opening the new instrumental, so reload the guide after switching tracks. A
failed load leaves the engine with no source (silent, media clock reset to 0).

## Stage UI (Slice 8)

`LobbyActivity` is the leanback launcher. It shows `settings.json`'s server URL, creates a room via
`POST /api/rooms`, validates a typed four-letter code via `GET /api/rooms/{code}`, and displays the
server-rendered QR PNG from `GET /api/rooms/{code}/qr`. **Start stage** opens `StageActivity` with
the room code. `MainActivity` (the Slice 7 audio host) is still reachable by explicit intent but is
no longer a launcher entry.

`StageActivity` joins the room as the stage through `RoomConnectionService` (typed SignalR glue with
the [0, 1, 3, 5, 10] s reconnect ladder and snapshot rejoin), downloads the current song's stems and
`lyrics.json` into the app cache, loads them with `engine_load_track`/`engine_load_guide`, and runs a
30 Hz render loop from `engine_get_position_ms`. Pause/resume, skip, restart and report-ended are
room commands; the guide-vocal volume is both a hub command and a local engine gain.

- `KaraokeRenderer` — SkiaSharp `SKCanvasView` port of `CanvasLyricsRenderer.ts` (1280×720, the
  §6.1 clip-rect sweep, word chains, talky italics, dim/fade, 1.15× pulse).
- `CountdownDots` — in-song gap dots from `DotState` plus the room's four-beat `CountdownTicked`
  count-in (drawn from the broadcast; never decremented locally).
- `VideoSurfaceView` — ExoPlayer progressive MP4 on a SurfaceView. A `DefaultRenderersFactory`
  subclass substitutes a custom `ForwardingAudioSink`; a managed `BaseAudioProcessor` captures
  decoded PCM and pushes it into the engine's YouTube ring. No AudioTrack output is opened, so the
  engine remains the only audible path and the live mic still mixes over the video.
- `Core/Karaokay.Stage.Core` — renderer decisions, layout, clock filter, room reducers, claim retry,
  SignalR client and video pacing. It is a plain `net10.0` project in `karaokay.sln`; the golden
  fixtures are replayed by `src/tests/Karaokay.Stage.Tests` in the normal Linux CI lane.

### Packages

Pinned centrally in `Directory.Packages.props`:

- `SkiaSharp` **4.159.0** and `SkiaSharp.Views` **4.159.0** (the Android `SKCanvasView` is in
  `SkiaSharp.Views.Android.dll`).
- `Xamarin.AndroidX.Media3.Common` **1.11.1** and `Xamarin.AndroidX.Media3.ExoPlayer` **1.11.1**
  (ExoPlayer transitively brings DataSource, Extractor, Decoder and Container).
- `Microsoft.AspNetCore.SignalR.Client` is consumed by `Karaokay.Stage.Core` from the existing pin.

## Configuration (`Assets/settings.json`)

```json
{
  "serverBaseUrl": "http://localhost:5255"
}
```

The default is the documented dev API URL, which is not reachable from a TV. Replace it with the
LAN URL (for example `http://192.168.1.20:5255`) or the public `https://` URL, then rebuild. The
manifest enables `android:usesCleartextTraffic="true"` so the documented self-hosted HTTP flow works;
an `https://` deployment simply uses a TLS base URL.

## Key map (stage)

| Key | Action |
|---|---|
| OK / ENTER / MEDIA_PLAY_PAUSE | pause/resume |
| MEDIA_NEXT / DPAD_RIGHT | skip |
| MEDIA_PREVIOUS / DPAD_LEFT | restart |
| DPAD_UP / DPAD_DOWN | guide-vocal volume ±5 % |
| MENU | toggle the Slice 7 drift overlay |
| INFO / Q | toggle the persistent corner room QR |

## Build provenance

The Debug arm64 APK was built locally on 2026-12-03 with a user-local .NET 10 SDK, Temurin JDK 17,
Android platform 36/build-tools 36.0.0, CMake 3.22.1 and NDK 27.2.12479018; it contains
`lib/arm64-v8a/libkaraoke-audio.so`. The recipe is in the Build section above and in
`docs/tv-checklist.md` §0. The `android-native` CI job remains the independent confirmation and
asserts the native `.so` is packaged; the device checklist covers the rest.

The binding surface was also verified from the NuGet assemblies (`BaseAudioProcessor.QueueInput` is
abstract virtual; `ForwardingAudioSink` overrides are virtual;
`DefaultRenderersFactory.BuildAudioSink` is protected virtual; `SimpleExoPlayer.Builder` accepts an
`IRenderersFactory`).

## Debug overlay

`MainActivity` requests `RECORD_AUDIO`, enumerates USB devices for the log, and
hosts `Stage/DriftStatsOverlay.cs`. The overlay polls the wait-free
`engine_get_drift_stats` getter at 10 Hz. In the Slice 8 stage it is hidden by
default and toggled with **MENU**; the explicit `MainActivity` intent still opens
the Slice 7 debug host directly.

It draws:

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
