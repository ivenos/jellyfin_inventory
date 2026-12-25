using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Xunit;

namespace Jellyfin.Plugin.Inventory.Tests;

[Collection<Reading>]
public sealed class RepositoryTests(Fresh fresh)
{
    private const string Checksum = "0123456789abcdef0123456789abcdef";

    [Fact]
    public async Task TheReadmeListsExactlyTheColumnsThereAre()
    {
        var columns = (await fresh.Server.Schema()).GetProperty("Columns").EnumerateArray()
            .GroupBy(c => c.GetProperty("Group").GetString(), c => c.GetProperty("Label").GetString())
            .Select(g => $"| {g.Key} | {string.Join(", ", g)} |");
        var table = Regex.Match(Tool.Source("README.md"), @"## Columns\n\n(?:.*\n){2}((?:\|.*\n)+)").Groups[1].Value;
        Assert.Equal(columns, table.TrimEnd().Split('\n'));
    }

    [Theory]
    [InlineData("Jellyfin.Plugin.Inventory/Jellyfin.Plugin.Inventory.csproj", @"""Jellyfin\.\w+"" Version=""(\d+\.\d+)")]
    [InlineData("tests/Tool.cs", @"jellyfin/jellyfin:(\d+\.\d+)")]
    [InlineData("README.md", @"Jellyfin[ -](\d+\.\d+)")]
    [InlineData("CONTRIBUTING.md", @"Jellyfin (\d+\.\d+)")]
    public void EveryFileNamesTheJellyfinVersionOfTheBuild(string file, string pattern)
    {
        var built = Regex.Match(Tool.Source("build.yaml"), @"^targetAbi: ""(\d+\.\d+)", RegexOptions.Multiline).Groups[1].Value;
        Assert.Equal([built], Regex.Matches(Tool.Source(file), pattern).Select(m => m.Groups[1].Value).Distinct());
    }

    [Fact]
    public void ThePluginDescribesItselfInTheDashboardAsInTheCatalog()
    {
        var catalog = JsonDocument.Parse(Tool.Source("manifest.json")).RootElement[0].GetProperty("overview").GetString();
        Assert.Contains($"Description => \"{catalog}\"", Tool.Source("Jellyfin.Plugin.Inventory", "Plugin.cs"), StringComparison.Ordinal);
        Assert.Contains($"\noverview: \"{catalog}\"\n", Tool.Source("build.yaml"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AReleaseIsAddedToTheManifestOnceAndAheadOfTheOthers()
    {
        using var manifest = new Manifest();
        var kept = manifest.Versions;
        await manifest.Release(changelog: "- an older note");
        await manifest.Release(changelog: "- one\r\n- two", timestamp: "2100-01-01T00:00:00Z");
        var expected = new JsonObject
        {
            ["version"] = "99.9.9.0",
            ["changelog"] = "- one\n- two",
            ["targetAbi"] = "12.0.0.0",
            ["sourceUrl"] = "https://example.invalid/inventory.zip",
            ["checksum"] = Checksum,
            ["timestamp"] = "2099-01-01T00:00:00Z"
        };
        Assert.Equal([expected.ToJsonString(), .. kept], manifest.Versions);

        // Ordered by number, not as text.
        await manifest.Release(version: "99.10.0.0");
        Assert.StartsWith("{\"version\":\"99.10.0.0\"", manifest.Versions[0], StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("", "12.0.0.0")]
    [InlineData(Checksum, "")]
    public async Task AReleaseWithoutAChecksumOrATargetIsRefused(string checksum, string target)
    {
        using var manifest = new Manifest();
        var kept = manifest.Versions;
        await Assert.ThrowsAsync<InvalidOperationException>(() => manifest.Release(checksum: checksum, target: target));
        Assert.Equal(kept, manifest.Versions);
    }

    private sealed class Manifest : IDisposable
    {
        private readonly string _file = Path.GetTempFileName();

        public Manifest() => File.Copy(Path.Combine(Tool.Root, "manifest.json"), _file, true);

        public string[] Versions => [.. JsonNode.Parse(File.ReadAllText(_file))![0]!["versions"]!.AsArray().Select(v => v!.ToJsonString())];

        public Task Release(string version = "99.9.9.0", string checksum = Checksum, string target = "12.0.0.0", string changelog = "- a note", string timestamp = "2099-01-01T00:00:00Z")
            => Tool.Run(
                "python3",
                Path.Combine(Tool.Root, ".github/scripts/update-manifest.py"),
                "--manifest",
                _file,
                "--version",
                version,
                "--target-abi",
                target,
                "--source-url",
                "https://example.invalid/inventory.zip",
                "--timestamp",
                timestamp,
                "--checksum=" + checksum,
                "--changelog=" + changelog);

        public void Dispose() => File.Delete(_file);
    }
}
