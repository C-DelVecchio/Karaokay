using System.Text.Json;

namespace Karaokay.Stage.Tests;

/// <summary>Locates the committed web reference artifacts from the test output directory.</summary>
internal static class TestPaths
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = true,
    };

    /// <summary>The repository root (the directory containing <c>karaokay.sln</c>).</summary>
    public static string RepoRoot { get; } = FindRepoRoot();

    /// <summary>Path to a golden stage-clock fixture.</summary>
    public static string GoldenFixture(string songId)
        => Path.Combine(RepoRoot, "src", "clients", "web", "fixtures", "golden", "stage-clock", songId + ".json");

    /// <summary>Path to a demo track's committed lyrics document.</summary>
    public static string LyricsFile(string songId)
        => Path.Combine(RepoRoot, "src", "clients", "web", "public", "demo-tracks", songId, "lyrics.json");

    /// <summary>Reads and deserializes a test artifact, with a clear missing-file message.</summary>
    public static T LoadJson<T>(string path)
    {
        if (!File.Exists(path))
        {
            throw new FileNotFoundException(
                $"Expected test artifact '{path}' was not found. The tests locate the repository root by walking up from '{AppContext.BaseDirectory}' looking for karaokay.sln.",
                path);
        }

        return JsonSerializer.Deserialize<T>(File.ReadAllText(path), JsonOptions)
            ?? throw new InvalidOperationException($"'{path}' deserialized to null.");
    }

    private static string FindRepoRoot()
    {
        DirectoryInfo? directory = new(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "karaokay.sln")))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        throw new InvalidOperationException(
            $"Could not find karaokay.sln above '{AppContext.BaseDirectory}'. Run the tests from a repository checkout.");
    }
}
