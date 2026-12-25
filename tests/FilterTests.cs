using Xunit;

namespace Jellyfin.Plugin.Inventory.Tests;

[Collection<Reading>]
public sealed class FilterTests(Fresh fresh)
{
    private const string Blue = "Blue Harbour (2021)";
    private const string Double = "Double Cut (2022)";
    private const string Night = "Night Signal (2023)";
    private const string Quoted = "Ärger, \"Quoted\" & <Mövie> (2018)";
    private const string Trap = "=Formula Trap (2024)";
    private const string TwoCuts = "Two Cuts (2019)";
    private const string TwoPart = "Two Part Feature (2019)";

    private readonly Server _server = fresh.Server;

    [Theory]
    [InlineData("height", "ge", "1080", Blue, Night)]
    [InlineData("height", "le", "1080", Trap, Blue, TwoPart, Quoted)]
    [InlineData("height", "le", "1079", Trap, TwoPart, Quoted)]
    [InlineData("year", "eq", "2021", Blue)]
    [InlineData("duration", "le", "3", Trap, Quoted)]
    [InlineData("sizePerHour", "ge", "2000000000", Blue, Night)]
    [InlineData("audioBitrate", "ge", "600000", Night)]
    public async Task ANumberIsHeldAgainstTheValueInTheUnitItIsKeptIn(string column, string op, string value, params string[] films)
        => Assert.Equal(films, await Films((column, op, value)));

    [Fact]
    public async Task ASizeEqualToTheBoundIsWithinTheRangeItCloses()
    {
        var bytes = new FileInfo(Path.Combine(_server.Media, $"movies/{Blue}/{Blue}.mkv")).Length;
        Assert.Equal([Blue], await Films(("size", "ge", $"{bytes}")));
        Assert.Empty(await Films(("size", "ge", $"{bytes + 1}")));
    }

    [Theory]
    [InlineData("23.976", Blue)]
    [InlineData("23.98")]
    public async Task ARateIsHeldAgainstTheDigitsTheTableShows(string rate, params string[] films)
        => Assert.Equal(films, await Films(("frameRate", "eq", rate)));

    [Theory]
    [InlineData("eq", "1080p", Blue, Quoted)]
    [InlineData("ge", "1080p", Blue, Night, Quoted)]
    [InlineData("le", "360p", Trap, TwoPart)]
    [InlineData("eq", "4k", Night)]
    public async Task AQualityIsHeldAgainstAnotherByItsPlaceAmongTheClasses(string op, string value, params string[] films)
        => Assert.Equal(films, await Films(("quality", op, value)));

    [Theory]
    [InlineData("ge", "360p", Blue, Double, Night, TwoCuts, TwoPart, Quoted)]
    [InlineData("ge", "384p", Blue, Night, Quoted)]
    [InlineData("le", "4K", Trap, Blue, Night, TwoPart, Quoted)]
    [InlineData("eq", "360p", TwoPart)]
    [InlineData("ne", "1080p", Trap, Night, TwoPart)]
    public async Task AQualityOfSeveralClassesMeetsOnlyAtLeastWhatItsLowestReaches(string op, string value, params string[] films)
        => Assert.Equal(films, await Films(("quality", op, value)));

    [Theory]
    [InlineData("videoCodec", "eq", "hevc", Night)]
    [InlineData("videoCodec", "eq", "HEVC", Night)]
    [InlineData("genres", "contains", "drama", Blue)]
    public async Task TextIsHeldAgainstTheValueWhateverItsCase(string column, string op, string value, params string[] films)
        => Assert.Equal(films, await Films((column, op, value)));

    [Theory]
    [InlineData("genres", "eq", "drama", Blue)]
    [InlineData("genres", "ne", "drama", Trap, Double, Night, TwoCuts, TwoPart, Quoted)]
    [InlineData("audioLanguages", "eq", "und", Blue, Double, Night, TwoCuts, TwoPart)]
    public async Task AValueIsHeldAgainstEachOneAListCarries(string column, string op, string value, params string[] films)
        => Assert.Equal(films, await Films((column, op, value)));

    [Theory]
    [InlineData("notContains", "aac", Trap, Night, Quoted)]
    [InlineData("ne", "aac", Trap, Night, Quoted)]
    [InlineData("empty", null, Trap, Quoted)]
    [InlineData("notEmpty", null, Blue, Double, Night, TwoCuts, TwoPart)]
    public async Task AnEmptyCellMeetsOnlyANegatedConditionOrTheOneAskingForIt(string op, string? value, params string[] films)
        => Assert.Equal(films, await Films(("audioCodec", op, value)));

    [Theory]
    [InlineData("audioLanguages", "eng", "Harbour Lights S01E01", "Harbour Lights S01E02", "Harbour Lights S01E03")]
    [InlineData("genres", "documentary", "Harbour Lights S01E01", "Harbour Lights S01E02")]
    [InlineData("season", "2", "Long Run S02E01")]
    [InlineData("episode", "5", "Patchy S01E05")]
    [InlineData("videoCodec", "hevc", "Long Run S02E01")]
    public async Task AnEpisodeIsFoundByWhatItHoldsItself(string column, string value, params string[] episodes)
        => Assert.Equal(episodes, await Names("mediaType=Series&level=Episode", (column, "eq", value)));

    [Theory]
    [InlineData("height", "ge", "0", "Harbour Lights")]
    [InlineData("videoCodec", "ne", "hevc", "Harbour Lights")]
    [InlineData("videoCodec", "empty", null)]
    [InlineData("videoCodec", "notEmpty", null, "Harbour Lights")]
    public async Task ASeriesWhoseEpisodesDisagreeMeetsNoCondition(string column, string op, string? value, params string[] series)
        => Assert.Equal(series, await Names("mediaType=Series", (column, op, value)));

    [Fact]
    public async Task ADateIsHeldAgainstTheWholeDay()
    {
        var added = (await _server.Items("mediaType=Movie", ["name", "dateAdded"]))[Night].Text("dateAdded")![..10];
        Assert.Contains(Night, await Films(("dateAdded", "eq", added)));
        Assert.Contains(Night, await Films(("dateAdded", "le", added)));
        Assert.Contains(Night, await Films(("dateAdded", "ge", added)));
        Assert.Equal(7, (await Films(("dateAdded", "ge", "2000-01-01"))).Length);
        Assert.Empty(await Films(("dateAdded", "le", "2000-01-01")));
    }

    [Fact]
    public async Task SeveralConditionsAllHaveToBeMet()
        => Assert.Equal([Blue], await Films(("height", "ge", "1080"), ("audioCodec", "contains", "AAC")));

    [Theory]
    [InlineData("""[{"column":"height","op":"ge","value":1080}]""", 2)]
    [InlineData("""[{"column":"interlaced","op":"eq","value":false}]""", 7)]
    [InlineData("""[{"column":"interlaced","op":"eq","value":true}]""", 0)]
    public async Task AValueMayBeANumberOrATruthValueInJson(string filters, int films)
        => Assert.Equal(films, (await _server.Items(Raw(filters))).TotalCount);

    [Fact]
    public async Task ANoncharacterIsAnsweredRatherThanRefused()
        => Assert.Empty(await Films(("name", "contains", "\uFFFE")));

    [Fact]
    public async Task APersonIsFoundWithoutTheAccentInTheName()
        => Assert.Equal(["Loose Tale"], await Names("mediaType=AudioBook&level=Folder", ("authors", "contains", "bo writer")));

    [Fact]
    public async Task AnAudiobookIsFoundByItsAuthor()
        => Assert.Equal(["A Second Story", "A Short Story", "The Disc Book", "The Long Book"], await Names("mediaType=AudioBook&level=Folder", ("authors", "contains", "ada")));

    [Fact]
    public async Task EveryVersionOfAFilmNamesTheLibraryItIsIn()
    {
        const string Versions = "mediaType=Movie&level=Version";
        Assert.Empty(await Names(Versions, ("library", "empty", null)));
        Assert.Equal(await Names(Versions), await Names(Versions, ("library", "eq", "Movies")));
        Assert.Equal(9, (await Names(Versions)).Length);
    }

    [Fact]
    public async Task TheTotalsAreThoseOfTheRowsLeft()
    {
        var page = await _server.Items("mediaType=Movie" + Filter.Of(("videoCodec", "eq", "hevc")));
        Assert.Equal(1, page.TotalCount);
        Assert.Equal(new FileInfo(Path.Combine(_server.Media, $"movies/{Night}/{Night}.mkv")).Length, page.TotalSize);
    }

    [Fact]
    public async Task ASearchAcrossTheLevelsIsFilteredOnEachAndWeighsAFileOnce()
    {
        var page = await _server.Items("mediaType=Series&search=Long Run" + Filter.Of(("videoCodec", "eq", "hevc")));
        Assert.Equal(["Long Run S02E01", "Season 2"], page.Names.Order(StringComparer.Ordinal));
        Assert.Equal(new FileInfo(Path.Combine(_server.Media, "shows/Long Run (2020)/Season 02/Long Run S02E01.mkv")).Length, page.TotalSize);
    }

    [Fact]
    public async Task TheChildrenOfARowAreFilteredAsWell()
    {
        var show = (await _server.Items("mediaType=Series"))["Long Run"].Id;
        Assert.Equal(["Season 2"], await Names("mediaType=Series&level=Season&parentIds=" + show, ("videoCodec", "eq", "hevc")));
    }

    [Fact]
    public async Task AnExportIsFilteredTheWayTheTableIs()
    {
        var rows = await _server.Csv("mediaType=Movie" + Filter.Of(("videoCodec", "eq", "hevc")), ["name"]);
        Assert.Equal([Night], rows[1..].Select(r => r[0]));
    }

    [Theory]
    [InlineData("""[{"column":"siez","op":"ge","value":"1"}]""")]
    [InlineData("""[{"column":"height","op":"contains","value":"1"}]""")]
    [InlineData("""[{"column":"height","op":"ge","value":"tall"}]""")]
    [InlineData("""[{"column":"name","op":"contains"}]""")]
    [InlineData("""{"column":"name"}""")]
    [InlineData("not json")]
    [InlineData("""[{"column":"name","op":"ge","value":"a"}]""")]
    [InlineData("""[{"column":"interlaced","op":"ne","value":true}]""")]
    [InlineData("""[{"column":"size","op":"ge","value":"Infinity"}]""")]
    [InlineData("[null]")]
    [InlineData("""[{"column":"size","op":"eq","value":1}]""")]
    [InlineData("""[{"column":"name","op":"contains","value":"\ud800"}]""")]
    [InlineData("""[{"column":"quality","op":"ge","value":"1090p"}]""")]
    [InlineData("""[{"column":"quality","op":"contains","value":"1080"}]""")]
    public async Task AFilterThatCannotBeReadIsRefused(string filters)
    {
        Assert.Equal(400, await _server.Status("Inventory/Items?" + Raw(filters)));
        Assert.Equal(400, await _server.Status("Inventory/Export?format=csv&" + Raw(filters)));
    }

    [Fact]
    public async Task MoreConditionsThanTheSchemaAllowsAreRefusedRatherThanCutShort()
    {
        Assert.Equal(20, (await _server.Schema()).GetProperty("MaxFilters").GetInt32());
        Assert.Equal(200, await _server.Status("Inventory/Items?mediaType=Movie" + Filter.Of([.. Enumerable.Repeat(("name", "contains", "a"), 20)])));
        Assert.Equal(400, await _server.Status("Inventory/Items?mediaType=Movie" + Filter.Of([.. Enumerable.Repeat(("name", "contains", "a"), 21)])));
    }

    private static string Raw(string filters) => "mediaType=Movie&filters=" + Uri.EscapeDataString(filters);

    private Task<string[]> Films(params (string Column, string Op, string? Value)[] conditions) => Names("mediaType=Movie", conditions);

    private async Task<string[]> Names(string query, params (string Column, string Op, string? Value)[] conditions)
        => [.. (await _server.Items(query + Filter.Of(conditions))).Names.Order(StringComparer.Ordinal)];
}
