namespace Karaokay.Stage.Core.Video;

/// <summary>Raised when decoded PCM cannot be mapped onto the engine's fixed 48 kHz stereo format.</summary>
public sealed class PcmFormatException : Exception
{
    /// <summary>Creates a format rejection with a user-visible reason.</summary>
    public PcmFormatException(string message)
        : base(message)
    {
    }
}

/// <summary>
/// Streaming PCM converter for the YouTube path. The native engine requires interleaved 48 kHz
/// float PCM with one or two channels (docs/ARCHITECTURE.md §6.2 / Slice 8 DoD #2); Slice-5 media is
/// usually stereo AAC at 44.1 kHz, so this class resamples to 48 kHz and duplicates mono to stereo.
/// More than two input channels is rejected rather than silently dropped.
///
/// The conversion is allocation-free per buffer. Rate conversion uses linear interpolation with a
/// one-frame state carry between decode buffers; an exactly-48 kHz input is a straight channel-map
/// passthrough with no interpolation latency.
/// </summary>
public sealed class PcmResampler
{
    /// <summary>The engine's fixed sample rate.</summary>
    public const int TargetSampleRate = 48000;

    /// <summary>The engine's YouTube path always receives stereo float frames.</summary>
    public const int OutputChannels = 2;

    private readonly int _inputSampleRate;
    private readonly int _inputChannels;
    private readonly bool _passthrough;
    private readonly double _step;

    private double _nextPosition;
    private long _bufferStart;
    private long _totalInputFrames;
    private float _previousLeft;
    private float _previousRight;
    private bool _hasPrevious;

    /// <summary>Creates a converter for one decoder output format.</summary>
    public PcmResampler(int inputSampleRate, int inputChannels)
    {
        if (inputSampleRate <= 0)
        {
            throw new PcmFormatException("The decoded sample rate is invalid.");
        }

        if (inputChannels is < 1 or > 2)
        {
            throw new PcmFormatException(
                FormattableString.Invariant(
                    $"Video audio has {inputChannels} channels; only mono and stereo can be mixed."));
        }

        _inputSampleRate = inputSampleRate;
        _inputChannels = inputChannels;
        _passthrough = inputSampleRate == TargetSampleRate;
        _step = (double)inputSampleRate / TargetSampleRate;
    }

    /// <summary>The decoder's sample rate.</summary>
    public int InputSampleRate => _inputSampleRate;

    /// <summary>The decoder's channel count (1 or 2).</summary>
    public int InputChannels => _inputChannels;

    /// <summary>Upper bound on output frames for one input buffer.</summary>
    public int MaxOutputFrames(int inputFrames)
    {
        if (inputFrames <= 0)
        {
            return 0;
        }

        return _passthrough
            ? inputFrames
            : (int)Math.Ceiling(inputFrames / _step) + 2;
    }

    /// <summary>Clears the interpolation state; call on flush/seek.</summary>
    public void Reset()
    {
        _nextPosition = 0.0;
        _bufferStart = 0;
        _totalInputFrames = 0;
        _previousLeft = 0.0f;
        _previousRight = 0.0f;
        _hasPrevious = false;
    }

    /// <summary>
    /// Converts <paramref name="inputFrames"/> interleaved input frames into interleaved 48 kHz
    /// stereo frames in <paramref name="output"/>. Returns the number of output frames written.
    /// </summary>
    public int Convert(float[] input, int inputFrames, float[] output)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentOutOfRangeException.ThrowIfNegative(inputFrames);

        if (inputFrames == 0)
        {
            return 0;
        }

        int neededSamples = checked(inputFrames * _inputChannels);
        if (input.Length < neededSamples)
        {
            throw new ArgumentException("The input buffer is smaller than the declared frame count.", nameof(input));
        }

        int maxOutputFrames = output.Length / OutputChannels;
        if (maxOutputFrames <= 0)
        {
            return 0;
        }

        if (_passthrough)
        {
            int copied = Math.Min(inputFrames, maxOutputFrames);
            for (int frame = 0; frame < copied; frame++)
            {
                int source = frame * _inputChannels;
                float left = input[source];
                float right = _inputChannels == 1 ? left : input[source + 1];
                int destination = frame * OutputChannels;
                output[destination] = left;
                output[destination + 1] = right;
            }

            _totalInputFrames += inputFrames;
            SaveLastFrame(input, inputFrames);
            return copied;
        }

        _bufferStart = _totalInputFrames;
        long lastIndex = _bufferStart + inputFrames - 1;
        int outputFrames = 0;

        while (outputFrames < maxOutputFrames)
        {
            double position = _nextPosition;
            long index = (long)Math.Floor(position);
            double fraction = position - index;

            // Interpolation needs the next frame; hold the tail until the following buffer arrives.
            if (index >= lastIndex)
            {
                break;
            }

            (float left0, float right0) = FrameAt(input, inputFrames, index);
            (float left1, float right1) = FrameAt(input, inputFrames, index + 1);
            int destination = outputFrames * OutputChannels;
            output[destination] = left0 + ((left1 - left0) * (float)fraction);
            output[destination + 1] = right0 + ((right1 - right0) * (float)fraction);
            outputFrames++;
            _nextPosition += _step;
        }

        _totalInputFrames += inputFrames;
        SaveLastFrame(input, inputFrames);
        return outputFrames;
    }

    private (float Left, float Right) FrameAt(float[] input, int inputFrames, long globalIndex)
    {
        if (globalIndex == _bufferStart - 1 && _hasPrevious)
        {
            return (_previousLeft, _previousRight);
        }

        int local = (int)(globalIndex - _bufferStart);
        if (local < 0)
        {
            return (_previousLeft, _previousRight);
        }

        if (local >= inputFrames)
        {
            local = inputFrames - 1;
        }

        int source = local * _inputChannels;
        float left = input[source];
        float right = _inputChannels == 1 ? left : input[source + 1];
        return (left, right);
    }

    private void SaveLastFrame(float[] input, int inputFrames)
    {
        int local = inputFrames - 1;
        int source = local * _inputChannels;
        _previousLeft = input[source];
        _previousRight = _inputChannels == 1 ? _previousLeft : input[source + 1];
        _hasPrevious = true;
    }
}
