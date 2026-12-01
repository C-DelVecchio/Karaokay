#include "schroeder.h"

namespace karaoke::audio {
namespace {

/* Flushes subnormal tails so long silent runs cannot trigger denormal stalls
 * and never produce NaN/Inf. */
inline float flushDenormal(float value) noexcept {
    return (value > -1e-15f && value < 1e-15f) ? 0.0f : value;
}

}  // namespace

SchroederReverb::SchroederReverb() { reset(); }

void SchroederReverb::reset() noexcept {
    for (int i = 0; i < kCombCount; ++i) {
        Comb& left = combsLeft_[i];
        Comb& right = combsRight_[i];
        left.delay = kCombDelays[i] - kStereoSpread;
        right.delay = kCombDelays[i] + kStereoSpread;
        left.index = 0;
        right.index = 0;
        left.store = 0.0f;
        right.store = 0.0f;
        for (int j = 0; j < kMaxCombDelay; ++j) {
            left.buffer[j] = 0.0f;
            right.buffer[j] = 0.0f;
        }
    }
    for (int i = 0; i < kAllpassCount; ++i) {
        Allpass& left = allpassLeft_[i];
        Allpass& right = allpassRight_[i];
        left.delay = kAllpassDelays[i];
        right.delay = kAllpassDelays[i];
        left.index = 0;
        right.index = 0;
        for (int j = 0; j < kMaxAllpassDelay; ++j) {
            left.buffer[j] = 0.0f;
            right.buffer[j] = 0.0f;
        }
    }
}

float SchroederReverb::processComb(Comb& comb, float input) noexcept {
    const float delayed = comb.buffer[comb.index];
    comb.store = flushDenormal(delayed * (1.0f - kCombDamping) + comb.store * kCombDamping);
    comb.buffer[comb.index] = flushDenormal(input + comb.store * kCombFeedback);
    if (++comb.index >= comb.delay) {
        comb.index = 0;
    }
    return delayed;
}

float SchroederReverb::processAllpass(Allpass& allpass, float input) noexcept {
    const float buffered = allpass.buffer[allpass.index];
    allpass.buffer[allpass.index] = flushDenormal(input + buffered * kAllpassGain);
    if (++allpass.index >= allpass.delay) {
        allpass.index = 0;
    }
    return flushDenormal(buffered - input);
}

void SchroederReverb::process(float micSample, float* outLeft, float* outRight) noexcept {
    const float input = micSample * kFreeverbInputGain;
    float sumLeft = 0.0f;
    float sumRight = 0.0f;
    for (int i = 0; i < kCombCount; ++i) {
        sumLeft += processComb(combsLeft_[i], input);
        sumRight += processComb(combsRight_[i], input);
    }
    for (int i = 0; i < kAllpassCount; ++i) {
        sumLeft = processAllpass(allpassLeft_[i], sumLeft);
        sumRight = processAllpass(allpassRight_[i], sumRight);
    }
    if (outLeft != nullptr) {
        *outLeft = flushDenormal(sumLeft);
    }
    if (outRight != nullptr) {
        *outRight = flushDenormal(sumRight);
    }
}

void SchroederReverb::processBlock(const float* monoMic, float* interleavedStereo,
                                   int32_t frames) noexcept {
    if (interleavedStereo == nullptr) {
        return;
    }
    for (int32_t i = 0; i < frames; ++i) {
        const float sample = monoMic != nullptr ? monoMic[i] : 0.0f;
        process(sample, &interleavedStereo[static_cast<size_t>(i) * 2],
                &interleavedStereo[static_cast<size_t>(i) * 2 + 1]);
    }
}

}  // namespace karaoke::audio
