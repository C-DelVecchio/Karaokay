/*
 * audio_streams.h - thin duplex stream abstraction.
 *
 * oboe_engine.cpp only ever sees these interfaces, so the desktop gtest
 * harness can substitute deterministic fake streams (stream_fake.cpp) for the
 * real Oboe/AAudio implementation (stream_oboe.cpp).  Callbacks are raw
 * function pointers: setting a callback is control-plane work and must not
 * allocate a closure.
 */
#ifndef KARAOKE_AUDIO_AUDIO_STREAMS_H
#define KARAOKE_AUDIO_AUDIO_STREAMS_H

#include <cstdint>
#include <memory>

namespace karaoke::audio {

enum class StreamDirection { Input, Output };

struct StreamConfig {
    int32_t sampleRate = 48000;
    int32_t channelCount = 2;
    int32_t framesPerBurst = 192;
    bool lowLatency = true;
    bool exclusivePreferred = true;
    bool usageGameMusic = false;
};

using OutputCallback = void (*)(void* context, float* interleavedStereo, int32_t frames);
using InputCallback = void (*)(void* context, const float* mono, int32_t frames);

/* Result of the §6.2 post-open getTimestamp() capability probe.  Oboe's
 * getFramesWritten()/getFramesRead() counters are always available (they
 * return -1 only on an API error), so no separate availability flag exists:
 * framePosition falls back to the counter whenever getTimestamp() fails. */
struct StreamTimestampProbe {
    bool hardwareTimestamp = false;  /* stream->getTimestamp() returned OK */
    int64_t framePosition = 0;       /* hardware position, else frame counter */
};

class AudioStream {
public:
    virtual ~AudioStream() = default;

    virtual bool open(const StreamConfig& config) = 0;
    virtual void close() = 0;
    virtual bool start() = 0;
    virtual void stop() = 0;

    virtual int32_t framesPerBurst() const = 0;
    virtual int32_t setBufferSizeInFrames(int32_t frames) = 0;
    virtual int32_t bufferSizeInFrames() const = 0;

    virtual bool isOpen() const = 0;
    virtual bool isExclusive() const = 0;
    virtual StreamDirection direction() const = 0;

    /* Default: no timestamp support (desktop fakes). */
    virtual StreamTimestampProbe timestampProbe() const { return {}; }
};

class OutputStream : public AudioStream {
public:
    virtual void setCallback(OutputCallback callback, void* context) = 0;
};

class InputStream : public AudioStream {
public:
    virtual void setCallback(InputCallback callback, void* context) = 0;
};

class StreamFactory {
public:
    virtual ~StreamFactory() = default;
    virtual std::unique_ptr<OutputStream> createOutputStream() = 0;
    virtual std::unique_ptr<InputStream> createInputStream() = 0;
};

/* Real Oboe streams; only linked into the Android/NDK flavor. */
std::unique_ptr<StreamFactory> create_oboe_factory();

/* Deterministic simulated streams; only linked into the desktop flavor. */
std::unique_ptr<StreamFactory> create_fake_factory();

/* Picks Oboe on Android and fakes on desktop. */
std::unique_ptr<StreamFactory> create_platform_factory();

}  // namespace karaoke::audio

#endif  // KARAOKE_AUDIO_AUDIO_STREAMS_H
