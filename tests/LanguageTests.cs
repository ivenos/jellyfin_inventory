using Xunit;

namespace Jellyfin.Plugin.Inventory.Tests;

// The five episodes hold the same languages, each spelled its own way, and "Elvish", which Jellyfin has no code for.
[Collection<LargerReading>]
public sealed class LanguageTests(Larger larger)
{
    private const string Subtitles = "deu, Elvish, gle, hrv, pt-br, spa, zh-hans";

    private readonly Server _server = larger.Server;

    [Fact]
    public async Task ALanguageIsListedByItsCodeHoweverATrackSpellsItSoAShowIsNotMixedInIt()
    {
        var page = await _server.Items("mediaType=Series&search=Spelled Out", ["name", "audioLanguages", "subtitleLanguages"]);
        Assert.Equal(
            ["Season 1", "Spelled Out", "Spelled Out S01E01", "Spelled Out S01E02", "Spelled Out S01E03", "Spelled Out S01E04", "Spelled Out S01E05"],
            page.Names);
        Assert.All(page.Rows, r => Assert.Equal(("deu, eng", Subtitles), (r.Text("audioLanguages"), r.Text("subtitleLanguages"))));
    }

    [Theory]
    [InlineData("audioLanguages", "eq", "German", 5)]
    [InlineData("audioLanguages", "eq", "de", 5)]
    [InlineData("audioLanguages", "eq", "de-AT", 5)]
    [InlineData("audioLanguages", "eq", "deutsch", 5)]
    [InlineData("subtitleLanguages", "eq", "ger", 5)]
    [InlineData("subtitleLanguages", "ne", "GERMAN", 0)]
    [InlineData("subtitleLanguages", "eq", "elvish", 5)]
    [InlineData("subtitleLanguages", "eq", "scr", 5)]
    [InlineData("subtitleLanguages", "eq", "ESPAÑOL", 5)]
    [InlineData("subtitleLanguages", "eq", "Spanish", 5)]
    [InlineData("subtitleLanguages", "eq", "pt-BR", 5)]
    [InlineData("subtitleLanguages", "eq", "pob", 5)]
    [InlineData("subtitleLanguages", "eq", "Portuguese", 0)]
    [InlineData("audioLanguages", "contains", "German", 5)]
    [InlineData("audioLanguages", "contains", "de-AT", 5)]
    [InlineData("audioLanguages", "contains", "Deutsch", 5)]
    [InlineData("audioLanguages", "contains", "de", 5)]
    [InlineData("audioLanguages", "contains", "eu", 5)]
    [InlineData("audioLanguages", "contains", "Dutch", 0)]
    [InlineData("audioLanguages", "notContains", "German", 0)]
    [InlineData("audioLanguages", "notContains", "de-AT", 0)]
    [InlineData("audioLanguages", "notContains", "Deutsch", 0)]
    [InlineData("audioLanguages", "notContains", "de", 0)]
    [InlineData("audioLanguages", "notContains", "eu", 0)]
    [InlineData("audioLanguages", "notContains", "Dutch", 5)]
    public async Task AFilterFindsALanguageByAnyOfItsSpellings(string column, string op, string value, int found)
        => Assert.Equal(found, (await _server.Items("mediaType=Series&level=Episode&search=Spelled Out" + Filter.Of((column, op, value)))).TotalCount);

    [Fact]
    public async Task TheAudioColumnsDescribeTheTrackThatPlaysByDefaultNotTheFirst()
        => Assert.Equal("ac3", (await _server.Items("mediaType=Series&search=Spelled Out", ["name", "audioCodec"]))["Spelled Out"].Text("audioCodec"));

    [Fact]
    public async Task AnExportWritesTheCode()
    {
        var csv = await _server.Csv("mediaType=Series&search=Spelled Out", ["name", "audioLanguages"]);
        Assert.Equal([["Name", "Audio languages"], ["Spelled Out", "deu, eng"]], csv.Select(r => r[..2]));
    }
}
