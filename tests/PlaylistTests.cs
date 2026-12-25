using Xunit;

namespace Jellyfin.Plugin.Inventory.Tests;

[Collection<Shelves>]
public sealed class PlaylistTests(Shelved shelf)
{
    private static readonly string[] _harbour = ["Harbour Lights S01E01", "Harbour Lights S01E02", "Harbour Lights S01E03"];

    private readonly Server _server = shelf.Server;

    [Fact]
    public async Task ANewPlaylistTakesTheEpisodesOfASeriesAndAFilmAndSkipsABookAndAPhoto()
    {
        var user = await _server.AddUser("maker");
        var made = await shelf.Queue(user, "Mix", "Harbour Lights", "Night Signal (2023)", "The Fixture Manual", "Beach");
        Assert.Equal(new Outcome(made.Id, "Mix", 4, 2), made);
        string[] entries = [.. _harbour, "Night Signal (2023)"];
        Assert.Equal(entries, await shelf.Entries(made, user));
        Assert.Equal("Mix", (await shelf.Rows("Movie", user))["Night Signal (2023)"].Text("playlists"));
        Assert.Equal("Mix", (await shelf.Rows("Series", user))["Harbour Lights"].Text("playlists"));
        Assert.Equal("Mix", (await shelf.Rows("Series&level=Season", user)).Rows.Single(r => r.Text("series") == "Harbour Lights").Text("playlists"));
        Assert.Equal("Mix", (await shelf.Rows("Series&level=Episode", user))["Harbour Lights S01E02"].Text("playlists"));
    }

    [Fact]
    public async Task EveryCutOfAFilmNamesThePlaylistsTheFilmIsIn()
    {
        var user = await _server.AddUser("cutter");
        await shelf.Queue(user, "Cuts", "Double Cut (2022)");
        var cuts = await shelf.Rows("Movie&level=Version&parentIds=" + shelf["Double Cut (2022)"], user);
        Assert.Equal(["Cuts", "Cuts"], cuts.Rows.Select(r => r.Text("playlists")));
    }

    [Fact]
    public async Task ASeasonGoesInWithItsOwnEpisodesAlone()
    {
        var user = await _server.AddUser("watcher");
        var season = (await shelf.Rows("Series&level=Season")).Rows.Single(r => r.Text("series") == "Long Run" && r.Name == "Season 2").Id;
        var made = await _server.Change(new Pick("Playlist", "Mix", Ids: [season]), user);
        Assert.Equal(["Long Run S02E01"], await shelf.Entries(made, user));
    }

    [Fact]
    public async Task ASeriesAddedAgainLeavesEveryEpisodeInOnce()
    {
        var user = await _server.AddUser("adder");
        var made = await shelf.Queue(user, "Mix", "Harbour Lights");
        var grown = await _server.Change(new Pick("Playlist", Id: made.Id, Ids: shelf.Ids("Harbour Lights", "Long Run S01E01")), user);
        Assert.Equal(made with { Count = 1 }, grown);
        string[] entries = [.. _harbour, "Long Run S01E01"];
        Assert.Equal(entries, await shelf.Entries(made, user));
        Assert.Equal("Mix", (await shelf.Rows("Series", user))["Long Run"].Text("playlists"));
    }

    [Fact]
    public async Task ASeriesPickedWithOneOfItsEpisodesAddsThatEpisodeOnce()
    {
        var user = await _server.AddUser("twice");
        var made = await shelf.Queue(user, "Twice", "Harbour Lights", "Harbour Lights S01E01");
        Assert.Equal(new Outcome(made.Id, "Twice", 3, 0), made);
        Assert.Equal(_harbour, await shelf.Entries(made, user));
    }

    [Fact]
    public async Task TakingASeriesOutTakesOutEachOfItsEpisodes()
    {
        var user = await _server.AddUser("remover");
        var made = await shelf.Queue(user, "Mix", "Harbour Lights", "Night Signal (2023)");
        var gone = await _server.Change(new Pick("Playlist", Id: made.Id, Remove: true, Ids: shelf.Ids("Harbour Lights")), user);
        Assert.Equal(new Outcome(made.Id, "Mix", 3, 0), gone);
        Assert.Equal(["Night Signal (2023)"], await shelf.Entries(made, user));
        Assert.Null((await shelf.Rows("Series", user))["Harbour Lights"].Text("playlists"));
    }

    [Fact]
    public async Task AnItemThatDoesNotExistCountsAsSkipped()
    {
        var user = await _server.AddUser("skipper");
        var made = await shelf.Queue(user, "Mix", "Night Signal (2023)");
        var grown = await _server.Change(new Pick("Playlist", Id: made.Id, Ids: ["0123456789abcdef0123456789abcdef", shelf["Blue Harbour (2021)"]]), user);
        Assert.Equal(new Outcome(made.Id, "Mix", 1, 1), grown);
    }

    [Fact]
    public async Task PlaylistsAreFilteredNamedAndOfferedAsTheCallerHasThem()
    {
        var user = await _server.AddUser("lister");
        await shelf.Queue(user, "Mix", "Harbour Lights", "Long Run S01E01");
        var unheld = new Listing("Series", "Episode", Filters: Filter.Json(("playlists", "empty", null)), Except: shelf.Ids("Patchy S01E05", "Patchy S01E06"));
        var made = await _server.Change(new Pick("Playlist", "Another Mix", All: unheld), user);
        Assert.Equal(new Outcome(made.Id, "Another Mix", 1, 0), made);
        Assert.Equal(["Long Run S02E01"], await shelf.Entries(made, user));
        Assert.Equal("Another Mix, Mix", (await shelf.Rows("Series", user))["Long Run"].Text("playlists"));
        Assert.Equal(["Harbour Lights", "Long Run"], (await _server.Items("mediaType=Series" + Filter.Of(("playlists", "eq", "mix")), user)).Names);
        Assert.Equal(["Another Mix", "Mix"], (await shelf.Offered(user)).Playlists!.Select(p => p.Name));
    }

    [Fact]
    public async Task AnEpisodeLeftOutOfASearchDoesNotComeBackThroughItsSeries()
    {
        var user = await _server.AddUser("leaver");
        await shelf.Queue(user, "First", "Long Run S01E01");
        await shelf.Queue(user, "Second", "Long Run S02E01");
        var whole = new Listing("Series", Search: "Long Run");
        var less = whole with { Except = shelf.Ids("Long Run S01E01") };
        Assert.Equal(["First", "Second"], (await shelf.Holding(new Pick(All: whole), user)).Playlists!.Select(p => p.Name));
        Assert.Equal(["Second"], (await shelf.Holding(new Pick(All: less), user)).Playlists!.Select(p => p.Name));
        var made = await _server.Change(new Pick("Playlist", "Run", All: less), user);
        Assert.Equal(new Outcome(made.Id, "Run", 1, 0), made);
        Assert.Equal(["Long Run S02E01"], await shelf.Entries(made, user));
        var both = await _server.Change(new Pick("Playlist", "Run Again", Ids: shelf.Ids("Long Run S01E01"), All: less), user);
        Assert.Equal(new Outcome(both.Id, "Run Again", 2, 0), both);
    }

    [Fact]
    public async Task ASeriesAnAlbumAndABookOnTwoDiscsGoInInTheOrderTheirTabsListThem()
    {
        var user = await _server.AddUser("orderer");
        var made = await shelf.Queue(user, "Order", "Long Run", "Test Pattern", "The Disc Book");
        Assert.Equal(
            ["Long Run S01E01", "Long Run S02E01", "Track 1", "Track 2", "Disc 1 Part 1", "Disc 1 Part 2", "Disc 2 Part 1"],
            await shelf.Entries(made, user));
    }

    [Fact]
    public async Task RequestsThatArriveTogetherAddEachEntryOnce()
    {
        var user = await _server.AddUser("racer");
        var made = await shelf.Queue(user, "Race", "Blue Harbour (2021)");
        var pick = new Pick("Playlist", Id: made.Id, Ids: shelf.Ids("Harbour Lights", "Long Run"));
        var added = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => _server.Change(pick, user)));
        Assert.Equal(5, added.Sum(a => a.Count));
        string[] entries = ["Blue Harbour (2021)", .. _harbour, "Long Run S01E01", "Long Run S02E01"];
        Assert.Equal(entries, await shelf.Entries(made, user));
    }

    [Fact]
    public async Task OfAnotherUsersPlaylistsOnlyTheOneSharedForEditingIsOfferedNamedAndTakesItems()
    {
        var user = await _server.AddUser("borrower");
        var owner = await _server.AddUser("owner");
        var closed = await Shared("Closed", false, []);
        var readable = await Shared("Shared Read", false, [new { UserId = user.Id, CanEdit = false }]);
        var editable = await Shared("Shared Edit", false, [new { UserId = user.Id, CanEdit = true }]);
        var open = await Shared("Open", true, []);
        Assert.Equal([new Target(editable, "Shared Edit")], (await shelf.Offered(user)).Playlists!);
        Assert.Equal("Shared Edit", (await shelf.Rows("Movie", user))["Blue Harbour (2021)"].Text("playlists"));
        foreach (var (playlist, status) in new[] { (closed, 400), (readable, 400), (open, 400), (editable, 200) })
        {
            Assert.Equal(status, await shelf.Status(new Pick("Playlist", Id: playlist, Ids: shelf.Ids("Night Signal (2023)")), user));
        }

        async Task<string> Shared(string name, bool everyone, object[] users)
            => (await _server.Post("Playlists", new { Name = name, Ids = shelf.Ids("Blue Harbour (2021)"), UserId = owner.Id, IsPublic = everyone, Users = users }, owner)).GetProperty("Id").GetString()!;
    }
}
