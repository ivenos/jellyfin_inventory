using Xunit;

namespace Jellyfin.Plugin.Inventory.Tests;

[Collection<LargerReading>]
public sealed class DuplicateFileTests(Larger larger)
{
    private readonly Server _server = larger.Server;

    [Fact]
    public async Task AnEpisodeInTwoFilesHoldsMixedWhatTheyDifferInAndSoDoItsSeasonAndItsShow()
    {
        var page = await _server.Items("mediaType=Series&search=Twin", ["name", "resolution", "quality"]);
        Assert.Equal(
            ["Season 1: Mixed, 360p+", "Twin Cut: Mixed, 360p+", "Twin Cut S01E01: Mixed, 360p+"],
            page.Rows.Where(r => r.Expandable).Select(r => $"{r.Name}: {r.Text("resolution")}, {r.Text("quality")}"));
        foreach (var rate in new[] { "sizePerHour", "totalBitrate" })
        {
            Assert.Empty((await _server.Items("mediaType=Series&search=Twin" + Filter.Of((rate, "empty", null)))).Names);
        }
    }

    [Fact]
    public async Task TheFilesOfAnEpisodeAreNamedAfterItAndWhatTheirNamesAddAndWeighWhatItsShowDoes()
    {
        var episode = (await _server.Items("mediaType=Series&level=Episode&search=Twin")).Rows.Single();
        var files = await _server.Items("mediaType=Series&level=Version&parentIds=" + episode.Id, ["name", "size"]);
        Assert.Equal(["Twin Cut S01E01", "Twin Cut S01E01 - Season 1 Remux"], files.Names);

        var weight = _server.Bytes("shows/Twin Cut (2024)", "*");
        Assert.Equal(weight, files.Rows.Sum(r => r.Number("size")));
        Assert.Equal(weight, (await _server.Items("mediaType=Series", ["name", "size"]))["Twin Cut"].Number("size"));
    }

    [Fact]
    public async Task TheFilesOfATabAreEveryEpisodeOnceAndTheOneInTwoFilesTwice()
    {
        var episodes = await _server.Items("mediaType=Series&level=Episode");
        var files = await _server.Items("mediaType=Series&level=Version");
        Assert.Equal((episodes.TotalCount + 1, episodes.TotalItems, episodes.TotalSize, episodes.TotalDuration), (files.TotalCount, files.TotalItems, files.TotalSize, files.TotalDuration));
    }

    [Fact]
    public async Task ASearchThatFindsASeasonAndOneOfItsFilesCountsTheFileOnce()
    {
        var found = await _server.Items("mediaType=Series&search=Season 1");
        Assert.Contains("Twin Cut S01E01 - Season 1 Remux", found.Names);
        Assert.Equal((await _server.Items("mediaType=Series&level=Season&search=Season 1")).TotalSize, found.TotalSize);
    }

    [Fact]
    public async Task TwoCutsOfWhichNeitherGoesByTheNameOfTheirFolderAreBothNamedAfterWhatTheirFileAdds()
    {
        var film = (await _server.Items("mediaType=Movie"))["Late Cut (2025)"];
        var cuts = await _server.Items("mediaType=Movie&level=Version&parentIds=" + film.Id);
        Assert.Equal(["Late Cut (2025) - [1080p]", "Late Cut (2025) - [360p]"], cuts.Names.Order());
    }

    [Fact]
    public async Task ASearchThatOnlyTheNamesOfTheCutsMeetCountsBothThoughOneGoesByTheIdOfTheFilm()
    {
        var film = (await _server.Items("mediaType=Movie"))["Renamed Cut"];
        var found = await _server.Items("mediaType=Movie&search=Renamed Cut -");
        Assert.Equal(["Renamed Cut - [1080p]", "Renamed Cut - [360p]"], found.Names.Order());
        Assert.Contains(film.Id, found.Rows.Select(r => r.Id));
        Assert.Equal(_server.Bytes("movies/Other Cut (2025)", "*") - new FileInfo(Path.Combine(_server.Media, "movies/Other Cut (2025)/movie.nfo")).Length, found.TotalSize);
    }

    [Theory]
    [InlineData("Film Halves", "Film Halves (2022) - 1080p", "Film Halves (2022) - 720p")]
    [InlineData("Letters", "Letters (2012)", "Letters (2012) - 720p")]
    public async Task AVersionInPartsIsNamedWithoutTheNumberOrTheLetterOfItsPart(string film, params string[] versions)
        => Assert.Equal(versions, (await _server.Items("mediaType=Movie&level=Version&search=" + film)).Names.Order());

    [Fact]
    public async Task AVersionASearchFindsNamesNoItemSinceItIsNamedAfterItsOwn()
    {
        var found = await _server.Items("mediaType=MusicVideo&search=Signal");
        Assert.Equal(["Signal Song - 1080p", "Signal Song - 1080p", "Signal Song - 360p"], found.Names.Order());
        Assert.All(found.Rows, r => Assert.Null(r.Within));
    }

    [Fact]
    public async Task ATabWithATitleInTwoFilesHasALevelForTheFiles()
    {
        var levels = (await _server.Schema()).GetProperty("MediaTypes").EnumerateArray()
            .ToDictionary(t => t.GetProperty("MediaType").GetString()!, t => t.GetProperty("Levels").EnumerateArray().Select(l => l.GetProperty("Level").GetString()!).ToArray());
        Assert.Equal(["Movie", "Version"], levels["Movie"]);
        Assert.Equal(["Series", "Season", "Episode", "Version"], levels["Series"]);
        Assert.Equal(["MusicVideo", "Version"], levels["MusicVideo"]);
        Assert.Equal(["Video"], levels["Video"]);
    }
}
