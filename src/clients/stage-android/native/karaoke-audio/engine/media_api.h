/*
 * media_api.h - tiny facade over NDK AMediaExtractor/AMediaCodec.
 *
 * decoder_amedia.cpp is compiled unchanged for both build flavors: on Android
 * the facade is media_ndk.cpp (real NDK calls), on desktop it is
 * media_fake.cpp (a state machine that serves PCM decoded by ffmpeg at test
 * time).  Keeping the facade this small makes it obvious that no compressed
 * audio ever reaches the mixer callback.
 */
#ifndef KARAOKE_AUDIO_MEDIA_API_H
#define KARAOKE_AUDIO_MEDIA_API_H

#include <cstddef>
#include <cstdint>
#include <memory>
#include <string>

namespace karaoke::media {

constexpr int32_t kPcmEncodingInt16 = 2;
constexpr int32_t kPcmEncodingFloat = 4;

constexpr uint32_t kBufferFlagCodecConfig = 1;
constexpr uint32_t kBufferFlagEndOfStream = 4;

struct PcmFormat {
    int32_t sampleRate = 0;
    int32_t channelCount = 0;
    int32_t encoding = 0;  // kPcmEncodingFloat or kPcmEncodingInt16
};

struct TrackInfo {
    int64_t durationUs = 0;
    int32_t sampleRate = 0;
    int32_t channelCount = 0;
    bool hasAudio = false;
};

class Extractor {
public:
    virtual ~Extractor() = default;

    virtual const char* path() const = 0;
    virtual TrackInfo trackInfo() const = 0;

    /* Platform track format (AMediaFormat* on Android, nullptr for fakes).
     * Only the platform codec implementation reads this. */
    virtual const void* nativeFormat() const = 0;

    virtual bool selectAudioTrack() = 0;

    /* Advances to the next compressed sample. */
    virtual bool readSample() = 0;
    virtual const uint8_t* sampleData() const = 0;
    virtual size_t sampleSize() const = 0;
    virtual int64_t sampleTimeUs() const = 0;
    virtual bool seekTo(int64_t timeUs) = 0;
};

class Codec {
public:
    enum class Event { Buffer, FormatChanged, TryAgain, EndOfStream, Error };

    struct BufferInfo {
        int32_t index = -1;
        int64_t timeUs = 0;
        size_t offset = 0;  /* byte offset of valid data inside the buffer */
        size_t size = 0;    /* valid bytes, not the buffer capacity */
        uint32_t flags = 0;
    };

    virtual ~Codec() = default;

    virtual bool configure(Extractor& extractor) = 0;
    virtual bool start() = 0;
    virtual void stop() = 0;

    virtual int32_t dequeueInputBuffer(int64_t timeoutUs) = 0;
    virtual bool queueInputBuffer(int32_t index, const uint8_t* data, size_t size,
                                  int64_t timeUs, uint32_t flags) = 0;

    virtual Event dequeueOutputBuffer(BufferInfo* info, int64_t timeoutUs) = 0;
    virtual PcmFormat outputFormat() const = 0;
    virtual const uint8_t* outputData(int32_t index, size_t* size) const = 0;
    virtual void releaseOutputBuffer(int32_t index) = 0;
};

std::unique_ptr<Extractor> open_extractor(const char* path, std::string* error);
std::unique_ptr<Codec> create_decoder_codec(const char* mime);

}  // namespace karaoke::media

#endif  // KARAOKE_AUDIO_MEDIA_API_H
