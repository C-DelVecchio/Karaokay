/*
 * youtube_pcm_jni.cpp - JNI entry for ExoPlayer decoded PCM.
 *
 * Slice 8's BaseAudioProcessor (C#) hands decoded 48 kHz PCM to this entry
 * instead of to an AudioTrack sink.  Copying the Java array happens on the
 * calling (ExoPlayer) thread -- never on an audio callback -- and the samples
 * land in the dedicated YouTube SPSC ring.  Pacing against
 * engine_get_position_ms() is the caller's responsibility.
 */
#include <cstdint>

#if defined(__ANDROID__)
#include <jni.h>
#endif

#include "karaoke_audio.h"

#if defined(__ANDROID__)

extern "C" JNIEXPORT jint JNICALL
Java_com_karaokay_stage_audio_ExoPlayerPcmBridge_nativePushPcm(JNIEnv* env, jclass /*clazz*/,
                                                               jfloatArray samples,
                                                               jint frames,
                                                               jint channels) {
    if (samples == nullptr || frames <= 0 || (channels != 1 && channels != 2)) {
        return 0;
    }
    const jsize length = env->GetArrayLength(samples);
    const jlong needed = static_cast<jlong>(frames) * static_cast<jlong>(channels);
    if (static_cast<jlong>(length) < needed) {
        frames = static_cast<jint>(length / channels);
    }
    if (frames <= 0) {
        return 0;
    }
    jfloat* data = env->GetFloatArrayElements(samples, nullptr);
    if (data == nullptr) {
        return 0;
    }
    const int32_t pushed = engine_youtube_push_pcm(data, frames, channels);
    env->ReleaseFloatArrayElements(samples, data, JNI_ABORT);
    return static_cast<jint>(pushed);
}

/* Called when the engine is started for a YouTube song: source + gains are set
 * once on the control plane, never per buffer. */
extern "C" JNIEXPORT void JNICALL
Java_com_karaokay_stage_audio_ExoPlayerPcmBridge_nativeBeginYoutube(JNIEnv* /*env*/,
                                                                   jclass /*clazz*/) {
    engine_set_source(KARAOKE_AUDIO_SOURCE_YOUTUBE);
}

#endif  // __ANDROID__
