#include "stream_fake.h"

#include <algorithm>
#include <cmath>

#ifndef KARAOKE_AUDIO_SAMPLE_RATE
#define KARAOKE_AUDIO_SAMPLE_RATE 48000
#endif

namespace karaoke::audio {
namespace {

constexpr double kTwoPi = 6.28318530717958647692;
constexpr double kToneHz = 440.0;

}  // namespace

FakeOutputStream::FakeOutputStream(const FakeStreamConfig& config) : fakeConfig_(config) {}

bool FakeOutputStream::open(const StreamConfig& config) {
    framesPerBurst_ = config.framesPerBurst > 0 ? config.framesPerBurst : fakeConfig_.outputBurst;
    bufferSizeFrames_ = framesPerBurst_ * 2;
    exclusive_ = config.exclusivePreferred;
    capture_.assign(static_cast<size_t>(fakeConfig_.maxBurst) * 2, 0.0f);
    open_ = true;
    return true;
}

void FakeOutputStream::close() {
    open_ = false;
    running_ = false;
}

bool FakeOutputStream::start() {
    running_ = open_;
    return open_;
}

void FakeOutputStream::stop() { running_ = false; }

int32_t FakeOutputStream::setBufferSizeInFrames(int32_t frames) {
    bufferSizeFrames_ = frames;
    return bufferSizeFrames_;
}

void FakeOutputStream::setCallback(OutputCallback callback, void* context) {
    callback_ = callback;
    context_ = context;
}

void FakeOutputStream::fire(int32_t frames) {
    if (!running_ || callback_ == nullptr || frames <= 0) {
        return;
    }
    if (frames > fakeConfig_.maxBurst) {
        frames = fakeConfig_.maxBurst;
    }
    std::fill(capture_.begin(), capture_.begin() + static_cast<size_t>(frames) * 2, 0.0f);
    callback_(context_, capture_.data(), frames);
    lastFrames_ = frames;
    ++callbackCount_;
}

FakeInputStream::FakeInputStream(const FakeStreamConfig& config) : fakeConfig_(config) {}

bool FakeInputStream::open(const StreamConfig& config) {
    framesPerBurst_ = config.framesPerBurst > 0 ? config.framesPerBurst : fakeConfig_.inputBurst;
    bufferSizeFrames_ = framesPerBurst_ * 2;
    exclusive_ = config.exclusivePreferred;
    signal_.assign(static_cast<size_t>(fakeConfig_.maxBurst), 0.0f);
    open_ = true;
    return true;
}

void FakeInputStream::close() {
    open_ = false;
    running_ = false;
}

bool FakeInputStream::start() {
    running_ = open_;
    return open_;
}

void FakeInputStream::stop() { running_ = false; }

int32_t FakeInputStream::setBufferSizeInFrames(int32_t frames) {
    bufferSizeFrames_ = frames;
    return bufferSizeFrames_;
}

void FakeInputStream::setCallback(InputCallback callback, void* context) {
    callback_ = callback;
    context_ = context;
}

void FakeInputStream::fire(int32_t frames) {
    if (!running_ || callback_ == nullptr || frames <= 0) {
        return;
    }
    if (frames > fakeConfig_.maxBurst) {
        frames = fakeConfig_.maxBurst;
    }
    for (int32_t i = 0; i < frames; ++i) {
        signal_[static_cast<size_t>(i)] = static_cast<float>(0.1 * std::sin(phase_ * kTwoPi));
        phase_ += kToneHz / static_cast<double>(KARAOKE_AUDIO_SAMPLE_RATE);
        if (phase_ >= 1.0) {
            phase_ -= 1.0;
        }
    }
    callback_(context_, signal_.data(), frames);
    ++callbackCount_;
}

void FakeInputStream::fireWith(const float* mono, int32_t frames) {
    if (!running_ || callback_ == nullptr || mono == nullptr || frames <= 0) {
        return;
    }
    if (frames > fakeConfig_.maxBurst) {
        frames = fakeConfig_.maxBurst;
    }
    callback_(context_, mono, frames);
    ++callbackCount_;
}

FakeStreamFactory::FakeStreamFactory(const FakeStreamConfig& config) : config_(config) {}

std::unique_ptr<OutputStream> FakeStreamFactory::createOutputStream() {
    auto stream = std::make_unique<FakeOutputStream>(config_);
    output_ = stream.get();
    return stream;
}

std::unique_ptr<InputStream> FakeStreamFactory::createInputStream() {
    auto stream = std::make_unique<FakeInputStream>(config_);
    input_ = stream.get();
    return stream;
}

void FakeStreamFactory::pump(double simulatedSeconds) {
    if (!output_ || !input_ || !output_->isOpen() || !input_->isOpen()) {
        return;
    }
    const double produceRate =
        static_cast<double>(KARAOKE_AUDIO_SAMPLE_RATE) * (1.0 + config_.producerPpm * 1e-6);
    const double consumeRate =
        static_cast<double>(KARAOKE_AUDIO_SAMPLE_RATE) * (1.0 + config_.consumerPpm * 1e-6);
    double time = 0.0;
    double nextInput = 0.0;
    double nextOutput = 0.0;
    while (time < simulatedSeconds) {
        if (nextInput <= nextOutput) {
            input_->fire(config_.inputBurst);
            time = nextInput;
            nextInput += static_cast<double>(config_.inputBurst) / produceRate;
        } else {
            output_->fire(config_.outputBurst);
            time = nextOutput;
            nextOutput += static_cast<double>(config_.outputBurst) / consumeRate;
        }
    }
}

void FakeStreamFactory::pumpInput(int32_t frames) {
    if (input_) {
        input_->fire(frames > 0 ? frames : config_.inputBurst);
    }
}

void FakeStreamFactory::pumpOutput(int32_t frames) {
    if (output_) {
        output_->fire(frames > 0 ? frames : config_.outputBurst);
    }
}

std::unique_ptr<StreamFactory> create_fake_factory() {
    return std::make_unique<FakeStreamFactory>();
}

#if !defined(__ANDROID__)
std::unique_ptr<StreamFactory> create_platform_factory() { return create_fake_factory(); }
#endif

}  // namespace karaoke::audio
