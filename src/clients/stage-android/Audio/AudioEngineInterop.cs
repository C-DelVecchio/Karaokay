using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Karaokay.Stage.Audio;

/// <summary>
/// Mirrors <c>KaraokeDriftStats</c> in <c>engine/karaoke_audio.h</c> field for
/// field. Keep the order and the sizes in sync with the C header: the engine
/// writes this struct directly through the C ABI.
/// </summary>
[StructLayout(LayoutKind.Sequential)]
internal struct KaraokeDriftStats
{
    public int StructSize;
    public int SampleRate;
    public int RingFillFrames;
    public int RingCapacityFrames;
    public int TargetFillFrames;
    public float FillRatio;
    public int CorrectionsTotal;
    public int CorrectionsLastSecond;
    public int DuplicateInserts;
    public int DroppedSamples;
    public int Overruns;
    public int Underruns;
    public int CallbackFrames;
    public int InputCallbacks;
    public int OutputCallbacks;
    public double PositionMs;
}

/// <summary>
/// Raw <c>[LibraryImport]</c> bindings for the stable C ABI. Every call here is
/// control plane except the wait-free position/telemetry getters. No managed
/// code is ever invoked from an audio callback.
/// </summary>
internal static partial class AudioEngineInterop
{
    internal const string LibraryName = "karaoke-audio";
    internal const int AbiVersion = 1;

    private static bool _loaded;

    internal static bool IsLoaded => _loaded;

    /// <summary>
    /// Loads <c>libkaraoke-audio.so</c> from the APK's native library directory
    /// and validates the ABI version. Idempotent.
    /// </summary>
    internal static void LoadEngine()
    {
        if (_loaded)
        {
            return;
        }

        Java.Lang.JavaSystem.LoadLibrary(LibraryName);
        int abi = EngineAbiVersion();
        if (abi != AbiVersion)
        {
            throw new InvalidOperationException(FormattableString.Invariant(
                $"libkaraoke-audio ABI {abi} does not match the managed binding ({AbiVersion})."));
        }

        string? version = EngineVersion();
        if (string.IsNullOrEmpty(version))
        {
            throw new InvalidOperationException("libkaraoke-audio returned no version string.");
        }

        // Smoke-check the fixed-format contract from engine/karaoke_audio.h.
        if (EngineSampleRate() != 48000)
        {
            throw new InvalidOperationException(
                "libkaraoke-audio was not built for the 48 kHz engine format.");
        }

        if (EngineMaxCallbackFrames() <= 0 || EngineMicRingCapacity() <= 0)
        {
            throw new InvalidOperationException(
                "libkaraoke-audio reported invalid ring/callback limits.");
        }

        _loaded = true;
    }

    [LibraryImport(LibraryName, EntryPoint = "engine_version", StringMarshalling = StringMarshalling.Utf8)]
    [UnmanagedCallConv(CallConvs = new[] { typeof(CallConvCdecl) })]
    internal static partial string? EngineVersion();

    [LibraryImport(LibraryName, EntryPoint = "engine_abi_version")]
    [UnmanagedCallConv(CallConvs = new[] { typeof(CallConvCdecl) })]
    internal static partial int EngineAbiVersion();

    [LibraryImport(LibraryName, EntryPoint = "engine_sample_rate")]
    [UnmanagedCallConv(CallConvs = new[] { typeof(CallConvCdecl) })]
    internal static partial int EngineSampleRate();

    [LibraryImport(LibraryName, EntryPoint = "engine_max_callback_frames")]
    [UnmanagedCallConv(CallConvs = new[] { typeof(CallConvCdecl) })]
    internal static partial int EngineMaxCallbackFrames();

    [LibraryImport(LibraryName, EntryPoint = "engine_mic_ring_capacity")]
    [UnmanagedCallConv(CallConvs = new[] { typeof(CallConvCdecl) })]
    internal static partial int EngineMicRingCapacity();

    [LibraryImport(LibraryName, EntryPoint = "engine_start")]
    [UnmanagedCallConv(CallConvs = new[] { typeof(CallConvCdecl) })]
    internal static partial int EngineStart(int bufferSizeHint);

    [LibraryImport(LibraryName, EntryPoint = "engine_stop")]
    [UnmanagedCallConv(CallConvs = new[] { typeof(CallConvCdecl) })]
    internal static partial void EngineStop();

    [LibraryImport(LibraryName, EntryPoint = "engine_load_track", StringMarshalling = StringMarshalling.Utf8)]
    [UnmanagedCallConv(CallConvs = new[] { typeof(CallConvCdecl) })]
    internal static partial int EngineLoadTrack(string path, double offsetMs);

    [LibraryImport(LibraryName, EntryPoint = "engine_load_guide", StringMarshalling = StringMarshalling.Utf8)]
    [UnmanagedCallConv(CallConvs = new[] { typeof(CallConvCdecl) })]
    internal static partial int EngineLoadGuide(string path);

    [LibraryImport(LibraryName, EntryPoint = "engine_set_gains")]
    [UnmanagedCallConv(CallConvs = new[] { typeof(CallConvCdecl) })]
    internal static partial void EngineSetGains(float music, float guide, float mic, float dry, float wet);

    [LibraryImport(LibraryName, EntryPoint = "engine_get_gains")]
    [UnmanagedCallConv(CallConvs = new[] { typeof(CallConvCdecl) })]
    internal static partial void EngineGetGains(
        out float music,
        out float guide,
        out float mic,
        out float dry,
        out float wet);

    [LibraryImport(LibraryName, EntryPoint = "engine_get_position_ms")]
    [UnmanagedCallConv(CallConvs = new[] { typeof(CallConvCdecl) })]
    internal static partial double EngineGetPositionMs();

    [LibraryImport(LibraryName, EntryPoint = "engine_get_drift_stats")]
    [UnmanagedCallConv(CallConvs = new[] { typeof(CallConvCdecl) })]
    internal static partial int EngineGetDriftStats(out KaraokeDriftStats stats);

    [LibraryImport(LibraryName, EntryPoint = "engine_set_source")]
    [UnmanagedCallConv(CallConvs = new[] { typeof(CallConvCdecl) })]
    internal static partial int EngineSetSource(int source);

    /// <summary>
    /// Pushes interleaved 48 kHz float PCM into the engine's YouTube SPSC ring. Called from the
    /// ExoPlayer decoding thread, never from the engine callback; the native side copies into the
    /// ring and returns the accepted frame count without blocking.
    /// </summary>
    [LibraryImport(LibraryName, EntryPoint = "engine_youtube_push_pcm")]
    [UnmanagedCallConv(CallConvs = new[] { typeof(CallConvCdecl) })]
    internal static partial int EngineYoutubePushPcm(float[] interleaved, int frames, int channels);
}

/// <summary>Managed mirror of the engine's five gain buses.</summary>
internal readonly record struct EngineGains(
    float Music,
    float Guide,
    float Mic,
    float Dry,
    float Wet);


/// <summary>
/// Thin managed facade over the raw bindings. The engine starts with
/// <c>dryMicGain = 0</c> (HDMI slapback prevention) and <c>reverbWet = 0.25</c>
/// so live vocals are monitored through the reverb bus by default.
/// </summary>
internal static class AudioEngine
{
    internal const float DefaultDryMicGain = 0.0f;
    internal const float DefaultReverbWet = 0.25f;
    internal const int SourceStems = 0;
    internal const int SourceYoutube = 1;

    private static bool _running;

    internal static bool IsRunning => _running;

    internal static void LoadEngine() => AudioEngineInterop.LoadEngine();

    internal static int Start(int bufferSizeHint = 0)
    {
        AudioEngineInterop.LoadEngine();
        int result = AudioEngineInterop.EngineStart(bufferSizeHint);
        _running = result == 0;
        if (_running)
        {
            AudioEngineInterop.EngineSetGains(1.0f, 1.0f, 1.0f, DefaultDryMicGain, DefaultReverbWet);
        }

        return result;
    }

    internal static void Stop()
    {
        if (!AudioEngineInterop.IsLoaded)
        {
            return;
        }

        AudioEngineInterop.EngineStop();
        _running = false;
    }

    internal static void SetGains(float music, float guide, float mic,
        float dry = DefaultDryMicGain, float wet = DefaultReverbWet)
    {
        if (!AudioEngineInterop.IsLoaded)
        {
            return;
        }

        AudioEngineInterop.EngineSetGains(music, guide, mic, dry, wet);
    }

    /// <summary>Reads the engine's current five-bus gain state.</summary>
    internal static EngineGains GetGains()
    {
        if (!AudioEngineInterop.IsLoaded)
        {
            return new EngineGains(1.0f, 1.0f, 1.0f, DefaultDryMicGain, DefaultReverbWet);
        }

        AudioEngineInterop.EngineGetGains(
            out float music,
            out float guide,
            out float mic,
            out float dry,
            out float wet);
        return new EngineGains(music, guide, mic, dry, wet);
    }

    /// <summary>Updates only the guide-vocal bus while preserving every other gain.</summary>
    internal static void SetGuideVocalGain(float guide)
    {
        EngineGains current = GetGains();
        SetGains(current.Music, guide, current.Mic, current.Dry, current.Wet);
    }

    /// <summary>Pushes interleaved 48 kHz float PCM into the YouTube ring.</summary>
    internal static int PushYoutubePcm(float[] interleaved, int frames, int channels)
        => AudioEngineInterop.IsLoaded
            ? AudioEngineInterop.EngineYoutubePushPcm(interleaved, frames, channels)
            : 0;

    /// <summary>
    /// Loads a new instrumental. The native engine joins and clears both
    /// current decoders first, so reload the guide after switching tracks.
    /// A failed load (non-zero result) leaves the engine with no source and
    /// resets its media clock to 0.
    /// </summary>
    internal static int LoadTrack(string path, double offsetMs = 0.0)
        => AudioEngineInterop.EngineLoadTrack(path, offsetMs);

    internal static int LoadGuide(string path) => AudioEngineInterop.EngineLoadGuide(path);

    internal static int SetSource(int source) => AudioEngineInterop.EngineSetSource(source);

    internal static double PositionMs
        => AudioEngineInterop.IsLoaded ? AudioEngineInterop.EngineGetPositionMs() : 0.0;

    internal static bool TryGetDriftStats(out KaraokeDriftStats stats)
    {
        if (!_running)
        {
            stats = default;
            return false;
        }

        if (AudioEngineInterop.EngineGetDriftStats(out stats) != 0)
        {
            return false;
        }

        return stats.StructSize == Marshal.SizeOf<KaraokeDriftStats>();
    }
}
