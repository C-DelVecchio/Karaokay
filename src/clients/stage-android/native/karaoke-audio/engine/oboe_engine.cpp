#include "oboe_engine.h"

#include <algorithm>
#include <cstring>
#include <limits>
#include <utility>

#if defined(__ANDROID__)
#include <android/log.h>
#endif

namespace karaoke::audio {
namespace {

/* ABI telemetry counters are int32_t; saturate rather than wrapping negative
 * on a multi-hour session (the overlay must never show a negative count). */
int32_t saturateToInt32(uint64_t value) noexcept {
    return value > static_cast<uint64_t>(std::numeric_limits<int32_t>::max())
               ? std::numeric_limits<int32_t>::max()
               : static_cast<int32_t>(value);
}

}  // namespace

Engine::Engine(std::unique_ptr<StreamFactory> streams, int32_t sampleRate)
    : streams_(std::move(streams)),
      sampleRate_(sampleRate > 0 ? sampleRate : kSampleRate),
      musicRing_(static_cast<size_t>(kRingFrames) * 2),
      guideRing_(static_cast<size_t>(kRingFrames) * 2),
      micRing_(static_cast<size_t>(kRingFrames)),
      youtubeRing_(static_cast<size_t>(kRingFrames) * 2),
      compensator_(DriftConfig{kRingFrames, sampleRate_, 0.35, 0.65, 0,
                               kMaxCallbackFrames}),
      musicScratch_(new float[static_cast<size_t>(kMaxCallbackFrames) * 2]),
      guideScratch_(new float[static_cast<size_t>(kMaxCallbackFrames) * 2]),
      micScratch_(new float[static_cast<size_t>(kMaxCallbackFrames)]),
      youtubeScratch_(new float[static_cast<size_t>(kMaxCallbackFrames) * 2]) {}

Engine::~Engine() { stop(); }

bool Engine::start(int32_t bufferSizeHint) {
    rt::LockGuard guard(controlMutex_);
    if (output_ != nullptr) {
        return true;
    }
    if (!streams_) {
        return false;
    }

    /* Streams are opened sequentially, output first so the input burst size
     * can follow the output stream.  Unordered/concurrent opening (only where
     * the device supports it) is deferred to on-device validation and will be
     * recorded in ADR-014. */
    output_ = streams_->createOutputStream();
    if (!output_) {
        return false;
    }
    output_->setCallback(&Engine::outputThunk, this);
    StreamConfig outConfig;
    outConfig.sampleRate = sampleRate_;
    outConfig.channelCount = KARAOKE_AUDIO_OUTPUT_CHANNELS;
    outConfig.framesPerBurst = 192;
    outConfig.lowLatency = true;
    outConfig.exclusivePreferred = true;
    outConfig.usageGameMusic = true;
    if (!output_->open(outConfig)) {
        output_.reset();
        return false;
    }
    const int32_t burst = output_->framesPerBurst() > 0 ? output_->framesPerBurst() : 192;
    output_->setBufferSizeInFrames(bufferSizeHint > 0 ? bufferSizeHint : burst * 2);
    if (!output_->start()) {
        output_->close();
        output_.reset();
        return false;
    }

    /* A missing or unplugged USB mic must not stop music playback. */
    auto input = streams_->createInputStream();
    if (input) {
        input->setCallback(&Engine::inputThunk, this);
        StreamConfig inConfig;
        inConfig.sampleRate = sampleRate_;
        inConfig.channelCount = KARAOKE_AUDIO_INPUT_CHANNELS;
        inConfig.framesPerBurst = burst;
        inConfig.lowLatency = true;
        inConfig.exclusivePreferred = true;
        if (input->open(inConfig) && input->start()) {
            input_ = std::move(input);
            micActive_.store(true, std::memory_order_relaxed);
        } else {
            input->close();
        }
    }

    playedFrames_.store(0, std::memory_order_relaxed);
    logTimestampProbe();
    return true;
}

void Engine::stop() {
    rt::LockGuard guard(controlMutex_);
    micActive_.store(false, std::memory_order_relaxed);
    if (input_) {
        input_->stop();
        input_->close();
        input_.reset();
    }
    if (output_) {
        output_->stop();
        output_->close();
        output_.reset();
    }
    closeTrack();
    closeGuide();
    micRing_.reset();
    youtubeRing_.reset();
    compensator_.reset();
    mixer_.reset();
    playedFrames_.store(0, std::memory_order_relaxed);
}

bool Engine::loadTrack(const char* path, double offsetMs) {
    rt::LockGuard guard(controlMutex_);
    if (output_ == nullptr) {
        return false;
    }

    /* Close/join the previous producers before the new decoder resets and
     * starts writing the same rings; otherwise the old and new decode threads
     * would race on musicRing_/guideRing_.  A failed open leaves no track,
     * matching the ABI's "load replaces the current source" semantics. */
    closeTrack();
    closeGuide();

    auto decoder = create_amedia_decoder(sampleRate_);
    std::string error;
    if (!decoder->open(path, offsetMs, musicRing_, &error)) {
        /* Contract: a failed load leaves no source at all. */
        startOffsetMs_.store(0.0, std::memory_order_relaxed);
        playedFrames_.store(0, std::memory_order_relaxed);
        source_.store(static_cast<int32_t>(SourceKind::Stems), std::memory_order_relaxed);
        return false;
    }
    musicDecoder_ = std::move(decoder);
    startOffsetMs_.store(offsetMs, std::memory_order_relaxed);
    playedFrames_.store(0, std::memory_order_relaxed);
    source_.store(static_cast<int32_t>(SourceKind::Stems), std::memory_order_relaxed);
    return true;
}

bool Engine::loadGuide(const char* path) {
    rt::LockGuard guard(controlMutex_);
    if (output_ == nullptr) {
        return false;
    }

    /* See loadTrack: join the old guide producer before resetting its ring. */
    closeGuide();

    auto decoder = create_amedia_decoder(sampleRate_);
    std::string error;
    if (!decoder->open(path, 0.0, guideRing_, &error)) {
        return false;
    }
    guideDecoder_ = std::move(decoder);
    return true;
}

void Engine::closeTrack() {
    if (musicDecoder_) {
        musicDecoder_->close();
        musicDecoder_.reset();
    }
    musicRing_.reset();
}

void Engine::closeGuide() {
    if (guideDecoder_) {
        guideDecoder_->close();
        guideDecoder_.reset();
    }
    guideRing_.reset();
}

void Engine::setGains(float music, float guide, float mic, float dry, float wet) {
    musicGain_.store(music, std::memory_order_relaxed);
    guideGain_.store(guide, std::memory_order_relaxed);
    micGain_.store(mic, std::memory_order_relaxed);
    dryMicGain_.store(dry, std::memory_order_relaxed);
    reverbWet_.store(wet, std::memory_order_relaxed);
}

Gains Engine::gains() const {
    Gains g;
    g.music = musicGain_.load(std::memory_order_relaxed);
    g.guide = guideGain_.load(std::memory_order_relaxed);
    g.mic = micGain_.load(std::memory_order_relaxed);
    g.dry = dryMicGain_.load(std::memory_order_relaxed);
    g.wet = reverbWet_.load(std::memory_order_relaxed);
    return g;
}

double Engine::positionMs() const {
    const int64_t frames = playedFrames_.load(std::memory_order_relaxed);
    return startOffsetMs_.load(std::memory_order_relaxed) +
           static_cast<double>(frames) * 1000.0 / static_cast<double>(sampleRate_);
}

void Engine::setSource(SourceKind source) {
    rt::LockGuard guard(controlMutex_);
    source_.store(static_cast<int32_t>(source), std::memory_order_relaxed);
    playedFrames_.store(0, std::memory_order_relaxed);
    startOffsetMs_.store(0.0, std::memory_order_relaxed);
}

SourceKind Engine::source() const {
    return static_cast<SourceKind>(source_.load(std::memory_order_relaxed));
}

size_t Engine::pushYoutubePcm(const float* interleaved, int32_t frames, int32_t channels) {
    if (interleaved == nullptr || frames <= 0 || (channels != 1 && channels != 2)) {
        return 0;
    }
    size_t accepted = 0;
    int32_t offset = 0;
    while (offset < frames) {
        const int32_t chunk = std::min(frames - offset, kMaxCallbackFrames);
        for (int32_t i = 0; i < chunk; ++i) {
            const size_t src = static_cast<size_t>(offset + i) * static_cast<size_t>(channels);
            const float left = interleaved[src];
            youtubeScratch_[static_cast<size_t>(i) * 2] = left;
            youtubeScratch_[static_cast<size_t>(i) * 2 + 1] =
                channels > 1 ? interleaved[src + 1] : left;
        }
        const size_t pushed = youtubeRing_.push(youtubeScratch_.get(),
                                                static_cast<size_t>(chunk) * 2);
        accepted += pushed / 2;
        offset += chunk;
    }
    return accepted;
}

void Engine::outputThunk(void* context, float* out, int32_t frames) {
    static_cast<Engine*>(context)->onOutput(out, frames);
}

void Engine::inputThunk(void* context, const float* in, int32_t frames) {
    static_cast<Engine*>(context)->onInput(in, frames);
}

void Engine::onInput(const float* mono, int32_t frames) {
    [[maybe_unused]] rt::RealtimeSection realtime;
    if (mono == nullptr || frames <= 0) {
        return;
    }
    micRing_.push(mono, static_cast<size_t>(frames));
    inputCallbacks_.fetch_add(1, std::memory_order_relaxed);
}

void Engine::onOutput(float* interleavedStereo, int32_t frames) {
    [[maybe_unused]] rt::RealtimeSection realtime;
    outputCallbacks_.fetch_add(1, std::memory_order_relaxed);
    if (interleavedStereo == nullptr || frames <= 0) {
        return;
    }
    lastCallbackFrames_.store(frames, std::memory_order_relaxed);

    int32_t remaining = frames;
    float* out = interleavedStereo;
    while (remaining > 0) {
        const int32_t chunk = remaining > kMaxCallbackFrames ? kMaxCallbackFrames : remaining;
        processChunk(out, chunk);
        out += static_cast<size_t>(chunk) * 2;
        remaining -= chunk;
    }
}

void Engine::processChunk(float* out, int32_t frames) {
    const Gains currentGains = gains();
    const size_t stereoCount = static_cast<size_t>(frames) * 2;

    fillSilence(musicScratch_.get(), stereoCount);
    fillSilence(guideScratch_.get(), stereoCount);

    if (static_cast<SourceKind>(source_.load(std::memory_order_relaxed)) == SourceKind::YouTube) {
        /* The ExoPlayer PCM ring replaces both stem buses. */
        youtubeRing_.pop(musicScratch_.get(), stereoCount);
    } else {
        /* Rings are always drained (an empty ring is silence); this keeps the
         * callback graph identical whether a decoder is attached or a test /
         * future source feeds the ring directly. */
        musicRing_.pop(musicScratch_.get(), stereoCount);
        guideRing_.pop(guideScratch_.get(), stereoCount);
    }

    if (micActive_.load(std::memory_order_relaxed)) {
        compensator_.read(micRing_, micScratch_.get(), frames);
    } else {
        fillSilence(micScratch_.get(), static_cast<size_t>(frames));
    }

    mixer_.process(musicScratch_.get(), guideScratch_.get(), micScratch_.get(), frames,
                   currentGains, out);
    playedFrames_.fetch_add(frames, std::memory_order_relaxed);
}

void Engine::fillSilence(float* dst, size_t samples) {
    if (dst != nullptr && samples > 0) {
        std::memset(dst, 0, samples * sizeof(float));
    }
}

void Engine::logTimestampProbe() const {
#if defined(__ANDROID__)
    if (output_) {
        const StreamTimestampProbe probe = output_->timestampProbe();
        __android_log_print(ANDROID_LOG_INFO, "KaraokeAudio",
                            "output getTimestamp hw=%d position=%lld (frame counter fallback always available)",
                            probe.hardwareTimestamp ? 1 : 0,
                            static_cast<long long>(probe.framePosition));
    }
    if (input_) {
        const StreamTimestampProbe probe = input_->timestampProbe();
        __android_log_print(ANDROID_LOG_INFO, "KaraokeAudio",
                            "input getTimestamp hw=%d position=%lld (frame counter fallback always available)",
                            probe.hardwareTimestamp ? 1 : 0,
                            static_cast<long long>(probe.framePosition));
    }
#else
    /* Desktop fakes have no hardware clock; the probe is a silent no-op so the
     * gtest output stays clean. */
#endif
}

KaraokeDriftStats Engine::driftStats() const {
    KaraokeDriftStats stats{};
    stats.struct_size = static_cast<int32_t>(sizeof(KaraokeDriftStats));
    stats.sample_rate = sampleRate_;
    const DriftTelemetry telemetry = compensator_.snapshot(micRing_);
    stats.ring_fill_frames = telemetry.fillFrames;
    stats.ring_capacity_frames = telemetry.capacityFrames;
    stats.target_fill_frames = telemetry.targetFillFrames;
    stats.fill_ratio = telemetry.fillRatio;
    stats.corrections_total = saturateToInt32(telemetry.correctionsTotal);
    stats.corrections_last_second = saturateToInt32(telemetry.correctionsLastSecond);
    stats.duplicate_inserts = saturateToInt32(telemetry.duplicates);
    stats.dropped_samples = saturateToInt32(telemetry.drops);
    stats.overruns = saturateToInt32(telemetry.overruns);
    stats.underruns = saturateToInt32(telemetry.underruns);
    stats.callback_frames = lastCallbackFrames_.load(std::memory_order_relaxed);
    stats.input_callbacks = inputCallbacks_.load(std::memory_order_relaxed);
    stats.output_callbacks = outputCallbacks_.load(std::memory_order_relaxed);
    stats.position_ms = positionMs();
    return stats;
}

}  // namespace karaoke::audio
