/*
 * reverb_tests.cpp - Freeverb-class parameter and impulse-response checks.
 *
 * The analytic reference below is an independent implementation of the comb /
 * allpass network described in ARCHITECTURE.md 6.2.  Tests pin the impulse
 * response, decay, damping, +/-11-sample stereo decorrelation, and stability
 * (no NaN / Inf / denormal blow-up) over long runs.
 */
#include <gtest/gtest.h>

#include <algorithm>
#include <cmath>
#include <cstddef>
#include <cstdint>
#include <limits>
#include <vector>

#include "reference_dsp.h"
#include "schroeder.h"

using karaoke::audio::kAllpassCount;
using karaoke::audio::kAllpassDelays;
using karaoke::audio::kAllpassGain;
using karaoke::audio::kCombCount;
using karaoke::audio::kCombDamping;
using karaoke::audio::kCombDelays;
using karaoke::audio::kCombFeedback;
using karaoke::audio::kFreeverbInputGain;
using karaoke::audio::kStereoSpread;
using karaoke::audio::SchroederReverb;
using karaoke::test::ReferenceReverb;

namespace {

constexpr int32_t kSampleRate = 48000;

}  // namespace

TEST(SchroederReverb, ParametersMatchArchitecture) {
    EXPECT_EQ(kCombCount, 8);
    EXPECT_EQ(kAllpassCount, 4);
    EXPECT_EQ(kCombDelays[0], 1557);
    EXPECT_EQ(kCombDelays[1], 1617);
    EXPECT_EQ(kCombDelays[7], 1116);
    EXPECT_EQ(kAllpassDelays[0], 225);
    EXPECT_EQ(kAllpassDelays[1], 556);
    EXPECT_EQ(kAllpassDelays[2], 441);
    EXPECT_EQ(kAllpassDelays[3], 341);
    EXPECT_FLOAT_EQ(kCombFeedback, 0.84f);
    EXPECT_FLOAT_EQ(kCombDamping, 0.2f);
    EXPECT_FLOAT_EQ(kAllpassGain, 0.5f);
    EXPECT_FLOAT_EQ(kFreeverbInputGain, 0.015f);
    EXPECT_EQ(kStereoSpread, 11);
}

TEST(SchroederReverb, ImpulseResponseMatchesReference) {
    SchroederReverb reverb;
    ReferenceReverb reference;

    const int32_t samples = kSampleRate;  // one second is plenty to catch drift
    double maxDifference = 0.0;
    for (int32_t i = 0; i < samples; ++i) {
        const float input = i == 0 ? 1.0f : 0.0f;
        float left = 0.0f;
        float right = 0.0f;
        float referenceLeft = 0.0f;
        float referenceRight = 0.0f;
        reverb.process(input, &left, &right);
        reference.process(input, &referenceLeft, &referenceRight);
        maxDifference = std::max(maxDifference, std::fabs(static_cast<double>(left) - referenceLeft));
        maxDifference =
            std::max(maxDifference, std::fabs(static_cast<double>(right) - referenceRight));
    }
    EXPECT_LT(maxDifference, 1e-6);
}

TEST(SchroederReverb, ImpulseDecaysAndDamps) {
    SchroederReverb reverb;
    std::vector<float> left(static_cast<size_t>(kSampleRate) * 2, 0.0f);
    std::vector<float> right(left.size(), 0.0f);
    for (int32_t i = 0; i < kSampleRate * 2; ++i) {
        const float input = i == 0 ? 1.0f : 0.0f;
        reverb.process(input, &left[static_cast<size_t>(i)], &right[static_cast<size_t>(i)]);
    }

    auto rms = [](const std::vector<float>& data, int32_t from, int32_t to) {
        double energy = 0.0;
        for (int32_t i = from; i < to; ++i) {
            energy += static_cast<double>(data[static_cast<size_t>(i)]) *
                      data[static_cast<size_t>(i)];
        }
        return std::sqrt(energy / static_cast<double>(to - from));
    };

    /* Early tail (50-100 ms) versus 1.0-1.1 s: damping + feedback must decay. */
    const double early = rms(left, kSampleRate / 20, kSampleRate / 10);
    const double late = rms(left, kSampleRate, kSampleRate + kSampleRate / 10);
    ASSERT_GT(early, 0.0);
    EXPECT_LT(late, early * 0.25);
    EXPECT_GT(late, 0.0);
}

TEST(SchroederReverb, StereoRunsAreDecorrelated) {
    SchroederReverb reverb;
    double maxDifference = 0.0;
    double energy = 0.0;
    for (int32_t i = 0; i < kSampleRate / 2; ++i) {
        const float input = i == 0 ? 1.0f : 0.0f;
        float left = 0.0f;
        float right = 0.0f;
        reverb.process(input, &left, &right);
        maxDifference = std::max(maxDifference, std::fabs(static_cast<double>(left) - right));
        energy += static_cast<double>(left) * left + static_cast<double>(right) * right;
    }
    EXPECT_GT(energy, 0.0);
    EXPECT_GT(maxDifference, 1e-4);
}

TEST(SchroederReverb, LongRunStaysFiniteAndFlushesDenormals) {
    SchroederReverb reverb;
    uint32_t state = 0x12345678u;
    bool allFinite = true;
    bool allBounded = true;
    bool allNormal = true;
    for (int32_t i = 0; i < kSampleRate * 10; ++i) {
        state = state * 1664525u + 1013904223u;
        const float input = (static_cast<float>(state >> 8) / 8388608.0f - 1.0f) * 0.5f;
        float left = 0.0f;
        float right = 0.0f;
        reverb.process(input, &left, &right);
        for (float value : {left, right}) {
            if (!std::isfinite(value)) {
                allFinite = false;
            }
            if (std::fabs(value) > 4.0f) {
                allBounded = false;
            }
            const float magnitude = std::fabs(value);
            if (magnitude != 0.0f && magnitude < 1e-15f) {
                allNormal = false;
            }
        }
    }
    EXPECT_TRUE(allFinite);
    EXPECT_TRUE(allBounded);
    EXPECT_TRUE(allNormal) << "denormal tails must be flushed";
}

TEST(SchroederReverb, SilenceTailReturnsToZero) {
    SchroederReverb reverb;
    reverb.process(1.0f, nullptr, nullptr);
    float left = 1.0f;
    float right = 1.0f;
    for (int32_t i = 0; i < kSampleRate * 10; ++i) {
        reverb.process(0.0f, &left, &right);
    }
    EXPECT_FLOAT_EQ(left, 0.0f);
    EXPECT_FLOAT_EQ(right, 0.0f);
}

TEST(SchroederReverb, ResetClearsTail) {
    SchroederReverb reverb;
    for (int32_t i = 0; i < 1000; ++i) {
        reverb.process(1.0f, nullptr, nullptr);
    }
    reverb.reset();
    float left = 1.0f;
    float right = 1.0f;
    reverb.process(0.0f, &left, &right);
    EXPECT_FLOAT_EQ(left, 0.0f);
    EXPECT_FLOAT_EQ(right, 0.0f);
}
