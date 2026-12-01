/*
 * reference_dsp.h - independent reference implementations used by
 * reverb_tests and mixer_tests.
 *
 * The reference deliberately re-derives Freeverb from the parameters in
 * ARCHITECTURE.md 6.2 instead of calling engine code, so the comparison checks
 * the implementation rather than restating it through a shared helper.  It
 * intentionally reuses the constants from schroeder.h; the
 * ParametersMatchArchitecture test pins those literals against §6.2.
 */
#ifndef KARAOKE_AUDIO_TEST_REFERENCE_DSP_H
#define KARAOKE_AUDIO_TEST_REFERENCE_DSP_H

#include <cmath>
#include <cstddef>
#include <cstdint>
#include <vector>

#include "mixer.h"
#include "schroeder.h"

namespace karaoke::test {

inline float flushDenormalReference(float value) {
    return (value > -1e-15f && value < 1e-15f) ? 0.0f : value;
}

class ReferenceReverb {
public:
    ReferenceReverb() { reset(); }

    void reset() {
        for (int ch = 0; ch < 2; ++ch) {
            for (int i = 0; i < karaoke::audio::kCombCount; ++i) {
                const int delay =
                    karaoke::audio::kCombDelays[i] + (ch == 0 ? -karaoke::audio::kStereoSpread
                                                              : karaoke::audio::kStereoSpread);
                combDelay_[ch][i] = delay;
                combBuffer_[ch][i].assign(static_cast<size_t>(delay), 0.0f);
                combIndex_[ch][i] = 0;
                combStore_[ch][i] = 0.0f;
            }
            for (int i = 0; i < karaoke::audio::kAllpassCount; ++i) {
                const int delay = karaoke::audio::kAllpassDelays[i];
                allpassDelay_[ch][i] = delay;
                allpassBuffer_[ch][i].assign(static_cast<size_t>(delay), 0.0f);
                allpassIndex_[ch][i] = 0;
            }
        }
    }

    void process(float input, float* outLeft, float* outRight) {
        const float scaled = input * karaoke::audio::kFreeverbInputGain;
        float sum[2] = {0.0f, 0.0f};
        for (int ch = 0; ch < 2; ++ch) {
            for (int i = 0; i < karaoke::audio::kCombCount; ++i) {
                float& buffered = combBuffer_[ch][i][static_cast<size_t>(combIndex_[ch][i])];
                const float delayed = buffered;
                combStore_[ch][i] = flushDenormalReference(
                    delayed * (1.0f - karaoke::audio::kCombDamping) +
                    combStore_[ch][i] * karaoke::audio::kCombDamping);
                buffered = flushDenormalReference(
                    scaled + combStore_[ch][i] * karaoke::audio::kCombFeedback);
                if (++combIndex_[ch][i] >= combDelay_[ch][i]) {
                    combIndex_[ch][i] = 0;
                }
                sum[ch] += delayed;
            }
            for (int i = 0; i < karaoke::audio::kAllpassCount; ++i) {
                float& buffered = allpassBuffer_[ch][i][static_cast<size_t>(allpassIndex_[ch][i])];
                const float previous = buffered;
                buffered = flushDenormalReference(sum[ch] +
                                                  previous * karaoke::audio::kAllpassGain);
                if (++allpassIndex_[ch][i] >= allpassDelay_[ch][i]) {
                    allpassIndex_[ch][i] = 0;
                }
                sum[ch] = flushDenormalReference(previous - sum[ch]);
            }
        }
        if (outLeft != nullptr) {
            *outLeft = sum[0];
        }
        if (outRight != nullptr) {
            *outRight = sum[1];
        }
    }

private:
    int combDelay_[2][karaoke::audio::kCombCount] = {};
    std::vector<float> combBuffer_[2][karaoke::audio::kCombCount];
    int combIndex_[2][karaoke::audio::kCombCount] = {};
    float combStore_[2][karaoke::audio::kCombCount] = {};

    int allpassDelay_[2][karaoke::audio::kAllpassCount] = {};
    std::vector<float> allpassBuffer_[2][karaoke::audio::kAllpassCount];
    int allpassIndex_[2][karaoke::audio::kAllpassCount] = {};
};

inline void referenceMix(const float* music, const float* guide, const float* mic, int32_t frames,
                         const karaoke::audio::Gains& gains, ReferenceReverb& reverb,
                         float* out) {
    for (int32_t i = 0; i < frames; ++i) {
        const size_t stereoIndex = static_cast<size_t>(i) * 2;
        const float micSample = mic != nullptr ? mic[i] : 0.0f;
        float wetLeft = 0.0f;
        float wetRight = 0.0f;
        reverb.process(micSample, &wetLeft, &wetRight);

        const float musicLeft = music != nullptr ? music[stereoIndex] : 0.0f;
        const float musicRight = music != nullptr ? music[stereoIndex + 1] : 0.0f;
        const float guideLeft = guide != nullptr ? guide[stereoIndex] : 0.0f;
        const float guideRight = guide != nullptr ? guide[stereoIndex + 1] : 0.0f;

        out[stereoIndex] = gains.music * musicLeft + gains.guide * guideLeft +
                           gains.mic * gains.dry * micSample + gains.mic * gains.wet * wetLeft;
        out[stereoIndex + 1] = gains.music * musicRight + gains.guide * guideRight +
                               gains.mic * gains.dry * micSample + gains.mic * gains.wet * wetRight;
    }
}

}  // namespace karaoke::test

#endif  // KARAOKE_AUDIO_TEST_REFERENCE_DSP_H
