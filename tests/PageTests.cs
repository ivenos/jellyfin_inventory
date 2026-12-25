using System.Text.RegularExpressions;
using Xunit;

namespace Jellyfin.Plugin.Inventory.Tests;

public sealed class PageTests(Fresh fresh) : IClassFixture<Fresh>
{
    private static readonly string _html = Tool.Source("Jellyfin.Plugin.Inventory", "Configuration", "configPage.html");

    [Fact]
    public async Task ThePageShowsAndDoesWhatItShould()
    {
        var server = fresh.Server;
        await server.Columns("Movie", "name", "size", "duration", "sizePerHour", "videoCodec", "interlaced");

        // Two rows to a page, so there are pages to turn.
        await server.Post("Inventory/PageSize?size=2");
        var folder = Directory.CreateDirectory(Path.Combine(server.Media, "..", "page")).FullName;
        var packages = Directory.CreateDirectory(Path.Combine(Tool.Cache, "npm")).FullName;
        foreach (var (file, query) in new[]
        {
            ("schema", "Schema"), ("items", "Items?mediaType=Movie&sortBy=size&descending=true&limit=100"), ("one", "Items?mediaType=Movie&search=Two%20Part")
        })
        {
            await File.WriteAllBytesAsync(Path.Combine(folder, file + ".json"), await server.Download("Inventory/" + query), TestContext.Current.CancellationToken);
        }

        await File.WriteAllTextAsync(Path.Combine(folder, "configPage.html"), _html, TestContext.Current.CancellationToken);
        foreach (var file in new[] { "page.mjs", "rows.json", "package.json" })
        {
            File.Copy(Path.Combine(Tool.Root, "tests", file), Path.Combine(folder, file), true);
        }

        // Far from UTC, so a date shown in the wrong time zone is a day off.
        await Tool.Contained(
            Tool.Node,
            ["-e", "HOME=/tmp", "-e", "TZ=Asia/Tokyo", "-e", "npm_config_cache=/npm", "-v", packages + ":/npm", "-v", folder + ":/w", "-w", "/w"],
            "sh", "-c", "npm install --prefer-offline --no-audit --no-fund --loglevel=error && node page.mjs configPage.html schema.json items.json one.json rows.json");
    }

    [Fact]
    public void ThePageTakesItsColorsFromTheThemeAndSizesNothingByTheWindow()
    {
        var styles = Regex.Matches(_html, @"<style[^>]*>(.*?)</style>|style=""([^""]*)""", RegexOptions.Singleline).Select(m => m.Value);
        var bare = Regex.Replace(string.Join('\n', styles), @"url\(data:[^)]*\)|var\(--jf-[^()]*(?:\([^()]*\))?[^()]*\)", string.Empty);
        Assert.NotEmpty(bare);
        Assert.Empty(Regex.Matches(bare, @"#[0-9a-fA-F]{3,8}\b|\b(?:rgba?|hsla?|hwb|lab|lch|oklab|oklch)\([^)]*\)|[\d.]+[sld]?vh\b").Select(m => m.Value));
    }

    // Firefox draws sticky cells low after a wheel scroll.
    [Fact]
    public void TheHeaderSticksAsAWhole()
        => Assert.Equal(["thead"], Regex.Matches(_html, @"([^{}]+)\{[^{}]*position:\s*sticky").Select(m => m.Groups[1].Value.Trim().Split()[^1]));

    // The upgrade throws on an input that already has the class.
    [Fact]
    public void NoInputAsksForTheUpgrade() => Assert.DoesNotContain("is=\"emby-input\"", _html, StringComparison.Ordinal);
}
