using System.Net;
using Xunit;

namespace Jellyfin.Plugin.Inventory.Tests;

public sealed class GrowingTests(Fresh fresh) : IClassFixture<Fresh>
{
    private const string Short = "shows/Long Run (2020)/Season 02/Long Run S02E01.mkv";

    private readonly Server _server = fresh.Server;

    [Fact]
    public async Task AFilmReachesTheTableWithoutARestartAndLeavesItOnceTakenAway()
    {
        var before = (await _server.Items("mediaType=Movie")).Names;
        _server.Copy("spare/Late Arrival 10 (2025)", "movies/Late Arrival 10 (2025)");
        await _server.Scan();
        Assert.Equal(before.Append("Late Arrival 10 (2025)").Order(), (await _server.Items("mediaType=Movie")).Names.Order());

        _server.Delete("movies/Late Arrival 10 (2025)");
        await _server.Scan();
        Assert.Equal(before, (await _server.Items("mediaType=Movie")).Names);
    }

    [Fact]
    public async Task ACutAddedToAFilmAlreadyPlayedCountsAsPlayedLikeTheFilm()
    {
        const string Film = "Late Arrival 11 (2025)";
        _server.Copy("spare/" + Film, "movies/" + Film);
        await _server.Scan();
        var film = (await _server.Items("mediaType=Movie"))[Film].Id;
        await _server.Play(film);

        _server.Copy($"spare/{Film}/{Film}.m4v", $"movies/{Film}/{Film} - 4K.m4v");
        await _server.Scan();
        var cuts = await _server.Items("mediaType=Movie&level=Version&parentIds=" + film, ["name", "played", "playCount", "everyonePlayed"]);
        Assert.Equal([$"{Film} True 1 1", $"{Film} - 4K True 0 1"], cuts.Rows.Select(r => $"{r.Name} {r.Text("played")} {r.Text("playCount")} {r.Text("everyonePlayed")}"));
    }

    [Fact]
    public async Task ATabHasALevelForFilesOnlyWhileAnEpisodeIsInTwo()
    {
        Assert.Equal(["Series", "Season", "Episode"], await Levels());
        _server.Copy(Short, "shows/Twin Cut (2024)/Season 01/Twin Cut S01E01.mkv");
        _server.Copy(Short, "shows/Twin Cut (2024)/Season 01/Twin Cut S01E01 - Remux.mkv");
        await _server.Scan();
        Assert.Equal(["Series", "Season", "Episode", "Version"], await Levels());

        _server.Delete("shows/Twin Cut (2024)");
        await _server.Scan();
        Assert.Equal(["Series", "Season", "Episode"], await Levels());

        async Task<IEnumerable<string?>> Levels()
            => (await _server.Schema()).GetProperty("MediaTypes").EnumerateArray().Single(t => t.GetProperty("MediaType").GetString() == "Series")
                .GetProperty("Levels").EnumerateArray().Select(l => l.GetProperty("Level").GetString());
    }

    [Fact]
    public async Task AnEpisodeNamesItsShowAndGoesIntoAPlaylistWithItBeforeJellyfinHasRefreshedIt()
    {
        for (var episode = 1; episode <= 12; episode++)
        {
            _server.Copy(Short, $"shows/Fresh Paint (2024)/Season 01/Fresh Paint S01E{episode:00}.mkv");
        }

        await _server.Idle();
        await _server.Post("Library/Refresh");
        string?[] shows = [];
        await _server.Until("the table lists the episodes", async () =>
        {
            shows = [.. (await _server.Items("mediaType=Series&level=Episode&search=Fresh Paint", ["name", "series"])).Rows.Select(r => r.Text("series"))];
            return shows.Length == 12;
        });
        Assert.Equal(["Fresh Paint"], shows.Distinct());

        var show = (await _server.Items("mediaType=Series"))["Fresh Paint"];
        var outcome = await _server.Change(new { Kind = "Playlist", Name = "Fresh", Ids = new[] { show.Id } });
        Assert.Equal((12, 0), (outcome.Count, outcome.Skipped));
        await _server.Idle();
    }

    [Fact]
    public async Task ACollectionThatIsAFolderInALibraryTakesNothingSinceJellyfinWouldDropItsFilms()
    {
        string[] films = ["Saga One (2001)", "Saga Two (2002)"];
        foreach (var film in films)
        {
            _server.Copy(Short, $"movies/Film Saga [boxset]/{film}/{film}.mkv");
        }

        await _server.Scan();
        var blue = (await _server.Items("mediaType=Movie"))["Blue Harbour (2021)"].Id;
        var saga = (await _server.Get("Items?includeItemTypes=BoxSet&recursive=true&userId=" + _server.Admin.Id)).GetProperty("Items").EnumerateArray()
            .Single(i => i.GetProperty("Name").GetString() == "Film Saga").GetProperty("Id").GetString()!;
        Assert.Equal(0, await Offered());
        Assert.Equal((int)HttpStatusCode.NotFound, await _server.Status(HttpMethod.Post, "Inventory/Targets", new { Kind = "Collection", Id = saga, Ids = new[] { blue } }));

        // One of its name is made beside it.
        var made = await _server.Change(new { Kind = "Collection", Name = "Film Saga", Ids = new[] { blue } });
        Assert.Equal((1, 0), (made.Count, made.Skipped));
        Assert.NotEqual(Guid.Parse(saga), Guid.Parse(made.Id));
        await _server.Scan();
        Assert.Equal(films, (await _server.Items("mediaType=Movie&search=Saga", ["name"])).Names);
        Assert.Equal(1, await Offered());

        // Once Jellyfin's own client has added a film to the folder, it can be taken out again.
        await _server.Post($"Collections/{saga}/Items?ids={blue}");
        Assert.Equal(2, await Offered());
        Assert.Equal(1, (await _server.Change(new { Kind = "Collection", Id = saga, Ids = new[] { blue }, Remove = true })).Count);

        // That made Jellyfin drop the films of the folder, and a scan brings them back for the other tests.
        await _server.Scan();

        async Task<int> Offered()
            => (await _server.Get("Inventory/Targets")).GetProperty("Collections").EnumerateArray().Count(c => c.GetProperty("Name").GetString() == "Film Saga");
    }

    [Fact]
    public async Task AFileNamedAfterItsShowWithoutTheColonDoesNotNameTheShowInFront()
    {
        await _server.Edit((await _server.Items("mediaType=Series"))["Harbour Lights"].Id, new() { ["Name"] = "Harbour: Lights" });
        var found = (await _server.Items("mediaType=Series&search=Harbour Lights")).Rows;
        Assert.Equal(
            ["Harbour Lights S01E01=", "Harbour Lights S01E02=", "Harbour Lights S01E03=", "Harbour: Lights=", "Season 1=Harbour: Lights"],
            found.Select(r => $"{r.Name}={r.Within}").Order());
    }

    [Fact]
    public async Task AnEpisodeKeptFromAnAdministratorStaysOutOfThePlaylistOfItsShow()
    {
        var hidden = (await _server.Items("mediaType=Series&level=Episode"))["Long Run S01E01"];
        await _server.Edit(hidden.Id, new() { ["Tags"] = new[] { "hidden" } });
        var user = await _server.AddUser("third", new { BlockedTags = new[] { "hidden" } });
        var show = (await _server.Items("mediaType=Series"))["Long Run"];
        var outcome = await _server.Change(new { Kind = "Playlist", Name = "Hidden", Ids = new[] { show.Id } }, user);
        Assert.Equal((1, 0), (outcome.Count, outcome.Skipped));
    }

    [Fact]
    public async Task ARenamedLibraryGoesByItsNewNameWithoutAnotherScan()
    {
        Assert.Equal("Shelf", await Library());
        await _server.Idle();
        await _server.Post("Library/VirtualFolders/Name?name=Shelf&newName=Upper shelf&refreshLibrary=true");
        await _server.Until("the library goes by its new name", async () => await Library() == "Upper shelf", 15);

        // Jellyfin takes the items of a library it renames out for a moment.
        async Task<string?> Library()
            => (await _server.Items("mediaType=Book", ["name", "library"])).Rows.SingleOrDefault(r => r.Name == "The Second Shelf")?.Text("library");
    }
}
