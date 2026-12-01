#include "mixer.h"

#include <cstddef>

namespace karaoke::audio {

void Mixer::reset() noexcept { reverb_.reset(); }

void Mixer::process(const float* musicStereo, const float* guideStereo, const float* micMono,
                    int32_t frames, const Gains& gains, float* outStereo) noexcept {
    if (outStereo == nullptr || frames <= 0) {
        return;
    }
    for (int32_t i = 0; i < frames; ++i) {
        const size_t stereoIndex = static_cast<size_t>(i) * 2;
        const float micSample = micMono != nullptr ? micMono[i] : 0.0f;

        float wetLeft = 0.0f;
        float wetRight = 0.0f;
        reverb_.process(micSample, &wetLeft, &wetRight);

        const float musicLeft = musicStereo != nullptr ? musicStereo[stereoIndex] : 0.0f;
        const float musicRight = musicStereo != nullptr ? musicStereo[stereoIndex + 1] : 0.0f;
        const float guideLeft = guideStereo != nullptr ? guideStereo[stereoIndex] : 0.0f;
        const float guideRight = guideStereo != nullptr ? guideStereo[stereoIndex + 1] : 0.0f;

        const float micDry = gains.mic * gains.dry * micSample;
        const float micWetLeft = gains.mic * gains.wet * wetLeft;
        const float micWetRight = gains.mic * gains.wet * wetRight;

        outStereo[stereoIndex] = gains.music * musicLeft + gains.guide * guideLeft + micDry + micWetLeft;
        outStereo[stereoIndex + 1] =
            gains.music * musicRight + gains.guide * guideRight + micDry + micWetRight;
    }
}

}  // namespace karaoke::audio
