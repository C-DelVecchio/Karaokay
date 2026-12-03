using Android.Content;
using Android.Views;

using AndroidX.Media3.Common;
using AndroidX.Media3.Common.Audio;
using AndroidX.Media3.ExoPlayer;
using AndroidX.Media3.ExoPlayer.Audio;

using Java.Nio;

using Karaokay.Stage.Audio;

using Media3AudioFormat = AndroidX.Media3.Common.Audio.AudioProcessorAudioFormat;
using Media3Format = AndroidX.Media3.Common.Format;

namespace Karaokay.Stage.Stage;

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

    /// <summary>Current video position in milliseconds.</summary>
    internal long PositionMs => _player?.CurrentPosition ?? 0L;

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

        _processor = new PcmCaptureProcessor();
        _sink = new PcmCaptureAudioSink(context, _processor);
        _renderersFactory = new PcmRenderersFactory(context, _sink);
        _listener = new PlayerListener(this);
        HasRenderedFrame = false;

        _player = new SimpleExoPlayer.Builder(context, _renderersFactory).Build();
        _player.AddListener(_listener);
        _player.SetVideoSurfaceHolder(Holder);
        _player.SetMediaItem(MediaItem.FromUri(url));
        _player.Prepare();
        _player.SeekTo(Math.Max(0L, startMs));
        if (play)
        {
            _player.Play();
        }
        else
        {
            _player.Pause();
        }

        ExoPlayerPcmBridge.BeginYoutube();
    }

    /// <summary>Starts/resumes video playback.</summary>
    internal void Play() => _player?.Play();

    /// <summary>Pauses video playback while keeping the player prepared.</summary>
    internal void Pause() => _player?.Pause();

    /// <summary>Seeks the video to a millisecond position.</summary>
    internal void SeekTo(long positionMs) => _player?.SeekTo(Math.Max(0L, positionMs));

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
        _sink?.Dispose();
        _sink = null;
        _processor?.Dispose();
        _processor = null;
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

        public void OnPlayerError(PlaybackException error)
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
    /// float PCM and pushed into the engine's YouTube ring. It emits no output buffer.
    /// </summary>
    private sealed class PcmCaptureProcessor : BaseAudioProcessor
    {
        private int _channels = 2;
        private int _encoding = PcmFloat;
        private float[] _sampleBuffer = Array.Empty<float>();
        private short[] _shortBuffer = Array.Empty<short>();

        public override void QueueInput(ByteBuffer inputBuffer)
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

            inputBuffer.Order(ByteOrder.LittleEndian);
            int channels = Math.Max(1, _channels);

            if (_encoding == PcmFloat)
            {
                int samples = remaining / 4;
                if (samples <= 0)
                {
                    inputBuffer.Position(inputBuffer.Limit());
                    return;
                }

                EnsureSampleBuffer(samples);
                inputBuffer.AsFloatBuffer().Get(_sampleBuffer, 0, samples);
                inputBuffer.Position(inputBuffer.Limit());
                int frames = samples / channels;
                if (frames > 0)
                {
                    ExoPlayerPcmBridge.PushPcm(_sampleBuffer, frames, channels);
                }

                return;
            }

            if (_encoding == Pcm16Bit)
            {
                int samples = remaining / 2;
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

                int frames = samples / channels;
                if (frames > 0)
                {
                    ExoPlayerPcmBridge.PushPcm(_sampleBuffer, frames, channels);
                }

                return;
            }

            // Unsupported PCM encoding: consume and drop rather than stall the renderer.
            inputBuffer.Position(inputBuffer.Limit());
        }

        protected override Media3AudioFormat OnConfigure(Media3AudioFormat inputAudioFormat)
        {
            ArgumentNullException.ThrowIfNull(inputAudioFormat);
            _channels = Math.Max(1, inputAudioFormat.ChannelCount);
            _encoding = inputAudioFormat.Encoding;
            return new Media3AudioFormat(
                inputAudioFormat.SampleRate,
                inputAudioFormat.ChannelCount,
                inputAudioFormat.Encoding);
        }

        protected override void OnFlush()
        {
        }

        protected override void OnReset()
        {
            _channels = 2;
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
        private bool _playing;

        internal PcmCaptureAudioSink(Context context, PcmCaptureProcessor processor)
            : this(new DefaultAudioSink.Builder(context).Build(), processor)
        {
        }

        private PcmCaptureAudioSink(DefaultAudioSink inner, PcmCaptureProcessor processor)
            : base(inner)
        {
            _inner = inner;
            _processor = processor;
        }

        public override bool HasPendingData => _playing;

        public override bool IsEnded => false;

        public override void Configure(AudioSinkAudioSinkConfig config)
        {
            if (config?.Format is null)
            {
                return;
            }

            Media3Format format = config.Format;
            _processor.Configure(new Media3AudioFormat(
                format.SampleRate,
                format.ChannelCount,
                format.PcmEncoding));
        }

        public override bool HandleBuffer(ByteBuffer buffer, long presentationTimeUs, int encodedAccessUnitCount)
        {
            if (buffer is null)
            {
                return true;
            }

            _processor.QueueInput(buffer);
            return true;
        }

        public override long GetCurrentPositionUs(bool allowEndOfStream)
            => (long)(AudioEngine.PositionMs * 1000.0);

        public override void Play() => _playing = true;

        public override void Pause() => _playing = false;

        public override void Flush()
        {
            _playing = false;
            _processor.Flush();
        }

        public override void Reset()
        {
            _playing = false;
            _processor.Reset();
        }

        public override void PlayToEndOfStream()
        {
        }

        public override void HandleDiscontinuity()
        {
        }

        public override void Release()
        {
            _playing = false;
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
            Context context,
            bool enableFloatOutput,
            bool enableAudioTrackPlaybackParams)
            => _sink;
    }
}
