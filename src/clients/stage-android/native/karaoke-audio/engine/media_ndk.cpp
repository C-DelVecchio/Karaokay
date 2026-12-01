/*
 * media_ndk.cpp - real AMediaExtractor + AMediaCodec implementation of the
 * media facade (Android/NDK flavor only).
 *
 * Opus is decoded through MediaCodec into 48 kHz PCM; the codec may hand back
 * 16-bit or float PCM depending on the device, and decoder_amedia.cpp handles
 * both encodings.  This file is not part of the desktop gtest build; the NDK
 * cross-compile lane (Phase B CI) verifies it with the real NDK headers.
 */
#include "media_api.h"

#if defined(__ANDROID__)

#include <media/NdkMediaCodec.h>
#include <media/NdkMediaExtractor.h>
#include <media/NdkMediaFormat.h>

#include <algorithm>
#include <cstring>
#include <utility>
#include <vector>

namespace karaoke::media {
namespace {

constexpr size_t kSampleCapacity = 256 * 1024;

class NdkExtractor final : public Extractor {
public:
    ~NdkExtractor() override {
        if (format_ != nullptr) {
            AMediaFormat_delete(format_);
        }
        if (extractor_ != nullptr) {
            AMediaExtractor_delete(extractor_);
        }
    }

    bool init(const char* path, std::string* error) {
        path_ = path;
        extractor_ = AMediaExtractor_new();
        if (extractor_ == nullptr) {
            if (error != nullptr) {
                *error = "AMediaExtractor_new failed";
            }
            return false;
        }
        if (AMediaExtractor_setDataSource(extractor_, path) != AMEDIA_OK) {
            if (error != nullptr) {
                *error = "AMediaExtractor_setDataSource failed";
            }
            return false;
        }
        const size_t trackCount = AMediaExtractor_getTrackCount(extractor_);
        for (size_t i = 0; i < trackCount; ++i) {
            AMediaFormat* format = AMediaExtractor_getTrackFormat(extractor_, i);
            if (format == nullptr) {
                continue;
            }
            const char* mime = nullptr;
            if (AMediaFormat_getString(format, AMEDIAFORMAT_KEY_MIME, &mime) && mime != nullptr &&
                std::strcmp(mime, "audio/opus") == 0) {
                int32_t sampleRate = 0;
                int32_t channels = 0;
                int64_t duration = 0;
                AMediaFormat_getInt32(format, AMEDIAFORMAT_KEY_SAMPLE_RATE, &sampleRate);
                AMediaFormat_getInt32(format, AMEDIAFORMAT_KEY_CHANNEL_COUNT, &channels);
                AMediaFormat_getInt64(format, AMEDIAFORMAT_KEY_DURATION, &duration);
                info_.durationUs = duration;
                info_.sampleRate = sampleRate;
                info_.channelCount = channels;
                info_.hasAudio = true;
                trackIndex_ = static_cast<int32_t>(i);
                format_ = format;
                sample_.resize(kSampleCapacity);
                return true;
            }
            AMediaFormat_delete(format);
        }
        if (error != nullptr) {
            *error = "no Opus audio track";
        }
        return false;
    }

    const char* path() const override { return path_.c_str(); }
    TrackInfo trackInfo() const override { return info_; }
    const void* nativeFormat() const override { return format_; }

    bool selectAudioTrack() override {
        return format_ != nullptr && AMediaExtractor_selectTrack(extractor_, trackIndex_) == AMEDIA_OK;
    }

    bool readSample() override {
        if (extractor_ == nullptr) {
            return false;
        }
        const ssize_t size = AMediaExtractor_readSampleData(extractor_, sample_.data(), sample_.size());
        if (size < 0) {
            return false;
        }
        sampleSize_ = static_cast<size_t>(size);
        sampleTimeUs_ = AMediaExtractor_getSampleTime(extractor_);
        AMediaExtractor_advance(extractor_);
        return true;
    }

    const uint8_t* sampleData() const override { return sample_.data(); }
    size_t sampleSize() const override { return sampleSize_; }
    int64_t sampleTimeUs() const override { return sampleTimeUs_; }

    bool seekTo(int64_t timeUs) override {
        return AMediaExtractor_seekTo(extractor_, timeUs, AMEDIAEXTRACTOR_SEEK_CLOSEST_SYNC) ==
               AMEDIA_OK;
    }

private:
    AMediaExtractor* extractor_ = nullptr;
    AMediaFormat* format_ = nullptr;
    std::string path_;
    TrackInfo info_;
    std::vector<uint8_t> sample_;
    size_t sampleSize_ = 0;
    int64_t sampleTimeUs_ = 0;
    int32_t trackIndex_ = -1;
};

class NdkCodec final : public Codec {
public:
    ~NdkCodec() override {
        if (codec_ != nullptr) {
            AMediaCodec_stop(codec_);
            AMediaCodec_delete(codec_);
        }
    }

    bool configure(Extractor& extractor) override {
        const auto* format = static_cast<const AMediaFormat*>(extractor.nativeFormat());
        if (format == nullptr) {
            return false;
        }
        codec_ = AMediaCodec_createDecoderByType("audio/opus");
        if (codec_ == nullptr) {
            return false;
        }
        return AMediaCodec_configure(codec_, const_cast<AMediaFormat*>(format), nullptr, nullptr, 0) ==
               AMEDIA_OK;
    }

    bool start() override { return codec_ != nullptr && AMediaCodec_start(codec_) == AMEDIA_OK; }

    void stop() override {
        if (codec_ != nullptr) {
            AMediaCodec_stop(codec_);
        }
    }

    int32_t dequeueInputBuffer(int64_t timeoutUs) override {
        const ssize_t index = AMediaCodec_dequeueInputBuffer(codec_, timeoutUs);
        return index >= 0 ? static_cast<int32_t>(index) : -1;
    }

    bool queueInputBuffer(int32_t index, const uint8_t* data, size_t size,
                          int64_t timeUs, uint32_t flags) override {
        size_t capacity = 0;
        uint8_t* destination = AMediaCodec_getInputBuffer(codec_, static_cast<size_t>(index),
                                                          &capacity);
        if (destination == nullptr || size > capacity) {
            return false;
        }
        if (data != nullptr && size > 0) {
            std::memcpy(destination, data, size);
        }
        return AMediaCodec_queueInputBuffer(codec_, static_cast<size_t>(index), 0, size, timeUs,
                                            flags) == AMEDIA_OK;
    }

    Event dequeueOutputBuffer(BufferInfo* info, int64_t timeoutUs) override {
        AMediaCodecBufferInfo bufferInfo{};
        const ssize_t index = AMediaCodec_dequeueOutputBuffer(codec_, &bufferInfo, timeoutUs);
        if (index >= 0) {
            if (info == nullptr) {
                return Event::Error;
            }
            info->index = static_cast<int32_t>(index);
            info->timeUs = bufferInfo.presentationTimeUs;
            info->offset = static_cast<size_t>(bufferInfo.offset);
            info->size = static_cast<size_t>(bufferInfo.size);
            info->flags = bufferInfo.flags;
            lastIndex_ = info->index;
            lastOffset_ = info->offset;
            lastSize_ = info->size;
            return Event::Buffer;
        }
        if (index == AMEDIACODEC_INFO_OUTPUT_FORMAT_CHANGED) {
            refreshFormat();
            return Event::FormatChanged;
        }
        if (index == AMEDIACODEC_INFO_OUTPUT_BUFFERS_CHANGED) {
            return Event::TryAgain;
        }
        if (index == AMEDIACODEC_INFO_TRY_AGAIN_LATER) {
            return Event::TryAgain;
        }
        return Event::Error;
    }

    PcmFormat outputFormat() const override { return format_; }

    /* Returns exactly the valid range recorded by dequeueOutputBuffer:
     * AMediaCodec_getOutputBuffer exposes the buffer capacity, while the codec
     * fills [offset, offset + size) only.  Handing the full capacity to the
     * decoder would feed padding/stale bytes into the PCM ring on device. */
    const uint8_t* outputData(int32_t index, size_t* size) const override {
        if (index != lastIndex_) {
            if (size != nullptr) {
                *size = 0;
            }
            return nullptr;
        }
        size_t capacity = 0;
        uint8_t* data = AMediaCodec_getOutputBuffer(codec_, static_cast<size_t>(index), &capacity);
        if (data == nullptr || lastOffset_ > capacity) {
            if (size != nullptr) {
                *size = 0;
            }
            return nullptr;
        }
        const size_t available = capacity - lastOffset_;
        const size_t valid = lastSize_ < available ? lastSize_ : available;
        if (size != nullptr) {
            *size = valid;
        }
        return data + lastOffset_;
    }

    void releaseOutputBuffer(int32_t index) override {
        AMediaCodec_releaseOutputBuffer(codec_, static_cast<size_t>(index), false);
        if (index == lastIndex_) {
            lastIndex_ = -1;
            lastSize_ = 0;
            lastOffset_ = 0;
        }
    }

private:
    void refreshFormat() {
        AMediaFormat* format = AMediaCodec_getOutputFormat(codec_);
        if (format == nullptr) {
            return;
        }
        int32_t sampleRate = 48000;
        int32_t channels = 0;
        int32_t encoding = kPcmEncodingInt16;
        AMediaFormat_getInt32(format, AMEDIAFORMAT_KEY_SAMPLE_RATE, &sampleRate);
        AMediaFormat_getInt32(format, AMEDIAFORMAT_KEY_CHANNEL_COUNT, &channels);
        AMediaFormat_getInt32(format, AMEDIAFORMAT_KEY_PCM_ENCODING, &encoding);
        format_.sampleRate = sampleRate;
        format_.channelCount = channels;
        format_.encoding = encoding;
        AMediaFormat_delete(format);
    }

    AMediaCodec* codec_ = nullptr;
    PcmFormat format_;
    int32_t lastIndex_ = -1;
    size_t lastOffset_ = 0;
    size_t lastSize_ = 0;
};

}  // namespace

std::unique_ptr<Extractor> open_extractor(const char* path, std::string* error) {
    if (path == nullptr || path[0] == '\0') {
        if (error != nullptr) {
            *error = "empty path";
        }
        return nullptr;
    }
    auto extractor = std::make_unique<NdkExtractor>();
    if (!extractor->init(path, error)) {
        return nullptr;
    }
    return extractor;
}

std::unique_ptr<Codec> create_decoder_codec(const char* mime) {
    if (mime == nullptr || std::strcmp(mime, "audio/opus") != 0) {
        return nullptr;
    }
    return std::make_unique<NdkCodec>();
}

}  // namespace karaoke::media

#endif  // __ANDROID__
