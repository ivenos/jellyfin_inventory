using System.Text.Json;
using System.Text.RegularExpressions;
using Xunit;

namespace Jellyfin.Plugin.Inventory.Tests;

public sealed partial class StringsTests
{
    private static readonly string _folder = Path.Combine(Tool.Root, "Jellyfin.Plugin.Inventory", "Strings");

    // A key written twice would go unnoticed otherwise, since the last one wins.
    private static readonly JsonSerializerOptions _strict = new() { AllowDuplicateProperties = false };

    private static readonly Dictionary<string, string> _english = Read("en");

    public static TheoryData<string> Cultures => [.. Directory.GetFiles(_folder, "*.json").Select(f => Path.GetFileNameWithoutExtension(f)).Order()];

    [Theory]
    [MemberData(nameof(Cultures))]
    public void EveryCultureHasTheKeysAndThePlaceholdersOfEnglish(string culture)
    {
        var strings = Read(culture);
        Assert.Equal(_english.Keys.Order(), strings.Keys.Order());
        Assert.All(strings, s =>
        {
            Assert.False(string.IsNullOrWhiteSpace(s.Value));
            Assert.DoesNotMatch("[\u2013\u2014]", s.Value);
            Assert.Equal(Placeholders(_english[s.Key]), Placeholders(s.Value));
        });
    }

    [Fact]
    public void ThePageAsksForStringsThatExist()
    {
        // The closing bracket keeps a key built by concatenation out.
        var asked = Regex.Matches(Tool.Source("Jellyfin.Plugin.Inventory", "Configuration", "configPage.html"), @"\bt\('([^']+)'\s*[,)]").Select(m => m.Groups[1].Value);
        Assert.NotEmpty(asked);
        Assert.Empty(asked.Except(_english.Keys));
    }

    // The schema lists only tabs that hold something, so an unnamed level would go unnoticed there.
    [Fact]
    public void EveryTabAndEveryLevelHasAName()
    {
        var tabs = Regex.Matches(Tool.Source("Jellyfin.Plugin.Inventory", "Hierarchy.cs"), @"^\s*\[(BaseItemKind\.[^\]]+)\]", RegexOptions.Multiline)
            .Select(m => Regex.Matches(m.Value, @"BaseItemKind\.(\w+)").Select(k => k.Groups[1].Value).ToArray()).ToArray();
        Assert.NotEmpty(tabs);
        var wanted = tabs.SelectMany(levels => levels.Select(l => "level." + l).Append("mediaType." + (levels[0] == "Folder" ? levels[^1] : levels[0]))).Append("level.Version");
        Assert.Empty(wanted.Except(_english.Keys));
    }

    private static string[] Placeholders(string text) => [.. Placeholder().Matches(text).Select(m => m.Value).Order()];

    private static Dictionary<string, string> Read(string culture)
        => JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(Path.Combine(_folder, culture + ".json")), _strict)!;

    [GeneratedRegex(@"\{\d+\}")]
    private static partial Regex Placeholder();
}
