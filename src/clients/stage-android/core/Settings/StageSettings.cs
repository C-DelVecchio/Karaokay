using System.Text.Json;

namespace Karaokay.Stage.Core.Settings;

/// <summary>
/// Stage app settings loaded from the bundled <c>settings.json</c> asset. The TV app targets a
/// self-hosted/dev API with media endpoints enabled (the cloud profile serves no media bytes).
/// </summary>
public sealed record StageSettings(string ServerBaseUrl)
{
    /// <summary>The documented local dev API URL.</summary>
    public const string DefaultServerBaseUrl = "http://localhost:5255";

    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = true,
    };

    /// <summary>A settings instance with the documented defaults.</summary>
    public static StageSettings Default { get; } = new(DefaultServerBaseUrl);

    /// <summary>Parses a settings document; blank values fall back to the defaults.</summary>
    public static StageSettings Parse(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        StageSettings? parsed = JsonSerializer.Deserialize<StageSettings>(json, Options);
        if (parsed is null || string.IsNullOrWhiteSpace(parsed.ServerBaseUrl))
        {
            return Default;
        }

        return parsed with { ServerBaseUrl = NormalizeBaseUrl(parsed.ServerBaseUrl) };
    }

    /// <summary>Loads settings from a file; a missing file yields the defaults.</summary>
    public static StageSettings LoadFile(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        return File.Exists(path) ? Parse(File.ReadAllText(path)) : Default;
    }

    /// <summary>Loads settings from a stream.</summary>
    public static StageSettings Load(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        using var reader = new StreamReader(stream, leaveOpen: true);
        return Parse(reader.ReadToEnd());
    }

    /// <summary>The absolute hub URL for <c>/hubs/stage</c>.</summary>
    public string StageHubUrl => $"{ServerBaseUrl}/hubs/stage";

    /// <summary>The absolute REST URL for a path beginning with <c>/</c>.</summary>
    public string ApiUrl(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        return $"{ServerBaseUrl}{(path.StartsWith('/') ? path : "/" + path)}";
    }

    private static string NormalizeBaseUrl(string value) => value.Trim().TrimEnd('/');
}
