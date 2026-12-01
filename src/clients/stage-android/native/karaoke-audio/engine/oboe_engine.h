/*
 * oboe_engine.h - the duplex engine: input callback -> mic SPSC ring ->
 * output callback -> drift compensation -> 3-bus mixer -> reverb.
 *
 * The class is stream-agnostic: it is driven either by real Oboe streams on
 * Android or by the deterministic fake streams in the desktop test harness.
 */
#ifndef KARAOKE_AUDIO_OBOE_ENGINE_H
#define KARAOKE_AUDIO_OBOE_ENGINE_H

#include <atomic>
#include <cstdint>
#include <memory>

#include "audio_streams.h"
#include "decoder_amedia.h"
#include "drift_compensator.h"
#include "karaoke_audio.h"
#include "mixer.h"
#include "rt_guard.h"
#include "spsc_ring.h"

namespace karaoke::audio {

enum class SourceKind : int32_t { Stems = 0, YouTube = 1 };

class Engine {
public:
    explicit Engine(std::unique_ptr<StreamFactory> streams, int32_t sampleRate = 48000);
    ~Engine();

    Engine(const Engine&) = delete;
    Engine& operator=(const Engine&) = delete;

    /* Control plane.  bufferSizeHint <= 0 means framesPerBurst * 2. */
    bool start(int32_t bufferSizeHint = 0);
    void stop();
    bool isRunning() const { return output_ != nullptr; }

    bool loadTrack(const char* path, double offsetMs);
    bool loadGuide(const char* path);
    void closeTrack();
    void closeGuide();

    void setGains(float music, float guide, float mic, float dry, float wet);
    Gains gains() const;

    double positionMs() const;
    KaraokeDriftStats driftStats() const;

    void setSource(SourceKind source);
    SourceKind source() const;

    /* YouTube PCM path (ExoPlayer BaseAudioProcessor -> JNI -> here). */
    size_t pushYoutubePcm(const float* interleaved, int32_t frames, int32_t channels);

    /* Audio callback entry points; called from the streams. */
    void onInput(const float* mono, int32_t frames);
    void onOutput(float* interleavedStereo, int32_t frames);

    /* Test / diagnostic hooks. */
    FloatRing& musicRing() { return musicRing_; }
    FloatRing& guideRing() { return guideRing_; }
    FloatRing& micRing() { return micRing_; }
    FloatRing& youtubeRing() { return youtubeRing_; }
    int32_t outputCallbackCount() const {
        return outputCallbacks_.load(std::memory_order_relaxed);
    }
    int32_t inputCallbackCount() const {
        return inputCallbacks_.load(std::memory_order_relaxed);
    }
    int32_t sampleRate() const { return sampleRate_; }
    bool inputActive() const { return micActive_.load(std::memory_order_relaxed); }

private:
    static void outputThunk(void* context, float* out, int32_t frames);
    static void inputThunk(void* context, const float* in, int32_t frames);

    void processChunk(float* out, int32_t frames);
    static void fillSilence(float* dst, size_t samples);
    void logTimestampProbe() const;

    static constexpr int32_t kSampleRate = 48000;
    static constexpr int32_t kRingFrames = 8192;
    static constexpr int32_t kMaxCallbackFrames = KARAOKE_AUDIO_MAX_CALLBACK_FRAMES;

    std::unique_ptr<StreamFactory> streams_;
    std::unique_ptr<OutputStream> output_;
    std::unique_ptr<InputStream> input_;
    int32_t sampleRate_ = kSampleRate;

    FloatRing musicRing_;
    FloatRing guideRing_;
    FloatRing micRing_;
    FloatRing youtubeRing_;

    std::unique_ptr<MediaDecoder> musicDecoder_;
    std::unique_ptr<MediaDecoder> guideDecoder_;

    DriftCompensator compensator_;
    Mixer mixer_;

    std::unique_ptr<float[]> musicScratch_;
    std::unique_ptr<float[]> guideScratch_;
    std::unique_ptr<float[]> micScratch_;
    std::unique_ptr<float[]> youtubeScratch_;

    rt::Mutex controlMutex_;

    std::atomic<float> musicGain_{1.0f};
    std::atomic<float> guideGain_{1.0f};
    std::atomic<float> micGain_{1.0f};
    std::atomic<float> dryMicGain_{0.0f};
    std::atomic<float> reverbWet_{0.25f};

    std::atomic<int32_t> source_{static_cast<int32_t>(SourceKind::Stems)};
    std::atomic<int64_t> playedFrames_{0};
    std::atomic<double> startOffsetMs_{0.0};
    std::atomic<int32_t> lastCallbackFrames_{0};
    std::atomic<int32_t> outputCallbacks_{0};
    std::atomic<int32_t> inputCallbacks_{0};
    std::atomic<bool> micActive_{false};
};

}  // namespace karaoke::audio

#endif  // KARAOKE_AUDIO_OBOE_ENGINE_H
