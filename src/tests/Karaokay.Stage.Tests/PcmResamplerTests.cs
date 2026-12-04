using Karaokay.Stage.Core.Video;

namespace Karaokay.Stage.Tests;

/// <summary>Pure tests for the YouTube PCM format conversion (Slice 8 audit M1).</summary>
public sealed class PcmResamplerTests
{
    private const int TargetRate = PcmResampler.TargetSampleRate;

    [Fact]
    public void Stereo48kIsAPassthrough()
    {
        var converter = new PcmResampler(TargetRate, 2);
        float[] input = [0.1f, 0.2f, 0.3f, 0.4f, 0.5f, 0.6f];
        var output = new float[input.Length];

        int frames = converter.Convert(input, 3, output);

        Assert.Equal(3, frames);
        Assert.Equal(input, output);
    }

    [Fact]
    public void Mono48kIsDuplicatedToStereo()
    {
        var converter = new PcmResampler(TargetRate, 1);
        float[] input = [0.25f, -0.5f];
        var output = new float[4];

        int frames = converter.Convert(input, 2, output);

        Assert.Equal(2, frames);
        Assert.Equal([0.25f, 0.25f, -0.5f, -0.5f], output);
    }

    [Fact]
    public void Stereo441kKeepsBothChannelsAndConvertsTheRate()
    {
        var converter = new PcmResampler(44_100, 2);
        const int inputFrames = 44_100;
        var input = new float[inputFrames * 2];
        for (int frame = 0; frame < inputFrames; frame++)
        {
            input[frame * 2] = 0.25f;
            input[frame * 2 + 1] = -0.25f;
        }

        var output = new float[converter.MaxOutputFrames(inputFrames) * PcmResampler.OutputChannels];
        int frames = converter.Convert(input, inputFrames, output);

        // One second at 44.1 kHz becomes one second at 48 kHz, less the one-frame interpolation carry.
        Assert.InRange(frames, 47_999, 48_000);
        for (int frame = 0; frame < frames; frame++)
        {
            Assert.Equal(0.25f, output[frame * 2]);
            Assert.Equal(-0.25f, output[frame * 2 + 1]);
        }
    }

    [Fact]
    public void Mono441kIsResampledAndDuplicatedAcrossBufferBoundaries()
    {
        var converter = new PcmResampler(44_100, 1);
        const int chunkFrames = 441;
        float[] input = Enumerable.Repeat(0.5f, chunkFrames).ToArray();
        var output = new float[converter.MaxOutputFrames(chunkFrames) * PcmResampler.OutputChannels];
        int totalFrames = 0;

        for (int chunk = 0; chunk < 100; chunk++)
        {
            int frames = converter.Convert(input, chunkFrames, output);
            totalFrames += frames;
            for (int frame = 0; frame < frames; frame++)
            {
                Assert.Equal(0.5f, output[frame * 2]);
                Assert.Equal(0.5f, output[frame * 2 + 1]);
            }
        }

        // 44,100 input frames at 44.1 kHz become ~48,000 output frames at 48 kHz.
        Assert.InRange(totalFrames, 47_999, 48_001);
    }

    [Fact]
    public void IntegerRateRatioProducesTheExpectedFrameCount()
    {
        var converter = new PcmResampler(96_000, 2);
        const int inputFrames = 9_600;
        var input = new float[inputFrames * 2];
        var output = new float[converter.MaxOutputFrames(inputFrames) * PcmResampler.OutputChannels];

        int frames = converter.Convert(input, inputFrames, output);

        // 96 kHz → 48 kHz is a 2:1 downsample, with one held tail frame.
        Assert.InRange(frames, 4_799, 4_800);
    }

    [Fact]
    public void RampAcrossTwoChunksTracksInterpolatedValues()
    {
        var converter = new PcmResampler(44_100, 1);
        const int chunkFrames = 4_410;
        const double step = 44_100.0 / 48_000.0;
        var output = new float[converter.MaxOutputFrames(chunkFrames) * PcmResampler.OutputChannels];
        int outputIndex = 0;

        for (int chunk = 0; chunk < 2; chunk++)
        {
            var input = new float[chunkFrames];
            for (int frame = 0; frame < chunkFrames; frame++)
            {
                int globalFrame = (chunk * chunkFrames) + frame;
                input[frame] = globalFrame * 0.001f;
            }

            int frames = converter.Convert(input, chunkFrames, output);
            for (int frame = 0; frame < frames; frame++)
            {
                // Input value == global frame index · 0.001, so linear interpolation at output
                // position k·step has the exact expected value k·step·0.001. A carry reset at the
                // chunk boundary or a nearest-neighbour regression would miss this.
                float expected = (float)(outputIndex * step * 0.001);
                Assert.True(
                    Math.Abs(output[frame * 2] - expected) <= 1e-4f,
                    FormattableString.Invariant(
                        $"left @ {outputIndex}: expected {expected:R} but got {output[frame * 2]:R}."));
                Assert.True(
                    Math.Abs(output[frame * 2 + 1] - expected) <= 1e-4f,
                    FormattableString.Invariant(
                        $"right @ {outputIndex}: expected {expected:R} but got {output[frame * 2 + 1]:R}."));
                outputIndex++;
            }
        }

        Assert.InRange(outputIndex, 9_599, 9_601);
    }

    [Fact]
    public void MoreThanTwoChannelsIsRejectedExplicitly()
    {
        PcmFormatException error = Assert.Throws<PcmFormatException>(() => new PcmResampler(48_000, 3));
        Assert.Contains("only mono and stereo", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void InvalidRateIsRejected()
    {
        Assert.Throws<PcmFormatException>(() => new PcmResampler(0, 2));
    }

    [Fact]
    public void ResetClearsTheInterpolationCarry()
    {
        var converter = new PcmResampler(44_100, 1);
        var input = Enumerable.Repeat(0.25f, 441).ToArray();
        var output = new float[converter.MaxOutputFrames(441) * PcmResampler.OutputChannels];

        int first = converter.Convert(input, 441, output);
        converter.Reset();
        int second = converter.Convert(input, 441, output);

        Assert.InRange(first, 479, 480);
        Assert.Equal(first, second);
    }
}
