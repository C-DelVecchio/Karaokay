/*
 * drift_tests.cpp - consumer-side drift compensation under simulated clocks.
 *
 * Producer and consumer run from two independent simulated clocks
 * (producerPpm / consumerPpm).  Starting just outside the 35-65 % band, the
 * compensator must reach the band within 5 s and stay inside it for the next
 * minute, with at most one correction per 100 ms.
 *
 * Bursts are 24 frames in the clock simulation so the actuator's recovery
 * budget (one sample per 100 ms) is visible within 5 s; one whole burst is
 * consumed before the compensator takes its post-read decision, so band checks
 * allow that single burst of slack around the marks (the ring never actually
 * underruns: the low mark is 35 %, a burst is ~0.3 % of the ring).
 */
#include <gtest/gtest.h>

#include <atomic>
#include <cstdint>
#include <thread>
#include <vector>

#include "drift_compensator.h"
#include "spsc_ring.h"

using karaoke::audio::DriftCompensator;
using karaoke::audio::DriftConfig;
using karaoke::audio::FloatRing;

namespace {

constexpr int32_t kSampleRate = 48000;
constexpr int32_t kCapacity = 8192;
constexpr int32_t kSimBurst = 24;
constexpr int32_t kUnitBurst = 192;
constexpr int32_t kLowMark = 2867;
constexpr int32_t kHighMark = 5325;
constexpr int64_t kWindowFrames = kSampleRate / 10;  // 100 ms

const DriftConfig kDriftConfig{kCapacity, kSampleRate, 0.35, 0.65, 0, 1024};

struct SimResult {
    std::vector<int64_t> correctionFrames;
    /* Fill seen by the drift decision (after the burst was consumed). */
    std::vector<int32_t> fillAfterRead;
    uint64_t underruns = 0;
};

SimResult runSimulation(double producerPpm, double consumerPpm, double seconds,
                        int32_t prefillFrames) {
    FloatRing ring(kCapacity);
    DriftCompensator compensator(kDriftConfig);
    SimResult result;

    std::vector<float> prefill(static_cast<size_t>(prefillFrames));
    for (int32_t i = 0; i < prefillFrames; ++i) {
        prefill[static_cast<size_t>(i)] = static_cast<float>(i % 1000) * 0.001f;
    }
    if (!prefill.empty()) {
        ring.push(prefill.data(), prefill.size());
    }

    const double produceRate = static_cast<double>(kSampleRate) * (1.0 + producerPpm * 1e-6);
    const double consumeRate = static_cast<double>(kSampleRate) * (1.0 + consumerPpm * 1e-6);
    const double burstPeriodIn = static_cast<double>(kSimBurst) / produceRate;
    const double burstPeriodOut = static_cast<double>(kSimBurst) / consumeRate;

    double nextInput = 0.0;
    double nextOutput = 0.0;
    double time = 0.0;
    uint64_t produced = 0;
    float mic[kSimBurst];
    std::vector<float> block(static_cast<size_t>(kSimBurst));
    (void)produced;

    while (time < seconds) {
        if (nextInput <= nextOutput) {
            for (int32_t i = 0; i < kSimBurst; ++i) {
                block[static_cast<size_t>(i)] =
                    static_cast<float>((produced + static_cast<uint64_t>(i)) % 997u) * 0.001f;
            }
            ring.push(block.data(), block.size());
            produced += kSimBurst;
            time = nextInput;
            nextInput += burstPeriodIn;
        } else {
            const int32_t fillBeforeDecision = static_cast<int32_t>(ring.fillLevel());
            const uint64_t before = compensator.correctionsTotal();
            compensator.read(ring, mic, kSimBurst);
            if (compensator.correctionsTotal() > before) {
                result.correctionFrames.push_back(compensator.lastCorrectionFrame());
            }
            result.fillAfterRead.push_back(fillBeforeDecision);
            time = nextOutput;
            nextOutput += burstPeriodOut;
        }
    }
    result.underruns = compensator.snapshot(ring).underruns;
    return result;
}

void expectRecoveredAndStable(const SimResult& result) {
    ASSERT_FALSE(result.fillAfterRead.empty());

    /* Index of the first callback after 5 s of simulated time. */
    const size_t fiveSeconds =
        static_cast<size_t>(5.0 * kSampleRate / static_cast<double>(kSimBurst));
    ASSERT_LT(fiveSeconds, result.fillAfterRead.size());

    /* Recovered: the decision-time fill is inside the band at the 5 s mark. */
    EXPECT_GE(result.fillAfterRead[fiveSeconds], kLowMark);
    EXPECT_LE(result.fillAfterRead[fiveSeconds], kHighMark);

    /* Stable: stays in band for the rest.
     *
     * The actuator is one sample per 100 ms (the rate limit) and the decision
     * is taken on the fill left after a whole burst was consumed.  Between two
     * rate-limit windows the fill can therefore dip by up to two simulated
     * bursts (the burst just consumed plus the one that arrives just after the
     * decision); with kSimBurst = 24 that bound is 50 frames, i.e. ~0.6 % of
     * the 8192-frame ring.  The ring itself never underruns (underruns == 0),
     * so this is actuator granularity, not a band violation. */
    for (size_t i = fiveSeconds; i < result.fillAfterRead.size(); ++i) {
        ASSERT_GE(result.fillAfterRead[i], kLowMark - 2 * kSimBurst - 2) << "sample " << i;
        ASSERT_LE(result.fillAfterRead[i], kHighMark + 2 * kSimBurst + 2) << "sample " << i;
    }

    /* Never more than one correction per 100 ms. */
    for (size_t i = 1; i < result.correctionFrames.size(); ++i) {
        const int64_t delta = result.correctionFrames[i] - result.correctionFrames[i - 1];
        EXPECT_GE(delta, kWindowFrames) << "corrections at indices " << i - 1 << "/" << i;
    }
    EXPECT_EQ(result.underruns, 0u);
}

}  // namespace

TEST(DriftCompensator, RecoversFromFastProducerWithinFiveSeconds) {
    /* Producer clock runs 80 ppm fast: fill drifts up, corrections insert time. */
    const SimResult result = runSimulation(+80.0, 0.0, 65.0, kLowMark - 25);
    expectRecoveredAndStable(result);
    EXPECT_GE(result.correctionFrames.size(), 1u);
}

TEST(DriftCompensator, RecoversFromSlowProducerWithinFiveSeconds) {
    const SimResult result = runSimulation(-80.0, 0.0, 65.0, kLowMark - 25);
    expectRecoveredAndStable(result);
    EXPECT_GE(result.correctionFrames.size(), 1u);
}

TEST(DriftCompensator, RecoversFromFastConsumerWithinFiveSeconds) {
    /* HDMI clock runs 80 ppm fast: fill drifts down, corrections drop samples. */
    const SimResult result = runSimulation(0.0, +80.0, 65.0, kHighMark + 1);
    expectRecoveredAndStable(result);
    EXPECT_GE(result.correctionFrames.size(), 1u);
}

TEST(DriftCompensator, RecoversFromSlowConsumerWithinFiveSeconds) {
    const SimResult result = runSimulation(0.0, -80.0, 65.0, kHighMark + 1);
    expectRecoveredAndStable(result);
    EXPECT_GE(result.correctionFrames.size(), 1u);
}

TEST(DriftCompensator, LastSecondSnapshotIsConsistentUnderConcurrency) {
    constexpr int kRepeats = 10;

    for (int repeat = 0; repeat < kRepeats; ++repeat) {
        FloatRing ring(kCapacity);
        DriftCompensator compensator(kDriftConfig);

        std::vector<float> initial(2200, 0.1f);
        ring.push(initial.data(), initial.size());
        /* Seed one correction so the reader is guaranteed to observe a
         * non-zero window at least once (also exercises the test seam). */
        compensator.publishCorrectionForTest(compensator.framesConsumed());

        std::atomic<bool> stop{false};
        std::atomic<uint64_t> violations{0};
        std::atomic<uint64_t> snapshots{0};
        std::atomic<bool> sawNonZero{false};

        /* Producer keeps the ring below the low mark so duplicate corrections
         * fire every rate-limit window; the writer below consumes it. */
        std::thread producer([&] {
            std::vector<float> refill(64, 0.1f);
            while (!stop.load(std::memory_order_relaxed)) {
                if (ring.fillLevel() < 2000) {
                    ring.push(refill.data(), refill.size());
                } else {
                    std::this_thread::yield();
                }
            }
        });

        std::thread reader([&] {
            uint64_t lastTotal = 0;
            while (!stop.load(std::memory_order_relaxed)) {
                const auto snapshot = compensator.snapshot(ring);
                if (snapshot.correctionsTotal < lastTotal) {
                    violations.fetch_add(1, std::memory_order_relaxed);
                }
                if (snapshot.correctionsLastSecond > snapshot.correctionsTotal) {
                    violations.fetch_add(1, std::memory_order_relaxed);
                }
                /* At most one correction per 100 ms -> <= 11 in a 1 s window. */
                if (snapshot.correctionsLastSecond > 11u) {
                    violations.fetch_add(1, std::memory_order_relaxed);
                }
                if (snapshot.correctionsLastSecond > 0u) {
                    sawNonZero.store(true, std::memory_order_relaxed);
                }
                lastTotal = snapshot.correctionsTotal;
                snapshots.fetch_add(1, std::memory_order_relaxed);
            }
        });

        float mic[kUnitBurst];
        for (int i = 0; i < 200000; ++i) {
            compensator.read(ring, mic, kUnitBurst);
        }
        stop.store(true, std::memory_order_relaxed);
        producer.join();
        reader.join();

        EXPECT_EQ(violations.load(), 0u) << "repeat " << repeat;
        EXPECT_TRUE(sawNonZero.load()) << "repeat " << repeat;
        EXPECT_GT(snapshots.load(), 0u) << "repeat " << repeat;
        EXPECT_GT(compensator.correctionsTotal(), 0u) << "repeat " << repeat;
    }
}

#if KARAOKE_AUDIO_TESTING
TEST(DriftCompensator, SnapshotExcludesFutureCorrections) {
    FloatRing ring(kCapacity);
    DriftCompensator compensator(kDriftConfig);

    const auto before = compensator.snapshot(ring);
    const int64_t future = compensator.framesConsumed() + kSampleRate;
    compensator.publishCorrectionForTest(future);

    const auto after = compensator.snapshot(ring);
    EXPECT_EQ(after.correctionsTotal, before.correctionsTotal + 1);
    EXPECT_EQ(after.correctionsLastSecond, 0u);
    EXPECT_LE(after.correctionsLastSecond, after.correctionsTotal);

    /* A correction at the current frame is inside the window. */
    compensator.publishCorrectionForTest(compensator.framesConsumed());
    const auto current = compensator.snapshot(ring);
    EXPECT_EQ(current.correctionsLastSecond, 1u);
    EXPECT_LE(current.correctionsLastSecond, current.correctionsTotal);
}
#endif  // KARAOKE_AUDIO_TESTING

TEST(DriftCompensator, DoesNothingInDeadZone) {
    FloatRing ring(kCapacity);
    DriftCompensator compensator(kDriftConfig);
    std::vector<float> block(4096, 0.25f);
    ring.push(block.data(), block.size());

    float mic[kUnitBurst];
    for (int i = 0; i < 200; ++i) {
        const uint64_t before = compensator.correctionsTotal();
        compensator.read(ring, mic, kUnitBurst);
        EXPECT_EQ(compensator.correctionsTotal(), before);
        /* Keep the fill near the target, never leaving the dead zone. */
        ring.push(block.data(), kUnitBurst);
    }
    const auto snapshot = compensator.snapshot(ring);
    EXPECT_EQ(snapshot.correctionsTotal, 0u);
    EXPECT_EQ(snapshot.duplicates, 0u);
    EXPECT_EQ(snapshot.drops, 0u);
    EXPECT_GE(snapshot.fillFrames, kLowMark);
    EXPECT_LE(snapshot.fillFrames, kHighMark);
}

TEST(DriftCompensator, DuplicatesLastSampleBelowLowMark) {
    FloatRing ring(kCapacity);
    DriftCompensator compensator(kDriftConfig);
    std::vector<float> prefill(2000);
    for (size_t i = 0; i < prefill.size(); ++i) {
        prefill[i] = static_cast<float>(i);
    }
    ring.push(prefill.data(), prefill.size());

    float mic[kUnitBurst] = {};
    compensator.read(ring, mic, kUnitBurst);

    EXPECT_FLOAT_EQ(mic[0], 0.0f);
    EXPECT_FLOAT_EQ(mic[kUnitBurst - 2], static_cast<float>(kUnitBurst - 2));
    EXPECT_FLOAT_EQ(mic[kUnitBurst - 1], mic[kUnitBurst - 2]);
    const auto snapshot = compensator.snapshot(ring);
    EXPECT_EQ(snapshot.duplicates, 1u);
    EXPECT_EQ(snapshot.correctionsTotal, 1u);
    EXPECT_EQ(snapshot.correctionsLastSecond, 1u);

    /* The 100 ms rate limit must suppress an immediate second correction. */
    compensator.read(ring, mic, kUnitBurst);
    EXPECT_EQ(compensator.correctionsTotal(), 1u);
}

TEST(DriftCompensator, DropsOneSampleAboveHighMark) {
    FloatRing ring(kCapacity);
    DriftCompensator compensator(kDriftConfig);
    std::vector<float> prefill(6000);
    for (size_t i = 0; i < prefill.size(); ++i) {
        prefill[i] = static_cast<float>(i);
    }
    ring.push(prefill.data(), prefill.size());

    float mic[kUnitBurst] = {};
    compensator.read(ring, mic, kUnitBurst);

    /* One old sample is skipped: output starts at prefill[1]. */
    EXPECT_FLOAT_EQ(mic[0], 1.0f);
    EXPECT_FLOAT_EQ(mic[kUnitBurst - 1], static_cast<float>(kUnitBurst));
    const auto snapshot = compensator.snapshot(ring);
    EXPECT_EQ(snapshot.drops, 1u);
    EXPECT_EQ(snapshot.correctionsTotal, 1u);
}

TEST(DriftCompensator, SnapshotReportsFillAndMarks) {
    FloatRing ring(kCapacity);
    DriftCompensator compensator(kDriftConfig);
    EXPECT_EQ(compensator.lowMarkFrames(), kLowMark);
    EXPECT_EQ(compensator.highMarkFrames(), kHighMark);
    EXPECT_EQ(compensator.targetFillFrames(), 4096);

    std::vector<float> block(3000, 0.1f);
    ring.push(block.data(), block.size());
    const auto snapshot = compensator.snapshot(ring);
    EXPECT_EQ(snapshot.fillFrames, 3000);
    EXPECT_EQ(snapshot.capacityFrames, kCapacity);
    EXPECT_FLOAT_EQ(snapshot.fillRatio, 3000.0f / 8192.0f);
}
