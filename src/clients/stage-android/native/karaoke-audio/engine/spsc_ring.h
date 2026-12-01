/*
 * spsc_ring.h - lock-free single-producer/single-consumer float ring.
 *
 * One contiguous allocation made on the control plane.  The producer never
 * blocks: when the ring is full it drops the OLDEST samples (advancing the
 * consumer index) and counts both the overrun and the dropped samples, as
 * required by ARCHITECTURE.md 6.2.
 *
 * Indexing: head (write cursor) is owned by the producer, tail (read cursor)
 * by the consumer; both are monotonically increasing size_t counters masked
 * into the power-of-two storage.  The producer reads tail with acquire and
 * publishes head with release (and vice versa), so payload writes are visible
 * before the cursor that exposes them.
 *
 * The payload cells are std::atomic<float> accessed with relaxed ordering.
 * The cursors carry the synchronization; atomics exist so the consumer's
 * copy-then-CAS retry (which may read cells a producer is concurrently
 * overwriting after a drop-oldest) is a standards-clean race rather than UB.
 * Atomic float is asserted lock-free below, so this costs a plain load/store
 * on ARM and x86.
 */
#ifndef KARAOKE_AUDIO_SPSC_RING_H
#define KARAOKE_AUDIO_SPSC_RING_H

#include <atomic>
#include <cstddef>
#include <cstdint>
#include <memory>
#include <new>
#include <stdexcept>
#include <utility>

namespace karaoke::audio {

class FloatRing {
public:
    static_assert(sizeof(std::atomic<float>) == sizeof(float),
                  "atomic<float> must not add storage to the ring payload");
    static_assert(std::atomic<float>::is_always_lock_free,
                  "the realtime ring requires lock-free atomic float");

    explicit FloatRing(size_t capacitySamples)
        : data_(std::make_unique<std::atomic<float>[]>(capacitySamples)),
          capacity_(capacitySamples),
          mask_(capacitySamples - 1) {
        if (capacitySamples < 2 || (capacitySamples & (capacitySamples - 1)) != 0) {
            throw std::invalid_argument("FloatRing capacity must be a power of two >= 2");
        }
    }

    FloatRing(const FloatRing&) = delete;
    FloatRing& operator=(const FloatRing&) = delete;
    FloatRing(FloatRing&&) = delete;
    FloatRing& operator=(FloatRing&&) = delete;

    size_t capacity() const noexcept { return capacity_; }

    /* Producer side.  Returns the number of samples stored (equals count
     * unless count exceeds the ring capacity). */
    size_t push(const float* src, size_t count) noexcept {
        if (src == nullptr || count == 0) {
            return 0;
        }
        /* A burst larger than the whole ring keeps only its newest part. */
        size_t dropped = 0;
        if (count > capacity_) {
            dropped = count - capacity_;
            src += dropped;
            count = capacity_;
        }

        size_t head = head_.load(std::memory_order_relaxed);
        size_t tail = tail_.load(std::memory_order_acquire);
        size_t used = head - tail;
        size_t freeSamples = capacity_ - used;

        if (count > freeSamples) {
            /* Drop oldest samples until the new burst fits.  This is the only
             * path where the producer moves tail; compare_exchange keeps it
             * safe against a concurrent consumer. */
            for (;;) {
                tail = tail_.load(std::memory_order_acquire);
                used = head - tail;
                freeSamples = capacity_ - used;
                if (count <= freeSamples) {
                    break;
                }
                size_t drop = count - freeSamples;
                if (drop > used) {
                    drop = used;
                }
                if (tail_.compare_exchange_weak(tail, tail + drop, std::memory_order_release,
                                                std::memory_order_relaxed)) {
                    dropped += drop;
                    break;
                }
            }
        }
        if (dropped > 0) {
            droppedSamples_.fetch_add(dropped, std::memory_order_relaxed);
            overruns_.fetch_add(1, std::memory_order_relaxed);
        }

        const size_t pos = head & mask_;
        const size_t first = (capacity_ - pos < count) ? capacity_ - pos : count;
        for (size_t i = 0; i < first; ++i) {
            data_[pos + i].store(src[i], std::memory_order_relaxed);
        }
        for (size_t i = first; i < count; ++i) {
            data_[i - first].store(src[i], std::memory_order_relaxed);
        }
        head_.store(head + count, std::memory_order_release);
        return count;
    }

    /* Consumer side.  Returns the number of samples actually read.
     *
     * The cursor is published with compare_exchange, never a plain store: the
     * producer's drop-oldest overrun path also advances tail, so a consumer
     * that blindly stored its stale snapshot could move the cursor backwards
     * and corrupt fill/free accounting.  The copy happens before the CAS; if
     * the CAS fails, a producer may have stolen (and overwritten) cells under
     * the copy, so the data is discarded and the read retried from the new
     * cursor.  A bounded retry count prevents livelock under sustained
     * overrun. */
    size_t pop(float* dst, size_t count) noexcept {
        if (dst == nullptr || count == 0) {
            return 0;
        }
        for (int attempt = 0; attempt < kMaxPopAttempts; ++attempt) {
            size_t tail = tail_.load(std::memory_order_acquire);
            const size_t head = head_.load(std::memory_order_acquire);
            const size_t available = head - tail;
            /* Defensive clamp: a torn read across a control-plane reset must
             * never let the copy index past the preallocated block. */
            const size_t used = available < capacity_ ? available : capacity_;
            if (used == 0) {
                return 0;
            }
            const size_t toRead = (count < used) ? count : used;
            const size_t pos = tail & mask_;
            const size_t first = (capacity_ - pos < toRead) ? capacity_ - pos : toRead;
            for (size_t i = 0; i < first; ++i) {
                dst[i] = data_[pos + i].load(std::memory_order_relaxed);
            }
            for (size_t i = first; i < toRead; ++i) {
                dst[i] = data_[i - first].load(std::memory_order_relaxed);
            }
            /* Strong CAS: the tail is monotonic, so a spurious failure would
             * only burn a retry and occasionally zero-fill a callback. */
            if (tail_.compare_exchange_strong(tail, tail + toRead, std::memory_order_release,
                                              std::memory_order_relaxed)) {
                return toRead;
            }
            /* tail_ was refreshed by the failed CAS; retry from there. */
        }
        return 0;
    }

    /* Wait-free snapshot, safe from any thread (telemetry overlay).  A control
     * plane reset() (decoder swap) can move tail between the two loads; clamp
     * that torn read to empty so accounting never reports a bogus fill. */
    size_t fillLevel() const noexcept {
        const size_t head = head_.load(std::memory_order_acquire);
        const size_t tail = tail_.load(std::memory_order_acquire);
        const size_t used = head - tail;
        return used <= capacity_ ? used : 0u;
    }

    size_t freeLevel() const noexcept { return capacity_ - fillLevel(); }

    bool empty() const noexcept { return fillLevel() == 0; }
    bool full() const noexcept { return fillLevel() == capacity_; }

    uint64_t overruns() const noexcept { return overruns_.load(std::memory_order_relaxed); }
    uint64_t droppedSamples() const noexcept {
        return droppedSamples_.load(std::memory_order_relaxed);
    }

    /* Control plane only (engine stop/start, decoder swap): drains the ring by
     * advancing tail to head.  Cursors are monotonic and are never zeroed, so
     * a concurrent consumer/producer can only observe data disappearing, not
     * an underflowing head-tail difference. */
    void reset() noexcept {
        for (;;) {
            const size_t head = head_.load(std::memory_order_acquire);
            size_t tail = tail_.load(std::memory_order_acquire);
            if (tail == head) {
                break;
            }
            if (tail_.compare_exchange_weak(tail, head, std::memory_order_release,
                                            std::memory_order_relaxed)) {
                break;
            }
        }
        overruns_.store(0, std::memory_order_relaxed);
        droppedSamples_.store(0, std::memory_order_relaxed);
    }

private:
    static constexpr int kMaxPopAttempts = 16;

    std::unique_ptr<std::atomic<float>[]> data_;
    size_t capacity_;
    size_t mask_;
    alignas(64) std::atomic<size_t> head_{0};
    alignas(64) std::atomic<size_t> tail_{0};
    std::atomic<uint64_t> overruns_{0};
    std::atomic<uint64_t> droppedSamples_{0};
};

}  // namespace karaoke::audio

#endif  // KARAOKE_AUDIO_SPSC_RING_H
