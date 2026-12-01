/*
 * engine_tests.cpp - decoder lifecycle through the public Engine API.
 *
 * These tests drive the real AmediaDecoder threads against the fake media
 * harness with synthetic Ogg/Opus containers (OpusHead header + registered
 * PCM), and verify the documented load contract:
 *   - load track then guide => both decode,
 *   - load guide then track => the guide is joined/cleared and reloadable,
 *   - two sequential tracks => only the newest decode reaches the ring,
 *   - a failed load => no track, no guide, media clock reset.
 */
#include <gtest/gtest.h>

#include <chrono>
#include <cstddef>
#include <filesystem>
#include <fstream>
#include <memory>
#include <string>
#include <thread>
#include <vector>

#include "media_fake.h"
#include "oboe_engine.h"
#include "stream_fake.h"

using karaoke::audio::Engine;
using karaoke::audio::FakeStreamFactory;
using karaoke::audio::FloatRing;

namespace {

constexpr int kSourceFrames = 48000;  // one second of synthetic PCM

std::string writeContainer(const std::filesystem::path& directory, const std::string& name) {
    const std::filesystem::path path = directory / name;
    std::ofstream out(path, std::ios::binary);
    /* Minimal Ogg/Opus-shaped header: parseOpusHead reads channels at +9,
     * pre-skip at +10 and input sample rate at +12. */
    const unsigned char header[16] = {'O', 'p', 'u', 's', 'H', 'e', 'a', 'd',
                                      1,   2,   0,   0,   0x80, 0xBB, 0x00, 0x00};
    out.write(reinterpret_cast<const char*>(header), sizeof(header));
    std::vector<char> padding(4096 - static_cast<int>(sizeof(header)), 0);
    out.write(padding.data(), static_cast<std::streamsize>(padding.size()));
    return path.string();
}

karaoke::media::fake::FakePcmSource makeSource(float value) {
    karaoke::media::fake::FakePcmSource source;
    source.samples.assign(static_cast<size_t>(kSourceFrames) * 2, value);
    source.sampleRate = 48000;
    source.channelCount = 2;
    return source;
}

bool waitForFill(FloatRing& ring, size_t minimumSamples, int timeoutMs) {
    const auto deadline = std::chrono::steady_clock::now() + std::chrono::milliseconds(timeoutMs);
    while (ring.fillLevel() < minimumSamples) {
        if (std::chrono::steady_clock::now() >= deadline) {
            return false;
        }
        std::this_thread::sleep_for(std::chrono::milliseconds(1));
    }
    return true;
}

void drain(FloatRing& ring) {
    float buffer[1024];
    while (ring.pop(buffer, 1024) > 0) {
    }
}

bool popAllEqual(FloatRing& ring, float expected, size_t samples) {
    std::vector<float> buffer(samples);
    const size_t got = ring.pop(buffer.data(), buffer.size());
    if (got != samples) {
        return false;
    }
    for (size_t i = 0; i < got; ++i) {
        if (buffer[i] != expected) {
            return false;
        }
    }
    return true;
}

class EngineLifecycleTest : public ::testing::Test {
protected:
    void SetUp() override {
        directory_ = std::filesystem::temp_directory_path() / "karaoke-engine-lifecycle-tests";
        std::filesystem::remove_all(directory_);
        std::filesystem::create_directories(directory_);

        trackA_ = writeContainer(directory_, "track-a.opus");
        trackB_ = writeContainer(directory_, "track-b.opus");
        guideC_ = writeContainer(directory_, "guide-c.opus");
        karaoke::media::fake::registerSource(trackA_, makeSource(0.1f));
        karaoke::media::fake::registerSource(trackB_, makeSource(0.2f));
        karaoke::media::fake::registerSource(guideC_, makeSource(0.3f));

        engine_ = std::make_unique<Engine>(std::make_unique<FakeStreamFactory>());
        ASSERT_TRUE(engine_->start());
    }

    void TearDown() override {
        engine_.reset();
        karaoke::media::fake::clearSources();
        std::filesystem::remove_all(directory_);
    }

    std::filesystem::path directory_;
    std::string trackA_;
    std::string trackB_;
    std::string guideC_;
    std::unique_ptr<Engine> engine_;
};

}  // namespace

TEST_F(EngineLifecycleTest, TrackThenGuideBothDecode) {
    ASSERT_TRUE(engine_->loadTrack(trackA_.c_str(), 0.0));
    ASSERT_TRUE(waitForFill(engine_->musicRing(), 4096, 3000));

    ASSERT_TRUE(engine_->loadGuide(guideC_.c_str()));
    ASSERT_TRUE(waitForFill(engine_->guideRing(), 4096, 3000));

    EXPECT_TRUE(popAllEqual(engine_->musicRing(), 0.1f, 256));
    EXPECT_TRUE(popAllEqual(engine_->guideRing(), 0.3f, 256));
    EXPECT_EQ(engine_->musicRing().overruns(), 0u);
    EXPECT_EQ(engine_->guideRing().overruns(), 0u);
}

TEST_F(EngineLifecycleTest, LoadingTrackClearsAndAllowsReloadingGuide) {
    ASSERT_TRUE(engine_->loadGuide(guideC_.c_str()));
    ASSERT_TRUE(waitForFill(engine_->guideRing(), 4096, 3000));

    ASSERT_TRUE(engine_->loadTrack(trackA_.c_str(), 0.0));
    /* The old guide producer is joined and its ring drained by loadTrack. */
    EXPECT_EQ(engine_->guideRing().fillLevel(), 0u);

    ASSERT_TRUE(waitForFill(engine_->musicRing(), 4096, 3000));
    EXPECT_TRUE(popAllEqual(engine_->musicRing(), 0.1f, 256));

    /* The guide can be reloaded normally after the track swap. */
    ASSERT_TRUE(engine_->loadGuide(guideC_.c_str()));
    ASSERT_TRUE(waitForFill(engine_->guideRing(), 4096, 3000));
    EXPECT_TRUE(popAllEqual(engine_->guideRing(), 0.3f, 256));
}

TEST_F(EngineLifecycleTest, SequentialTracksPlayOnlyTheNewestDecode) {
    ASSERT_TRUE(engine_->loadTrack(trackA_.c_str(), 0.0));
    ASSERT_TRUE(waitForFill(engine_->musicRing(), 4096, 3000));
    drain(engine_->musicRing());

    ASSERT_TRUE(engine_->loadTrack(trackB_.c_str(), 0.0));
    ASSERT_TRUE(waitForFill(engine_->musicRing(), 4096, 3000));

    EXPECT_TRUE(popAllEqual(engine_->musicRing(), 0.2f, 256));
    EXPECT_EQ(engine_->musicRing().overruns(), 0u);
}

TEST_F(EngineLifecycleTest, FailedTrackLoadLeavesNoSource) {
    ASSERT_TRUE(engine_->loadTrack(trackA_.c_str(), 0.0));
    ASSERT_TRUE(engine_->loadGuide(guideC_.c_str()));
    ASSERT_TRUE(waitForFill(engine_->musicRing(), 4096, 3000));
    ASSERT_TRUE(waitForFill(engine_->guideRing(), 4096, 3000));

    EXPECT_FALSE(engine_->loadTrack("/nonexistent/karaokay-track.opus", 0.0));

    EXPECT_EQ(engine_->musicRing().fillLevel(), 0u);
    EXPECT_EQ(engine_->guideRing().fillLevel(), 0u);
    std::this_thread::sleep_for(std::chrono::milliseconds(20));
    EXPECT_EQ(engine_->musicRing().fillLevel(), 0u);
    EXPECT_EQ(engine_->guideRing().fillLevel(), 0u);
    EXPECT_DOUBLE_EQ(engine_->positionMs(), 0.0);

    /* The engine is still usable: a new guide can be loaded. */
    ASSERT_TRUE(engine_->loadGuide(guideC_.c_str()));
    ASSERT_TRUE(waitForFill(engine_->guideRing(), 4096, 3000));
    EXPECT_TRUE(popAllEqual(engine_->guideRing(), 0.3f, 256));
}
