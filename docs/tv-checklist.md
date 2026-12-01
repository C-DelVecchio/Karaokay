# On-device smoke checklist — Slice 7 audio engine

Manual acceptance for the native Oboe engine on the flagship TV box. Slice 8
extends this document with the full TV-path checklist (renderer, lobby, video
mode, reconnects).

**Device:** Onn 4K Pro (Android 12+), USB microphone, HDMI to TV.
**Build under test:** `Karaokay.Stage.csproj` Debug, `arm64-v8a`.

Record the device build fingerprint and the APK git SHA at the top of every run.

## 0. Build, install, launch

```
dotnet build src/clients/stage-android/Karaokay.Stage.csproj -c Debug \
  -p:AndroidBuildApplicationPackage=true
adb install -r src/clients/stage-android/bin/Debug/net10.0-android/android-arm64/com.karaokay.stage-Signed.apk
adb shell am start -n com.karaokay.stage/.MainActivity
adb logcat -c
adb logcat -s KaraokayStage:V
```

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

## Pass/fail

- Result: PASS / FAIL
- Tester:
- Date:
- Device build fingerprint:
- APK SHA:
- Notes / defects filed:
