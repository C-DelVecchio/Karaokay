/*
 * schroeder.h - Freeverb-class stereo reverb for the mic bus.
 *
 * Parameters are fixed by ARCHITECTURE.md 6.2 at 48 kHz: 8 parallel combs with
 * delays 1557..1116, feedback 0.84, damping 0.2; 4 serial allpasses 225/556/
 * 441/341 with gain 0.5.  The right channel offsets every comb delay by +11
 * samples, the left by -11, giving two decorrelated runs from the same mono
 * feed.  All delay memory lives in the instance (preallocated at construction);
 * process() never allocates, locks or branches on heap state.
 */
#ifndef KARAOKE_AUDIO_SCHROEDER_H
#define KARAOKE_AUDIO_SCHROEDER_H

#include <cstddef>
#include <cstdint>

namespace karaoke::audio {

inline constexpr int kCombCount = 8;
inline constexpr int kAllpassCount = 4;
inline constexpr int kStereoSpread = 11;

inline constexpr int kCombDelays[kCombCount] = {1557, 1617, 1491, 1422,
                                                1277, 1356, 1188, 1116};
inline constexpr int kAllpassDelays[kAllpassCount] = {225, 556, 441, 341};

inline constexpr float kCombFeedback = 0.84f;
inline constexpr float kCombDamping = 0.2f;
inline constexpr float kAllpassGain = 0.5f;
/* Freeverb's input scaling; keeps the 8-comb bank at unity-ish gain so the
 * mixer's reverbWet (default 0.25) is the only level control. */
inline constexpr float kFreeverbInputGain = 0.015f;

class SchroederReverb {
public:
    SchroederReverb();
    ~SchroederReverb() = default;

    SchroederReverb(const SchroederReverb&) = delete;
    SchroederReverb& operator=(const SchroederReverb&) = delete;

    void reset() noexcept;

    /* One mono sample in, decorrelated stereo wet pair out. */
    void process(float micSample, float* outLeft, float* outRight) noexcept;

    /* Block form: interleaved stereo wet output. */
    void processBlock(const float* monoMic, float* interleavedStereo, int32_t frames) noexcept;

private:
    static constexpr int kMaxCombDelay = kCombDelays[1] + kStereoSpread;
    static constexpr int kMaxAllpassDelay = kAllpassDelays[1];

    struct Comb {
        float buffer[kMaxCombDelay] = {};
        int32_t delay = 0;
        int32_t index = 0;
        float store = 0.0f;
    };

    struct Allpass {
        float buffer[kMaxAllpassDelay] = {};
        int32_t delay = 0;
        int32_t index = 0;
    };

    float processComb(Comb& comb, float input) noexcept;
    float processAllpass(Allpass& allpass, float input) noexcept;

    Comb combsLeft_[kCombCount];
    Comb combsRight_[kCombCount];
    Allpass allpassLeft_[kAllpassCount];
    Allpass allpassRight_[kAllpassCount];
};

}  // namespace karaoke::audio

#endif  // KARAOKE_AUDIO_SCHROEDER_H
