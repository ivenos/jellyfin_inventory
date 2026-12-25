using Xunit;

namespace Jellyfin.Plugin.Inventory.Tests;

[Collection<Reading>]
public sealed class PlaybackNobodyTests(Fresh fresh)
{
    private readonly Server _server = fresh.Server;

    [Fact]
    public async Task AFilmNobodyPlayedCountsNoPlaysWhichAFilterCanHoldItBy()
    {
        var films = await _server.Items("mediaType=Movie" + Filter.Of(("playCount", "le", "0")), PlaybackTests.Shown);
        Assert.Equal(7, films.TotalCount);
        Assert.All(films.Rows, film => Assert.Equal("False 0 - 0 0 -", PlaybackTests.Playback(film)));
    }
}

public sealed class PlaybackTests(Fresh fresh) : IClassFixture<Fresh>
{
    internal static readonly string[] Shown = ["name", "played", "playCount", "lastPlayed", "everyonePlayed", "everyonePlayCount", "everyoneLastPlayed"];

    private readonly Server _server = fresh.Server;

    [Fact]
    public async Task MarkingAFilmPlayedShowsInTheTable()
    {
        Assert.Equal("False 0 - 0 0 -", await Playback("Night Signal (2023)"));
        await _server.Play(await Film("Night Signal (2023)"), "2024-05-01");
        Assert.Equal("True 1 2024-05-01 1 1 2024-05-01", await Playback("Night Signal (2023)"));
        var played = (await _server.Items("mediaType=Movie&sortBy=played&descending=true", Shown)).Rows.Select(r => r.Text("played")!).ToArray();
        Assert.Equal("True", played[0]);
        Assert.Equal(played.OrderDescending(StringComparer.Ordinal), played);
    }

    [Fact]
    public async Task AFilmWatchedToItsEndCountsLikeOneMarkedPlayed()
    {
        var film = await Film("Ärger, \"Quoted\" & <Mövie> (2018)");
        Assert.Equal("False 0 - 0 0 -", await Playback("Ärger, \"Quoted\" & <Mövie> (2018)"));
        await _server.Post("Sessions/Playing", new { ItemId = film });
        await _server.Post("Sessions/Playing/Stopped", new { ItemId = film, PositionTicks = 20_000_000 });
        Assert.StartsWith("True 1 ", await Playback("Ärger, \"Quoted\" & <Mövie> (2018)"), StringComparison.Ordinal);
    }

    // Jellyfin keeps no playback record on a series or a season.
    [Fact]
    public async Task ASeriesAndItsSeasonAreFoldedFromTheirEpisodes()
    {
        await _server.Play(await Episode("Harbour Lights S01E01"), "2024-05-01");
        await _server.Play(await Episode("Harbour Lights S01E02"), "2024-05-03");
        await _server.Play(await Episode("Harbour Lights S01E03"), "2024-05-02");
        var series = (await _server.Items("mediaType=Series", Shown))["Harbour Lights"];
        Assert.Equal("True 3 2024-05-03 1 3 2024-05-03", Playback(series));
        Assert.Equal(["True 3 2024-05-03 1 3 2024-05-03"], (await Seasons(series.Id)).Rows.Select(Playback));
    }

    [Fact]
    public async Task ASeriesWithAnEpisodeLeftOverIsNotPlayedButItsSeasonPlayedThroughIs()
    {
        await _server.Play(await Episode("Long Run S01E01"), "2024-05-01");
        var series = (await _server.Items("mediaType=Series", Shown))["Long Run"];
        Assert.Equal("False 1 2024-05-01 0 1 2024-05-01", Playback(series));
        Assert.Equal(["True 1 2024-05-01 1 1 2024-05-01", "False 0 - 0 0 -"], (await Seasons(series.Id)).Rows.Select(Playback));
    }

    [Fact]
    public async Task PlaybackBelongsToWhoeverAsksWhileTheTotalsSpanAllUsers()
    {
        var second = await _server.AddUser("second");
        var film = await Film("Blue Harbour (2021)");
        await _server.Play(film, "2024-05-02");
        Assert.Equal("True 1 2024-05-02 1 1 2024-05-02", await Playback("Blue Harbour (2021)"));
        Assert.Equal("False 0 - 1 1 2024-05-02", await Playback("Blue Harbour (2021)", second));

        await _server.Play(film, "2024-05-01", second);
        Assert.Equal("True 1 2024-05-01 2 2 2024-05-02", await Playback("Blue Harbour (2021)", second));
        await _server.Play(film, "2024-05-03", second);
        Assert.Equal("True 2 2024-05-03 2 3 2024-05-03", await Playback("Blue Harbour (2021)", second));
        Assert.Equal("True 1 2024-05-02 2 3 2024-05-03", await Playback("Blue Harbour (2021)"));
    }

    // Jellyfin keeps a play on the cut that was played, and marks every cut of the film played.
    [Fact]
    public async Task AFilmPlayedInItsSecondCutCountsAndDatesThatPlay()
    {
        var film = await Film("Two Cuts (2019)");
        var cut = (await _server.Items("mediaType=Movie&level=Version&parentIds=" + film, Shown))["Two Cuts (2019) - Directors Cut"];
        await _server.Play(cut.Id, "2024-05-01");
        Assert.Equal("True 1 2024-05-01 1 1 2024-05-01", await Playback("Two Cuts (2019)"));
        var cuts = (await _server.Items("mediaType=Movie&level=Version&parentIds=" + film, Shown)).Rows;
        Assert.Equal(["Two Cuts (2019) True 0", "Two Cuts (2019) - Directors Cut True 1"], cuts.Select(r => $"{r.Name} {r.Text("played")} {r.Text("everyonePlayCount")}"));
    }

    [Fact]
    public async Task AnApiKeyIsNobodysSoItReadsTheTotalsAndNoPlaybackOfItsOwn()
    {
        await _server.Play(await Film("=Formula Trap (2024)"), "2024-05-01");
        Assert.Equal("- - - 1 1 2024-05-01", await Playback("=Formula Trap (2024)", await _server.AddKey()));
    }

    [Theory]
    [InlineData("en", "Fully played", "Yes", "No")]
    [InlineData("de", "Vollständig wiedergegeben", "Ja", "Nein")]
    public async Task ATruthValueIsWrittenInTheLanguageOfTheHeaderBesideIt(string culture, string header, string yes, string no)
    {
        await _server.Play(await Film("Two Part Feature (2019)"), "2024-05-01");
        var query = "mediaType=Movie&culture=" + culture;
        var words = (await _server.Items(query, ["name", "played"])).Rows.Select(r => r.Text("played") == "True" ? yes : no).ToArray();
        Assert.Contains(yes, words);
        Assert.Contains(no, words);
        Assert.Equal([header, .. words], (await _server.Csv(query, ["name", "played"])).Select(r => r[1]));

        var cells = (await _server.Ods(query, ["name", "played"])).Descendants().Where(e => e.Name.LocalName == "table-row").Select(r => r.Elements().Last()).ToArray();
        Assert.Equal([header, .. words], cells.Select(c => c.Value));
        Assert.Equal(words.Select(w => w == yes ? "true" : "false"), cells[1..].Select(c => c.Attributes().Single(a => a.Name.LocalName == "boolean-value").Value));
    }

    internal static string Playback(Row row)
        => string.Join(' ', Shown[1..].Select(c => (c.EndsWith("LastPlayed", StringComparison.OrdinalIgnoreCase) ? row.Text(c)?[..10] : row.Text(c)) ?? "-"));

    private async Task<string> Playback(string film, User? user = null) => Playback((await _server.Items("mediaType=Movie", Shown, user))[film]);

    private async Task<string> Film(string name) => (await _server.Items("mediaType=Movie", ["name"]))[name].Id;

    private async Task<string> Episode(string name) => (await _server.Items("mediaType=Series&level=Episode", ["name"]))[name].Id;

    private Task<Page> Seasons(string series) => _server.Items("mediaType=Series&level=Season&parentIds=" + series, Shown);
}
