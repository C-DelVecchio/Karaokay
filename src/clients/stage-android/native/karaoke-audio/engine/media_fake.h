/*
 * media_fake.h - test-only MediaCodec/MediaExtractor harness registration.
 *
 * The fake layer never invents audio: tests decode the committed Opus stems
 * with ffmpeg at test time and register the resulting 48 kHz float PCM here.
 * The fake extractor still opens and parses the real container (OpusHead) so
 * the demux plumbing in decoder_amedia.cpp is genuinely exercised.
 */
#ifndef KARAOKE_AUDIO_MEDIA_FAKE_H
#define KARAOKE_AUDIO_MEDIA_FAKE_H

#include <cstdint>
#include <string>
#include <vector>

namespace karaoke::media::fake {

struct FakePcmSource {
    std::vector<float> samples;  // interleaved float at sampleRate
    int32_t sampleRate = 48000;
    int32_t channelCount = 2;
};

/* Registers the reference decode for the container whose path is given. */
void registerSource(const std::string& path, FakePcmSource source);
void clearSources();
bool hasSource(const std::string& path);

}  // namespace karaoke::media::fake

#endif  // KARAOKE_AUDIO_MEDIA_FAKE_H
