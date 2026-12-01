#include "media_fake.h"

#include <cstdio>
#include <cstring>
#include <map>
#include <mutex>
#include <utility>
#include <vector>

#include "media_api.h"

namespace karaoke::media::fake {

namespace fakeimpl {

constexpr int kPacketFrames = 960;  // 20 ms Opus frame at 48 kHz

struct Registry {
    std::mutex mutex;
    std::map<std::string, FakePcmSource> sources;
};

Registry& registry() {
    static Registry instance;
    return instance;
}

uint32_t readLe16(const uint8_t* data) {
    return static_cast<uint32_t>(data[0]) | (static_cast<uint32_t>(data[1]) << 8);
}

uint32_t readLe32(const uint8_t* data) {
    return static_cast<uint32_t>(data[0]) | (static_cast<uint32_t>(data[1]) << 8) |
           (static_cast<uint32_t>(data[2]) << 16) | (static_cast<uint32_t>(data[3]) << 24);
}

struct OpusHeader {
    bool found = false;
    int32_t channels = 0;
    int32_t preSkip = 0;
    int32_t inputSampleRate = 0;
};

OpusHeader parseOpusHead(const std::string& path) {
    OpusHeader header;
    std::FILE* file = std::fopen(path.c_str(), "rb");
    if (file == nullptr) {
        return header;
    }
    std::vector<uint8_t> buffer(65536);
    const size_t read = std::fread(buffer.data(), 1, buffer.size(), file);
    std::fclose(file);
    buffer.resize(read);
    for (size_t i = 0; i + 19 <= buffer.size(); ++i) {
        if (std::memcmp(buffer.data() + i, "OpusHead", 8) == 0) {
            header.found = true;
            header.channels = static_cast<int32_t>(buffer[i + 9]);
            header.preSkip = static_cast<int32_t>(readLe16(buffer.data() + i + 10));
            header.inputSampleRate = static_cast<int32_t>(readLe32(buffer.data() + i + 12));
            return header;
        }
    }
    return header;
}

FakePcmSource* findSource(const std::string& path) {
    Registry& reg = registry();
    std::lock_guard<std::mutex> lock(reg.mutex);
    auto it = reg.sources.find(path);
    return it == reg.sources.end() ? nullptr : &it->second;
}

class FakeExtractor final : public Extractor {
public:
    FakeExtractor(std::string path, TrackInfo info) : path_(std::move(path)), info_(info) {}

    const char* path() const override { return path_.c_str(); }
    TrackInfo trackInfo() const override { return info_; }
    const void* nativeFormat() const override { return nullptr; }

    bool selectAudioTrack() override { return info_.hasAudio; }

    bool readSample() override {
        if (info_.durationUs <= 0) {
            return false;
        }
        const int64_t totalFrames = info_.durationUs * 48000 / 1000000;
        if (sampleIndex_ * kPacketFrames >= totalFrames) {
            return false;
        }
        sampleTimeUs_ = sampleIndex_ * kPacketFrames * 1000000 / 48000;
        ++sampleIndex_;
        return true;
    }

    const uint8_t* sampleData() const override { return packet_; }
    size_t sampleSize() const override { return sizeof(packet_); }
    int64_t sampleTimeUs() const override { return sampleTimeUs_; }

    bool seekTo(int64_t timeUs) override {
        if (timeUs < 0) {
            timeUs = 0;
        }
        sampleIndex_ = timeUs * 48000 / 1000000 / kPacketFrames;
        return true;
    }

private:
    std::string path_;
    TrackInfo info_;
    int64_t sampleIndex_ = 0;
    int64_t sampleTimeUs_ = 0;
    uint8_t packet_[16] = {};
};

class FakeCodec final : public Codec {
public:
    bool configure(Extractor& extractor) override {
        source_ = findSource(extractor.path());
        if (source_ == nullptr || source_->channelCount <= 0 || source_->samples.empty()) {
            return false;
        }
        format_.sampleRate = source_->sampleRate;
        format_.channelCount = source_->channelCount;
        format_.encoding = kPcmEncodingFloat;
        return true;
    }

    bool start() override {
        cursorFrames_ = 0;
        emitFormat_ = true;
        emitEos_ = false;
        lastChunkFrames_ = 0;
        lastIndex_ = -1;
        inputEos_ = false;
        return source_ != nullptr;
    }

    void stop() override { source_ = nullptr; }

    int32_t dequeueInputBuffer(int64_t /*timeoutUs*/) override { return 0; }

    bool queueInputBuffer(int32_t /*index*/, const uint8_t* /*data*/, size_t /*size*/,
                          int64_t /*timeUs*/, uint32_t flags) override {
        if ((flags & kBufferFlagEndOfStream) != 0) {
            inputEos_ = true;
        }
        return true;
    }

    Event dequeueOutputBuffer(BufferInfo* info, int64_t /*timeoutUs*/) override {
        if (info == nullptr || source_ == nullptr) {
            return Event::Error;
        }
        if (emitFormat_) {
            emitFormat_ = false;
            return Event::FormatChanged;
        }
        const int64_t totalFrames = static_cast<int64_t>(
            source_->samples.size() / static_cast<size_t>(source_->channelCount));
        if (cursorFrames_ >= totalFrames) {
            emitEos_ = true;
            return Event::EndOfStream;
        }
        (void)inputEos_;
        const int64_t remaining = totalFrames - cursorFrames_;
        const int32_t chunk =
            remaining > kPacketFrames ? kPacketFrames : static_cast<int32_t>(remaining);
        lastChunkFrames_ = chunk;
        lastOffsetFrames_ = cursorFrames_;
        lastIndex_ = ++indexCounter_;
        info->index = lastIndex_;
        info->timeUs = cursorFrames_ * 1000000 / 48000;
        info->size = static_cast<size_t>(chunk) * static_cast<size_t>(source_->channelCount) *
                     sizeof(float);
        info->flags = 0;
        return Event::Buffer;
    }

    PcmFormat outputFormat() const override { return format_; }

    const uint8_t* outputData(int32_t index, size_t* size) const override {
        if (source_ == nullptr || index != lastIndex_ || lastChunkFrames_ <= 0) {
            if (size != nullptr) {
                *size = 0;
            }
            return nullptr;
        }
        if (size != nullptr) {
            *size = static_cast<size_t>(lastChunkFrames_) *
                    static_cast<size_t>(source_->channelCount) * sizeof(float);
        }
        const size_t offset =
            static_cast<size_t>(lastOffsetFrames_) * static_cast<size_t>(source_->channelCount);
        return reinterpret_cast<const uint8_t*>(source_->samples.data() + offset);
    }

    void releaseOutputBuffer(int32_t index) override {
        if (index == lastIndex_) {
            cursorFrames_ += lastChunkFrames_;
            lastChunkFrames_ = 0;
            lastIndex_ = -1;
        }
    }

private:
    FakePcmSource* source_ = nullptr;
    PcmFormat format_;
    int64_t cursorFrames_ = 0;
    int64_t lastOffsetFrames_ = 0;
    int32_t lastChunkFrames_ = 0;
    int32_t lastIndex_ = -1;
    int32_t indexCounter_ = 0;
    bool emitFormat_ = true;
    bool emitEos_ = false;
    bool inputEos_ = false;
};

}  // namespace fakeimpl

void registerSource(const std::string& path, FakePcmSource source) {
    fakeimpl::Registry& reg = fakeimpl::registry();
    std::lock_guard<std::mutex> lock(reg.mutex);
    reg.sources[path] = std::move(source);
}

void clearSources() {
    fakeimpl::Registry& reg = fakeimpl::registry();
    std::lock_guard<std::mutex> lock(reg.mutex);
    reg.sources.clear();
}

bool hasSource(const std::string& path) {
    return fakeimpl::findSource(path) != nullptr;
}

}  // namespace karaoke::media::fake

namespace karaoke::media {

std::unique_ptr<Extractor> open_extractor(const char* path, std::string* error) {
    if (path == nullptr || path[0] == '\0') {
        if (error != nullptr) {
            *error = "empty path";
        }
        return nullptr;
    }
    const fake::fakeimpl::OpusHeader header = fake::fakeimpl::parseOpusHead(path);
    std::FILE* file = std::fopen(path, "rb");
    if (file == nullptr) {
        if (error != nullptr) {
            *error = "file not found: " + std::string(path);
        }
        return nullptr;
    }
    std::fclose(file);
    if (!header.found) {
        if (error != nullptr) {
            *error = "no OpusHead in container: " + std::string(path);
        }
        return nullptr;
    }
    fake::FakePcmSource* source = fake::fakeimpl::findSource(path);
    TrackInfo info;
    info.hasAudio = true;
    info.sampleRate = source != nullptr
                          ? source->sampleRate
                          : (header.inputSampleRate > 0 ? header.inputSampleRate : 48000);
    info.channelCount = source != nullptr ? source->channelCount : header.channels;
    if (source != nullptr && source->channelCount > 0) {
        info.durationUs = static_cast<int64_t>(source->samples.size()) * 1000000 /
                          (static_cast<int64_t>(source->channelCount) * 48000);
    }
    return std::make_unique<fake::fakeimpl::FakeExtractor>(path, info);
}

std::unique_ptr<Codec> create_decoder_codec(const char* mime) {
    if (mime == nullptr || std::strcmp(mime, "audio/opus") != 0) {
        return nullptr;
    }
    return std::make_unique<fake::fakeimpl::FakeCodec>();
}

}  // namespace karaoke::media
