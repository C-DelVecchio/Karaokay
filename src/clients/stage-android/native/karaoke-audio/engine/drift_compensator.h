/*
 * drift_compensator.h - consumer-side USB->HDMI clock drift correction.
 *
 * After each output callback has consumed its burst, the fill level of the mic
 * ring decides whether one sample of time must be inserted (fill below 35 %)
 * or removed (fill above 65 %).  Corrections are rate limited to one per
 * 100 ms, which bounds the speed error to 0.1 % -- inaudible and stable.
 * Telemetry is published through atomics for the debug overlay.
 */
#ifndef KARAOKE_AUDIO_DRIFT_COMPENSATOR_H
#define KARAOKE_AUDIO_DRIFT_COMPENSATOR_H

#include <atomic>
#include <cstdint>
#include <memory>

#include "spsc_ring.h"

#ifndef KARAOKE_AUDIO_TESTING
#define KARAOKE_AUDIO_TESTING 0
#endif

namespace karaoke::audio {

struct DriftConfig {
    int32_t capacityFrames = 8192;
    int32_t sampleRate = 48000;
    double lowRatio = 0.35;
    double highRatio = 0.65;
    int32_t correctionWindowFrames = 0;  // 0 -> sampleRate / 10 (100 ms)
    int32_t maxBlockFrames = 1024;
};

struct DriftTelemetry {
    int32_t fillFrames = 0;
    int32_t capacityFrames = 0;
    int32_t targetFillFrames = 0;
    int32_t lowMarkFrames = 0;
    int32_t highMarkFrames = 0;
    float fillRatio = 0.0f;
    uint64_t correctionsTotal = 0;
    uint32_t correctionsLastSecond = 0;
    uint64_t duplicates = 0;
    uint64_t drops = 0;
    uint64_t underruns = 0;
    uint64_t overruns = 0;
    int64_t framesConsumed = 0;
};

class DriftCompensator {
public:
    explicit DriftCompensator(const DriftConfig& config = {});

    DriftCompensator(const DriftCompensator&) = delete;
    DriftCompensator& operator=(const DriftCompensator&) = delete;

    /* Consumer side of the audio callback: writes exactly `frames` mic
     * samples into dst, applying at most one drift correction. */
    void read(FloatRing& ring, float* dst, int32_t frames) noexcept;

    DriftTelemetry snapshot(const FloatRing& ring) const noexcept;

    int32_t lowMarkFrames() const noexcept { return lowMark_; }
    int32_t highMarkFrames() const noexcept { return highMark_; }
    int32_t targetFillFrames() const noexcept { return targetFill_; }
    int32_t capacityFrames() const noexcept { return config_.capacityFrames; }

    int64_t framesConsumed() const noexcept {
        return framesConsumed_.load(std::memory_order_relaxed);
    }
    uint64_t correctionsTotal() const noexcept {
        return correctionsTotal_.load(std::memory_order_relaxed);
    }
    int64_t lastCorrectionFrame() const noexcept {
        return lastCorrectionFrame_.load(std::memory_order_relaxed);
    }

    /* Control plane only. */
    void reset() noexcept;

#if KARAOKE_AUDIO_TESTING
    /* Test seam: publish a correction at an arbitrary frame index so tests can
     * exercise the future-frame exclusion path of snapshot(). */
    void publishCorrectionForTest(int64_t frame) noexcept { publishCorrection(frame); }
#endif

private:
    void recordCorrection() noexcept;
    void publishCorrection(int64_t frame) noexcept;

    static constexpr int kHistorySize = 256;

    DriftConfig config_;
    int32_t lowMark_ = 0;
    int32_t highMark_ = 0;
    int32_t targetFill_ = 0;
    int32_t windowFrames_ = 0;
    std::unique_ptr<float[]> scratch_;

    std::atomic<int64_t> framesConsumed_{0};
    std::atomic<int64_t> lastCorrectionFrame_{-1};
    std::atomic<uint64_t> correctionsTotal_{0};
    std::atomic<uint64_t> duplicates_{0};
    std::atomic<uint64_t> drops_{0};
    std::atomic<uint64_t> underruns_{0};
    std::atomic<int32_t> fillFrames_{0};

    /* Correction timestamps in consumed-frame units, ascending modulo the
     * circular index.  The audio thread is the single writer; snapshot() runs
     * on the UI thread, so the trio (history_, historyCount_, historyNext_) is
     * published through a single-writer seqlock.  The timestamps themselves are
     * atomics so the concurrent reads are not a C++ data race; the sequence
     * counter gives readers a consistent window (old or new, never torn). */
    std::atomic<uint32_t> historySeq_{0};
    std::atomic<int64_t> history_[kHistorySize] = {};
    std::atomic<int> historyNext_{0};
    std::atomic<int> historyCount_{0};
};

}  // namespace karaoke::audio

#endif  // KARAOKE_AUDIO_DRIFT_COMPENSATOR_H
