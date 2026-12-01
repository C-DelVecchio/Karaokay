/*
 * stream_fake.h - deterministic fake Oboe streams for the desktop harness.
 *
 * FakeStreamFactory owns one input and one output stream and can pump them
 * according to two independent simulated clocks (producer/consumer ppm), so
 * the drift guard is exercised through the real engine callbacks rather than a
 * synthetic stand-in for them.
 */
#ifndef KARAOKE_AUDIO_STREAM_FAKE_H
#define KARAOKE_AUDIO_STREAM_FAKE_H

#include <cstdint>
#include <memory>
#include <vector>

#include "audio_streams.h"

namespace karaoke::audio {

struct FakeStreamConfig {
    int32_t inputBurst = 192;
    int32_t outputBurst = 192;
    double producerPpm = 0.0;  // USB ADC clock error vs 48 kHz
    double consumerPpm = 0.0;  // HDMI DAC clock error vs 48 kHz
    int32_t inputChannels = 1;
    int32_t outputChannels = 2;
    int32_t maxBurst = 4096;
};

class FakeOutputStream : public OutputStream {
public:
    explicit FakeOutputStream(const FakeStreamConfig& config);

    bool open(const StreamConfig& config) override;
    void close() override;
    bool start() override;
    void stop() override;
    int32_t framesPerBurst() const override { return framesPerBurst_; }
    int32_t setBufferSizeInFrames(int32_t frames) override;
    int32_t bufferSizeInFrames() const override { return bufferSizeFrames_; }
    bool isOpen() const override { return open_; }
    bool isExclusive() const override { return exclusive_; }
    StreamDirection direction() const override { return StreamDirection::Output; }
    void setCallback(OutputCallback callback, void* context) override;

    /* Harness hook: run one output callback (captured for assertions). */
    void fire(int32_t frames);

    const float* lastOutput() const { return capture_.data(); }
    int32_t lastFrames() const { return lastFrames_; }
    int32_t callbackCount() const { return callbackCount_; }

private:
    FakeStreamConfig fakeConfig_;
    OutputCallback callback_ = nullptr;
    void* context_ = nullptr;
    std::vector<float> capture_;
    int32_t framesPerBurst_ = 192;
    int32_t bufferSizeFrames_ = 384;
    int32_t lastFrames_ = 0;
    int32_t callbackCount_ = 0;
    bool open_ = false;
    bool running_ = false;
    bool exclusive_ = false;
};

class FakeInputStream : public InputStream {
public:
    explicit FakeInputStream(const FakeStreamConfig& config);

    bool open(const StreamConfig& config) override;
    void close() override;
    bool start() override;
    void stop() override;
    int32_t framesPerBurst() const override { return framesPerBurst_; }
    int32_t setBufferSizeInFrames(int32_t frames) override;
    int32_t bufferSizeInFrames() const override { return bufferSizeFrames_; }
    bool isOpen() const override { return open_; }
    bool isExclusive() const override { return exclusive_; }
    StreamDirection direction() const override { return StreamDirection::Input; }
    void setCallback(InputCallback callback, void* context) override;

    /* Harness hook: run one input callback with a generated 440 Hz test tone. */
    void fire(int32_t frames);
    /* Harness hook: run one callback with caller-provided mono samples. */
    void fireWith(const float* mono, int32_t frames);

    int32_t callbackCount() const { return callbackCount_; }

private:
    FakeStreamConfig fakeConfig_;
    InputCallback callback_ = nullptr;
    void* context_ = nullptr;
    std::vector<float> signal_;
    double phase_ = 0.0;
    int32_t framesPerBurst_ = 192;
    int32_t bufferSizeFrames_ = 384;
    int32_t callbackCount_ = 0;
    bool open_ = false;
    bool running_ = false;
    bool exclusive_ = false;
};

class FakeStreamFactory : public StreamFactory {
public:
    explicit FakeStreamFactory(const FakeStreamConfig& config = {});

    std::unique_ptr<OutputStream> createOutputStream() override;
    std::unique_ptr<InputStream> createInputStream() override;

    FakeOutputStream* outputStream() const { return output_; }
    FakeInputStream* inputStream() const { return input_; }
    const FakeStreamConfig& config() const { return config_; }

    /* Runs both streams against two independent simulated clocks. */
    void pump(double simulatedSeconds);
    void pumpInput(int32_t frames = -1);
    void pumpOutput(int32_t frames = -1);

private:
    FakeStreamConfig config_;
    /* Non-owning: the engine owns the streams created by this factory. */
    FakeOutputStream* output_ = nullptr;
    FakeInputStream* input_ = nullptr;
};

}  // namespace karaoke::audio

#endif  // KARAOKE_AUDIO_STREAM_FAKE_H
