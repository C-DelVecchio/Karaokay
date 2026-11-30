namespace Karaokay.IntegrationTests;

/// <summary>
/// Keeps the standalone systemd unit and the heredoc embedded in the LXC provisioner identical
/// (docs/ARCHITECTURE.md §7, Slice 6b). The provisioner is the copy that actually executes on the
/// host, so drift between the two would ship a unit nobody reviewed.
/// </summary>
public sealed class SelfHostingScriptsTests
{
    private const string BeginSentinel = "# karaokay-api.service begin";
    private const string EndSentinel = "# karaokay-api.service end";

    [Fact]
    public void ProvisionerEmbedsTheStandaloneUnitVerbatim()
    {
        var scriptPath = Path.Combine(
            RepoPaths.RepoRoot,
            "scripts",
            "proxmox",
            "provision-karaokay.sh");
        var unitPath = Path.Combine(
            RepoPaths.RepoRoot,
            "scripts",
            "proxmox",
            "karaokay-api.service");

        var script = File.ReadAllText(scriptPath).ReplaceLineEndings("\n");
        var unit = File.ReadAllText(unitPath).ReplaceLineEndings("\n");

        var beginIndex = script.IndexOf(BeginSentinel, StringComparison.Ordinal);
        var endIndex = script.IndexOf(EndSentinel, StringComparison.Ordinal);
        Assert.True(beginIndex >= 0, $"'{BeginSentinel}' is missing from {scriptPath}.");
        Assert.True(endIndex > beginIndex, $"'{EndSentinel}' must follow the begin sentinel.");
        Assert.Equal(beginIndex, script.LastIndexOf(BeginSentinel, StringComparison.Ordinal));
        Assert.Equal(endIndex, script.LastIndexOf(EndSentinel, StringComparison.Ordinal));

        var endOfLine = script.IndexOf('\n', endIndex);
        Assert.True(endOfLine > 0, "The end sentinel must be its own line.");
        var embedded = script[beginIndex..endOfLine];

        Assert.Equal(unit.TrimEnd('\n'), embedded.TrimEnd('\n'));
    }
}
