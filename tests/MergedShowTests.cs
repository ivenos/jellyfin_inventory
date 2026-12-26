using Xunit;

namespace Jellyfin.Plugin.Inventory.Tests;

/// <summary>
/// A library on two drives, with a show kept on both and a show whose seasons are split between them.
/// </summary>
public sealed class Drives(Library library) : Fresh(library)
{
    public const string Twice = "Far Run (2020)";

    public const string Split = "Half Run (2021)";

    public const string Cuts = "Other Run (2022)";

    public const string Wide = "Wide Run (2023)";

    protected override async Task Arrange()
    {
        foreach (var drive in new[] { "first", "second", "extra" })
        {
            Server.Copy("shows/Long Run (2020)/Season 01", $"{drive}/{Wide}/Season 01");
        }

        foreach (var drive in new[] { "first", "second" })
        {
            Server.Copy("shows/Long Run (2020)", $"{drive}/{Twice}");
            Server.Copy("shows/Long Run (2020)", $"{drive}/{Cuts}");
        }

        Server.Copy("shows/Long Run (2020)/Season 01", $"first/{Split}/Season 01");
        Server.Copy("shows/Long Run (2020)/Season 02", $"second/{Split}/Season 02");
        await Server.AddLibrary("Drives", "tvshows", "/media/first", "/media/second", "/media/extra");
        await Server.Scan();
    }
}

public sealed class MergedShowTests(Drives drives) : IClassFixture<Drives>
{
    private readonly Server _server = drives.Server;

    [Theory]
    [InlineData("Far Run", 4, "Season 1=2", "Season 2=2")]
    [InlineData("Half Run", 2, "Season 1=1", "Season 2=1")]
    public async Task AShowOnTwoDrivesOfALibraryIsOneRowThatOpensToEachSeasonOnce(string name, int episodes, params string[] seasons)
    {
        var shows = await _server.Items("mediaType=Series", ["name", "path", "children", "size"]);
        var show = shows[name];
        var bytes = new[] { "first", "second" }.Sum(drive => _server.Bytes($"{drive}/{(name == "Far Run" ? Drives.Twice : Drives.Split)}"));
        Assert.Equal((episodes, bytes, "Mixed"), (show.Number("children"), (long)show.Number("size"), show.Text("path")));

        var opened = await _server.Items("mediaType=Series&level=Season&parentIds=" + show.Id, ["name", "series", "children"]);
        Assert.Equal(seasons, opened.Rows.Select(r => $"{r.Name}={r.Text("children")}"));
        Assert.All(opened.Rows, season => Assert.Equal(name, season.Text("series")));

        var tab = (await _server.Schema()).GetProperty("MediaTypes").EnumerateArray().Single(t => t.GetProperty("MediaType").GetString() == "Series");
        Assert.Equal(shows.TotalCount, tab.GetProperty("Count").GetInt32());
    }

    [Theory]
    [InlineData("Series")]
    [InlineData("Season")]
    public async Task TheRowsAreTheOnesJellyfinShows(string level)
    {
        var shown = await _server.Get($"Items?recursive=true&includeItemTypes={level}&userId={_server.Admin.Id}");
        Assert.Equal(
            shown.GetProperty("Items").EnumerateArray().Select(i => i.GetProperty("Id").GetString()!).Order(StringComparer.Ordinal),
            (await _server.Items("mediaType=Series&level=" + level)).Rows.Select(r => r.Id).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task OnlyTheEpisodesKeptTwiceAreDuplicates()
    {
        var shows = await _server.Items("mediaType=Series&level=Episode", ["name", "series", "duplicates"]);
        Assert.Equal(["1", "1", "1", "1"], shows.Rows.Where(r => r.Text("series") == "Far Run").Select(r => r.Text("duplicates")));
        Assert.Equal(["0", "0"], shows.Rows.Where(r => r.Text("series") == "Half Run").Select(r => r.Text("duplicates")));
        Assert.All((await _server.Items("mediaType=Series&level=Season", ["name", "duplicates"])).Rows, season => Assert.Equal("0", season.Text("duplicates")));
    }

    [Fact]
    public async Task ASearchForOneDriveFindsWhatIsOnItAndNotTheWholeShow()
        => Assert.Equal(
            ["Long Run S02E01", "Season 2"],
            (await _server.Items("mediaType=Series&search=second/" + Drives.Split)).Names.Order(StringComparer.Ordinal));

    [Fact]
    public async Task ACollectionThatHoldsTheOtherFolderOfAShowHoldsTheShow()
    {
        var show = (await _server.Items("mediaType=Series"))["Far Run"].Id;

        // Jellyfin merges the folders for a user, which an API key is none of.
        var folders = (await _server.Get("Items?recursive=true&includeItemTypes=Series", await _server.AddKey())).GetProperty("Items").EnumerateArray()
            .Where(i => i.GetProperty("Name").GetString() == "Far Run").Select(i => i.GetProperty("Id").GetString()!).ToArray();
        Assert.Equal(2, folders.Length);
        var made = await _server.Post("Collections?name=Drive&ids=" + folders.Single(id => id != show));
        var collection = made.GetProperty("Id").GetString()!;

        Assert.Equal("Drive", (await _server.Items("mediaType=Series", ["name", "collections"]))["Far Run"].Text("collections"));
        var held = await _server.Post("Inventory/Targets/Held", new { Ids = new[] { show } });
        Assert.Equal(["Drive"], held.GetProperty("Collections").EnumerateArray().Select(c => c.GetProperty("Name").GetString()));

        var added = await _server.Change(new { Kind = "Collection", Id = collection, Ids = new[] { show } });
        Assert.Equal((0, 0), (added.Count, added.Skipped));
        var removed = await _server.Change(new { Kind = "Collection", Remove = true, Id = collection, Ids = new[] { show } });
        Assert.Equal((1, 0), (removed.Count, removed.Skipped));
        Assert.Null((await _server.Items("mediaType=Series", ["name", "collections"]))["Far Run"].Text("collections"));
    }

    [Fact]
    public async Task AShowOnThreeDrivesIsOneRowInTheTableAndInACollection()
    {
        var show = (await _server.Items("mediaType=Series", ["name", "children", "dateAdded"]))["Wide Run"];
        var folders = (await _server.Get("Items?recursive=true&includeItemTypes=Series&fields=DateCreated", await _server.AddKey())).GetProperty("Items").EnumerateArray()
            .Where(i => i.GetProperty("Name").GetString() == "Wide Run").ToArray();
        Assert.Equal(3, folders.Length);
        Assert.Equal(3, show.Number("children"));
        Assert.Equal(folders.Min(i => i.GetProperty("DateCreated").GetDateTime()), DateTime.Parse(show.Text("dateAdded")!, null, System.Globalization.DateTimeStyles.RoundtripKind));

        var ids = folders.Select(i => i.GetProperty("Id").GetString()!).ToArray();
        var made = await _server.Change(new { Kind = "Collection", Name = "Wide", Ids = ids });
        Assert.Equal((1, 0), (made.Count, made.Skipped));
        await _server.Post($"Collections/{made.Id}/Items?ids=" + string.Join(',', ids.Where(id => id != show.Id)));
        Assert.Equal(3, (await _server.Change(new { Kind = "Collection", Remove = true, made.Id, Ids = new[] { show.Id } })).Count);

        await _server.Post("Collections?name=Last&ids=" + ids.Max(StringComparer.Ordinal));
        Assert.Equal("Last", (await _server.Items("mediaType=Series", ["name", "collections"]))["Wide Run"].Text("collections"));
    }

    [Fact]
    public async Task APlaylistTakesTheEpisodesOfBothDrives()
    {
        var show = (await _server.Items("mediaType=Series"))["Half Run"].Id;
        var playlist = await _server.Change(new { Kind = "Playlist", Name = "Half", Ids = new[] { show } });
        Assert.Equal(["Season 01/Long Run S01E01.mkv", "Season 02/Long Run S02E01.mkv"], await _server.Playlist(playlist.Id, 2));
        Assert.Equal(2, (await _server.Change(new { Kind = "Playlist", Remove = true, playlist.Id, Ids = new[] { show } })).Count);
    }

    [Fact]
    public async Task AShowIsPlayedOnceTheEpisodesOnBothDrivesAre()
    {
        foreach (var (episode, played) in (await Episodes("Half Run")).Zip(["False", "True"]))
        {
            await _server.Play(episode.Id);
            Assert.Equal(played, (await _server.Items("mediaType=Series", ["name", "played"]))["Half Run"].Text("played"));
        }
    }

    [Fact]
    public async Task AnEpisodeGroupedWithItsCopyOnTheOtherDriveIsOneRowWithBothAsVersions()
    {
        foreach (var copies in (await Episodes("Other Run")).GroupBy(e => e.Name))
        {
            await _server.Post("Videos/MergeVersions?ids=" + string.Join(',', copies.Select(e => e.Id)));
        }

        var episodes = await Episodes("Other Run");
        Assert.Equal([2, 2], episodes.Select(e => e.Number("children")));
        var show = (await _server.Items("mediaType=Series", ["name", "children", "size"]))["Other Run"];
        Assert.Equal((2, _server.Bytes("first/" + Drives.Cuts) * 2), (show.Number("children"), show.Number("size")));

        // A scan by 12.0 undoes the grouping.
        await _server.Scan();
        Assert.Equal(show.Number("size"), (await _server.Items("mediaType=Series", ["name", "size"]))["Other Run"].Number("size"));
    }

    [Fact]
    public async Task AShowStaysOneRowPerFolderWhereTheLibraryDoesNotMergeThem()
    {
        _server.Copy("shows/Long Run (2020)", "third/Lone Run (2023)");
        _server.Copy("shows/Long Run (2020)", "fourth/Lone Run (2023)");
        await _server.Idle();
        await _server.Post(
            "Library/VirtualFolders?name=Apart&collectionType=tvshows&paths=/media/third&paths=/media/fourth&refreshLibrary=false",
            new { LibraryOptions = new { EnableAutomaticSeriesGrouping = false, TypeOptions = new[] { new { Type = "Series", MetadataFetchers = Array.Empty<string>(), ImageFetchers = Array.Empty<string>() } } } });
        await _server.Scan();
        var shows = (await _server.Items("mediaType=Series", ["name", "children"])).Rows.Where(r => r.Name == "Lone Run");
        Assert.Equal([2, 2], shows.Select(s => s.Number("children")));
    }

    private async Task<Row[]> Episodes(string show)
        => [.. (await _server.Items("mediaType=Series&level=Episode", ["name", "series", "children"])).Rows.Where(r => r.Text("series") == show)];
}
