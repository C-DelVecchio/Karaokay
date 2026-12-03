namespace Karaokay.Stage.Audio;

/// <summary>
/// ExoPlayer PCM bridge. Slice 8 deliberately calls the stable C ABI through
/// <see cref="AudioEngine.PushYoutubePcm"/> instead of the JNI-named
/// <c>Java_com_karaokay_stage_audio_ExoPlayerPcmBridge_nativePushPcm</c> exports: the capture
/// processor is managed C# (a media3 <c>BaseAudioProcessor</c> subclass), so a JNI round trip would
/// add a Java frame for no benefit. The exported JNI names remain available for another client.
/// </summary>
internal static class ExoPlayerPcmBridge
{
    /// <summary>Switches the engine to the YouTube PCM source.</summary>
    internal static void BeginYoutube() => AudioEngine.SetSource(AudioEngine.SourceYoutube);

    /// <summary>Switches the engine back to the multitrack stems source.</summary>
    internal static void EndYoutube() => AudioEngine.SetSource(AudioEngine.SourceStems);

    /// <summary>Pushes decoded interleaved float PCM and returns the accepted frame count.</summary>
    internal static int PushPcm(float[] interleaved, int frames, int channels)
        => AudioEngine.PushYoutubePcm(interleaved, frames, channels);
}
