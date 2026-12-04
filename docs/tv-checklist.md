# On-device smoke checklist — Slice 7 audio engine + Slice 8 dual-mode stage

Manual acceptance for the native Oboe engine and the Slice 8 stage UI on the flagship TV box.
Slice 7 sections remain valid; Slice 8 adds the lobby, renderer, video, QR and reconnect paths.

**Device:** Onn 4K Pro (Android 12+), USB microphone, HDMI to TV.
**Build under test:** `Karaokay.Stage.csproj` Debug, `arm64-v8a`.

Record the device build fingerprint and the APK git SHA at the top of every run.

## 0. Build, install, launch

```
dotnet build src/clients/stage-android/Karaokay.Stage.csproj -c Debug \
  -p:AndroidBuildApplicationPackage=true
adb install -r src/clients/stage-android/bin/Debug/net10.0-android/com.karaokay.stage-Signed.apk
adb shell am start -n com.karaokay.stage/.MainActivity
adb logcat -c
adb logcat -s KaraokayStage:V
```

On a machine without a system JDK/SDK/NDK/workload, the build was proven with a user-local
toolchain. Set the paths once (adjust the versions if yours differ) and run the same command:

```
export JAVA_HOME=$HOME/toolchains/jdk17
export ANDROID_HOME=$HOME/Android/Sdk
export ANDROID_SDK_ROOT=$ANDROID_HOME
export ANDROID_NDK_HOME=$ANDROID_HOME/ndk/27.2.12479018
export CMAKE_GENERATOR=Ninja
export PATH=$ANDROID_HOME/cmake/3.22.1/bin:$JAVA_HOME/bin:$HOME/toolchains/dotnet:$PATH

dotnet build src/clients/stage-android/Karaokay.Stage.csproj -c Debug \
  -p:AndroidBuildApplicationPackage=true \
  -p:AndroidSdkDirectory=$ANDROID_HOME \
  -p:AndroidNdkDirectory=$ANDROID_NDK_HOME
```

`CMAKE_GENERATOR=Ninja` is required when the machine has no `make`; the SDK CMake package ships
Ninja. The signed APK lands at
`src/clients/stage-android/bin/Debug/net10.0-android/com.karaokay.stage-Signed.apk`.

Expected in logcat: `USB device ... audioInterface=true` for the mic, and no
`engine_start failed`.

- [ ] APK contains `lib/arm64-v8a/libkaraoke-audio.so`
      (`unzip -l <apk>`).
- [ ] Activity is listed in the leanback launcher with the banner.
- [ ] `RECORD_AUDIO` prompt appears once and is granted.

## 1. Stream configuration

```
adb shell dumpsys media.audio_flinger
```

- [ ] Engine output stream is 48 kHz, stereo, float (low-latency/AAudio path).
- [ ] Input stream is 48 kHz, mono, float, and reports the USB device.
- [ ] Overlay callback size is burst-sized (typically 96–256 frames).

## 2. Full-duplex proof (USB-in → HDMI-out)

1. Press **OK** to show the drift overlay.
2. Speak/tap the mic and listen to the TV.

- [ ] Reverb-monitored voice is audible on HDMI (dryMicGain = 0, wet = 0.25).
- [ ] Overlay ring fill moves and stays inside the 35–65 % band; the bar turns
      amber only transiently, if ever.
- [ ] `callbacks in/out` counters both increase (input stream is running).
- [ ] `underruns` stays at 0 after the first second; `overruns` stays at 0.
- [ ] Corrections/second stays ≤ 10 (the 100 ms rate limit).

Screenshot: overlay with fill inside the band and both callback counters
increasing.

## 3. Round-trip latency (drum test)

1. Place the USB mic 30–50 cm from the TV speaker, pointed at the screen.
2. Show the overlay, then clap or tap a drum transient next to the mic.
3. Record the TV with a phone in slow-motion (120/240 fps) including the
   speaker and the clap in frame.
4. Count frames between the clap and the first audible reverb burst; divide by
   the recording fps.

- [ ] Measured mic → speaker latency ≤ 150 ms (target 10–40 ms native engine
      path; TV DSP adds 30–100 ms).
- [ ] No speech-jamming slapback (confirms dryMicGain stays 0 by default).
- [ ] With dryMicGain toggled to 1.0 the direct voice is clearly audible
      (stage toggle still works).

Screenshot/video frame numbers: ______________________

## 4. Clock-drift stability (10 minutes)

1. Keep the overlay visible with the mic connected and a song or the mic
   reverb running.
2. Leave it for 10 minutes without touching the remote.
3. Note fill %, corrections/s, total corrections and under/overruns at 0, 5 and
   10 minutes.

| t | fill % | corrections/s | total | underruns | overruns |
|---|---|---|---|---|---|
| 0 min | | | | | |
| 5 min | | | | | |
| 10 min | | | | | |

- [ ] Fill stays within 35–65 % for the whole session (occasional one-burst
      excursions at a correction are acceptable).
- [ ] Drift stays within ±0.05 % (corrections/s stable, no monotonic fill walk
      to a rail).
- [ ] No audible dropouts or duplicate-sample clicks during the session.
- [ ] Screenshot at 10 minutes attached.

## 5. Permission and recovery paths

- [ ] Deny `RECORD_AUDIO`, relaunch: music-only path starts, overlay shows
      `engine idle` or zero input callbacks, no crash.
- [ ] Grant the permission in system settings and resume the app: input
      callbacks resume (activity restarts the engine on permission result).
- [ ] Unplug the USB mic while running: no crash; engine keeps playing music.
- [ ] Re-plug the mic and resume: input callbacks return.
- [ ] Press HOME and return: `OnPause` stops the engine, `OnResume` restarts it
      cleanly (no crash, fill re-centres).
- [ ] Toggle the overlay repeatedly with OK/MENU: polling stops when hidden and
      restarts when shown.

## 6. Slice 8 lobby, renderer, video and reconnect

### 6.1 Lobby room code and QR on the TV

1. Launch the leanback app (it now opens `LobbyActivity`, not `MainActivity`).
2. Confirm the configured server URL is visible.
3. Choose **Create room**, then confirm the four-letter code and the server-rendered QR appear.
4. Scan the QR with a phone and complete the join-sing flow.
5. Alternatively, type an existing code and choose **Join code**.

- [ ] The lobby is the launcher entry in the leanback row with the banner.
- [ ] The big room code matches the API's room code.
- [ ] The QR PNG is the real server image (`GET /api/rooms/{code}/qr`), not a placeholder.
- [ ] A phone outside the TV's app scans the QR and reaches the remote.
- [ ] Typing a bad/closed code shows a clear error, not a crash.

### 6.2 SkiaSharp sweep-fill and countdown dots (multitrack)

1. Enqueue a multitrack demo song (for example `synth-twinkle-variations` or
   `synth-countdown-canyon`) from a phone.
2. Start playback on the TV.
3. Put the browser stage and the TV on the same room (two clients) and compare.

- [ ] The TV shows the same active line as the browser stage at the same instant
      (within a few frames).
- [ ] Word chains sweep as words (for example "Twin-kle"), not as disconnected
      syllables; the leading edge eases over ~50 ms.
- [ ] The active syllable pulses to ~1.15× while filling.
- [ ] The next line is dimmed; the previous line fades over ~300 ms.
- [ ] Talky syllables render italic and fill as a step.
- [ ] The in-song countdown dots fill from right to left and stop at the song's
      first lyric.
- [ ] The four-dot room count-in matches the phone's countdown; the TV does not
      decrement the dots locally between broadcasts.

### 6.3 YouTube video mode with live mic mixing

1. Enqueue a YouTube song whose cached video is present.
2. Start it and speak/sing into the USB mic.

- [ ] The viewport switches to the MP4 video; no lyrics canvas is drawn over it.
- [ ] The video is audible exactly once (the engine's YouTube ring), not twice.
- [ ] `adb shell dumpsys media.audio_flinger` shows no second ExoPlayer AudioTrack
      output; the engine output remains the audible track.
- [ ] A 44.1 kHz AAC source plays at the correct pitch and tempo (no chipmunk/fast
      playback); the managed resampler targets exactly 48 kHz.
- [ ] Left/right stereo are preserved (no swapped or duplicated channel in a
      stereo test signal).
- [ ] A >2-channel source is rejected with a visible notice, not silently dropped
      or played incorrectly.
- [ ] Live mic reverb is mixed over the video (dryMicGain = 0, wet = 0.25).
- [ ] The video and engine stay within ~120 ms; a one-time hard seek recovers a
      large drift and a 1 ± 0.005 rate nudge recovers the 40–120 ms band. The
      rate returns to 1× within ~5 s even while the drift stays in-band.
- [ ] Joining or reconnecting mid-video starts the picture and the engine clock at
      the same position (not from 0), and lyrics/end detection stay aligned.
- [ ] The video reaches its end and the room advances to the next item (the
      `STATE_ENDED` path is not stuck).
- [ ] A missing/corrupt video shows "Video unavailable" and the stage remains usable.

### 6.4 Persistent corner QR during songs

1. Start any song.
2. Toggle the corner QR with **INFO** (or **Q**) on the remote.

- [ ] The room code + QR are visible in the top-right corner during playback.
- [ ] Toggling hides/shows the overlay without interrupting audio or video.
- [ ] A phone can join from the corner QR mid-song.

### 6.5 Mid-song network disconnect/reconnect

1. Start a song and note the position.
2. Put the TV's network interface down (or unplug Ethernet/Wi-Fi) for ~10 s.
3. Restore it and wait for the stage to reconnect.

- [ ] The stage shows a reconnecting notice, then clears it.
- [ ] After reconnect the song resumes at the authority snapshot's position
      (within one network transit), not from 0.
- [ ] Lyrics/video continue from the restored position; no duplicate audio.
- [ ] The corner QR and room membership survive.

### 6.6 `settings.json` server URL

1. Edit `src/clients/stage-android/Assets/settings.json` and rebuild, or push a
   test build with the LAN URL.
2. Launch the lobby.

- [ ] The lobby shows the edited `serverBaseUrl`.
- [ ] `http://<LAN-IP>:5255` works from the TV (cleartext is enabled for dev/self-host).
- [ ] An `https://` public URL also works unchanged.
- [ ] `localhost:5255` is documented as the dev default but is not reachable from the TV.

### 6.7 Drift overlay spot checks in the new UI

1. Press **MENU** during a multitrack song.
2. Confirm the Slice 7 overlay still reports live telemetry.
3. Press **MENU** again to hide it.

- [ ] Ring fill stays in the 35–65 % band with the mic connected.
- [ ] Corrections/second stays ≤ 10.
- [ ] Overruns/underruns remain 0 after the first second.
- [ ] The overlay does not capture D-pad focus from the stage controls.

### 6.8 Key map

| Key | Action |
|---|---|
| OK / ENTER / MEDIA_PLAY_PAUSE | pause/resume |
| MEDIA_NEXT / DPAD_RIGHT | skip |
| MEDIA_PREVIOUS / DPAD_LEFT | restart |
| DPAD_UP / DPAD_DOWN | guide-vocal volume ±5 % |
| MENU | toggle drift overlay |
| INFO / Q | toggle corner QR |

## Pass/fail

- Result: PASS / FAIL
- Tester:
- Date:
- Device build fingerprint:
- APK SHA:
- Notes / defects filed:
