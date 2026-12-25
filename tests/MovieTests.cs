using Xunit;

namespace Jellyfin.Plugin.Inventory.Tests;

[Collection<Reading>]
public sealed class MovieTests(Fresh fresh)
{
    private const string Quoted = "Ärger, \"Quoted\" & <Mövie> (2018)";

    private const string DoubleCut = "movies/Double Cut (2022)";

    private readonly Server _server = fresh.Server;

    [Fact]
    public async Task FilmsSortByNameTheWayTheLanguageDoes()
        => Assert.Equal(
            ["=Formula Trap (2024)", Quoted, "Blue Harbour (2021)", "Double Cut (2022)", "Night Signal (2023)", "Two Cuts (2019)", "Two Part Feature (2019)"],
            (await _server.Items("mediaType=Movie&sortBy=name")).Names);

    [Fact]
    public async Task FilmsSortBySize()
    {
        var films = await _server.Items("mediaType=Movie&sortBy=size&descending=true");
        Assert.Equal("Blue Harbour (2021)", films.Names[0]);
        Assert.Equal(films.Rows.Select(r => r.Number("size")).OrderDescending(), films.Rows.Select(r => r.Number("size")));
    }

    [Fact]
    public async Task ATableAskedForNoOrderIsSortedByItsFirstColumn()
    {
        var sizes = (await _server.Items("mediaType=Movie&sortBy=", ["size", "name"])).Rows.Select(r => r.Number("size")).ToArray();
        Assert.Equal(7, sizes.Length);
        Assert.Equal(sizes.Order(), sizes);
    }

    [Theory]
    [InlineData(false, new[] { "aac", "aac", "aac", "aac", "eac3", null, null })]
    [InlineData(true, new[] { "eac3", "aac", "aac", "aac", "aac", null, null })]
    public async Task EmptyCellsStayAtTheEndInBothDirections(bool descending, string?[] codecs)
        => Assert.Equal(codecs, (await _server.Items($"mediaType=Movie&sortBy=audioCodec&descending={descending}")).Cells("audioCodec"));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MixedCellsStayAtTheEndInBothDirections(bool descending)
        => Assert.Equal(["Mixed", "Mixed"], (await _server.Items($"mediaType=Movie&sortBy=path&descending={descending}", ["name", "path"])).Cells("path")[^2..]);

    [Fact]
    public async Task PagingReturnsTheNextRows()
    {
        var all = (await _server.Items("mediaType=Movie&sortBy=name")).Names;
        Assert.Equal(all[2..5], (await _server.Items("mediaType=Movie&sortBy=name&limit=3&startIndex=2")).Names);
    }

    [Fact]
    public async Task APageOfNoRowsIsAnsweredWithOne()
        => Assert.Single((await _server.Items("mediaType=Movie&limit=0")).Rows);

    [Fact]
    public async Task APageBehindTheLastIsEmptyAndStillCountsEveryRow()
    {
        var page = await _server.Items("mediaType=Movie&startIndex=100");
        Assert.Equal((0, 7), (page.Rows.Length, page.TotalCount));
    }

    [Fact]
    public async Task TheTotalsAddUpTheRuntimesShown()
    {
        var films = await _server.Items("mediaType=Movie");
        Assert.True(films.TotalDuration > 0);
        Assert.Equal(films.Rows.Sum(r => r.Number("duration")), films.TotalDuration, 0.001);
    }

    [Fact]
    public async Task AnExtraBesideAFilmIsNeitherListedNorWeighed()
    {
        Assert.Equal(0, (await _server.Items("mediaType=Movie&search=Making")).TotalCount);
        Assert.Equal(0, (await _server.Items("mediaType=Video")).TotalCount);
        var film = (await _server.Items("mediaType=Movie"))["Blue Harbour (2021)"];
        Assert.Equal(_server.Bytes("movies/Blue Harbour (2021)", "Blue Harbour (2021).mkv"), film.Number("size"));
    }

    [Fact]
    public async Task TheRatesOfAFilmFollowFromItsSizeAndRuntime()
    {
        var film = (await _server.Items("mediaType=Movie"))["Blue Harbour (2021)"];
        Assert.Equal(film.Number("size") / film.Number("duration") * 3600, film.Number("sizePerHour"), 1.0);
        Assert.Equal(Math.Floor(film.Number("size") * 8 / film.Number("duration")), film.Number("totalBitrate"));
    }

    [Fact]
    public async Task ARowSaysWhatFfprobeSaysOfTheStreams()
    {
        string[] columns = ["videoCodec", "videoProfile", "videoRange", "frameRate", "bitDepth", "pixelFormat", "interlaced", "audioLayout", "audioChannels", "audioSampleRate"];
        var film = (await _server.Items("mediaType=Movie", ["name", "audioBitrate", "videoBitrate", "totalBitrate", .. columns]))["Night Signal (2023)"];
        Assert.Equal(["hevc", "Main 10", "HDR10", "24", "10", "yuv420p10le", "False", "5.1", "6", "44100"], film.Cells(columns));
        Assert.Equal(640_000, film.Number("audioBitrate"), 5_000.0);
        Assert.InRange(film.Number("videoBitrate"), 1_000, film.Number("totalBitrate"));
    }

    [Fact]
    public async Task AFilmAt24000Over1001RunsAtThatRateRatherThanAtItsTimeBase()
        => Assert.Equal(23.976, (await _server.Items("mediaType=Movie", ["name", "frameRate"]))["Blue Harbour (2021)"].Number("frameRate"), 0.0005);

    [Theory]
    [InlineData("Blue Harbour (2021)", "1080p")]
    [InlineData("Night Signal (2023)", "4K")]
    [InlineData(Quoted, "1080p")]
    [InlineData("=Formula Trap (2024)", "240p")]
    public async Task AFrameIsClassedByItsLongSideEvenIfCroppedOrUpright(string film, string quality)
        => Assert.Equal(quality, (await _server.Items("mediaType=Movie", ["name", "quality"]))[film].Text("quality"));

    [Fact]
    public async Task QualitySortsByClassAndOneOfSeveralRightAfterItsLowest()
        => Assert.Equal(
            ["240p", "360p", "360p+", "360p+", "1080p", "1080p", "4K"],
            (await _server.Items("mediaType=Movie&sortBy=quality", ["name", "quality"])).Cells("quality"));

    [Fact]
    public async Task AFilmListsItsGenresInTheOrderOfItsMetadata()
    {
        var films = await _server.Items("mediaType=Movie", ["name", "genres"]);
        Assert.Equal("Mystery, Drama", films["Blue Harbour (2021)"].Text("genres"));
        Assert.Null(films["Night Signal (2023)"].Text("genres"));
    }

    [Theory]
    [InlineData("ÄRGER")]
    [InlineData("movie>")]
    public async Task ASearchFindsAnAccentedNameInAnyCaseAndWithoutItsAccents(string search)
        => Assert.Equal([Quoted], (await _server.Items("mediaType=Movie&search=" + Uri.EscapeDataString(search))).Names);

    [Theory]
    [InlineData("Two Part Feature (2019)", 10)]
    [InlineData("Double Cut (2022)", 5)]
    [InlineData("Two Cuts (2019)", 10)]
    public async Task AFilmWeighsAllItsFilesAndRunsAsLongAsTheCutItPlaysByDefault(string film, int seconds)
    {
        var row = (await _server.Items("mediaType=Movie"))[film];
        Assert.Equal(_server.Bytes("movies/" + film), row.Number("size"));
        Assert.Equal(seconds, row.Number("duration"), 0.5);
    }

    [Fact]
    public async Task OnlyAFilmInSeveralCutsOpensAndItsCellsAreMixedWhereTheyDiffer()
    {
        string[] columns = ["children", "sizePerHour", "totalBitrate", "videoCodec", "resolution", "quality", "path"];
        var films = await _server.Items("mediaType=Movie&sortBy=name", ["name", .. columns]);
        Assert.Equal(["Double Cut (2022)", "Two Cuts (2019)"], films.Rows.Where(r => r.Expandable).Select(r => r.Name));
        Assert.Equal(["2", "Mixed", "Mixed", "h264", "Mixed", "360p+", "Mixed"], films["Double Cut (2022)"].Cells(columns));
    }

    [Theory]
    [InlineData("Double Cut (2022)", "Double Cut (2022) - 720p")]
    [InlineData("Two Cuts (2019)", "Two Cuts (2019) - Directors Cut")]
    public async Task AFilmOpensToItsCutsNamedByWhatTheirFilesAddTheDefaultOneFirst(string film, string other)
    {
        var id = (await _server.Items("mediaType=Movie"))[film].Id;
        var cuts = await _server.Items("mediaType=Movie&level=Version&parentIds=" + id);
        Assert.Equal([film, other], cuts.Names);
        Assert.Equal([id, id], cuts.Rows.Select(r => r.VersionOf));
    }

    [Fact]
    public async Task ACutWeighsItsOwnFilesAtARateOfItsOwn()
    {
        var cuts = await _server.Items("mediaType=Movie&level=Version");
        var whole = cuts["Double Cut (2022)"];
        var split = cuts["Double Cut (2022) - 720p"];
        Assert.Equal(_server.Bytes(DoubleCut, "Double Cut (2022).mkv"), whole.Number("size"));
        Assert.Equal(_server.Bytes(DoubleCut, "*720p*.mkv"), split.Number("size"));
        Assert.All([whole, split], cut => Assert.Equal(cut.Number("size") / cut.Number("duration") * 3600, cut.Number("sizePerHour"), 1.0));
    }

    [Fact]
    public async Task TheVersionLevelListsEveryCutOnceAndWeighsAndCountsWhatTheFilmsDo()
    {
        var cuts = await _server.Items("mediaType=Movie&level=Version");
        var films = await _server.Items("mediaType=Movie");
        Assert.Equal((9, 7), (cuts.TotalCount, cuts.TotalItems));
        Assert.Equal((7, 7), (films.TotalCount, films.TotalItems));
        Assert.Equal((films.TotalSize, films.TotalDuration), (cuts.TotalSize, cuts.TotalDuration));
        Assert.All(films.Rows, film => Assert.Null(film.VersionOf));
    }

    [Fact]
    public async Task AFilterOnTheVersionLevelFindsTheCutAMixedFilmHides()
    {
        var filter = Filter.Of(("quality", "eq", "720p"));
        Assert.Equal(["Double Cut (2022) - 720p", "Two Cuts (2019) - Directors Cut"], (await _server.Items("mediaType=Movie&level=Version&sortBy=name" + filter)).Names);
        Assert.Empty((await _server.Items("mediaType=Movie" + filter)).Names);
    }

    [Theory]
    [InlineData("Double Cut", 3, "*.mkv")]
    [InlineData("Cut (2022) - 720", 1, "*720p*.mkv")]
    public async Task ASearchFindsAFilmAndItsCutsCountsTheFilmOnceAndWeighsEachFileOnce(string search, int count, string files)
    {
        var found = await _server.Items("mediaType=Movie&search=" + search);
        Assert.Equal((count, 1, _server.Bytes(DoubleCut, files)), (found.TotalCount, found.TotalItems, found.TotalSize));
    }
}
