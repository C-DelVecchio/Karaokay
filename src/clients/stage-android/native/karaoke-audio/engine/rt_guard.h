/*
 * rt_guard.h - debug-only real-time discipline guard (Slice 7 DoD #4).
 *
 * The CMake option KARAOKE_AUDIO_RT_GUARD defaults OFF, so release builds pay
 * nothing at runtime.  The desktop test flavor forces it ON, because the gtest
 * harness is the thing that needs to observe violations.  When defined:
 *   - every global operator new / new[] increments the allocation counter;
 *   - every rt::Mutex acquisition increments the lock counter.
 *
 * The counters are thread-local-gated: allocations made by control-plane
 * threads (decoder thread, UI, gtest) while the audio thread is inside its
 * section are NOT counted, which is what "no allocation in the callback"
 * means.  In release builds RealtimeSection is an empty inline object, so the
 * production audio path pays nothing.
 */
#ifndef KARAOKE_AUDIO_RT_GUARD_H
#define KARAOKE_AUDIO_RT_GUARD_H

#include <atomic>
#include <cstddef>
#include <cstdint>
#include <mutex>

#ifndef KARAOKE_AUDIO_RT_GUARD
#define KARAOKE_AUDIO_RT_GUARD 0
#endif

namespace karaoke::rt {

#if KARAOKE_AUDIO_RT_GUARD

struct Counters {
    std::atomic<uint64_t> allocations{0};
    std::atomic<uint64_t> deallocations{0};
    std::atomic<uint64_t> lockAcquisitions{0};
    std::atomic<uint64_t> sectionEntries{0};
};

Counters& counters();
void resetCounters();

bool inRealtimeSection() noexcept;
void noteAllocation(std::size_t size) noexcept;
void noteDeallocation(std::size_t size) noexcept;
void noteLock() noexcept;

/* Marks the calling thread as running real-time audio code. */
class RealtimeSection {
public:
    RealtimeSection() noexcept;
    ~RealtimeSection();
    RealtimeSection(const RealtimeSection&) = delete;
    RealtimeSection& operator=(const RealtimeSection&) = delete;

private:
    bool active_ = false;
};

#else

class RealtimeSection {
public:
    RealtimeSection() noexcept = default;
    ~RealtimeSection() = default;
    RealtimeSection(const RealtimeSection&) = delete;
    RealtimeSection& operator=(const RealtimeSection&) = delete;
};

#endif  // KARAOKE_AUDIO_RT_GUARD

/* Control-plane mutex that participates in the guard.  Audio callbacks must
 * never touch one, and if they do the test observes a lock acquisition. */
class Mutex {
public:
    void lock() {
#if KARAOKE_AUDIO_RT_GUARD
        if (inRealtimeSection()) {
            noteLock();
        }
#endif
        mutex_.lock();
    }

    void unlock() { mutex_.unlock(); }

    bool tryLock() { return mutex_.try_lock(); }

private:
    std::mutex mutex_;
};

class LockGuard {
public:
    explicit LockGuard(Mutex& mutex) : mutex_(mutex) { mutex_.lock(); }
    ~LockGuard() { mutex_.unlock(); }
    LockGuard(const LockGuard&) = delete;
    LockGuard& operator=(const LockGuard&) = delete;

private:
    Mutex& mutex_;
};

}  // namespace karaoke::rt

#endif  // KARAOKE_AUDIO_RT_GUARD_H
