/*
 * stream_oboe.cpp - real Oboe implementation (Android/NDK flavor only).
 *
 * Output: Float/stereo/48 kHz, LowLatency, Usage::Game + ContentType::Music,
 * Exclusive with an explicit Shared retry, buffer = framesPerBurst * 2.
 * Input: Float/mono/48 kHz, LowLatency, burst-sized callbacks.
 */
#include "audio_streams.h"

#if defined(__ANDROID__)

#include <oboe/Oboe.h>

#include <android/log.h>

#include <cstring>
#include <memory>
#include <time.h>

namespace karaoke::audio {
namespace {

/* Oboe 1.9.3 returns ResultWithValue<int32_t> here.  On success the value is
 * the effective buffer size; on failure keep the stream's current size so the
 * engine always holds a valid figure and log the error for the device log. */
int32_t applyBufferSize(oboe::AudioStream* stream, int32_t frames) noexcept {
    if (stream == nullptr) {
        return 0;
    }
    const auto result = stream->setBufferSizeInFrames(frames);
    if (result) {
        return result.value();
    }
    __android_log_print(ANDROID_LOG_WARN, "KaraokeAudio",
                        "setBufferSizeInFrames(%d) failed: %d; keeping %d", frames,
                        static_cast<int>(result.error()), stream->getBufferSizeInFrames());
    return stream->getBufferSizeInFrames();
}

class OboeOutputStream final : public OutputStream, public oboe::AudioStreamDataCallback {
public:
    oboe::DataCallbackResult onAudioReady(oboe::AudioStream* /*stream*/, void* audioData,
                                          int32_t numFrames) override {
        auto* out = static_cast<float*>(audioData);
        if (callback_ != nullptr) {
            callback_(context_, out, numFrames);
        } else {
            std::memset(out, 0, sizeof(float) * 2 * static_cast<size_t>(numFrames));
        }
        return oboe::DataCallbackResult::Continue;
    }

    bool open(const StreamConfig& config) override {
        for (int attempt = 0; attempt < 2; ++attempt) {
            oboe::AudioStreamBuilder builder;
            builder.setDirection(oboe::Direction::Output)
                ->setPerformanceMode(oboe::PerformanceMode::LowLatency)
                ->setSharingMode(attempt == 0 ? oboe::SharingMode::Exclusive
                                              : oboe::SharingMode::Shared)
                ->setFormat(oboe::AudioFormat::Float)
                ->setChannelCount(config.channelCount)
                ->setSampleRate(config.sampleRate)
                ->setUsage(oboe::Usage::Game)
                ->setContentType(oboe::ContentType::Music)
                ->setDataCallback(this);
            oboe::AudioStream* raw = nullptr;
            const oboe::Result result = builder.openStream(&raw);
            if (result == oboe::Result::OK && raw != nullptr) {
                stream_.reset(raw);
                framesPerBurst_ = stream_->getFramesPerBurst();
                bufferFrames_ = stream_->getBufferSizeInFrames();
                return true;
            }
        }
        return false;
    }

    void close() override {
        if (stream_) {
            stream_->close();
            stream_.reset();
        }
        bufferFrames_ = 0;
    }

    bool start() override { return stream_ && stream_->requestStart() == oboe::Result::OK; }

    void stop() override {
        if (stream_) {
            stream_->requestStop();
        }
    }

    int32_t framesPerBurst() const override { return framesPerBurst_; }

    int32_t setBufferSizeInFrames(int32_t frames) override {
        if (!stream_) {
            return 0;
        }
        bufferFrames_ = applyBufferSize(stream_.get(), frames);
        return bufferFrames_;
    }

    int32_t bufferSizeInFrames() const override { return bufferFrames_; }
    bool isOpen() const override { return stream_ != nullptr; }
    bool isExclusive() const override {
        return stream_ && stream_->getSharingMode() == oboe::SharingMode::Exclusive;
    }
    StreamDirection direction() const override { return StreamDirection::Output; }

    void setCallback(OutputCallback callback, void* context) override {
        callback_ = callback;
        context_ = context;
    }

    StreamTimestampProbe timestampProbe() const override {
        StreamTimestampProbe probe;
        if (!stream_) {
            return probe;
        }
        const auto timestamp = stream_->getTimestamp(CLOCK_MONOTONIC);
        if (timestamp) {
            probe.hardwareTimestamp = true;
            probe.framePosition = timestamp.value().position;
        } else {
            /* Frame counters are unconditionally available on Oboe (-1 only on
             * an API error), so they are the fallback clock. */
            probe.framePosition = stream_->getFramesWritten();
        }
        return probe;
    }

private:
    std::unique_ptr<oboe::AudioStream> stream_;
    OutputCallback callback_ = nullptr;
    void* context_ = nullptr;
    int32_t framesPerBurst_ = 192;
    int32_t bufferFrames_ = 0;
};

class OboeInputStream final : public InputStream, public oboe::AudioStreamDataCallback {
public:
    oboe::DataCallbackResult onAudioReady(oboe::AudioStream* /*stream*/, void* audioData,
                                          int32_t numFrames) override {
        if (callback_ != nullptr) {
            callback_(context_, static_cast<const float*>(audioData), numFrames);
        }
        return oboe::DataCallbackResult::Continue;
    }

    bool open(const StreamConfig& config) override {
        for (int attempt = 0; attempt < 2; ++attempt) {
            oboe::AudioStreamBuilder builder;
            builder.setDirection(oboe::Direction::Input)
                ->setPerformanceMode(oboe::PerformanceMode::LowLatency)
                ->setSharingMode(attempt == 0 ? oboe::SharingMode::Exclusive
                                              : oboe::SharingMode::Shared)
                ->setFormat(oboe::AudioFormat::Float)
                ->setChannelCount(config.channelCount)
                ->setSampleRate(config.sampleRate)
                /* Singing, not speech: Unprocessed avoids HAL AGC/noise
                 * suppression colouring the vocal. */
                ->setInputPreset(oboe::InputPreset::Unprocessed)
                ->setDataCallback(this);
            oboe::AudioStream* raw = nullptr;
            const oboe::Result result = builder.openStream(&raw);
            if (result == oboe::Result::OK && raw != nullptr) {
                stream_.reset(raw);
                framesPerBurst_ = stream_->getFramesPerBurst();
                bufferFrames_ = stream_->getBufferSizeInFrames();
                return true;
            }
        }
        return false;
    }

    void close() override {
        if (stream_) {
            stream_->close();
            stream_.reset();
        }
        bufferFrames_ = 0;
    }

    bool start() override { return stream_ && stream_->requestStart() == oboe::Result::OK; }

    void stop() override {
        if (stream_) {
            stream_->requestStop();
        }
    }

    int32_t framesPerBurst() const override { return framesPerBurst_; }

    int32_t setBufferSizeInFrames(int32_t frames) override {
        if (!stream_) {
            return 0;
        }
        bufferFrames_ = applyBufferSize(stream_.get(), frames);
        return bufferFrames_;
    }

    int32_t bufferSizeInFrames() const override { return bufferFrames_; }
    bool isOpen() const override { return stream_ != nullptr; }
    bool isExclusive() const override {
        return stream_ && stream_->getSharingMode() == oboe::SharingMode::Exclusive;
    }
    StreamDirection direction() const override { return StreamDirection::Input; }

    void setCallback(InputCallback callback, void* context) override {
        callback_ = callback;
        context_ = context;
    }

    StreamTimestampProbe timestampProbe() const override {
        StreamTimestampProbe probe;
        if (!stream_) {
            return probe;
        }
        const auto timestamp = stream_->getTimestamp(CLOCK_MONOTONIC);
        if (timestamp) {
            probe.hardwareTimestamp = true;
            probe.framePosition = timestamp.value().position;
        } else {
            /* See the output probe: the frame counter is the fallback clock. */
            probe.framePosition = stream_->getFramesRead();
        }
        return probe;
    }

private:
    std::unique_ptr<oboe::AudioStream> stream_;
    InputCallback callback_ = nullptr;
    void* context_ = nullptr;
    int32_t framesPerBurst_ = 192;
    int32_t bufferFrames_ = 0;
};

class OboeStreamFactory final : public StreamFactory {
public:
    std::unique_ptr<OutputStream> createOutputStream() override {
        return std::make_unique<OboeOutputStream>();
    }
    std::unique_ptr<InputStream> createInputStream() override {
        return std::make_unique<OboeInputStream>();
    }
};

}  // namespace

std::unique_ptr<StreamFactory> create_oboe_factory() {
    return std::make_unique<OboeStreamFactory>();
}

std::unique_ptr<StreamFactory> create_platform_factory() { return create_oboe_factory(); }

}  // namespace karaoke::audio

#endif  // __ANDROID__
