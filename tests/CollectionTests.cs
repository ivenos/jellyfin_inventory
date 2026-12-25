using System.Text.Json;
using Xunit;

namespace Jellyfin.Plugin.Inventory.Tests;

[Collection<Reading>]
public sealed class CollectionOfferTests(Fresh fresh)
{
    private readonly Server _server = fresh.Server;

    [Fact]
    public async Task EachTabSaysWhatItsRowsCanBeAddedTo()
    {
        var targets = (await _server.Schema()).GetProperty("MediaTypes").EnumerateArray()
            .Select(t => $"{t.GetProperty("MediaType")}={string.Join(',', t.GetProperty("Targets").EnumerateArray())}");
        Assert.Equal(
            [
                "Movie=Collection,Playlist", "Series=Collection,Playlist", "MusicAlbum=Collection,Playlist",
                "Book=Collection", "AudioBook=Collection,Playlist", "Photo="
            ],
            targets);
    }

    [Fact]
    public async Task AServerWithoutCollectionsOrPlaylistsOffersNone()
    {
        var offered = (await _server.Get("Inventory/Targets")).Deserialize<Targets>()!;
        Assert.Empty(offered.Collections);
        Assert.Empty(offered.Playlists!);
        var film = (await _server.Items("mediaType=Movie", ["name", "collections", "playlists"]))["Blue Harbour (2021)"];
        Assert.Null(film.Text("collections"));
        Assert.Null(film.Text("playlists"));
    }
}

[Collection<Shelves>]
public sealed class CollectionTests(Shelved shelf)
{
    private readonly Server _server = shelf.Server;

    [Fact]
    public async Task TheFirstCollectionMakesTheOneLibraryForThemAndStartsNoScan()
    {
        var libraries = (await _server.Get("Library/VirtualFolders")).EnumerateArray();
        Assert.Single(libraries, l => l.GetProperty("CollectionType").GetString() == "boxsets");

        // A scan can save over a collection made meanwhile and empty it.
        Assert.Equal(shelf.ScanBefore, await shelf.LastScan());
    }

    [Fact]
    public async Task ANewCollectionTakesAFilmAndASeriesUnderTheTrimmedNameAndSkipsATrackAndAPhoto()
    {
        var made = await shelf.Collect(" New Shelf ", "Night Signal (2023)", "Harbour Lights", "Track 1", "Beach");
        Assert.Equal(new Outcome(made.Id, "New Shelf", 2, 2), made);
        Assert.Equal(["New Shelf"], (await shelf.Rows("Movie"))["Night Signal (2023)"].Collections("New"));
        Assert.Equal(["New Shelf"], (await shelf.Rows("Series"))["Harbour Lights"].Collections("New"));
        Assert.Empty((await shelf.Rows("Series&level=Episode"))["Harbour Lights S01E01"].Collections("New"));
        Assert.Equal(["Harbour Lights", "Night Signal (2023)"], await shelf.Films(made));

        // Unlocked, a collection on TMDb of the same name could take it over.
        Assert.True((await _server.Get($"Items/{made.Id}?userId={_server.Admin.Id}")).GetProperty("LockData").GetBoolean());
    }

    [Fact]
    public async Task AddingCountsOnlyWhatTheCollectionDidNotHold()
    {
        var made = await shelf.Collect("Grown", "Blue Harbour (2021)");
        var grown = await _server.Change(new Pick("Collection", Id: made.Id, Ids: shelf.Ids("Blue Harbour (2021)", "Night Signal (2023)")));
        Assert.Equal(made with { Count = 1 }, grown);
        Assert.Equal(["Blue Harbour (2021)", "Night Signal (2023)"], await shelf.Films(made));
    }

    [Fact]
    public async Task CollectionsAreNamedFoundAndOfferedInTheOrderTheirNumbersGo()
    {
        await shelf.Collect("Number 10", "Blue Harbour (2021)", "Night Signal (2023)");
        var listing = new Listing("Movie", Filters: Filter.Json(("collections", "contains", "number 10")), Except: shelf.Ids("Night Signal (2023)"));
        var made = await _server.Change(new Pick("Collection", "Number 9", All: listing));
        Assert.Equal(new Outcome(made.Id, "Number 9", 1, 0), made);
        Assert.Equal(["Number 9", "Number 10"], (await shelf.Rows("Movie"))["Blue Harbour (2021)"].Collections("Number"));
        Assert.Equal(["Number 9", "Number 10"], (await shelf.Offered()).Collections.Named("Number"));
        Assert.Equal(["Blue Harbour (2021)"], (await _server.Items("mediaType=Movie" + Filter.Of(("collections", "eq", "number 9")))).Names);
    }

    [Theory]
    [InlineData("Twin Shelf", "twin shelf")]
    [InlineData("Tab Shelf", "tab\tshelf")]
    [InlineData("AC/DC", "AC:DC")]
    public async Task ANewCollectionThatMakesTheFolderOfOneThereGoesIntoThatOne(string there, string typed)
    {
        var made = await shelf.Collect(there, "Blue Harbour (2021)");
        Assert.Equal(made with { Count = 1 }, await shelf.Collect(typed, "Double Cut (2022)"));
        Assert.Equal(["Blue Harbour (2021)", "Double Cut (2022)"], await shelf.Films(made));
    }

    [Fact]
    public async Task ANewCollectionNamedLikeOneWasBeforeItsRenameGoesIntoThatOne()
    {
        var made = await shelf.Collect("Byway", "Blue Harbour (2021)");

        // Locked, or the refresh Jellyfin queued for the new collection can write the old name back.
        await _server.Edit(made.Id, new() { ["Name"] = "Highway", ["LockedFields"] = new[] { "Name" } });
        Assert.Equal(new Outcome(made.Id, "Highway", 1, 0), await shelf.Collect("Byway", "Night Signal (2023)"));
        Assert.Equal(["Blue Harbour (2021)", "Night Signal (2023)"], await shelf.Films(made));
    }

    [Fact]
    public async Task TakingItemsOutCountsThoseTheCollectionHeld()
    {
        var made = await shelf.Collect("Emptied", "Blue Harbour (2021)", "Double Cut (2022)", "Night Signal (2023)");
        var gone = await _server.Change(new Pick("Collection", Id: made.Id, Remove: true, Ids: shelf.Ids("Blue Harbour (2021)", "Double Cut (2022)", "Two Cuts (2019)", "Beach")));
        Assert.Equal(new Outcome(made.Id, "Emptied", 2, 1), gone);
        Assert.Empty((await shelf.Rows("Movie"))["Blue Harbour (2021)"].Collections("Emptied"));
        Assert.Equal(["Night Signal (2023)"], await shelf.Films(made));
    }

    [Fact]
    public async Task ATrackJellyfinPutIntoACollectionComesOutOfItAgain()
    {
        var id = (await _server.Post($"Collections?name=Tracks&ids={shelf["Track 1"]}")).GetProperty("Id").GetString()!;
        Assert.Equal(new Outcome(id, "Tracks", 1, 0), await _server.Change(new Pick("Collection", Id: id, Remove: true, Ids: shelf.Ids("Track 1"))));
    }

    [Fact]
    public async Task ItemsPickedByHandGoInBesideAWholeListing()
    {
        var made = await _server.Change(new Pick("Collection", "Pile", Ids: shelf.Ids("Blue Harbour (2021)"), All: new("Series", Search: "Patchy")));
        Assert.Equal(new Outcome(made.Id, "Pile", 2, 0), made);
        Assert.Equal(["Blue Harbour (2021)", "Patchy"], await shelf.Films(made));
    }

    [Fact]
    public async Task AVersionGoesInAsItsFilmOnce()
    {
        var film = shelf["Double Cut (2022)"];
        var version = (await _server.Items("mediaType=Movie&level=Version&parentIds=" + film)).Rows.Last().Id;
        Assert.NotEqual(film, version);
        var made = await _server.Change(new Pick("Collection", "One Cut", Ids: [version, film]));
        Assert.Equal(new Outcome(made.Id, "One Cut", 1, 0), made);
        Assert.Equal(["One Cut"], (await shelf.Rows("Movie"))["Double Cut (2022)"].Collections("One Cut"));
        Assert.All((await shelf.Rows("Movie&level=Version&parentIds=" + film)).Rows, cut => Assert.Equal(["One Cut"], cut.Collections("One Cut")));
        Assert.Equal(["One Cut"], (await shelf.Holding(new Pick(Ids: [version]))).Collections.Named("One Cut"));
    }

    [Fact]
    public async Task AListingOfVersionsPutsEachFilmInOnceAndAFilmLeftOutTakesItsVersionsAlong()
    {
        var every = await _server.Change(new Pick("Collection", "Every Version", All: new("Movie", "Version", "Cut")));
        Assert.Equal(new Outcome(every.Id, "Every Version", 2, 0), every);
        Assert.Equal(["Double Cut (2022)", "Two Cuts (2019)"], await shelf.Films(every));
        var other = await _server.Change(new Pick("Collection", "Other Versions", All: new("Movie", "Version", "Cut", Except: shelf.Ids("Double Cut (2022)"))));
        Assert.Equal(new Outcome(other.Id, "Other Versions", 1, 0), other);
        Assert.Equal(["Two Cuts (2019)"], await shelf.Films(other));
    }

    [Fact]
    public async Task ASeriesLeftOutOfASearchLeavesTheSeasonsTheSearchFindsIn()
    {
        var found = new Listing("Series", Search: "Long Run");
        var seasons = found with { Except = shelf.Ids("Long Run") };
        var made = await _server.Change(new Pick("Collection", "Seasons", All: seasons));
        Assert.Equal(new Outcome(made.Id, "Seasons", 2, 0), made);
        var rows = (await shelf.Rows("Series&level=Season")).Rows.ToLookup(r => r.Text("series"), r => string.Join('|', r.Collections("Seasons")));
        Assert.Equal(["Seasons", "Seasons"], rows["Long Run"]);
        Assert.Equal([""], rows["Harbour Lights"]);
        Assert.Equal(["Seasons"], (await shelf.Holding(new Pick(All: seasons))).Collections.Named("Seasons"));
        Assert.Empty((await shelf.Holding(new Pick(All: found))).Collections.Named("Seasons"));
    }

    [Fact]
    public async Task AnApiKeyIsOfferedEveryCollectionAndNoPlaylist()
    {
        var key = await _server.AddKey();
        var made = await shelf.Collect("Keyed", "Blue Harbour (2021)");
        await shelf.Queue(_server.Admin, "Not Keyed", "Blue Harbour (2021)");
        var offered = await shelf.Offered(key);
        Assert.Contains(new Target(made.Id, "Keyed"), offered.Collections);
        Assert.Equal((await shelf.Offered()).Collections, offered.Collections);
        Assert.Null(offered.Playlists);
        Assert.Null((await shelf.Rows("Movie", key))["Blue Harbour (2021)"].Text("playlists"));
        var held = await shelf.Holding(new Pick(Ids: shelf.Ids("Blue Harbour (2021)")), key);
        Assert.Equal(["Keyed"], held.Collections.Named("Keyed"));
        Assert.Null(held.Playlists);
        Assert.Equal(400, await shelf.Status(new Pick("Playlist", "Keyed", Ids: shelf.Ids("Blue Harbour (2021)")), key));
    }

    [Fact]
    public async Task RequestsThatArriveTogetherAddEachItemOnceAndLoseNone()
    {
        var made = await shelf.Collect("Rack", "Blue Harbour (2021)");
        string[] more = ["Harbour Lights", "Long Run", "Night Signal (2023)", "Double Cut (2022)", "Two Cuts (2019)"];
        var added = await Task.WhenAll(more.Concat(more).Select(name => _server.Change(new Pick("Collection", Id: made.Id, Ids: shelf.Ids(name)))));
        Assert.Equal(5, added.Sum(a => a.Count));
        Assert.Equal(["Blue Harbour (2021)", "Double Cut (2022)", "Harbour Lights", "Long Run", "Night Signal (2023)", "Two Cuts (2019)"], await shelf.Films(made));
    }

    // A name that starts with a dot makes a folder Jellyfin hides, and a control character cannot go into its XML file.
    [Theory]
    [InlineData("Collection", " .hack")]
    [InlineData("Playlist", "..")]
    [InlineData("Collection", "Bell\aRing")]
    [InlineData("Collection", "   ")]
    [InlineData("Collection", null)]
    [InlineData("Shelf", "Odd")]
    public async Task ANameOrKindThatCannotBeIsRefused(string kind, string? name)
        => Assert.Equal(400, await shelf.Status(new Pick(kind, name, Ids: shelf.Ids("Blue Harbour (2021)"))));

    [Theory]
    [InlineData("Collection")]
    [InlineData("Playlist")]
    public async Task ANameTooLongForAFolderIsRefused(string kind)
        => Assert.Equal(400, await shelf.Status(new Pick(kind, new string('ä', 130), Ids: shelf.Ids("Blue Harbour (2021)"))));

    [Fact]
    public async Task AnEmojiInANameIsNoCharacterToRefuse()
    {
        var made = await shelf.Collect("Shelf \U0001F3AC", "Blue Harbour (2021)");
        Assert.Equal(new Outcome(made.Id, "Shelf \U0001F3AC", 1, 0), made);
    }

    [Theory]
    [InlineData("Collection", "Track 1", "Beach")]
    [InlineData("Playlist", "The Fixture Manual", "Beach")]
    public async Task ATargetThatNothingPickedCanGoIntoIsNotMade(string kind, params string[] items)
    {
        Assert.Equal(422, await shelf.Status(new Pick(kind, "Nothing", Ids: shelf.Ids(items))));
        Assert.Equal(422, await shelf.Status(new Pick(kind, "Nothing", All: new("Movie", Search: "matches nothing"))));
        Assert.Equal(422, await shelf.Status(new Pick(kind, "Nothing", All: new("Movie", Search: "Double Cut", Except: shelf.Ids("Double Cut (2022)")))));
        var offered = await shelf.Offered();
        Assert.Empty(offered.Collections.Named("Nothing"));
        Assert.Empty(offered.Playlists!.Named("Nothing"));
    }

    [Fact]
    public async Task ARequestThatCannotBeCarriedOutIsRefusedAndChangesNothing()
    {
        var film = shelf.Ids("Night Signal (2023)");
        var made = await shelf.Collect("Refusing", "Blue Harbour (2021)");
        var playlist = await shelf.Queue(_server.Admin, "Refusing", "Blue Harbour (2021)");
        Pick[] wrong =
        [
            new("Collection", "Refusing Both", made.Id, Ids: film),
            new("Collection", "Refusing", Remove: true, Ids: shelf.Ids("Blue Harbour (2021)")),
            new("Collection", "Refusing Empty", Ids: []),
            new("Collection", "Refusing Type", All: new("Nonsense")),
            new("Collection", "Refusing Filter", All: new("Movie", Filters: "not json")),
            new("Collection", "Refusing Sort", All: new("Movie", SortBy: "nonsense")),
            new("Playlist", Id: playlist.Id, Ids: ["not-an-id"])
        ];
        foreach (var pick in wrong)
        {
            Assert.Equal((pick, 400), (pick, await shelf.Status(pick)));
        }

        Assert.Equal(404, await shelf.Status(new Pick("Collection", Id: "0123456789abcdef0123456789abcdef", Ids: film)));
        Assert.Equal(404, await shelf.Status(new Pick("Collection", Id: playlist.Id, Ids: film)));
        Assert.Equal(["Refusing"], (await shelf.Offered()).Collections.Named("Refusing"));
        Assert.Equal(["Blue Harbour (2021)"], await shelf.Films(made));
        Assert.Equal(["Blue Harbour (2021)"], await shelf.Entries(playlist, _server.Admin));
    }

    [Fact]
    public async Task WhatHoldsAPickIsTheCollectionsItIsInAndThePlaylistsThatHoldWhatItPlays()
    {
        var user = await _server.AddUser("holder");
        await shelf.Collect("Held 10", "Blue Harbour (2021)", "Night Signal (2023)");
        await shelf.Collect("Held 9", "Harbour Lights");
        await shelf.Queue(user, "Mix", "Harbour Lights S01E02");
        await shelf.Queue(user, "Other", "Night Signal (2023)");
        var held = await shelf.Holding(new Pick(Ids: shelf.Ids("Blue Harbour (2021)", "Harbour Lights")), user);
        Assert.Equal(["Held 9", "Held 10"], held.Collections.Named("Held"));
        Assert.Equal(["Mix"], held.Playlists!.Select(p => p.Name));
        var photo = await shelf.Holding(new Pick(Ids: shelf.Ids("Beach")), user);
        Assert.Empty(photo.Collections);
        Assert.Empty(photo.Playlists!);
        Assert.Equal(400, await _server.Status(HttpMethod.Post, "Inventory/Targets/Held", new Pick(Ids: [])));
    }

    [Theory]
    [InlineData("Movie", null, null, null, "Blue Harbour (2021)", "Double Cut (2022)")]
    [InlineData("Movie", null, "blue", null, "Blue Harbour (2021)")]
    [InlineData("Series", null, "harbour", null, "Harbour Lights", "Harbour Lights S01E01")]
    [InlineData("Movie", null, null, "name contains cut", "Double Cut (2022)")]
    [InlineData("Movie", null, "nothing at all", null)]
    [InlineData("Movie", "Version", null, "quality eq 720p", "Double Cut (2022)")]
    public async Task AListingTellsWhichRowsItHolds(string mediaType, string? level, string? search, string? filter, params string[] found)
    {
        var filters = filter?.Split(' ') is [var column, var op, var value] ? Filter.Json((column, op, value)) : null;
        var ids = shelf.Ids("Harbour Lights", "Harbour Lights S01E01", "Blue Harbour (2021)", "Double Cut (2022)");
        var listed = await _server.Post("Inventory/Targets/Listed", new Pick(Ids: ids, All: new(mediaType, level, search, filters)));
        Assert.Equal(shelf.Ids(found), listed.Deserialize<string[]>());
    }

    [Fact]
    public async Task NoListingAndAnUnknownOneAreRefused()
    {
        var ids = shelf.Ids("Blue Harbour (2021)");
        Assert.Equal(400, await _server.Status(HttpMethod.Post, "Inventory/Targets/Listed", new Pick(Ids: ids)));
        Assert.Equal(400, await _server.Status(HttpMethod.Post, "Inventory/Targets/Listed", new Pick(Ids: ids, All: new("Nonsense"))));
    }
}
