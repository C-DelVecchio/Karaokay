/*
 * mixer_tests.cpp - per-bus reference mix and routing guarantees.
 *
 * Covers the spec formula within 1e-6 against an independent reference mix,
 * the dryMicGain = 0 default (vocals only through the reverb bus), the
 * music/guide bus path through the engine, and the YouTube PCM ring replacing
 * both stem buses.
 */
#include <gtest/gtest.h>

#include <cmath>
#include <cstddef>
#include <cstdint>
#include <memory>
#include <vector>

#include "mixer.h"
#include "oboe_engine.h"
#include "reference_dsp.h"
#include "stream_fake.h"

using karaoke::audio::Engine;
using karaoke::audio::FakeStreamFactory;
using karaoke::audio::Gains;
using karaoke::audio::Mixer;
using karaoke::audio::SourceKind;
using karaoke::test::ReferenceReverb;
using karaoke::test::referenceMix;

namespace {

/* Longer than the shortest comb delay (1116 - 11) so the reverb tail is real
 * within the block, not just an empty delay line. */
constexpr int32_t kFrames = 4096;

std::vector<float> makeSignal(size_t samples, uint32_t seed, float amplitude) {
    std::vector<float> values(samples);
    uint32_t state = seed;
    for (size_t i = 0; i < samples; ++i) {
        state = state * 1664525u + 1013904223u;
        values[i] = amplitude * (static_cast<float>(state >> 8) / 8388608.0f - 1.0f);
    }
    return values;
}

}  // namespace

TEST(Mixer, MatchesReferenceMixWithinTolerance) {
    const std::vector<float> music = makeSignal(kFrames * 2, 1u, 0.4f);
    const std::vector<float> guide = makeSignal(kFrames * 2, 2u, 0.25f);
    const std::vector<float> mic = makeSignal(kFrames, 3u, 0.6f);

    Gains gains;
    gains.music = 0.8f;
    gains.guide = 0.35f;
    gains.mic = 0.9f;
    gains.dry = 0.0f;  // spec default: no dry mic on HDMI
    gains.wet = 0.25f;

    std::vector<float> out(kFrames * 2);
    std::vector<float> reference(kFrames * 2);

    Mixer mixer;
    mixer.process(music.data(), guide.data(), mic.data(), kFrames, gains, out.data());

    ReferenceReverb reverb;
    referenceMix(music.data(), guide.data(), mic.data(), kFrames, gains, reverb,
                 reference.data());

    for (size_t i = 0; i < out.size(); ++i) {
        ASSERT_NEAR(out[i], reference[i], 1e-6) << "sample " << i;
    }
}

TEST(Mixer, DryMicGainZeroSilencesDirectMicPath) {
    const std::vector<float> music = makeSignal(kFrames * 2, 4u, 0.5f);
    const std::vector<float> guide = makeSignal(kFrames * 2, 5u, 0.3f);
    const std::vector<float> mic = makeSignal(kFrames, 6u, 0.9f);

    Gains gains;
    gains.music = 0.7f;
    gains.guide = 0.2f;
    gains.mic = 1.0f;
    gains.dry = 0.0f;
    gains.wet = 0.0f;  // reverb muted too: no mic path may reach the output

    std::vector<float> out(kFrames * 2);
    Mixer mixer;
    mixer.process(music.data(), guide.data(), mic.data(), kFrames, gains, out.data());

    for (int32_t i = 0; i < kFrames; ++i) {
        const float expectedLeft =
            gains.music * music[static_cast<size_t>(i) * 2] +
            gains.guide * guide[static_cast<size_t>(i) * 2];
        const float expectedRight =
            gains.music * music[static_cast<size_t>(i) * 2 + 1] +
            gains.guide * guide[static_cast<size_t>(i) * 2 + 1];
        ASSERT_NEAR(out[static_cast<size_t>(i) * 2], expectedLeft, 1e-9);
        ASSERT_NEAR(out[static_cast<size_t>(i) * 2 + 1], expectedRight, 1e-9);
    }
}

TEST(Mixer, VocalIsAudibleOnlyThroughReverbBusWithDryZero) {
    const std::vector<float> mic = makeSignal(kFrames, 7u, 0.8f);
    Gains gains;
    gains.music = 0.0f;
    gains.guide = 0.0f;
    gains.mic = 1.0f;
    gains.dry = 0.0f;
    gains.wet = 0.25f;

    std::vector<float> out(kFrames * 2);
    Mixer mixer;
    mixer.process(nullptr, nullptr, mic.data(), kFrames, gains, out.data());

    double energy = 0.0;
    for (float value : out) {
        energy += static_cast<double>(value) * value;
    }
    EXPECT_GT(energy, 0.0);

    /* Same signal through the reference reverb, with the dry path forced off. */
    std::vector<float> reference(kFrames * 2);
    ReferenceReverb reverb;
    referenceMix(nullptr, nullptr, mic.data(), kFrames, gains, reverb, reference.data());
    for (size_t i = 0; i < out.size(); ++i) {
        ASSERT_NEAR(out[i], reference[i], 1e-6) << "sample " << i;
    }
}

TEST(Mixer, DryMicGainIsAStageToggle) {
    const std::vector<float> mic = makeSignal(kFrames, 8u, 0.5f);
    Gains gains;
    gains.music = 0.0f;
    gains.guide = 0.0f;
    gains.mic = 1.0f;
    gains.dry = 1.0f;
    gains.wet = 0.0f;

    std::vector<float> out(kFrames * 2);
    Mixer mixer;
    mixer.process(nullptr, nullptr, mic.data(), kFrames, gains, out.data());
    for (int32_t i = 0; i < kFrames; ++i) {
        ASSERT_NEAR(out[static_cast<size_t>(i) * 2], mic[static_cast<size_t>(i)], 1e-7);
        ASSERT_NEAR(out[static_cast<size_t>(i) * 2 + 1], mic[static_cast<size_t>(i)], 1e-7);
    }
}

TEST(Mixer, StemBusesFlowThroughEngine) {
    auto factory = std::make_unique<FakeStreamFactory>();
    Engine engine(std::move(factory));
    ASSERT_TRUE(engine.start());
    engine.setSource(SourceKind::Stems);
    engine.setGains(0.75f, 0.5f, 1.0f, 0.0f, 0.25f);

    constexpr int32_t frames = 96;
    std::vector<float> music = makeSignal(static_cast<size_t>(frames) * 2, 9u, 0.4f);
    std::vector<float> guide = makeSignal(static_cast<size_t>(frames) * 2, 10u, 0.2f);
    engine.musicRing().push(music.data(), music.size());
    engine.guideRing().push(guide.data(), guide.size());

    float out[frames * 2] = {};
    engine.onOutput(out, frames);

    for (size_t i = 0; i < music.size(); ++i) {
        const float expected = 0.75f * music[i] + 0.5f * guide[i];
        ASSERT_NEAR(out[i], expected, 1e-6) << "sample " << i;
    }
}

TEST(Mixer, YoutubeRingReplacesBothStemBuses) {
    auto factory = std::make_unique<FakeStreamFactory>();
    Engine engine(std::move(factory));
    ASSERT_TRUE(engine.start());
    engine.setSource(SourceKind::YouTube);
    engine.setGains(0.5f, 0.25f, 1.0f, 0.0f, 0.25f);

    constexpr int32_t frames = 128;
    std::vector<float> pcm = makeSignal(static_cast<size_t>(frames) * 2, 11u, 0.3f);
    ASSERT_EQ(engine.pushYoutubePcm(pcm.data(), frames, 2), static_cast<size_t>(frames));

    /* Stale guide audio must be ignored while YouTube is the source. */
    std::vector<float> guide = makeSignal(static_cast<size_t>(frames) * 2, 12u, 0.9f);
    engine.guideRing().push(guide.data(), guide.size());

    float out[frames * 2] = {};
    engine.onOutput(out, frames);

    for (size_t i = 0; i < pcm.size(); ++i) {
        ASSERT_NEAR(out[i], 0.5f * pcm[i], 1e-6) << "sample " << i;
    }
    EXPECT_NEAR(engine.positionMs(), 128.0 * 1000.0 / 48000.0, 1e-6);
}

TEST(Mixer, YoutubePushDownmixesMonoToStereo) {
    auto factory = std::make_unique<FakeStreamFactory>();
    Engine engine(std::move(factory));
    ASSERT_TRUE(engine.start());
    engine.setSource(SourceKind::YouTube);
    engine.setGains(1.0f, 1.0f, 1.0f, 0.0f, 0.25f);

    std::vector<float> mono = makeSignal(64, 13u, 0.2f);
    ASSERT_EQ(engine.pushYoutubePcm(mono.data(), 64, 1), 64u);

    float out[128] = {};
    engine.onOutput(out, 64);
    for (int32_t i = 0; i < 64; ++i) {
        ASSERT_NEAR(out[static_cast<size_t>(i) * 2], mono[static_cast<size_t>(i)], 1e-6);
        ASSERT_NEAR(out[static_cast<size_t>(i) * 2 + 1], mono[static_cast<size_t>(i)], 1e-6);
    }
}
