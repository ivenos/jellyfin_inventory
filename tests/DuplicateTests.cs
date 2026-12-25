using Xunit;

namespace Jellyfin.Plugin.Inventory.Tests;

/// <summary>
/// A library with films and shows kept twice, of which one film is grouped with its copy into versions.
/// </summary>
public sealed class Twice(Library library) : Fresh(library)
{
    public const string Grouped = "Night Signal (2023)";

    public const string Third = "Two Cuts (2019)";

    public const string Apart = "Far Shore (2018)";

    public const string Upgraded = "Far Light (2017)";

    public const string Both = "Far Sound (2016)";

    protected override async Task Arrange()
    {
        Server.Copy("movies/Night Signal (2023)/Night Signal (2023).mkv", "copies/Night Signal (2023)/Night Signal (2023) - 4K.mkv");
        Server.Copy("movies/Blue Harbour (2021)/Blue Harbour (2021).mkv", "copies/Blue Harbour (2021)/Blue Harbour (2021).mkv");
        Server.Copy("shows/Long Run (2020)", "again/Long Run Again (2020)");
        Server.Copy("shows/Patchy (2021)", "shows/Patchy Again (2021)");

        foreach (var file in new[] { "copies", "first" }.SelectMany(library => new[] { "1080p", "720p" }.Select(cut => $"{library}/{Both}/{Both} - {cut}.mkv")))
        {
            Server.Copy("movies/Blue Harbour (2021)/Blue Harbour (2021).mkv", file);
        }

        // A scan by 12.0 drops the id an edit gave the copy once it is merged, but not one its folder holds.
        Server.Write("copies/Night Signal (2023)/movie.nfo", "<movie><tmdbid>1003</tmdbid></movie>");
        await Server.AddLibrary("Copies", "movies", "/media/copies");

        foreach (var drive in new[] { "first", "second" })
        {
            Server.Copy("movies/Blue Harbour (2021)/Blue Harbour (2021).mkv", $"{drive}/{Apart}/{Apart}.mkv");
            Server.Copy("movies/Blue Harbour (2021)/Blue Harbour (2021).mkv", $"{drive}/{Upgraded}/{Upgraded} - 1080p.mkv");
        }

        await Server.AddLibrary("Drives", "movies", "/media/first", "/media/second");

        await Server.AddLibrary("Again", "tvshows", "/media/again");
        await Server.Scan();

        foreach (var film in (await Server.Items("mediaType=Movie")).Rows.Where(r => r.Name is Grouped or Third or "Blue Harbour (2021)"))
        {
            await Server.Edit(film.Id, new() { ["Genres"] = new[] { "Drama" }, ["ProviderIds"] = new { Tmdb = film.Name is Grouped or Third ? "1003" : "1004" } });
        }

        foreach (var show in (await Server.Items("mediaType=Series&search=Long Run")).Rows.Where(r => r.Name is "Long Run" or "Long Run Again"))
        {
            await Server.Edit(show.Id, new() { ["ProviderIds"] = new { Tvdb = "2001" } });
        }

        var copies = (await Server.Items("mediaType=Movie&search=" + Grouped)).Rows.Select(r => r.Id);
        await Server.Post("Videos/MergeVersions?ids=" + string.Join(',', copies));
    }
}

public sealed class DuplicateTests(Twice twice) : IClassFixture<Twice>
{
    private readonly Server _server = twice.Server;

    [Fact]
    public async Task TheSameFilmInASecondLibraryIsADuplicateOfTheFirst()
        => Assert.Equal(["Blue Harbour (2021)=1", "Blue Harbour (2021)=1"], await Duplicates("mediaType=Movie&search=Blue Harbour"));

    [Fact]
    public async Task AFilmGroupedWithItsCopyInAnotherLibraryIsOneTitleToAThirdAndWeighsBothFilesOnce()
    {
        await Check();

        // A scan by 12.0 forgets on the copy that it was grouped, but not on the film.
        await _server.Scan();
        await Check();

        async Task Check()
        {
            // Jellyfin 12.0 hides the version in the other library, while 12.1 lists it there as a row of its own.
            var films = (await Duplicates("mediaType=Movie")).Where(d => d.Split('=')[0] is Twice.Grouped or Twice.Third).Distinct();
            Assert.Equal([Twice.Grouped + "=1", Twice.Third + "=1"], films);
            Assert.Equal(_server.Bytes("movies/Night Signal (2023)", "*") * 2, (await _server.Items("mediaType=Movie&search=" + Twice.Grouped)).TotalSize);
        }
    }

    [Fact]
    public async Task AFilmGroupedWithItsCopyInAnotherFolderOfTheLibraryIsOneRowWithBothAsVersions()
    {
        var copies = (await _server.Items("mediaType=Movie")).Rows.Where(r => r.Name == Twice.Apart).Select(r => r.Id).ToArray();
        Assert.Equal(2, copies.Length);

        await _server.Post("Videos/MergeVersions?ids=" + string.Join(',', copies));
        var films = await _server.Items("mediaType=Movie", ["name", "children", "size"]);
        var film = films[Twice.Apart];
        Assert.Equal((2, _server.Bytes("first/" + Twice.Apart, "*") * 2), (film.Number("children"), film.Number("size")));

        var playlist = await _server.Change(new { Kind = "Playlist", Name = "Apart", Ids = copies });
        Assert.Equal(1, playlist.Count);
        Assert.Equal([film.Id], (await _server.Get($"Playlists/{playlist.Id}/Items")).GetProperty("Items").EnumerateArray().Select(i => i.GetProperty("Id").GetString()));

        var tab = (await _server.Schema()).List("MediaTypes").Single(t => t.GetProperty("MediaType").GetString() == "Movie");
        Assert.Equal(films.TotalCount, tab.GetProperty("Count").GetInt32());
    }

    [Fact]
    public async Task AFilmInSeveralVersionsInEachOfTwoLibrariesWeighsEveryFileOnceAfterTheyAreGrouped()
    {
        var copies = (await _server.Items("mediaType=Movie&search=" + Twice.Both)).Rows.Where(r => r.VersionOf is null).Select(r => r.Id).ToArray();
        Assert.Equal(2, copies.Length);
        await _server.Post("Videos/MergeVersions?ids=" + string.Join(',', copies));
        var files = await _server.Items("mediaType=Movie&level=Version&search=" + Twice.Both, ["name", "path"]);
        Assert.Equal(
            ["/media/copies", "/media/copies", "/media/first", "/media/first"],
            files.Rows.Select(r => string.Join('/', r.Text("path")!.Split('/')[..3])).Order(StringComparer.Ordinal));
        Assert.Equal(_server.Bytes("copies/" + Twice.Both) * 2, files.TotalSize);
    }

    [Fact]
    public async Task EveryFileOfAFilmInTwoFoldersStaysInTheTableOnceABetterOneIsAdded()
    {
        const string File = $"{Twice.Upgraded}/{Twice.Upgraded}";
        var copies = (await _server.Items("mediaType=Movie", ["name", "path"])).Rows.Where(r => r.Text("path")!.Contains(Twice.Upgraded, StringComparison.Ordinal));
        await _server.Post("Videos/MergeVersions?ids=" + string.Join(',', copies.Select(r => r.Id)));
        string[] files = [$"/media/first/{File} - 1080p.mkv", $"/media/second/{File} - 1080p.mkv"];

        foreach (var drive in new[] { "second", "first" })
        {
            _server.Copy($"{drive}/{File} - 1080p.mkv", $"{drive}/{File} - 2160p.mkv");
            await _server.Scan();
            files = [.. files, $"/media/{drive}/{File} - 2160p.mkv"];

            // Jellyfin 12.0 lists the copy again only once it has a better version of its own.
            var listed = drive == "second" && Tool.Image.EndsWith(":12.0", StringComparison.Ordinal) ? files[1..] : files;
            await _server.Until("each file is listed once", async () =>
                (await _server.Items("mediaType=Movie&level=Version", ["name", "path"])).Rows
                    .Select(r => r.Text("path")!).Where(p => p.Contains(Twice.Upgraded, StringComparison.Ordinal))
                    .Order(StringComparer.Ordinal).SequenceEqual(listed.Order(StringComparer.Ordinal)), 30);
        }
    }

    [Fact]
    public async Task TheCutsOfAFilmShareItsGenresAndItsDuplicates()
    {
        var film = (await _server.Items("mediaType=Movie"))[Twice.Third];
        var cuts = await _server.Items("mediaType=Movie&level=Version&parentIds=" + film.Id, ["name", "genres", "duplicates"]);
        Assert.Equal(["Drama 1", "Drama 1"], cuts.Rows.Select(r => $"{r.Text("genres")} {r.Text("duplicates")}"));
    }

    [Fact]
    public async Task AFilmTakenOutOfACollectionLeavesItThoughTwoOfItsFilmsWereGroupedMeanwhile()
    {
        var films = await _server.Items("mediaType=Movie");
        string[] ids = [films["Two Part Feature (2019)"].Id, films["=Formula Trap (2024)"].Id];
        var collection = await _server.Change(new { Kind = "Collection", Name = "Pair", Ids = ids });
        await _server.Post("Videos/MergeVersions?ids=" + string.Join(',', ids));
        await _server.Change(new { Kind = "Collection", Remove = true, collection.Id, Ids = ids });
        Assert.Equal(0, (await _server.Get($"Items?parentId={collection.Id}&userId={_server.Admin.Id}")).GetProperty("TotalRecordCount").GetInt32());
    }

    [Fact]
    public async Task AShowWithTheIdOfAnotherIsADuplicateAndSoIsEachOfItsSeasonsAndEpisodesWhileOneWithoutAnIdIsNone()
    {
        Assert.Equal(
            ["Harbour Lights=", "Long Run Again=1", "Long Run=1", "Patchy Again=", "Patchy="],
            await Duplicates("mediaType=Series"));
        Assert.Equal(
            [
                "Harbour Lights/Season 1=0", "Long Run Again/Season 1=1", "Long Run Again/Season 2=1", "Long Run/Season 1=1", "Long Run/Season 2=1",
                "Patchy Again/Season 1=0", "Patchy/Season 1=0"
            ],
            await Duplicates("mediaType=Series&level=Season"));
        Assert.Equal(
            [
                "Harbour Lights/Harbour Lights S01E01=0", "Harbour Lights/Harbour Lights S01E02=0", "Harbour Lights/Harbour Lights S01E03=0",
                "Long Run Again/Long Run S01E01=1", "Long Run Again/Long Run S02E01=1", "Long Run/Long Run S01E01=1", "Long Run/Long Run S02E01=1",
                "Patchy Again/Patchy S01E05=0", "Patchy Again/Patchy S01E06=0", "Patchy/Patchy S01E05=0", "Patchy/Patchy S01E06=0"
            ],
            await Duplicates("mediaType=Series&level=Episode"));
    }

    private async Task<IEnumerable<string>> Duplicates(string query)
        => (await _server.Items(query, ["name", "series", "duplicates"])).Rows
            .Select(r => $"{(r.Text("series") is { } show ? show + "/" : string.Empty)}{r.Name}={r.Text("duplicates")}")
            .Order(StringComparer.Ordinal);
}
