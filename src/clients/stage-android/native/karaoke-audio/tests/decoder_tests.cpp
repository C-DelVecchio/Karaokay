/*
 * decoder_tests.cpp - AMediaDecoder against an FFmpeg reference decode.
 *
 * Test time only: the committed Opus stems are decoded to raw 48 kHz stereo
 * float PCM with ffmpeg and registered with the fake MediaCodec layer.  The
 * decoder under test still demuxes the real Ogg/Opus container (OpusHead), runs
 * the codec state machine, converts/rechannels to float stereo, and feeds the
 * playback ring.  No reference PCM is ever committed (.gitignore keeps binary
 * media out of the repo; CI installs ffmpeg).
 *
 * Scope: this test proves the demux -> codec state machine -> float/48 kHz
 * conversion -> playback ring -> position plumbing against an FFmpeg reference
 * decode.  It does NOT validate on-device MediaCodec Opus decoding, which is
 * device-specific and covered by docs/tv-checklist.md.
 *
 * Tolerance: compare after aligning by up to 80 ms (the Opus pre-skip range).
 * MediaCodec may emit priming/padding at the head of a stream, but the sample
 * values themselves must match exactly once aligned, so the bound is 1e-6
 * (the only arithmetic is a float copy; the small allowance absorbs a compiler
 * contracting a channel copy).
 */
#include <gtest/gtest.h>

#include <algorithm>
#include <chrono>
#include <cmath>
#include <cstddef>
#include <limits>
#include <cstdint>
#include <cstdlib>
#include <filesystem>
#include <fstream>
#include <string>
#include <thread>
#include <vector>

#include "decoder_amedia.h"
#include "media_fake.h"
#include "spsc_ring.h"

#ifndef KARAOKE_FFMPEG_BIN
#define KARAOKE_FFMPEG_BIN "ffmpeg"
#endif

#ifndef KARAOKE_DEMO_TRACKS_DIR
#define KARAOKE_DEMO_TRACKS_DIR "src/clients/web/public/demo-tracks"
#endif

namespace {

std::string environment(const char* name, const char* fallback) {
    const char* value = std::getenv(name);
    return value != nullptr && value[0] != '\0' ? value : fallback;
}

std::string quoted(const std::string& value) { return "'" + value + "'"; }

bool ffmpegAvailable(const std::string& ffmpeg) {
    const std::string command = quoted(ffmpeg) + " -version > /dev/null 2>&1";
    return std::system(command.c_str()) == 0;
}

std::string tempDirectory() {
    return (std::filesystem::temp_directory_path() / "karaoke-audio-decoder-tests").string();
}

bool decodeWithFfmpeg(const std::string& ffmpeg, const std::string& input,
                      const std::string& output) {
    const std::string command = quoted(ffmpeg) + " -v error -y -i " + quoted(input) +
                                " -f f32le -acodec pcm_f32le -ar 48000 -ac 2 " + quoted(output);
    return std::system(command.c_str()) == 0;
}

std::vector<float> readFloats(const std::string& path) {
    std::ifstream stream(path, std::ios::binary | std::ios::ate);
    if (!stream) {
        return {};
    }
    const std::streamsize bytes = stream.tellg();
    if (bytes <= 0 || bytes % static_cast<std::streamsize>(sizeof(float)) != 0) {
        return {};
    }
    std::vector<float> samples(static_cast<size_t>(bytes) / sizeof(float));
    stream.seekg(0, std::ios::beg);
    stream.read(reinterpret_cast<char*>(samples.data()), bytes);
    return samples;
}

std::vector<float> drainDecoder(karaoke::audio::MediaDecoder& decoder,
                                karaoke::audio::FloatRing& ring) {
    std::vector<float> decoded;
    float buffer[2048];
    const auto deadline = std::chrono::steady_clock::now() + std::chrono::seconds(60);
    while (!decoder.finished() || ring.fillLevel() > 0) {
        const size_t got = ring.pop(buffer, 2048);
        decoded.insert(decoded.end(), buffer, buffer + got);
        if (std::chrono::steady_clock::now() > deadline) {
            ADD_FAILURE() << "decoder drain timed out";
            break;
        }
        if (got == 0) {
            std::this_thread::sleep_for(std::chrono::milliseconds(1));
        }
    }
    return decoded;
}

double bestAlignedDifference(const std::vector<float>& decoded, const std::vector<float>& reference,
                             size_t* bestOffset) {
    const size_t compareFrames = std::min<size_t>(48000, reference.size() / 2);
    const size_t maxOffsetFrames = 3840;  // 80 ms Opus pre-skip bound
    double best = std::numeric_limits<double>::infinity();
    size_t bestIndex = 0;
    for (size_t offset = 0; offset <= maxOffsetFrames; ++offset) {
        if ((offset + compareFrames) * 2 > decoded.size()) {
            break;
        }
        double worst = 0.0;
        for (size_t i = 0; i < compareFrames * 2; ++i) {
            const double delta = std::fabs(static_cast<double>(decoded[offset * 2 + i]) -
                                           static_cast<double>(reference[i]));
            if (delta > worst) {
                worst = delta;
            }
        }
        if (worst < best) {
            best = worst;
            bestIndex = offset;
        }
    }
    if (bestOffset != nullptr) {
        *bestOffset = bestIndex;
    }
    return best;
}

}  // namespace

TEST(DecoderAmedia, MatchesFfmpegReferenceForCommittedStems) {
    const std::string ffmpeg = environment("KARAOKE_FFMPEG_BIN", KARAOKE_FFMPEG_BIN);
    if (!ffmpegAvailable(ffmpeg)) {
        GTEST_SKIP() << "ffmpeg not found ('" << ffmpeg
                     << "'); install ffmpeg or pass -DKARAOKE_AUDIO_FFMPEG=<path>";
    }

    const std::string demoRoot = environment("KARAOKE_DEMO_TRACKS_DIR", KARAOKE_DEMO_TRACKS_DIR);
    const std::string trackDir = demoRoot + "/synth-twinkle-variations";
    const std::string temp = tempDirectory();
    std::filesystem::create_directories(temp);

    for (const char* stem : {"instrumental.opus", "vocals.opus"}) {
        const std::string stemPath = trackDir + "/" + stem;
        if (!std::filesystem::exists(stemPath)) {
            GTEST_SKIP() << "committed demo stem missing: " << stemPath;
        }

        const std::string referencePath = temp + "/" + std::string(stem) + ".f32";
        ASSERT_TRUE(decodeWithFfmpeg(ffmpeg, stemPath, referencePath))
            << "ffmpeg failed for " << stemPath;
        const std::vector<float> reference = readFloats(referencePath);
        ASSERT_FALSE(reference.empty()) << "reference decode is empty";
        std::filesystem::remove(referencePath);

        karaoke::media::fake::FakePcmSource source;
        source.samples = reference;
        source.sampleRate = 48000;
        source.channelCount = 2;
        karaoke::media::fake::registerSource(stemPath, std::move(source));

        karaoke::audio::FloatRing ring(8192 * 2);
        auto decoder = karaoke::audio::create_amedia_decoder();
        std::string error;
        ASSERT_TRUE(decoder->open(stemPath.c_str(), 0.0, ring, &error))
            << stem << ": " << error;
        EXPECT_EQ(decoder->sampleRate(), 48000) << stem;
        EXPECT_EQ(decoder->channelCount(), 2) << stem;

        const std::vector<float> decoded = drainDecoder(*decoder, ring);
        ASSERT_FALSE(decoded.empty()) << stem;
        ASSERT_EQ(decoded.size(), reference.size()) << stem;

        size_t offset = 0;
        const double worst = bestAlignedDifference(decoded, reference, &offset);
        EXPECT_EQ(offset, 0u) << stem;
        EXPECT_LE(worst, 1e-6) << stem;

        decoder->close();
        karaoke::media::fake::clearSources();
    }
    std::filesystem::remove_all(temp);
}

TEST(DecoderAmedia, UnregisteredContainerFailsCleanly) {
    const std::string demoRoot = environment("KARAOKE_DEMO_TRACKS_DIR", KARAOKE_DEMO_TRACKS_DIR);
    const std::string stemPath = demoRoot + "/synth-twinkle-variations/instrumental.opus";
    if (!std::filesystem::exists(stemPath)) {
        GTEST_SKIP() << "committed demo stem missing: " << stemPath;
    }
    karaoke::media::fake::clearSources();

    karaoke::audio::FloatRing ring(8192 * 2);
    auto decoder = karaoke::audio::create_amedia_decoder();
    std::string error;
    EXPECT_FALSE(decoder->open(stemPath.c_str(), 0.0, ring, &error));
    EXPECT_FALSE(error.empty());
}

TEST(DecoderAmedia, MissingFileFailsCleanly) {
    karaoke::media::fake::clearSources();
    karaoke::audio::FloatRing ring(8192 * 2);
    auto decoder = karaoke::audio::create_amedia_decoder();
    std::string error;
    EXPECT_FALSE(decoder->open("/nonexistent/karaoke/stem.opus", 0.0, ring, &error));
    EXPECT_FALSE(error.empty());
}
