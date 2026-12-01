/*
 * decoder_amedia.h - Opus stem decoder feeding a caller-owned 48 kHz float
 * stereo ring.
 *
 * One instance per stem.  Decoding happens on a dedicated control-plane
 * thread; the audio callback only pops from the ring it owns.  Opus via
 * MediaCodec is Android 10+, and the target device runs Android 12+.
 */
#ifndef KARAOKE_AUDIO_DECODER_AMEDIA_H
#define KARAOKE_AUDIO_DECODER_AMEDIA_H

#include <cstdint>
#include <memory>
#include <string>

#include "spsc_ring.h"

namespace karaoke::audio {

class MediaDecoder {
public:
    virtual ~MediaDecoder() = default;

    /* Starts the decode thread and fills `ring` (interleaved stereo, reset on
     * open).  Returns false and fills *error when the container/codec cannot
     * be opened.  offsetMs seeks before playback. */
    virtual bool open(const char* path, double offsetMs, FloatRing& ring,
                      std::string* error) = 0;
    virtual void close() = 0;

    virtual bool isOpen() const = 0;
    virtual int32_t sampleRate() const = 0;
    virtual int32_t channelCount() const = 0;

    /* True once the codec reached EOS (buffered audio may still be in ring). */
    virtual bool finished() const = 0;
    virtual bool waitForCompletion(int timeoutMs) = 0;
};

std::unique_ptr<MediaDecoder> create_amedia_decoder(int32_t sampleRate = 48000);

}  // namespace karaoke::audio

#endif  // KARAOKE_AUDIO_DECODER_AMEDIA_H
