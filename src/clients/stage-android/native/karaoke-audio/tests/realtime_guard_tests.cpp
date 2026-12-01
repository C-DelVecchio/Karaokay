/*
 * realtime_guard_tests.cpp - DoD #4: zero heap allocations and zero lock
 * acquisitions inside either audio callback.
 *
 * The guard is debug-only (KARAOKE_AUDIO_RT_GUARD).  A negative control proves
 * the instrumentation is live; the positive tests drive the real engine
 * callbacks through the fake Oboe streams (and directly with an oversized
 * callback to exercise the chunking path).
 */
#include <gtest/gtest.h>

#include <atomic>
#include <cstdint>
#include <memory>
#include <vector>

#include "oboe_engine.h"
#include "rt_guard.h"
#include "stream_fake.h"

using karaoke::audio::Engine;
using karaoke::audio::FakeStreamConfig;
using karaoke::audio::FakeStreamFactory;
using karaoke::rt::counters;

#if KARAOKE_AUDIO_RT_GUARD

TEST(RealtimeGuard, NegativeControlDetectsAllocationAndLock) {
    karaoke::rt::resetCounters();
    std::atomic<void*> sink{nullptr};
    {
        karaoke::rt::RealtimeSection section;
        /* Explicit replaceable-operator-new call: guaranteed not to be elided
         * by the optimizer, so the hook itself is under test. */
        void* value = ::operator new(64);
        std::vector<int> data(64, 1);
        sink.store(value);
        sink.store(data.data());
        karaoke::rt::Mutex mutex;
        mutex.lock();
        mutex.unlock();
        ::operator delete(value);
    }
    EXPECT_NE(sink.load(), nullptr);
    EXPECT_GT(counters().allocations.load(), 0u);
    EXPECT_GT(counters().lockAcquisitions.load(), 0u);
    karaoke::rt::resetCounters();
}

TEST(RealtimeGuard, EngineCallbacksDoNotAllocateOrLock) {
    FakeStreamConfig config;
    config.inputBurst = 192;
    config.outputBurst = 192;
    auto factory = std::make_unique<FakeStreamFactory>(config);
    FakeStreamFactory* harness = factory.get();
    Engine engine(std::move(factory));
    ASSERT_TRUE(engine.start());
    ASSERT_TRUE(engine.inputActive());

    karaoke::rt::resetCounters();
    harness->pump(2.0);  // ~2 s of simulated duplex audio

    EXPECT_EQ(counters().allocations.load(), 0u);
    EXPECT_EQ(counters().deallocations.load(), 0u);
    EXPECT_EQ(counters().lockAcquisitions.load(), 0u);
    EXPECT_GT(counters().sectionEntries.load(), 0u);
    EXPECT_GT(engine.outputCallbackCount(), 0);
    EXPECT_GT(engine.inputCallbackCount(), 0);
}

TEST(RealtimeGuard, OversizedCallbackChunkingDoesNotAllocate) {
    auto factory = std::make_unique<FakeStreamFactory>();
    Engine engine(std::move(factory));
    ASSERT_TRUE(engine.start());
    engine.setGains(0.8f, 0.4f, 1.0f, 0.0f, 0.25f);

    std::vector<float> mic(4096, 0.05f);
    std::vector<float> out(4096 * 2, 0.0f);

    karaoke::rt::resetCounters();
    engine.onInput(mic.data(), 4096);
    engine.onOutput(out.data(), 4096);

    EXPECT_EQ(counters().allocations.load(), 0u);
    EXPECT_EQ(counters().lockAcquisitions.load(), 0u);

    bool anyNonZero = false;
    for (float value : out) {
        if (value != 0.0f) {
            anyNonZero = true;
            break;
        }
    }
    EXPECT_TRUE(anyNonZero) << "mic-only path should still produce reverb audio";
}

TEST(RealtimeGuard, GuardIsNotTriggeredByControlPlaneWork) {
    karaoke::rt::resetCounters();
    {
        std::vector<int> data(1024, 2);  // outside any realtime section
        karaoke::rt::Mutex mutex;
        mutex.lock();
        mutex.unlock();
        EXPECT_EQ(data.size(), 1024u);
    }
    EXPECT_EQ(counters().allocations.load(), 0u);
    EXPECT_EQ(counters().lockAcquisitions.load(), 0u);
}

#else

TEST(RealtimeGuard, GuardIsDisabledInThisBuild) {
    GTEST_SKIP() << "KARAOKE_AUDIO_RT_GUARD is off; enable it to run DoD #4";
}

#endif  // KARAOKE_AUDIO_RT_GUARD
