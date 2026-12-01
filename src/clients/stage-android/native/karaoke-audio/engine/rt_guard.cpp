#include "rt_guard.h"

#include <cstdlib>
#include <new>

#if KARAOKE_AUDIO_RT_GUARD

namespace {

thread_local int g_rtDepth = 0;

karaoke::rt::Counters g_counters;

}  // namespace

namespace karaoke::rt {

Counters& counters() { return g_counters; }

void resetCounters() {
    g_counters.allocations.store(0, std::memory_order_relaxed);
    g_counters.deallocations.store(0, std::memory_order_relaxed);
    g_counters.lockAcquisitions.store(0, std::memory_order_relaxed);
    g_counters.sectionEntries.store(0, std::memory_order_relaxed);
}

bool inRealtimeSection() noexcept { return g_rtDepth > 0; }

void noteAllocation(std::size_t size) noexcept {
    (void)size;
    g_counters.allocations.fetch_add(1, std::memory_order_relaxed);
}

void noteDeallocation(std::size_t size) noexcept {
    (void)size;
    g_counters.deallocations.fetch_add(1, std::memory_order_relaxed);
}

void noteLock() noexcept { g_counters.lockAcquisitions.fetch_add(1, std::memory_order_relaxed); }

RealtimeSection::RealtimeSection() noexcept : active_(g_rtDepth == 0) {
    ++g_rtDepth;
    if (active_) {
        g_counters.sectionEntries.fetch_add(1, std::memory_order_relaxed);
    }
}

RealtimeSection::~RealtimeSection() { --g_rtDepth; }

}  // namespace karaoke::rt

/* Global allocation hooks: any C++ heap traffic from inside a real-time
 * section is recorded.  std::malloc is used underneath so the hook itself is
 * allocation-free apart from the user's request. */
void* operator new(std::size_t size) {
    if (karaoke::rt::inRealtimeSection()) {
        karaoke::rt::noteAllocation(size);
    }
    if (void* p = std::malloc(size == 0 ? 1 : size)) {
        return p;
    }
    throw std::bad_alloc();
}

void* operator new[](std::size_t size) { return ::operator new(size); }

void* operator new(std::size_t size, const std::nothrow_t&) noexcept {
    if (karaoke::rt::inRealtimeSection()) {
        karaoke::rt::noteAllocation(size);
    }
    return std::malloc(size == 0 ? 1 : size);
}

void* operator new[](std::size_t size, const std::nothrow_t& tag) noexcept {
    return ::operator new(size, tag);
}

void operator delete(void* ptr) noexcept {
    if (ptr != nullptr && karaoke::rt::inRealtimeSection()) {
        karaoke::rt::noteDeallocation(0);
    }
    std::free(ptr);
}

void operator delete[](void* ptr) noexcept { ::operator delete(ptr); }

void operator delete(void* ptr, std::size_t size) noexcept {
    if (ptr != nullptr && karaoke::rt::inRealtimeSection()) {
        karaoke::rt::noteDeallocation(size);
    }
    std::free(ptr);
}

void operator delete[](void* ptr, std::size_t size) noexcept { ::operator delete(ptr, size); }

void operator delete(void* ptr, const std::nothrow_t&) noexcept { ::operator delete(ptr); }

void operator delete[](void* ptr, const std::nothrow_t&) noexcept { ::operator delete(ptr); }

#endif  // KARAOKE_AUDIO_RT_GUARD
