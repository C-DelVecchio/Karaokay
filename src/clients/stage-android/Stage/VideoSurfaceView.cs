using Android.Content;
using Android.Views;

using AndroidX.Media3.Common;
using AndroidX.Media3.Common.Audio;
using AndroidX.Media3.ExoPlayer;
using AndroidX.Media3.ExoPlayer.Audio;

using Java.Nio;

using Karaokay.Stage.Audio;
using Karaokay.Stage.Core.Video;

using Media3AudioFormat = AndroidX.Media3.Common.Audio.AudioProcessorAudioFormat;
using Media3Format = AndroidX.Media3.Common.Format;

namespace Karaokay.Stage.Stage;

#pragma warning disable CS0618 // SimpleExoPlayer is the only builder exposed by the media3 binding.

/// <summary>
/// YouTube video surface (docs/ARCHITECTURE.md §7 Slice 8). ExoPlayer renders video to this
/// SurfaceView while a custom media3 audio pipeline captures decoded PCM into the engine's YouTube
/// SPSC ring. The audio sink never forwards to an AudioTrack: the engine is the only audible path
/// and the live microphone mixes over it.
/// </summary>
internal sealed class VideoSurfaceView : SurfaceView, ISurfaceHolderCallback
{
    private const int PlayerStateEnded = 4;
    private const int Pcm16Bit = 2;
    private const int PcmFloat = 4;

    private SimpleExoPlayer? _player;
    private PcmCaptureAudioSink? _sink;
    private PcmCaptureProcessor? _processor;
    private PcmRenderersFactory? _renderersFactory;
    private PlayerListener? _listener;
    private long _startOffsetMs;

    internal VideoSurfaceView(Context context)
        : base(context)
    {
        Holder?.AddCallback(this);
        SetWillNotDraw(false);
        SetBackgroundColor(Android.Graphics.Color.Black);
        Focusable = false;
    }

    /// <summary>Raised when the video reaches its end.</summary>
    internal event Action? PlaybackEnded;

    /// <summary>Raised with a user-visible message when the player fails.</summary>
    internal event Action<string>? Error;

    /// <summary>
    /// Current media position in milliseconds. The engine's YouTube clock counts frames pushed since
    /// <c>BeginYoutube</c>, so a mid-song start adds the configured seek offset.
    /// </summary>
    internal long PositionMs
        => (long)VideoPacing.MediaPositionMs(AudioEngine.PositionMs, _startOffsetMs);

    /// <summary>ExoPlayer's own decoded position (diagnostics only).</summary>
    internal long PlayerPositionMs => _player?.CurrentPosition ?? 0L;

    /// <summary>Total video duration in milliseconds, or 0 until known.</summary>
    internal long DurationMs => _player?.Duration ?? 0L;

    /// <summary>True after the first frame has been rendered.</summary>
    internal bool HasRenderedFrame { get; private set; }

    /// <summary>
    /// Creates a fresh player for a progressive MP4 URL and starts it at <paramref name="startMs"/>.
    /// </summary>
    internal void Prepare(Context context, string url, long startMs, bool play)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentException.ThrowIfNullOrWhiteSpace(url);

        ReleasePlayer();

        // Switch the engine source before any decoded buffer can be pushed (audit S1).
        _startOffsetMs = Math.Max(0L, startMs);
        ExoPlayerPcmBridge.BeginYoutube();

        _processor = new PcmCaptureProcessor();
        _processor.Error += message => OnError(message);
        _sink = new PcmCaptureAudioSink(context, _processor, () => _startOffsetMs);
        _renderersFactory = new PcmRenderersFactory(context, _sink);
        _listener = new PlayerListener(this);
        HasRenderedFrame = false;

        SimpleExoPlayer? player = new SimpleExoPlayer.Builder(context, _renderersFactory).Build();
        if (player is null)
        {
            OnError("Video player could not be created.");
            return;
        }

        _player = player;
        player.AddListener(_listener);
        if (Holder is not null)
        {
            player.SetVideoSurfaceHolder(Holder);
        }

        player.SetMediaItem(MediaItem.FromUri(url));
        player.Prepare();
        player.SeekTo(Math.Max(0L, startMs));
        if (play)
        {
            player.Play();
        }
        else
        {
            player.Pause();
        }
    }

    /// <summary>Starts/resumes video playback.</summary>
    internal void Play() => _player?.Play();

    /// <summary>Pauses video playback while keeping the player prepared.</summary>
    internal void Pause() => _player?.Pause();

    /// <summary>
    /// Seeks the video to a millisecond position and rebases the start offset so the media clock
    /// remains aligned to the seek target for the rest of the song.
    /// </summary>
    internal void SeekTo(long positionMs)
    {
        long targetMs = Math.Max(0L, positionMs);
        _player?.SeekTo(targetMs);
        _startOffsetMs = VideoPacing.RebaseStartOffset(targetMs, AudioEngine.PositionMs);
    }

    /// <summary>Applies a playback-rate multiplier (soft pacing nudge).</summary>
    internal void SetRate(double rate) => _player?.SetPlaybackSpeed((float)rate);

    /// <summary>Stops and releases the current player while keeping the view alive.</summary>
    internal void StopVideo() => ReleasePlayer();

    /// <inheritdoc />
    public void SurfaceCreated(ISurfaceHolder? holder)
    {
        _player?.SetVideoSurfaceHolder(holder);
    }

    /// <inheritdoc />
    public void SurfaceChanged(ISurfaceHolder? holder, Android.Graphics.Format format, int width, int height)
    {
    }

    /// <inheritdoc />
    public void SurfaceDestroyed(ISurfaceHolder? holder)
    {
        _player?.ClearVideoSurface();
    }

    /// <inheritdoc />
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            ReleasePlayer();
        }

        base.Dispose(disposing);
    }

    private void ReleasePlayer()
    {
        if (_player is not null)
        {
            _player.RemoveListener(_listener);
            _player.Release();
            _player.Dispose();
            _player = null;
        }

        _listener?.Dispose();
        _listener = null;
        _renderersFactory?.Dispose();
        _renderersFactory = null;
        if (_sink is not null)
        {
            // The sink owns the processor peer; dispose it exactly once (audit N2).
            _sink.Dispose();
            _sink = null;
            _processor = null;
        }
        else
        {
            _processor?.Dispose();
            _processor = null;
        }

        _startOffsetMs = 0;
        ExoPlayerPcmBridge.EndYoutube();
    }

    private void OnEnded() => PlaybackEnded?.Invoke();

    private void OnError(string message) => Error?.Invoke(message);

    private sealed class PlayerListener(VideoSurfaceView owner) : Java.Lang.Object, IPlayerListener
    {
        private readonly VideoSurfaceView _owner = owner;

        public void OnPlaybackStateChanged(int playbackState)
        {
            if (playbackState == PlayerStateEnded)
            {
                _owner.OnEnded();
            }
        }

        public void OnPlayerError(PlaybackException? error)
        {
            _owner.OnError(error?.ErrorCodeName ?? "Video unavailable");
        }

        public void OnRenderedFirstFrame()
        {
            _owner.HasRenderedFrame = true;
        }
    }

    /// <summary>
    /// Custom media3 audio processor: every decoded buffer is converted to interleaved 48 kHz
    /// stereo float PCM and pushed into the engine's YouTube ring. It emits no output buffer.
    /// </summary>
    private sealed class PcmCaptureProcessor : BaseAudioProcessor
    {
        private int _inputChannels = 2;
        private int _encoding = PcmFloat;
        private bool _rejected;
        private PcmResampler? _resampler;
        private float[] _sampleBuffer = Array.Empty<float>();
        private short[] _shortBuffer = Array.Empty<short>();
        private float[] _outputBuffer = Array.Empty<float>();

        internal event Action<string>? Error;

        public override void QueueInput(ByteBuffer? inputBuffer)
        {
            if (inputBuffer is null)
            {
                return;
            }

            int remaining = inputBuffer.Remaining();
            if (remaining <= 0)
            {
                return;
            }

            inputBuffer.Order(ByteOrder.LittleEndian!);
            int channels = Math.Max(1, _inputChannels);
            int samples;

            if (_encoding == PcmFloat)
            {
                samples = remaining / 4;
                if (samples <= 0)
                {
                    inputBuffer.Position(inputBuffer.Limit());
                    return;
                }

                EnsureSampleBuffer(samples);
                inputBuffer.AsFloatBuffer().Get(_sampleBuffer, 0, samples);
                inputBuffer.Position(inputBuffer.Limit());
            }
            else if (_encoding == Pcm16Bit)
            {
                samples = remaining / 2;
                if (samples <= 0)
                {
                    inputBuffer.Position(inputBuffer.Limit());
                    return;
                }

                EnsureShortBuffer(samples);
                EnsureSampleBuffer(samples);
                inputBuffer.AsShortBuffer().Get(_shortBuffer, 0, samples);
                inputBuffer.Position(inputBuffer.Limit());
                for (int index = 0; index < samples; index++)
                {
                    _sampleBuffer[index] = _shortBuffer[index] / 32768f;
                }
            }
            else
            {
                // Unsupported PCM encoding: consume and drop rather than stall the renderer.
                inputBuffer.Position(inputBuffer.Limit());
                return;
            }

            if (_rejected || _resampler is null)
            {
                return;
            }

            int inputFrames = samples / channels;
            if (inputFrames <= 0)
            {
                return;
            }

            int maxOutputFrames = _resampler.MaxOutputFrames(inputFrames);
            EnsureOutputBuffer(maxOutputFrames * PcmResampler.OutputChannels);
            int outputFrames = _resampler.Convert(_sampleBuffer, inputFrames, _outputBuffer);
            if (outputFrames > 0)
            {
                ExoPlayerPcmBridge.PushPcm(
                    _outputBuffer,
                    outputFrames,
                    PcmResampler.OutputChannels);
            }
        }

        protected override Media3AudioFormat OnConfigure(Media3AudioFormat? inputAudioFormat)
        {
            ArgumentNullException.ThrowIfNull(inputAudioFormat);
            _encoding = inputAudioFormat.Encoding;
            _inputChannels = inputAudioFormat.ChannelCount;
            _rejected = false;
            _resampler = null;

            try
            {
                _resampler = new PcmResampler(inputAudioFormat.SampleRate, inputAudioFormat.ChannelCount);
            }
            catch (PcmFormatException ex)
            {
                _rejected = true;
                Error?.Invoke(ex.Message);
            }

            // Declare the engine's fixed output format. The processor converts to it; >2 channels
            // raises the error event above instead of silently dropping samples.
            return new Media3AudioFormat(
                PcmResampler.TargetSampleRate,
                PcmResampler.OutputChannels,
                PcmFloat);
        }

#pragma warning disable CS0672 // Override the obsolete protected no-argument Flush hook used by Flush().
        protected override void OnFlush()
#pragma warning restore CS0672
        {
            _resampler?.Reset();
        }

        protected override void OnReset()
        {
            _resampler?.Reset();
            _resampler = null;
            _rejected = false;
            _inputChannels = 2;
            _encoding = PcmFloat;
        }

        private void EnsureSampleBuffer(int count)
        {
            if (_sampleBuffer.Length < count)
            {
                _sampleBuffer = new float[count];
            }
        }

        private void EnsureShortBuffer(int count)
        {
            if (_shortBuffer.Length < count)
            {
                _shortBuffer = new short[count];
            }
        }

        private void EnsureOutputBuffer(int count)
        {
            if (_outputBuffer.Length < count)
            {
                _outputBuffer = new float[count];
            }
        }
    }

    /// <summary>
    /// No-AudioTrack audio sink. It forwards nothing to the wrapped <see cref="DefaultAudioSink"/>;
    /// configure/handle-buffer are intercepted so the decoded PCM can be captured and the engine
    /// clock can drive the player's position.
    /// </summary>
    private sealed class PcmCaptureAudioSink : ForwardingAudioSink
    {
        private readonly PcmCaptureProcessor _processor;
        private readonly DefaultAudioSink _inner;
        private readonly Func<long> _startOffsetMs;
        private bool _playing;
        private bool _ended;

        internal PcmCaptureAudioSink(
            Context context,
            PcmCaptureProcessor processor,
            Func<long> startOffsetMs)
            : this(new DefaultAudioSink.Builder(context).Build()!, processor, startOffsetMs)
        {
        }

        private PcmCaptureAudioSink(
            DefaultAudioSink inner,
            PcmCaptureProcessor processor,
            Func<long> startOffsetMs)
            : base(inner)
        {
            _inner = inner;
            _processor = processor;
            _startOffsetMs = startOffsetMs;
        }

        public override bool HasPendingData => _playing && !_ended;

        public override bool IsEnded => _ended;

        public override void Configure(AudioSinkAudioSinkConfig? config)
        {
            if (config?.Format is null)
            {
                return;
            }

            _ended = false;
            Media3Format format = config.Format;
            _processor.Configure(new Media3AudioFormat(
                format.SampleRate,
                format.ChannelCount,
                format.PcmEncoding));
        }

        public override bool HandleBuffer(ByteBuffer? buffer, long presentationTimeUs, int encodedAccessUnitCount)
        {
            if (buffer is null)
            {
                return true;
            }

            _processor.QueueInput(buffer);
            return true;
        }

        public override long GetCurrentPositionUs(bool allowEndOfStream)
            => (long)(VideoPacing.MediaPositionMs(AudioEngine.PositionMs, _startOffsetMs()) * 1000.0);

        public override void Play() => _playing = true;

        public override void Pause() => _playing = false;

        public override void Flush()
        {
            _playing = false;
            _ended = false;
            _processor.Flush();
        }

        public override void Reset()
        {
            _playing = false;
            _ended = false;
            _processor.Reset();
        }

        public override void PlayToEndOfStream()
        {
            // Every HandleBuffer call consumes synchronously, so EOS here means the last converted
            // buffer has already been pushed into the engine ring (audit S2).
            _ended = true;
            _playing = false;
        }

        public override void HandleDiscontinuity()
        {
        }

        public override void Release()
        {
            _playing = false;
            _ended = false;
            _processor.Reset();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _inner.Dispose();
                _processor.Dispose();
            }

            base.Dispose(disposing);
        }
    }

    /// <summary>Renderers factory that substitutes the PCM capture sink for ExoPlayer's AudioTrack.</summary>
    private sealed class PcmRenderersFactory : DefaultRenderersFactory
    {
        private readonly IAudioSink _sink;

        internal PcmRenderersFactory(Context context, IAudioSink sink)
            : base(context)
        {
            _sink = sink;
            SetEnableAudioFloatOutput(true);
        }

        protected override IAudioSink BuildAudioSink(
            Context? context,
            bool enableFloatOutput,
            bool enableAudioTrackPlaybackParams)
            => _sink;
    }
}
