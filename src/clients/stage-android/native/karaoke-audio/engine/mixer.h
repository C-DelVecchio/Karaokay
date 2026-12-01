/*
 * mixer.h - allocation-free 3-bus mixer with the reverb-primary mic routing.
 *
 *   out[t] = musicGain * music[t] + guideGain * guide[t]
 *          + micGain * (dryMicGain * mic[t] + reverbWet * schroeder(mic[t]))
 *
 * music/guide are interleaved stereo (48 kHz float); mic is mono.  For YouTube
 * songs the engine fills the music pointer from the ExoPlayer SPSC ring and
 * passes guide = nullptr, which is how "the ring replaces both buses" is
 * expressed here.  dryMicGain defaults to 0.0 (slapback prevention on HDMI).
 */
#ifndef KARAOKE_AUDIO_MIXER_H
#define KARAOKE_AUDIO_MIXER_H

#include <cstdint>

#include "schroeder.h"

namespace karaoke::audio {

struct Gains {
    float music = 1.0f;
    float guide = 1.0f;
    float mic = 1.0f;
    float dry = 0.0f;
    float wet = 0.25f;
};

class Mixer {
public:
    Mixer() = default;

    void reset() noexcept;

    /* All bus pointers are optional (nullptr = silent bus).  outStereo is
     * interleaved L/R and must hold frames * 2 floats. */
    void process(const float* musicStereo, const float* guideStereo, const float* micMono,
                 int32_t frames, const Gains& gains, float* outStereo) noexcept;

private:
    SchroederReverb reverb_;
};

}  // namespace karaoke::audio

#endif  // KARAOKE_AUDIO_MIXER_H
