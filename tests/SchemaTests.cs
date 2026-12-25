using System.Text.Json;
using Xunit;

namespace Jellyfin.Plugin.Inventory.Tests;

[Collection<Reading>]
public sealed class SchemaTests(Fresh fresh)
{
    private const string Streamed = "Movie,Series,MusicAlbum,MusicVideo,Video,AudioBook";

    private const string Filmed = "Movie,Series,MusicVideo,Video";

    private readonly Server _server = fresh.Server;

    [Fact]
    public async Task ThePluginServesTheImageItsMetaJsonNames()
    {
        var plugin = (await _server.Get("Plugins")).EnumerateArray().Single(p => p.GetProperty("Name").GetString() == "Inventory");
        using var image = await _server.Send(HttpMethod.Get, $"Plugins/{plugin.GetProperty("Id")}/9.9.9.0/Image", user: new User(string.Empty, string.Empty));
        Assert.Equal((200, "image/png"), ((int)image.StatusCode, image.Content.Headers.ContentType?.MediaType));
    }

    [Fact]
    public async Task EachTabCountsItsTitlesAndMusicItsTracks()
        => Assert.Equal(
            ["Movie=7", "Series=3", "MusicAlbum=3", "Book=2", "AudioBook=5", "Photo=3"],
            (await Tabs()).Select(t => $"{t.GetProperty("MediaType")}={t.GetProperty("Count")}"));

    [Fact]
    public async Task EachTabOffersItsLevelsAndOneForVersionsWhereATitleHasSeveral()
        => Assert.Equal(
            ["Movie,Version", "Series,Season,Episode", "MusicAlbum,Audio", "Book", "Folder,AudioBook", "Photo"],
            (await Tabs()).Select(t => string.Join(',', t.List("Levels").Select(l => l.GetProperty("Level")))));

    [Fact]
    public async Task ALevelIsNamedInTheLanguageOfTheCaller()
        => Assert.Equal(["Filme", "Versionen"], (await Tabs("culture=de"))[0].List("Levels").Select(l => l.GetProperty("Label").GetString()));

    [Fact]
    public async Task EveryColumnHasACaptionAndAGroup()
    {
        var columns = (await _server.Schema()).List("Columns");
        Assert.InRange(columns.Length, 31, int.MaxValue);
        Assert.DoesNotContain(columns, c => c.GetProperty("Label").GetString()!.StartsWith("column.", StringComparison.Ordinal));
        Assert.DoesNotContain(columns, c => c.GetProperty("Group").GetString()!.StartsWith("group.", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("name", "Movie,Series,MusicAlbum,MusicVideo,Video,Book,AudioBook,Photo")]
    [InlineData("series", "Series")]
    [InlineData("playlists", Streamed)]
    [InlineData("artists", "MusicAlbum,MusicVideo")]
    [InlineData("duplicates", "Movie,Series,MusicAlbum,MusicVideo,Video")]
    [InlineData("videoCodec", Filmed)]
    [InlineData("height", Filmed + ",Photo")]
    [InlineData("audioCodec", Streamed)]
    public async Task AColumnNamesTheTabsItCanHaveAValueIn(string column, string tabs)
        => Assert.Equal(tabs, string.Join(',', (await _server.Schema()).List("Columns").Single(c => c.GetProperty("Key").GetString() == column).List("MediaTypes")));

    [Theory]
    [InlineData("name", "contains", "notContains", "eq", "ne", "empty", "notEmpty")]
    [InlineData("size", "ge", "le", "empty", "notEmpty")]
    [InlineData("quality", "ge", "le", "eq", "ne", "empty", "notEmpty")]
    [InlineData("height", "ge", "le", "eq", "ne", "empty", "notEmpty")]
    [InlineData("played", "eq", "empty", "notEmpty")]
    public async Task TheSchemaSaysWhichConditionsAColumnTakes(string column, params string[] operators)
    {
        var known = (await _server.Schema()).List("Columns").Single(c => c.GetProperty("Key").GetString() == column);
        Assert.Equal(operators, known.GetProperty("Operators").EnumerateArray().Select(o => o.GetString()));
    }

    [Fact]
    public async Task TheSchemaListsTheClassesOfAQualityInTheirOrder()
    {
        var classes = (await _server.Schema()).List("Columns")
            .Where(c => c.TryGetProperty("Values", out _))
            .ToDictionary(c => c.GetProperty("Key").GetString()!, c => string.Join(',', c.GetProperty("Values").EnumerateArray()));
        Assert.Equal(new Dictionary<string, string> { ["quality"] = "144p,240p,360p,384p,404p,480p,540p,576p,720p,1080p,1440p,4K,8K" }, classes);
    }

    [Fact]
    public async Task TheSchemaSaysWhichColumnsHoldAList()
        => Assert.Equal(
            ["genres", "collections", "playlists", "artists", "authors", "narrators", "audioLanguages", "subtitleLanguages"],
            (await _server.Schema()).List("Columns").Where(c => c.GetProperty("List").GetBoolean()).Select(c => c.GetProperty("Key").GetString()));

    [Fact]
    public async Task TheSchemaSaysHowAColumnIsFormatted()
    {
        var formats = (await _server.Schema()).List("Columns").ToDictionary(c => c.GetProperty("Key").GetString()!, c => c.GetProperty("Format").GetString());
        Assert.Equal(["Date", "Duration", "Boolean", "Bytes", "BytesPerHour"], new[] { "dateAdded", "duration", "played", "size", "sizePerHour" }.Select(key => formats[key]));
    }

    [Fact]
    public async Task TheSchemaOffersThePlaybackColumns()
        => Assert.Equal(
            ["lastPlayed", "everyoneLastPlayed", "playCount", "everyonePlayCount", "played", "everyonePlayed"],
            (await _server.Schema()).List("Columns").Where(c => c.GetProperty("GroupKey").GetString() == "Playback").Select(c => c.GetProperty("Key").GetString()));

    [Theory]
    [InlineData("de", "de", "Größe/Stunde")]
    [InlineData("es", "es", "Tamaño/hora")]
    [InlineData("fr", "fr", "Taille/heure")]
    [InlineData("it", "it", "Dimensione/ora")]
    [InlineData("fr-CA", "fr", "Taille/heure")]
    [InlineData("xx-XX", "en", "Size/hour")]
    public async Task ACultureIsAnsweredInItsLanguageOrInEnglish(string culture, string answered, string label)
    {
        var schema = await _server.Schema("culture=" + culture);
        Assert.Equal(answered, schema.GetProperty("Culture").GetString());
        Assert.Equal(label, schema.GetProperty("Columns").EnumerateArray().Single(c => c.GetProperty("Key").GetString() == "sizePerHour").GetProperty("Label").GetString());
    }

    [Fact]
    public async Task TheTabsAndTheInterfaceAreTranslatedToo()
    {
        var schema = await _server.Schema("culture=de-DE");
        Assert.Equal("Serien", schema.GetProperty("MediaTypes").EnumerateArray().Single(t => t.GetProperty("MediaType").GetString() == "Series").GetProperty("Label").GetString());
        Assert.Equal("Inventar", schema.GetProperty("Strings", "Title"));
        Assert.Equal("Suche", schema.GetProperty("Strings", "Search"));
    }

    [Theory]
    [InlineData("mediaType=Movie", "name,year,size,duration,sizePerHour,totalBitrate,videoCodec,resolution,videoRange,audioCodec,audioLayout")]
    [InlineData("mediaType=MusicAlbum&level=Audio", "name,artists,year,size,duration,totalBitrate,audioCodec,audioChannels,audioSampleRate")]
    [InlineData("mediaType=AudioBook&level=Folder", "name,authors,narrators,year,children,size,duration,sizePerHour,container")]
    [InlineData("mediaType=AudioBook&level=AudioBook", "name,year,library,size,duration,sizePerHour,container")]
    [InlineData("mediaType=Book", "name,year,library,size,container,dateAdded")]
    public async Task ATableStartsWithColumnsOfItsOwn(string table, string columns)
        => Assert.Equal(columns, string.Join(',', (await _server.Items(table + "&limit=1")).Keys()));

    [Theory]
    [InlineData("mediaType=Movie&sortBy=siez", 400)]
    [InlineData("mediaType=Movie&sortBy=", 200)]
    [InlineData("mediaType=Movie&level=Episode", 400)]
    [InlineData("mediaType=MusicAlbum&level=Version", 400)]
    public async Task ASortColumnOrLevelTheTabDoesNotHaveIsRefused(string query, int status)
        => Assert.Equal(status, await _server.Status("Inventory/Items?" + query));

    private async Task<JsonElement[]> Tabs(string query = "") => (await _server.Schema(query)).List("MediaTypes");
}
