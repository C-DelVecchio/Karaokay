/*
 * karaoke_audio.h - stable C ABI for the Karaokay native audio engine.
 *
 * The Android stage client (C#) reaches this library through [LibraryImport]
 * (P/Invoke) against libkaraoke-audio.so.  Everything below is the contract:
 * plain C types, fixed-width integers, no C++ constructs and no ownership
 * transfers of engine-internal memory.
 *
 * Threading contract for callers:
 *   - engine_start / engine_stop / engine_load_* / engine_set_* are control
 *     plane calls.  They may take locks and allocate; never call them from an
 *     audio callback.
 *   - engine_get_position_ms / engine_get_drift_stats are wait-free reads of
 *     atomics and are safe from any thread (renderer, debug overlay, JNI).
 */
#ifndef KARAOKE_AUDIO_H
#define KARAOKE_AUDIO_H

#include <stdint.h>

#if defined(_WIN32)
#define KARAOKE_AUDIO_API __declspec(dllexport)
#elif defined(__GNUC__) || defined(__clang__)
#define KARAOKE_AUDIO_API __attribute__((visibility("default")))
#else
#define KARAOKE_AUDIO_API
#endif

#ifdef __cplusplus
extern "C" {
#endif

#define KARAOKE_AUDIO_VERSION_STRING "0.1.0"
#define KARAOKE_AUDIO_ABI_VERSION 1

/* Engine format constants from ARCHITECTURE.md 6.2 (non-negotiable). */
#define KARAOKE_AUDIO_SAMPLE_RATE 48000
#define KARAOKE_AUDIO_OUTPUT_CHANNELS 2
#define KARAOKE_AUDIO_INPUT_CHANNELS 1
#define KARAOKE_AUDIO_MIC_RING_CAPACITY 8192
#define KARAOKE_AUDIO_MAX_CALLBACK_FRAMES 1024

/* Status codes.  Negative values are failures. */
enum KaraokeAudioStatus {
    KARAOKE_AUDIO_OK = 0,
    KARAOKE_AUDIO_ERR_NOT_STARTED = -1,
    KARAOKE_AUDIO_ERR_INVALID_ARGUMENT = -2,
    KARAOKE_AUDIO_ERR_DECODER = -3,
    KARAOKE_AUDIO_ERR_UNSUPPORTED = -4,
    KARAOKE_AUDIO_ERR_STREAM = -5
};

/* Playback source selection. */
enum KaraokeAudioSource {
    KARAOKE_AUDIO_SOURCE_STEMS = 0,   /* instrumental.opus + vocals.opus */
    KARAOKE_AUDIO_SOURCE_YOUTUBE = 1  /* PCM pushed from ExoPlayer via JNI */
};

/* Live drift telemetry for the debug overlay (Slice 7 DoD #3). */
typedef struct KaraokeDriftStats {
    int32_t struct_size;            /* sizeof(KaraokeDriftStats) for versioning */
    int32_t sample_rate;
    int32_t ring_fill_frames;       /* mic SPSC ring fill right now */
    int32_t ring_capacity_frames;   /* 8192 */
    int32_t target_fill_frames;     /* capacity / 2 = 4096 */
    float fill_ratio;               /* fill / capacity, 0..1 */
    int32_t corrections_total;      /* duplicate/drop corrections since start */
    int32_t corrections_last_second;
    int32_t duplicate_inserts;      /* fill < low mark: inserted time */
    int32_t dropped_samples;        /* fill > high mark: removed time */
    int32_t overruns;               /* producer had to drop oldest samples */
    int32_t underruns;              /* consumer ran dry */
    int32_t callback_frames;        /* last output callback size */
    int32_t input_callbacks;
    int32_t output_callbacks;
    double position_ms;             /* ground-truth media clock */
} KaraokeDriftStats;

KARAOKE_AUDIO_API const char* engine_version(void);
KARAOKE_AUDIO_API int32_t engine_abi_version(void);
KARAOKE_AUDIO_API int32_t engine_sample_rate(void);
KARAOKE_AUDIO_API int32_t engine_max_callback_frames(void);
KARAOKE_AUDIO_API int32_t engine_mic_ring_capacity(void);

/* Starts both Oboe streams (input may be absent on a mic-less device: music
 * still plays).  buffer_size_hint <= 0 means "use framesPerBurst * 2". */
KARAOKE_AUDIO_API int32_t engine_start(int32_t buffer_size_hint);
KARAOKE_AUDIO_API void engine_stop(void);

/* Multitrack decode: both calls start an AMediaCodec decode thread that fills
 * a 48 kHz float stereo playback ring consumed by the mixer callback.
 *
 * engine_load_track replaces the current song: it joins and clears BOTH
 * current decoders (music and guide) before opening the new instrumental, so
 * reload the guide after switching tracks.  A failed load leaves the engine
 * with no source (silent, media clock reset to 0). */
KARAOKE_AUDIO_API int32_t engine_load_track(const char* path, double offset_ms);
KARAOKE_AUDIO_API int32_t engine_load_guide(const char* path);

KARAOKE_AUDIO_API void engine_set_gains(float music, float guide, float mic, float dry, float wet);
KARAOKE_AUDIO_API void engine_get_gains(float* out_music, float* out_guide, float* out_mic,
                                        float* out_dry, float* out_wet);

KARAOKE_AUDIO_API double engine_get_position_ms(void);
KARAOKE_AUDIO_API int32_t engine_get_drift_stats(KaraokeDriftStats* out_stats);

KARAOKE_AUDIO_API int32_t engine_set_source(int32_t source);

/* YouTube path: decoded ExoPlayer PCM, interleaved float, 48 kHz.  channels
 * must be 1 (duplicated) or 2.  Returns frames accepted (never blocks). */
KARAOKE_AUDIO_API int32_t engine_youtube_push_pcm(const float* interleaved, int32_t frames,
                                                  int32_t channels);

#ifdef __cplusplus
}  /* extern "C" */
#endif

#endif /* KARAOKE_AUDIO_H */
