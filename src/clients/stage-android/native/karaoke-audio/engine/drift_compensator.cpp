#include "drift_compensator.h"

#include <algorithm>
#include <cmath>

namespace karaoke::audio {

DriftCompensator::DriftCompensator(const DriftConfig& config) : config_(config) {
    if (config_.capacityFrames <= 0) {
        config_.capacityFrames = 8192;
    }
    if (config_.sampleRate <= 0) {
        config_.sampleRate = 48000;
    }
    if (config_.maxBlockFrames <= 0) {
        config_.maxBlockFrames = 1024;
    }
    targetFill_ = config_.capacityFrames / 2;
    lowMark_ = static_cast<int32_t>(std::lround(config_.lowRatio * config_.capacityFrames));
    highMark_ = static_cast<int32_t>(std::lround(config_.highRatio * config_.capacityFrames));
    windowFrames_ = config_.correctionWindowFrames > 0 ? config_.correctionWindowFrames
                                                       : config_.sampleRate / 10;
    scratch_ = std::make_unique<float[]>(static_cast<size_t>(config_.maxBlockFrames) + 1);
}

void DriftCompensator::reset() noexcept {
    framesConsumed_.store(0, std::memory_order_relaxed);
    lastCorrectionFrame_.store(-1, std::memory_order_relaxed);
    correctionsTotal_.store(0, std::memory_order_relaxed);
    duplicates_.store(0, std::memory_order_relaxed);
    drops_.store(0, std::memory_order_relaxed);
    underruns_.store(0, std::memory_order_relaxed);
    fillFrames_.store(0, std::memory_order_relaxed);

    /* Seqlock write section: keep the sequence even for snapshots. */
    const uint32_t seq = historySeq_.load(std::memory_order_relaxed);
    historySeq_.store(seq + 1, std::memory_order_release);
    for (int i = 0; i < kHistorySize; ++i) {
        history_[i].store(0, std::memory_order_relaxed);
    }
    historyNext_.store(0, std::memory_order_relaxed);
    historyCount_.store(0, std::memory_order_relaxed);
    historySeq_.store(seq + 2, std::memory_order_release);
}

void DriftCompensator::recordCorrection() noexcept {
    publishCorrection(framesConsumed_.load(std::memory_order_relaxed));
}

void DriftCompensator::publishCorrection(int64_t frame) noexcept {
    /* Publish the monotonically increasing total before the history entry so
     * snapshot() readers that observe the new window also observe the count. */
    correctionsTotal_.fetch_add(1, std::memory_order_relaxed);
    lastCorrectionFrame_.store(frame, std::memory_order_relaxed);

    /* Single-writer seqlock: odd sequence while history_ is inconsistent. */
    const uint32_t seq = historySeq_.load(std::memory_order_relaxed);
    historySeq_.store(seq + 1, std::memory_order_release);

    const int next = historyNext_.load(std::memory_order_relaxed);
    history_[next].store(frame, std::memory_order_relaxed);
    historyNext_.store((next + 1) % kHistorySize, std::memory_order_relaxed);
    const int count = historyCount_.load(std::memory_order_relaxed);
    if (count < kHistorySize) {
        historyCount_.store(count + 1, std::memory_order_relaxed);
    }

    historySeq_.store(seq + 2, std::memory_order_release);
}

void DriftCompensator::read(FloatRing& ring, float* dst, int32_t frames) noexcept {
    if (dst == nullptr || frames <= 0) {
        return;
    }
    if (frames > config_.maxBlockFrames) {
        frames = config_.maxBlockFrames;
    }

    const size_t fillBefore = ring.fillLevel();
    const int64_t consumed = framesConsumed_.load(std::memory_order_relaxed);
    const int64_t lastCorrection = lastCorrectionFrame_.load(std::memory_order_relaxed);
    const bool rateLimitOpen = lastCorrection < 0 || (consumed - lastCorrection) >= windowFrames_;

    int mode = 0;  // +1 duplicate (insert time), -1 drop (remove time)
    if (rateLimitOpen) {
        if (static_cast<int64_t>(fillBefore) < lowMark_ &&
            fillBefore >= static_cast<size_t>(frames)) {
            mode = 1;
        } else if (static_cast<int64_t>(fillBefore) > highMark_) {
            mode = -1;
        }
    }

    if (mode == 1) {
        const size_t want = static_cast<size_t>(frames) - 1;
        const size_t got = ring.pop(dst, want);
        if (got < want) {
            std::fill(dst + got, dst + want, 0.0f);
            underruns_.fetch_add(1, std::memory_order_relaxed);
        }
        dst[frames - 1] = frames >= 2 ? dst[frames - 2] : 0.0f;
        duplicates_.fetch_add(1, std::memory_order_relaxed);
        recordCorrection();
    } else if (mode == -1) {
        float* scratch = scratch_.get();
        const size_t want = static_cast<size_t>(frames) + 1;
        const size_t got = ring.pop(scratch, want);
        if (got >= want) {
            for (int32_t i = 0; i < frames; ++i) {
                dst[i] = scratch[i + 1];
            }
            drops_.fetch_add(1, std::memory_order_relaxed);
            recordCorrection();
        } else {
            for (size_t i = 0; i < got; ++i) {
                dst[i] = scratch[i];
            }
            std::fill(dst + got, dst + frames, 0.0f);
            underruns_.fetch_add(1, std::memory_order_relaxed);
        }
    } else {
        const size_t got = ring.pop(dst, static_cast<size_t>(frames));
        if (got < static_cast<size_t>(frames)) {
            std::fill(dst + got, dst + frames, 0.0f);
            underruns_.fetch_add(1, std::memory_order_relaxed);
        }
    }

    const int64_t advanced = consumed + frames;
    framesConsumed_.store(advanced, std::memory_order_relaxed);
    fillFrames_.store(static_cast<int32_t>(ring.fillLevel()), std::memory_order_relaxed);
}

DriftTelemetry DriftCompensator::snapshot(const FloatRing& ring) const noexcept {
    DriftTelemetry telemetry;
    telemetry.capacityFrames = config_.capacityFrames;
    telemetry.targetFillFrames = targetFill_;
    telemetry.lowMarkFrames = lowMark_;
    telemetry.highMarkFrames = highMark_;
    telemetry.fillFrames = static_cast<int32_t>(ring.fillLevel());
    telemetry.fillRatio = telemetry.capacityFrames > 0
                              ? static_cast<float>(telemetry.fillFrames) /
                                    static_cast<float>(telemetry.capacityFrames)
                              : 0.0f;
    telemetry.correctionsTotal = 0;
    telemetry.duplicates = duplicates_.load(std::memory_order_relaxed);
    telemetry.drops = drops_.load(std::memory_order_relaxed);
    telemetry.underruns = underruns_.load(std::memory_order_relaxed);
    telemetry.overruns = ring.overruns();
    telemetry.framesConsumed = framesConsumed_.load(std::memory_order_relaxed);

    const int64_t initialNow = telemetry.framesConsumed;
    uint32_t recent = 0;
    int64_t windowNow = initialNow;
    /* Seqlock read: bounded retries because the writer is the audio callback.
     * If every attempt loses the race the snapshot reports zero for this call;
     * the next snapshot picks up the published window (a correction is rare,
     * so sustained contention is not expected). */
    for (int attempt = 0; attempt < 8; ++attempt) {
        const uint32_t begin = historySeq_.load(std::memory_order_acquire);
        if ((begin & 1u) != 0u) {
            continue;
        }
        const int count = historyCount_.load(std::memory_order_relaxed);
        const int next = historyNext_.load(std::memory_order_relaxed);
        /* Read the clock inside the retry: a correction published after an
         * earlier read must not appear "in the future" relative to the window
         * (negative age), or the count could exceed the rate limit. */
        const int64_t now = framesConsumed_.load(std::memory_order_relaxed);
        uint32_t candidate = 0;
        for (int i = 0; i < count; ++i) {
            const int index = (next - 1 - i + (kHistorySize * 2)) % kHistorySize;
            const int64_t frame = history_[index].load(std::memory_order_relaxed);
            if (frame <= now && now - frame <= config_.sampleRate) {
                ++candidate;
            }
        }
        std::atomic_thread_fence(std::memory_order_acquire);
        if (historySeq_.load(std::memory_order_acquire) == begin) {
            recent = candidate;
            windowNow = now;
            break;
        }
    }
    telemetry.correctionsLastSecond = recent;
    telemetry.framesConsumed = windowNow;
    /* Loaded after the history snapshot so a reader can never see a new
     * correction in the window but an older total: the total is published
     * before the seqlock's even sequence. */
    telemetry.correctionsTotal = correctionsTotal_.load(std::memory_order_relaxed);
    return telemetry;
}

}  // namespace karaoke::audio
