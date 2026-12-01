#include "decoder_amedia.h"

#include <algorithm>
#include <atomic>
#include <chrono>
#include <condition_variable>
#include <cstring>
#include <mutex>
#include <thread>
#include <vector>

#include "media_api.h"

namespace karaoke::audio {
namespace {

constexpr int32_t kScratchFrames = 2048;

}  // namespace

class AmediaDecoder final : public MediaDecoder {
public:
    explicit AmediaDecoder(int32_t sampleRate)
        : sampleRate_(sampleRate),
          stereoScratch_(new float[static_cast<size_t>(kScratchFrames) * 2]) {}

    ~AmediaDecoder() override { close(); }

    bool open(const char* path, double offsetMs, FloatRing& ring,
              std::string* error) override {
        close();
        if (path == nullptr || path[0] == '\0') {
            if (error != nullptr) {
                *error = "empty decoder path";
            }
            return false;
        }
        {
            std::lock_guard<std::mutex> lock(startupMutex_);
            startupDone_ = false;
            startupOk_ = false;
            startupError_.clear();
        }
        stop_.store(false, std::memory_order_relaxed);
        finished_.store(false, std::memory_order_relaxed);
        ring_ = &ring;
        ring_->reset();
        path_ = path;
        offsetMs_ = offsetMs;
        open_.store(true, std::memory_order_release);
        thread_ = std::thread(&AmediaDecoder::decodeLoop, this);

        std::unique_lock<std::mutex> lock(startupMutex_);
        startupCv_.wait_for(lock, std::chrono::seconds(5),
                            [this] { return startupDone_; });
        if (!startupOk_) {
            if (error != nullptr) {
                *error = startupError_.empty() ? "decoder startup timed out" : startupError_;
            }
            lock.unlock();
            close();
            return false;
        }
        return true;
    }

    void close() override {
        stop_.store(true, std::memory_order_release);
        if (thread_.joinable()) {
            thread_.join();
        }
        open_.store(false, std::memory_order_release);
    }

    bool isOpen() const override { return open_.load(std::memory_order_acquire); }
    int32_t sampleRate() const override { return sampleRate_.load(std::memory_order_relaxed); }
    int32_t channelCount() const override { return channelCount_.load(std::memory_order_relaxed); }
    bool finished() const override { return finished_.load(std::memory_order_acquire); }

    bool waitForCompletion(int timeoutMs) override {
        const auto deadline = std::chrono::steady_clock::now() + std::chrono::milliseconds(timeoutMs);
        while (!finished()) {
            if (std::chrono::steady_clock::now() >= deadline) {
                return false;
            }
            std::this_thread::sleep_for(std::chrono::milliseconds(1));
        }
        return true;
    }

private:
    void failStartup(const std::string& message) {
        {
            std::lock_guard<std::mutex> lock(startupMutex_);
            startupError_ = message;
            startupOk_ = false;
            startupDone_ = true;
        }
        startupCv_.notify_all();
        finished_.store(true, std::memory_order_release);
    }

    void completeStartup() {
        {
            std::lock_guard<std::mutex> lock(startupMutex_);
            startupOk_ = true;
            startupDone_ = true;
        }
        startupCv_.notify_all();
    }

    void decodeLoop() {
        std::string error;
        auto extractor = media::open_extractor(path_.c_str(), &error);
        if (!extractor) {
            failStartup(error.empty() ? "cannot open container" : error);
            return;
        }
        if (!extractor->selectAudioTrack()) {
            failStartup("no audio track in container");
            return;
        }
        const media::TrackInfo track = extractor->trackInfo();
        if (!track.hasAudio) {
            failStartup("container has no audio track");
            return;
        }
        auto codec = media::create_decoder_codec("audio/opus");
        if (!codec || !codec->configure(*extractor) || !codec->start()) {
            failStartup("cannot configure Opus decoder");
            return;
        }
        if (offsetMs_ > 0.0) {
            extractor->seekTo(static_cast<int64_t>(offsetMs_ * 1000.0));
        }

        media::PcmFormat format;
        bool haveFormat = false;
        bool inputEos = false;
        bool outputEos = false;

        while (!stop_.load(std::memory_order_relaxed) && !outputEos) {
            if (!inputEos) {
                const int32_t inputIndex = codec->dequeueInputBuffer(2000);
                if (inputIndex >= 0) {
                    if (!extractor->readSample()) {
                        codec->queueInputBuffer(inputIndex, nullptr, 0, 0,
                                                media::kBufferFlagEndOfStream);
                        inputEos = true;
                    } else {
                        codec->queueInputBuffer(inputIndex, extractor->sampleData(),
                                                extractor->sampleSize(),
                                                extractor->sampleTimeUs(), 0);
                    }
                }
            }

            media::Codec::BufferInfo buffer;
            const media::Codec::Event event = codec->dequeueOutputBuffer(&buffer, 2000);
            if (event == media::Codec::Event::FormatChanged) {
                format = codec->outputFormat();
                haveFormat = true;
                /* Opus-in-Ogg always decodes at 48 kHz, so this check is safe
                 * before the platform has reported a format: anything else is
                 * an unexpected container/codec and fails cleanly. */
                if (format.sampleRate != sampleRate_.load(std::memory_order_relaxed)) {
                    failStartup("decoded sample rate is not 48 kHz");
                    codec->stop();
                    return;
                }
                if (format.channelCount <= 0) {
                    failStartup("decoded channel count is invalid");
                    codec->stop();
                    return;
                }
                channelCount_.store(format.channelCount, std::memory_order_relaxed);
                completeStartup();
                continue;
            }
            if (event == media::Codec::Event::EndOfStream) {
                outputEos = true;
                break;
            }
            if (event == media::Codec::Event::TryAgain) {
                continue;
            }
            if (event == media::Codec::Event::Error) {
                failStartup("codec output error");
                codec->stop();
                return;
            }
            if (event == media::Codec::Event::Buffer) {
                size_t size = 0;
                const uint8_t* data = codec->outputData(buffer.index, &size);
                /* buffer.size is the authoritative number of valid bytes; the
                 * platform buffer itself may be larger (capacity). The codec
                 * facade also applies buffer.offset, so the pointer starts at
                 * the first valid byte. */
                const size_t valid = size < buffer.size ? size : buffer.size;
                if (data != nullptr && valid > 0 && haveFormat) {
                    if (!convertAndPush(data, valid, format)) {
                        codec->releaseOutputBuffer(buffer.index);
                        break;
                    }
                }
                codec->releaseOutputBuffer(buffer.index);
            }
        }

        codec->stop();
        open_.store(false, std::memory_order_release);
        finished_.store(true, std::memory_order_release);
    }

    bool convertAndPush(const uint8_t* data, size_t size, const media::PcmFormat& format) {
        const int32_t channels = format.channelCount;
        if (channels <= 0) {
            return true;
        }
        if (format.encoding == media::kPcmEncodingFloat) {
            const size_t frames = size / (sizeof(float) * static_cast<size_t>(channels));
            return pushFrames(reinterpret_cast<const float*>(data), static_cast<int32_t>(frames),
                              channels);
        }
        const size_t frames = size / (sizeof(int16_t) * static_cast<size_t>(channels));
        const auto* samples = reinterpret_cast<const int16_t*>(data);
        converted_.resize(frames * static_cast<size_t>(channels));
        for (size_t i = 0; i < converted_.size(); ++i) {
            converted_[i] = static_cast<float>(samples[i]) / 32768.0f;
        }
        return pushFrames(converted_.data(), static_cast<int32_t>(frames), channels);
    }

    /* Downmixes/upmixes to stereo and blocks (control-plane thread) until the
     * playback ring has room.  Never called from the audio callback. */
    bool pushFrames(const float* interleaved, int32_t frames, int32_t channels) {
        int32_t offset = 0;
        while (offset < frames) {
            if (stop_.load(std::memory_order_relaxed)) {
                return false;
            }
            const int32_t chunk = std::min(frames - offset, kScratchFrames);
            for (int32_t i = 0; i < chunk; ++i) {
                const size_t src = static_cast<size_t>(offset + i) * static_cast<size_t>(channels);
                const float left = interleaved[src];
                const float right = channels > 1 ? interleaved[src + 1] : left;
                stereoScratch_[static_cast<size_t>(i) * 2] = left;
                stereoScratch_[static_cast<size_t>(i) * 2 + 1] = right;
            }
            offset += chunk;

            const size_t total = static_cast<size_t>(chunk) * 2;
            size_t written = 0;
            if (ring_ == nullptr) {
                return false;
            }
            while (written < total) {
                const size_t space = ring_->freeLevel();
                if (space > 0) {
                    const size_t toWrite = std::min(space, total - written);
                    written += ring_->push(stereoScratch_.get() + written, toWrite);
                } else {
                    std::this_thread::sleep_for(std::chrono::milliseconds(2));
                }
                if (stop_.load(std::memory_order_relaxed)) {
                    return false;
                }
            }
        }
        return true;
    }

    std::atomic<int32_t> sampleRate_;
    std::atomic<int32_t> channelCount_{0};
    FloatRing* ring_ = nullptr;
    std::unique_ptr<float[]> stereoScratch_;
    std::vector<float> converted_;

    std::string path_;
    double offsetMs_ = 0.0;
    std::thread thread_;
    std::atomic<bool> stop_{false};
    std::atomic<bool> open_{false};
    std::atomic<bool> finished_{false};

    std::mutex startupMutex_;
    std::condition_variable startupCv_;
    bool startupDone_ = false;
    bool startupOk_ = false;
    std::string startupError_;
};

std::unique_ptr<MediaDecoder> create_amedia_decoder(int32_t sampleRate) {
    return std::make_unique<AmediaDecoder>(sampleRate);
}

}  // namespace karaoke::audio
