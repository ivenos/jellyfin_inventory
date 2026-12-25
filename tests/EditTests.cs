using Xunit;

namespace Jellyfin.Plugin.Inventory.Tests;

public sealed class EditTests(Fresh fresh) : IClassFixture<Fresh>
{
    private const string Books = "mediaType=AudioBook&level=Folder";
    private const string Films = "mediaType=Movie";
    private const string Tracks = "mediaType=MusicAlbum&level=Audio";
    private const string LongBook = "Ada Author/Long Book (2020)";
    private const string DiscBook = "Ada Author/Disc Book";

    private readonly Server _server = fresh.Server;

    [Fact]
    public async Task ABookShowsTheNameAndGenresLockedInJellyfinRatherThanThoseOfItsFiles()
    {
        // The audiobooks plugin locks what it edits.
        var book = await Find(Books, LongBook);
        await _server.Edit(book, new() { ["Name"] = "The Edited Book", ["Genres"] = new[] { "Satire" }, ["LockedFields"] = new[] { "Name", "Genres" } });
        Assert.Equal(("The Edited Book", "Satire"), await Shown());

        await _server.Edit(book, new() { ["Name"] = "Long Book (2020)" });
        Assert.Equal(("Long Book (2020)", "Satire"), await Shown());

        await _server.Edit(book, new() { ["Genres"] = Array.Empty<string>() });
        Assert.Equal(("Long Book (2020)", null), await Shown());

        async Task<(string, string?)> Shown()
        {
            var row = await Row(Books, book, "genres");
            return (row.Name, row.Text("genres"));
        }
    }

    [Fact]
    public async Task ABookRenamedWithoutALockShowsThatNameSinceItsFolderNoLongerGoesByItsNameOnDisk()
    {
        // Jellyfin's own editor locks nothing.
        var book = await Find(Books, DiscBook);
        await _server.Edit(book, new() { ["Name"] = "The Renamed Book", ["Genres"] = new[] { "Fable" }, ["LockedFields"] = Array.Empty<string>() });
        var row = await Row(Books, book, "genres");
        Assert.Equal(("The Renamed Book", "Fable"), (row.Name, row.Text("genres")));
    }

    [Fact]
    public async Task ABookIsPlayedOnceEveryFileOfItIs()
    {
        var book = await Find(Books, DiscBook);
        var files = (await _server.Items("mediaType=AudioBook&level=AudioBook&parentIds=" + book)).Rows;
        Assert.Equal(3, files.Length);
        foreach (var file in files)
        {
            Assert.Equal("False", (await Row(Books, book, "played")).Text("played"));
            await _server.Play(file.Id);
        }

        Assert.Equal("True", (await Row(Books, book, "played")).Text("played"));
    }

    [Theory]
    [InlineData(Films, "Two Cuts (2019)")]
    [InlineData("mediaType=Series", "Harbour Lights")]
    [InlineData(Books, LongBook)]
    public async Task ASortTitleTakesThePlaceOfTheName(string query, string path)
    {
        var item = await Find(query, path);
        await _server.Edit(item, new() { ["ForcedSortName"] = "Zzz" });
        Assert.Equal(item, (await _server.Items(query + "&sortBy=name")).Rows[^1].Id);
        Assert.Equal(item, (await _server.Items(query + "&sortBy=name&descending=true")).Rows[0].Id);
    }

    [Fact]
    public async Task ASortTitleSortsASeasonAmongThoseOfEveryShow()
    {
        var season = (await _server.Items("mediaType=Series&level=Season")).Rows.Single(r => r.Name == "Season 2").Id;
        await _server.Edit(season, new() { ["ForcedSortName"] = "Aaa" });
        Assert.Equal(season, (await _server.Items("mediaType=Series&level=Season&sortBy=name")).Rows[0].Id);
    }

    [Fact]
    public async Task TheVersionsOfAFilmSortByItsSortTitleToo()
    {
        var film = await Find(Films, "Two Cuts (2019)");
        await _server.Edit(film, new() { ["ForcedSortName"] = "Zzz" });
        Assert.Equal([film, film], (await _server.Items("mediaType=Movie&level=Version&sortBy=name")).Rows[^2..].Select(r => r.VersionOf));
    }

    [Fact]
    public async Task NamesThatOpenWithASignSortInTheByteOrderJellyfinKeepsThemIn()
    {
        await _server.Edit(await Find(Films, "Double Cut (2022)"), new() { ["Name"] = "_Double Cut (2022)" });
        await _server.Edit(await Find(Films, "Ärger"), new() { ["Name"] = "#Ärger" });
        Assert.Equal(
            ["#Ärger", "=Formula Trap (2024)", "_Double Cut (2022)"],
            (await _server.Items("mediaType=Movie&sortBy=name")).Names.Where(n => "#=_".Contains(n[0], StringComparison.Ordinal)));
    }

    [Fact]
    public async Task ANameWithACommaInItIsOneValueOfAList()
    {
        var film = await Find(Films, "Ärger");
        await _server.Edit(film, new() { ["Genres"] = new[] { "Crime, Thriller" }, ["LockedFields"] = new[] { "Genres" } });
        Assert.Equal("Crime, Thriller", (await Row(Films, film, "genres")).Text("genres"));
        Assert.Equal([film], await Found("eq", "crime, thriller"));
        Assert.Empty(await Found("eq", "crime"));
        var others = await Found("ne", "Crime, Thriller");
        Assert.Equal(6, others.Length);
        Assert.DoesNotContain(film, others);

        async Task<string[]> Found(string op, string genre) => [.. (await _server.Items(Films + Filter.Of(("genres", op, genre)))).Rows.Select(r => r.Id)];
    }

    [Fact]
    public async Task AFilmIsTheSameTitleAsOneItSharesAnIdOfAProviderWithAndAsAThirdSharingAnotherWithThatOne()
    {
        Assert.Empty(await Counted(Films));

        await Identify("Blue Harbour (2021)", new { Tmdb = "1001" });
        await Identify("Two Part Feature (2019)", new { Tmdb = "1001", Imdb = "tt0000002" });
        await Identify("=Formula Trap (2024)", new { Imdb = "TT0000002" });
        await Identify("Night Signal (2023)", new { Tmdb = "1002", Tvdb = "1001" });
        await Settles(["=Formula Trap (2024): 2", "Blue Harbour (2021): 2", "Night Signal (2023): 0", "Two Part Feature (2019): 2"], () => Counted(Films));
        Assert.Equal(["=Formula Trap (2024)", "Blue Harbour (2021)", "Two Part Feature (2019)"], (await _server.Items(Films + Filter.Of(("duplicates", "ge", "1")))).Names);

        async Task Identify(string film, object ids) => await _server.Edit(await Find(Films, film), new() { ["ProviderIds"] = ids });
    }

    [Fact]
    public async Task TracksAreTheSameTitleByTheirOwnIdAndNotByTheirAlbums()
    {
        await Identify("1", "2");
        await Settles(["Track 1: 0", "Track 2: 0"], () => Counted(Tracks));
        await Identify("1", "1");
        await Settles(["Track 1: 1", "Track 2: 1"], () => Counted(Tracks));

        async Task Identify(params string[] ids)
        {
            foreach (var (number, id) in ids.Index())
            {
                await _server.Edit(
                    await Find(Tracks, $"Track {number + 1}"),
                    new() { ["ProviderIds"] = new { MusicBrainzTrack = "5e8c2f6a-0000-4000-8000-00000000000" + id, MusicBrainzAlbum = "5e8c2f6a-0000-4000-8000-000000000009" } });
            }
        }
    }

    // By the path as well, since another test may have renamed the item.
    private async Task<string> Find(string query, string item)
        => (await _server.Items(query, ["name", "path"])).Rows.Single(r => r.Name == item || r.Text("path")!.Contains(item, StringComparison.Ordinal)).Id;

    private async Task<IEnumerable<string>> Counted(string query)
        => (await _server.Items(query, ["name", "duplicates"])).Rows.Where(r => !r.Empty("duplicates")).Select(r => $"{r.Name}: {r.Text("duplicates")}");

    private async Task<Row> Row(string query, string id, string column) => (await _server.Items(query, ["name", column])).Rows.Single(r => r.Id == id);

    // Jellyfin announces an edit before it has written the provider ids, which the plugin reads again a few seconds later.
    private static async Task Settles(string[] expected, Func<Task<IEnumerable<string>>> ask)
    {
        string[] found;
        var end = DateTime.UtcNow.AddSeconds(20);
        while (!(found = [.. (await ask()).Order(StringComparer.Ordinal)]).SequenceEqual(expected) && DateTime.UtcNow < end)
        {
            await Task.Delay(500, TestContext.Current.CancellationToken);
        }

        Assert.Equal(expected, found);
    }
}
