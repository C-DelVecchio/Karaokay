/*
 * ring_tests.cpp - SPSC ring FIFO/overrun/edge coverage.
 *
 * The headline test moves 1.2 M frames through the ring with randomized burst
 * sizes on both sides (three runs, two threads) and verifies order and
 * integrity sample by sample.  The overrun test locks in the documented
 * "drop oldest, count it" policy.
 */
#include <gtest/gtest.h>

#include <atomic>
#include <cstdint>
#include <deque>
#include <random>
#include <stdexcept>
#include <thread>
#include <vector>

#include "spsc_ring.h"

using karaoke::audio::FloatRing;

namespace {

constexpr size_t kRingCapacity = 8192;

float marker(uint64_t value) { return static_cast<float>(value & 0xFFFFFu); }

}  // namespace

TEST(SpscRing, CapacityMustBePowerOfTwo) {
    EXPECT_THROW(FloatRing(1000), std::invalid_argument);
    EXPECT_THROW(FloatRing(0), std::invalid_argument);
    EXPECT_NO_THROW(FloatRing{2});
    EXPECT_NO_THROW(FloatRing{kRingCapacity});
}

TEST(SpscRing, EmptyAndFullEdges) {
    FloatRing ring(8);
    EXPECT_TRUE(ring.empty());
    EXPECT_EQ(ring.fillLevel(), 0u);
    EXPECT_EQ(ring.freeLevel(), 8u);

    float out[8] = {};
    EXPECT_EQ(ring.pop(out, 4), 0u);

    const float in[8] = {0, 1, 2, 3, 4, 5, 6, 7};
    EXPECT_EQ(ring.push(in, 8), 8u);
    EXPECT_TRUE(ring.full());
    EXPECT_EQ(ring.freeLevel(), 0u);
    EXPECT_EQ(ring.fillLevel(), 8u);

    EXPECT_EQ(ring.pop(out, 8), 8u);
    for (int i = 0; i < 8; ++i) {
        EXPECT_FLOAT_EQ(out[i], static_cast<float>(i));
    }
    EXPECT_TRUE(ring.empty());
}

TEST(SpscRing, OverrunDropsOldestAndCounts) {
    constexpr size_t capacity = 16;
    FloatRing ring(capacity);
    std::vector<float> initial(capacity);
    for (size_t i = 0; i < capacity; ++i) {
        initial[i] = marker(i);
    }
    ring.push(initial.data(), initial.size());
    ASSERT_EQ(ring.fillLevel(), capacity);

    std::vector<float> extra(5);
    for (size_t i = 0; i < extra.size(); ++i) {
        extra[i] = marker(capacity + i);
    }
    EXPECT_EQ(ring.push(extra.data(), extra.size()), extra.size());
    EXPECT_EQ(ring.fillLevel(), capacity);
    EXPECT_EQ(ring.overruns(), 1u);
    EXPECT_EQ(ring.droppedSamples(), extra.size());

    std::vector<float> out(capacity);
    ASSERT_EQ(ring.pop(out.data(), out.size()), capacity);
    for (size_t i = 0; i < capacity; ++i) {
        /* The 5 oldest samples are gone; the buffer now starts at sample 5. */
        EXPECT_FLOAT_EQ(out[i], marker(i + extra.size())) << "i=" << i;
    }
}

TEST(SpscRing, BurstLargerThanCapacityKeepsNewest) {
    constexpr size_t capacity = 64;
    FloatRing ring(capacity);
    std::vector<float> input(200);
    for (size_t i = 0; i < input.size(); ++i) {
        input[i] = marker(i);
    }
    EXPECT_EQ(ring.push(input.data(), input.size()), capacity);
    EXPECT_EQ(ring.fillLevel(), capacity);
    EXPECT_EQ(ring.droppedSamples(), input.size() - capacity);

    std::vector<float> out(capacity);
    ASSERT_EQ(ring.pop(out.data(), out.size()), capacity);
    EXPECT_FLOAT_EQ(out[0], marker(input.size() - capacity));
    EXPECT_FLOAT_EQ(out[capacity - 1], marker(input.size() - 1));
    for (size_t i = 1; i < capacity; ++i) {
        EXPECT_FLOAT_EQ(out[i], marker(input.size() - capacity + i));
    }
}

TEST(SpscRing, RandomPushPopSingleThread) {
    FloatRing ring(kRingCapacity);
    std::mt19937 rng(0xC0FFEEu);
    std::uniform_int_distribution<int> burst(1, 600);
    std::deque<float> model;
    uint64_t produced = 0;
    uint64_t consumed = 0;

    std::vector<float> scratch(1024);
    std::vector<float> out(1024);

    for (int round = 0; round < 20000; ++round) {
        const bool doPush = (rng() & 1u) != 0;
        if (doPush) {
            const int count = burst(rng);
            for (int i = 0; i < count; ++i) {
                scratch[static_cast<size_t>(i)] = marker(produced + static_cast<uint64_t>(i));
            }
            /* Only push what fits so the FIFO model stays exact. */
            if (static_cast<size_t>(count) <= ring.freeLevel()) {
                ring.push(scratch.data(), static_cast<size_t>(count));
                for (int i = 0; i < count; ++i) {
                    model.push_back(scratch[static_cast<size_t>(i)]);
                }
                produced += static_cast<uint64_t>(count);
            }
        } else {
            const int count = burst(rng);
            const size_t got = ring.pop(out.data(), static_cast<size_t>(count));
            ASSERT_EQ(got, model.size() < static_cast<size_t>(count) ? model.size()
                                                                     : static_cast<size_t>(count));
            for (size_t i = 0; i < got; ++i) {
                ASSERT_FLOAT_EQ(out[i], model.front());
                model.pop_front();
            }
            consumed += got;
        }
    }
    EXPECT_GT(produced, 1'000'000u);
    EXPECT_GT(consumed, 0u);
    EXPECT_EQ(ring.fillLevel(), model.size());
}

TEST(SpscRing, ConcurrentSpscRandomBursts) {
    constexpr uint64_t kTotalFrames = 1'000'000;
    constexpr int kRuns = 3;

    for (int run = 0; run < kRuns; ++run) {
        FloatRing ring(kRingCapacity);
        std::atomic<bool> failed{false};
        std::atomic<bool> producerDone{false};

        std::thread producer([&] {
            std::mt19937 rng(static_cast<unsigned>(0x5EED + run));
            std::uniform_int_distribution<int> burst(1, 700);
            std::vector<float> block(1024);
            uint64_t sequence = 0;
            while (sequence < kTotalFrames) {
                const size_t count =
                    std::min<uint64_t>(static_cast<uint64_t>(burst(rng)), kTotalFrames - sequence);
                for (size_t i = 0; i < count; ++i) {
                    block[i] = marker(sequence + i);
                }
                /* Producer never blocks on a full ring; it waits for the room
                 * this test needs to keep the sequence gapless. */
                while (ring.freeLevel() < count) {
                    if (failed.load(std::memory_order_relaxed)) {
                        producerDone.store(true);
                        return;
                    }
                    std::this_thread::yield();
                }
                ring.push(block.data(), count);
                sequence += count;
            }
            producerDone.store(true, std::memory_order_release);
        });

        std::thread consumer([&] {
            std::mt19937 rng(static_cast<unsigned>(0xBEEF + run));
            std::uniform_int_distribution<int> burst(1, 512);
            std::vector<float> block(1024);
            uint64_t expected = 0;
            while (expected < kTotalFrames) {
                const size_t count = static_cast<size_t>(burst(rng));
                const size_t got = ring.pop(block.data(), std::min(count, block.size()));
                for (size_t i = 0; i < got; ++i) {
                    if (block[i] != marker(expected + i)) {
                        failed.store(true, std::memory_order_relaxed);
                        return;
                    }
                }
                expected += got;
                /* A zero-length pop can be a stale head load with samples
                 * still in flight, so only exit once the ring is actually
                 * empty after the producer finishes. */
                if (got == 0 && producerDone.load(std::memory_order_acquire) && ring.empty()) {
                    break;
                }
            }
            if (expected != kTotalFrames) {
                failed.store(true, std::memory_order_relaxed);
            }
        });

        producer.join();
        consumer.join();
        EXPECT_FALSE(failed.load()) << "run " << run;
        EXPECT_EQ(ring.fillLevel(), 0u) << "run " << run;
        EXPECT_EQ(ring.overruns(), 0u) << "run " << run;
    }
}

TEST(SpscRing, OverrunAccountingIsExact) {
    constexpr size_t capacity = 1024;
    constexpr size_t extra = 500;
    FloatRing ring(capacity);

    std::vector<float> initial(capacity);
    for (size_t i = 0; i < initial.size(); ++i) {
        initial[i] = marker(i);
    }
    ring.push(initial.data(), initial.size());

    std::vector<float> burst(extra);
    for (size_t i = 0; i < burst.size(); ++i) {
        burst[i] = marker(capacity + i);
    }
    ring.push(burst.data(), burst.size());

    const uint64_t produced = capacity + extra;
    EXPECT_EQ(ring.droppedSamples(), extra);
    EXPECT_EQ(ring.overruns(), 1u);

    std::vector<float> out(capacity);
    const size_t first = ring.pop(out.data(), out.size());
    ASSERT_EQ(first, capacity);
    /* FIFO after dropping the oldest `extra` samples. */
    EXPECT_FLOAT_EQ(out[0], marker(extra));
    EXPECT_FLOAT_EQ(out[capacity - 1], marker(produced - 1));
    for (size_t i = 1; i < first; ++i) {
        ASSERT_FLOAT_EQ(out[i], marker(extra + i));
    }

    uint64_t delivered = first;
    size_t got = 0;
    while ((got = ring.pop(out.data(), out.size())) > 0) {
        delivered += got;
    }
    EXPECT_EQ(delivered, capacity);
    EXPECT_EQ(delivered + ring.droppedSamples(), produced);
    EXPECT_EQ(ring.fillLevel(), 0u);
    EXPECT_LE(ring.fillLevel(), ring.capacity());
}

TEST(SpscRing, ConcurrentOverrunKeepsFifoAndCursors) {
    constexpr uint64_t kTotalFrames = 1'000'000;
    constexpr int kRepeats = 5;

    for (int repeat = 0; repeat < kRepeats; ++repeat) {
        FloatRing ring(kRingCapacity);
        std::atomic<bool> consumerStarted{false};
        std::atomic<bool> producerDone{false};
        std::atomic<bool> failed{false};
        std::atomic<uint64_t> delivered{0};
        std::atomic<uint64_t> deliveredWhileProducing{0};

        std::thread producer([&] {
            /* Start only after the consumer is running so delivery really
             * overlaps production. */
            while (!consumerStarted.load(std::memory_order_acquire)) {
                std::this_thread::yield();
            }
            std::vector<float> block(static_cast<size_t>(kRingCapacity) * 4);
            uint64_t sequence = 0;
            while (sequence < kTotalFrames) {
                const size_t count = static_cast<size_t>(std::min<uint64_t>(
                    static_cast<uint64_t>(kRingCapacity) * 4, kTotalFrames - sequence));
                for (size_t i = 0; i < count; ++i) {
                    block[i] = marker(sequence + i);
                }
                /* A full-ring burst with no backpressure guarantees overrun;
                 * the short sleep gives the consumer a scheduling window so a
                 * meaningful fraction is genuinely delivered in parallel. */
                ring.push(block.data(), count);
                sequence += count;
                std::this_thread::sleep_for(std::chrono::microseconds(500));
            }
            producerDone.store(true, std::memory_order_release);
        });

        std::thread consumer([&] {
            std::mt19937 rng(static_cast<unsigned>(0x5EED1234 + repeat));
            std::uniform_int_distribution<int> burst(1, 512);
            std::vector<float> block(1024);
            uint64_t last = 0;
            bool haveLast = false;
            consumerStarted.store(true, std::memory_order_release);
            for (;;) {
                const size_t got = ring.pop(block.data(), static_cast<size_t>(burst(rng)));
                for (size_t i = 0; i < got; ++i) {
                    const uint64_t value = static_cast<uint64_t>(block[i]);
                    /* Dropped samples create gaps, but delivered samples must
                     * never repeat or go backwards. */
                    if (haveLast && value <= last) {
                        failed.store(true, std::memory_order_relaxed);
                    }
                    last = value;
                    haveLast = true;
                }
                const bool wasProducing = !producerDone.load(std::memory_order_acquire);
                delivered.fetch_add(got, std::memory_order_relaxed);
                if (wasProducing) {
                    deliveredWhileProducing.fetch_add(got, std::memory_order_relaxed);
                }
                if (ring.fillLevel() > ring.capacity()) {
                    failed.store(true, std::memory_order_relaxed);
                }
                if (got == 0 && !wasProducing && ring.empty()) {
                    break;
                }
            }
        });

        producer.join();
        consumer.join();

        EXPECT_FALSE(failed.load()) << "repeat " << repeat;
        EXPECT_GT(ring.overruns(), 0u) << "repeat " << repeat;
        EXPECT_GT(ring.droppedSamples(), 0u) << "repeat " << repeat;
        /* Every produced sample is either delivered or counted as dropped. */
        EXPECT_EQ(delivered.load() + ring.droppedSamples(), kTotalFrames)
            << "repeat " << repeat;
        EXPECT_LE(delivered.load(), kTotalFrames) << "repeat " << repeat;
        /* Genuine overlap: the consumer drained at least 10 % while the
         * producer was still writing. */
        EXPECT_GE(deliveredWhileProducing.load() * 10u, kTotalFrames)
            << "repeat " << repeat;
        EXPECT_EQ(ring.fillLevel(), 0u) << "repeat " << repeat;
        EXPECT_LE(ring.fillLevel(), ring.capacity()) << "repeat " << repeat;
    }
}

TEST(SpscRing, ResetClearsState) {
    FloatRing ring(4);
    const float in[4] = {1.0f, 2.0f, 3.0f, 4.0f};
    ring.push(in, 4);
    ring.push(in, 1);  // overrun
    ring.reset();
    EXPECT_TRUE(ring.empty());
    EXPECT_EQ(ring.overruns(), 0u);
    EXPECT_EQ(ring.droppedSamples(), 0u);
}
