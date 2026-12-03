using Android.Content;

using Karaokay.Stage.Core.Settings;

namespace Karaokay.Stage;

/// <summary>Loads the bundled <c>Assets/settings.json</c> stage configuration.</summary>
internal static class StageSettingsLoader
{
    private const string AssetName = "settings.json";

    /// <summary>Reads the asset; a missing asset falls back to the documented defaults.</summary>
    internal static StageSettings Load(Context context)
    {
        ArgumentNullException.ThrowIfNull(context);
        try
        {
            using Stream? stream = context.Assets?.Open(AssetName);
            return stream is null ? StageSettings.Default : StageSettings.Load(stream);
        }
        catch (Java.IO.IOException)
        {
            return StageSettings.Default;
        }
    }
}
