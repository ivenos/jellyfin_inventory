using System.Text.Json;
using Xunit;

namespace Jellyfin.Plugin.Inventory.Tests;

public sealed class SettingsTests(Fresh fresh) : IClassFixture<Fresh>
{
    private readonly Server _server = fresh.Server;

    [Fact]
    public async Task ColumnsChosenForTheAudiobookTabBeforeItHadBooksShowOnItsBooksAndStayThere()
    {
        await Stored(new { Level = "AudioBook", Columns = new[] { "name", "size" } });
        Assert.Equal(["name", "size"], await Shown("AudioBook", "Folder"));

        await _server.Columns("AudioBook", "name", "duration");
        Assert.Equal(["name", "size"], await Shown("AudioBook", "Folder"));
        Assert.Equal(["name", "duration"], await Shown("AudioBook", "AudioBook"));
    }

    [Fact]
    public async Task BooksKeepTheirDefaultsWhenOnlyTheirFilesAreGivenColumns()
    {
        await Stored();
        await _server.Columns("AudioBook", "name", "duration");
        Assert.Equal(["name", "authors", "narrators", "year", "children", "size", "duration", "sizePerHour", "container"], await Shown("AudioBook", "Folder"));
    }

    [Fact]
    public async Task StoredColumnsAreShownInTheOrderTheyWereGivenWithoutThoseThatDoNotExist()
    {
        await _server.Columns("Episode", "name", "audioLanguages", "no-such-column");
        Assert.Equal(["name", "audioLanguages"], await Shown("Series", "Episode"));

        await _server.Columns("Episode", "audioLanguages", "name");
        Assert.Equal(["audioLanguages", "name"], await Shown("Series", "Episode"));
        Assert.Equal("deu, eng", (await _server.Items("mediaType=Series&level=Episode"))["Harbour Lights S01E01"].Text("audioLanguages"));
    }

    [Fact]
    public async Task VersionsStartWithColumnsOfTheirOwnAndKeepTheOnesChosenForThem()
    {
        await Stored();
        Assert.Equal(
            ["name", "size", "duration", "sizePerHour", "totalBitrate", "videoCodec", "resolution", "videoRange", "audioCodec", "audioLayout", "path"],
            await Shown("Movie", "Version"));

        var answer = await _server.Post("Inventory/Columns?level=version", new[] { "name", "path" });
        Assert.Equal("Version", answer.GetProperty("Level").GetString());
        Assert.Equal(["name", "path"], await Shown("Movie", "Version"));
    }

    [Theory]
    [InlineData("Series", "Episode", "Episode")]
    [InlineData("Series", "Season", "Season")]
    [InlineData("Movie", "version", "Version")]
    [InlineData("AudioBook", "AudioBook", "AudioBook")]
    [InlineData("AudioBook", "Folder", "Folder")]
    public async Task HowFarATabIsExpandedIsAnsweredAndRemembered(string tab, string level, string known)
    {
        var answer = await _server.Post($"Inventory/Expand?mediaType={tab}&level={level}");
        Assert.Equal((tab, known), (answer.GetProperty("MediaType").GetString(), answer.GetProperty("Level").GetString()));
        Assert.Equal(known, (await _server.Schema()).GetProperty("MediaTypes").EnumerateArray().Single(t => t.GetProperty("MediaType").GetString() == tab).GetProperty("ExpandedTo").GetString());
    }

    [Fact]
    public async Task ATabIsNotExpandedToALevelOfAnother()
        => Assert.Equal(400, await _server.Status(HttpMethod.Post, "Inventory/Expand?mediaType=Movie&level=Episode"));

    // Saved through Jellyfin's own endpoint, the way an older version of the plugin left them.
    private async Task Stored(params object[] presets)
    {
        var plugin = (await _server.Get("Plugins")).EnumerateArray().Single(p => p.GetProperty("Name").GetString() == "Inventory").GetProperty("Id").GetString();
        var path = $"Plugins/{plugin}/Configuration";
        var configuration = (await _server.Get(path)).Deserialize<Dictionary<string, object>>()!;
        configuration["Presets"] = presets;
        await _server.Post(path, configuration);
    }

    private async Task<string[]> Shown(string tab, string level)
        => (await _server.Items($"mediaType={tab}&level={level}&limit=1")).Keys();
}
