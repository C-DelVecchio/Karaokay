/*
 * jni_bridge.cpp - C ABI (P/Invoke) surface and the Android JNI glue.
 *
 * The singleton engine is allocated once and never destroyed.  The pointer is
 * published with an atomic release store after construction, so the wait-free
 * getters (which do an acquire load) can never observe a half-built engine,
 * even if they run before engine_start returns.  Control-plane calls are
 * serialized by an rt::Mutex(debug-guarded) mutex; no callback ever touches it.
 */
#include "karaoke_audio.h"

#include <atomic>
#include <memory>

#if defined(__ANDROID__)
#include <jni.h>
#endif

#include "audio_streams.h"
#include "oboe_engine.h"
#include "rt_guard.h"

namespace {

karaoke::rt::Mutex g_controlMutex;
std::atomic<karaoke::audio::Engine*> g_engine{nullptr};

karaoke::audio::Engine* engineOrNull() {
    return g_engine.load(std::memory_order_acquire);
}

karaoke::audio::Engine* ensureEngine() {
    karaoke::audio::Engine* existing = engineOrNull();
    if (existing != nullptr) {
        return existing;
    }
    auto* created = new karaoke::audio::Engine(karaoke::audio::create_platform_factory(),
                                               KARAOKE_AUDIO_SAMPLE_RATE);
    karaoke::audio::Engine* expected = nullptr;
    if (!g_engine.compare_exchange_strong(expected, created, std::memory_order_acq_rel)) {
        /* Another control-plane caller won; this path is only reachable if the
         * mutex contract is ever broken, but keep it leak-free. */
        delete created;
        return expected;
    }
    return created;
}

int32_t requireStarted(karaoke::audio::Engine* engine) {
    return (engine != nullptr && engine->isRunning()) ? KARAOKE_AUDIO_OK
                                                      : KARAOKE_AUDIO_ERR_NOT_STARTED;
}

}  // namespace

extern "C" {

const char* engine_version(void) { return KARAOKE_AUDIO_VERSION_STRING; }

int32_t engine_abi_version(void) { return KARAOKE_AUDIO_ABI_VERSION; }

int32_t engine_sample_rate(void) { return KARAOKE_AUDIO_SAMPLE_RATE; }

int32_t engine_max_callback_frames(void) { return KARAOKE_AUDIO_MAX_CALLBACK_FRAMES; }

int32_t engine_mic_ring_capacity(void) { return KARAOKE_AUDIO_MIC_RING_CAPACITY; }

int32_t engine_start(int32_t buffer_size_hint) {
    karaoke::rt::LockGuard lock(g_controlMutex);
    karaoke::audio::Engine* engine = ensureEngine();
    if (engine->start(buffer_size_hint)) {
        return KARAOKE_AUDIO_OK;
    }
    return KARAOKE_AUDIO_ERR_STREAM;
}

void engine_stop(void) {
    karaoke::rt::LockGuard lock(g_controlMutex);
    karaoke::audio::Engine* engine = engineOrNull();
    if (engine != nullptr) {
        engine->stop();
    }
}

int32_t engine_load_track(const char* path, double offset_ms) {
    karaoke::rt::LockGuard lock(g_controlMutex);
    karaoke::audio::Engine* engine = engineOrNull();
    const int32_t status = requireStarted(engine);
    if (status != KARAOKE_AUDIO_OK) {
        return status;
    }
    if (path == nullptr) {
        return KARAOKE_AUDIO_ERR_INVALID_ARGUMENT;
    }
    return engine->loadTrack(path, offset_ms) ? KARAOKE_AUDIO_OK : KARAOKE_AUDIO_ERR_DECODER;
}

int32_t engine_load_guide(const char* path) {
    karaoke::rt::LockGuard lock(g_controlMutex);
    karaoke::audio::Engine* engine = engineOrNull();
    const int32_t status = requireStarted(engine);
    if (status != KARAOKE_AUDIO_OK) {
        return status;
    }
    if (path == nullptr) {
        return KARAOKE_AUDIO_ERR_INVALID_ARGUMENT;
    }
    return engine->loadGuide(path) ? KARAOKE_AUDIO_OK : KARAOKE_AUDIO_ERR_DECODER;
}

void engine_set_gains(float music, float guide, float mic, float dry, float wet) {
    karaoke::audio::Engine* engine = engineOrNull();
    if (engine != nullptr) {
        engine->setGains(music, guide, mic, dry, wet);
    }
}

void engine_get_gains(float* out_music, float* out_guide, float* out_mic, float* out_dry,
                      float* out_wet) {
    karaoke::audio::Engine* engine = engineOrNull();
    const karaoke::audio::Gains gains = engine != nullptr ? engine->gains()
                                                          : karaoke::audio::Gains{};
    if (out_music != nullptr) {
        *out_music = gains.music;
    }
    if (out_guide != nullptr) {
        *out_guide = gains.guide;
    }
    if (out_mic != nullptr) {
        *out_mic = gains.mic;
    }
    if (out_dry != nullptr) {
        *out_dry = gains.dry;
    }
    if (out_wet != nullptr) {
        *out_wet = gains.wet;
    }
}

double engine_get_position_ms(void) {
    karaoke::audio::Engine* engine = engineOrNull();
    return engine != nullptr ? engine->positionMs() : 0.0;
}

int32_t engine_get_drift_stats(KaraokeDriftStats* out_stats) {
    if (out_stats == nullptr) {
        return KARAOKE_AUDIO_ERR_INVALID_ARGUMENT;
    }
    karaoke::audio::Engine* engine = engineOrNull();
    if (engine == nullptr) {
        return KARAOKE_AUDIO_ERR_NOT_STARTED;
    }
    *out_stats = engine->driftStats();
    return KARAOKE_AUDIO_OK;
}

int32_t engine_set_source(int32_t source) {
    karaoke::rt::LockGuard lock(g_controlMutex);
    karaoke::audio::Engine* engine = engineOrNull();
    if (engine == nullptr) {
        return KARAOKE_AUDIO_ERR_NOT_STARTED;
    }
    if (source != KARAOKE_AUDIO_SOURCE_STEMS && source != KARAOKE_AUDIO_SOURCE_YOUTUBE) {
        return KARAOKE_AUDIO_ERR_INVALID_ARGUMENT;
    }
    engine->setSource(static_cast<karaoke::audio::SourceKind>(source));
    return KARAOKE_AUDIO_OK;
}

int32_t engine_youtube_push_pcm(const float* interleaved, int32_t frames, int32_t channels) {
    karaoke::audio::Engine* engine = engineOrNull();
    if (engine == nullptr) {
        return KARAOKE_AUDIO_ERR_NOT_STARTED;
    }
    return static_cast<int32_t>(engine->pushYoutubePcm(interleaved, frames, channels));
}

}  // extern "C"

#if defined(__ANDROID__)

/* Phase B (C# interop) binds these names; keep the JNI surface minimal. */
extern "C" JNIEXPORT void JNICALL
Java_com_karaokay_stage_audio_AudioEngineNative_nativeSetGains(JNIEnv* /*env*/, jclass /*clazz*/,
                                                               jfloat music, jfloat guide,
                                                               jfloat mic, jfloat dry,
                                                               jfloat wet) {
    engine_set_gains(music, guide, mic, dry, wet);
}

extern "C" JNIEXPORT jdouble JNICALL
Java_com_karaokay_stage_audio_AudioEngineNative_nativeGetPositionMs(JNIEnv* /*env*/,
                                                                    jclass /*clazz*/) {
    return engine_get_position_ms();
}

extern "C" JNIEXPORT jint JNICALL JNI_OnLoad(JavaVM* /*vm*/, void* /*reserved*/) {
    return JNI_VERSION_1_6;
}

#endif  // __ANDROID__
