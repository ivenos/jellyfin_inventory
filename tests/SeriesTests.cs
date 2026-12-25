using System.Globalization;
using Xunit;

namespace Jellyfin.Plugin.Inventory.Tests;

[Collection<Reading>]
public sealed class SeriesTests(Fresh fresh)
{
    private readonly Server _server = fresh.Server;

    [Fact]
    public async Task ASeriesSumsUpItsEpisodes()
    {
        string[] columns = ["children", "videoCodec", "height", "audioTracks", "subtitleTracks", "subtitleLanguages"];
        var series = (await _server.Items("mediaType=Series", ["name", "size", "duration", "totalBitrate", "videoBitrate", .. columns]))["Harbour Lights"];
        Assert.Equal(["3", "h264", "1080", "2", "1", "eng"], series.Cells(columns));
        Assert.Equal(_server.Bytes("shows/Harbour Lights (2022)"), series.Number("size"));
        Assert.Equal(30, series.Number("duration"), 0.5);
        Assert.Equal(Math.Floor(series.Number("size") * 8 / series.Number("duration")), series.Number("totalBitrate"));
        Assert.False(series.Empty("videoBitrate"));
    }

    [Fact]
    public async Task ASeriesTotalsAcrossItsSeasons()
        => Assert.Equal("2", (await _server.Items("mediaType=Series"))["Long Run"].Text("children"));

    [Theory]
    [InlineData("Long Run", "videoCodec")]
    [InlineData("Long Run", "height")]
    [InlineData("Patchy", "videoCodec")]
    public async Task ACellTheEpisodesDisagreeOnIsWordedInTheLanguageOfTheCaller(string series, string column)
        => Assert.Equal("Gemischt", (await _server.Items("mediaType=Series&culture=de", ["name", column]))[series].Text(column));

    [Fact]
    public async Task ASeriesHoldsWhatAllItsEpisodesShareAndTheLowestOfTheirQualities()
    {
        string[] columns =
        [
            "container", "videoCodec", "videoProfile", "resolution", "height", "videoBitrate", "frameRate", "bitDepth", "videoRange", "dolbyVision", "pixelFormat", "interlaced",
            "audioCodec", "audioLayout", "audioChannels", "audioBitrate", "audioSampleRate", "spatialAudio", "audioTracks", "audioLanguages", "subtitleTracks", "subtitleLanguages"
        ];
        var folders = await _server.Items("mediaType=Series&sortBy=name", ["name", "series", "quality", .. columns]);
        var episodes = (await _server.Items("mediaType=Series&level=Episode&columnLevel=MusicVideo")).Rows.ToLookup(r => r.Text("series"));
        Assert.Equal(["Harbour Lights", "Long Run", "Patchy"], folders.Names);
        Assert.Equal(["1080p", "240p+", "Mixed"], folders.Cells("quality"));
        Assert.All(folders.Rows, folder => Assert.Equal(columns.Select(c => Shared([.. episodes[folder.Name].Select(e => e.Text(c))])), folder.Cells(columns)));

        static string? Shared(string?[] below) => below.Distinct().Count() == 1 ? below[0] : "Mixed";
    }

    [Fact]
    public async Task ARateThatDiffersOnlyPastTheDigitsShownIsOneRate()
        => Assert.Equal("23.976", (await _server.Items("mediaType=Series", ["name", "frameRate"]))["Long Run"].Text("frameRate"));

    [Fact]
    public async Task ASeriesWithAFileThatWasNeverProbedHasNoRates()
    {
        var series = (await _server.Items("mediaType=Series", ["name", "totalBitrate", "sizePerHour"]))["Patchy"];
        Assert.Equal([null, null], series.Cells("totalBitrate", "sizePerHour"));
        Assert.Null((await _server.Items("mediaType=Series&level=Episode", ["name", "audioTracks"]))["Patchy S01E06"].Text("audioTracks"));
    }

    [Fact]
    public async Task TheTotalRuntimeIsRoundedToTheDigitsOfTheRows()
    {
        var total = (await _server.Items("mediaType=Series&limit=1")).TotalDuration;
        Assert.Equal(Math.Round(total, 3), total);
    }

    [Fact]
    public async Task ASeriesOpensToItsSeasonsAndASeasonToItsEpisodesWhichDoNotOpen()
    {
        var series = (await _server.Items("mediaType=Series"))["Harbour Lights"];
        var seasons = await _server.Items("mediaType=Series&level=Season&parentIds=" + series.Id);
        var episodes = await _server.Items("mediaType=Series&level=Episode&parentIds=" + seasons.Rows.Single().Id);
        Assert.True(series.Expandable);
        Assert.Equal(["Season 1"], seasons.Names);
        Assert.Equal(["Harbour Lights S01E01", "Harbour Lights S01E02", "Harbour Lights S01E03"], episodes.Names);
        Assert.All(episodes.Rows, e => Assert.False(e.Expandable));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EpisodesOfEqualSizeKeepTheirOrderInBothDirections(bool descending)
    {
        var episodes = await _server.Items($"mediaType=Series&level=Episode&parentIds={await Season()}&sortBy=size&descending={descending}");
        Assert.Equal(["Harbour Lights S01E01", "Harbour Lights S01E02", "Harbour Lights S01E03"], episodes.Names);
    }

    [Fact]
    public async Task ASeasonNamesItsSeries()
        => Assert.Equal(["Harbour Lights", "Long Run", "Long Run", "Patchy"], (await _server.Items("mediaType=Series&level=Season&sortBy=series")).Cells("series"));

    [Fact]
    public async Task ChildrenKeepTheColumnsOfTheTableTheyAreShownIn()
        => Assert.Equal(
            (await _server.Items("mediaType=Series&limit=1")).Keys(),
            (await _server.Items($"mediaType=Series&level=Episode&parentIds={await Season()}&columnLevel=Series")).Keys());

    [Fact]
    public async Task ASeriesPassesItsGenresToTheSeasonsAndEpisodesThatHaveNone()
    {
        string[] columns = ["name", "series", "genres"];
        Assert.Equal("Documentary", (await _server.Items("mediaType=Series", columns))["Harbour Lights"].Text("genres"));
        Assert.Equal(["Documentary", null, null, null], (await _server.Items("mediaType=Series&level=Season&sortBy=series", columns)).Cells("genres"));
        var episodes = await _server.Items("mediaType=Series&level=Episode", columns);
        Assert.Equal("Documentary", episodes["Harbour Lights S01E01"].Text("genres"));
        Assert.Equal("Comedy", episodes["Harbour Lights S01E03"].Text("genres"));
        Assert.Null(episodes["Long Run S01E01"].Text("genres"));
    }

    [Theory]
    [InlineData("Long Run")]
    [InlineData("2020")]
    public async Task ASearchFindsEveryLevelByNameOrPathAndSaysWhichShowASeasonIsIn(string search)
        => Assert.Equal(
            ["Long Run S01E01 in none", "Long Run S02E01 in none", "Long Run in none", "Season 1 in Long Run", "Season 2 in Long Run"],
            (await _server.Items("mediaType=Series&search=" + search)).Places());

    [Fact]
    public async Task APlainListingDoesNotSayWhichShowASeasonIsIn()
        => Assert.All((await _server.Items("mediaType=Series&level=Season")).Rows, season => Assert.Null(season.Within));

    [Fact]
    public async Task ASearchAndItsExportWeighAMatchOnceRatherThanOncePerLevel()
    {
        var bytes = _server.Bytes("shows/Long Run (2020)");
        Assert.Equal(bytes, (await _server.Items("mediaType=Series&search=Long Run")).TotalSize);
        var file = await _server.Csv("mediaType=Series&search=Long Run", ["name", "size"]);
        Assert.Equal(bytes, file[1..].Sum(row => long.Parse(row[Array.IndexOf(file[0], "Size (B)")], CultureInfo.InvariantCulture)));
    }

    private async Task<string> Season()
        => (await _server.Items("mediaType=Series&level=Season")).Rows.Single(r => r.Text("series") == "Harbour Lights").Id;
}
