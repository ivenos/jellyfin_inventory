using System.Text.Json;
using Xunit;

namespace Jellyfin.Plugin.Inventory.Tests;

[Collection<LargerReading>]
public sealed class LargerLibraryTests(Larger larger)
{
    private readonly Server _server = larger.Server;

    [Fact]
    public async Task NamesSortByTheNumberInThem()
        => Assert.Equal(
            ["Late Arrival 2 (2025)", "Late Arrival 10 (2025)", "Late Arrival 11 (2025)"],
            (await _server.Items("mediaType=Movie&search=Late Arrival&sortBy=name")).Names);

    [Fact]
    public async Task NoColumnHasAValueInATabThatDoesNotOfferIt()
    {
        var schema = await _server.Schema();
        var offers = schema.GetProperty("Columns").EnumerateArray()
            .ToDictionary(c => c.GetProperty("Key").GetString()!, c => c.GetProperty("MediaTypes").Deserialize<string[]>()!);
        var tabs = new List<string>();
        var stray = new List<string>();
        foreach (var tab in schema.GetProperty("MediaTypes").EnumerateArray())
        {
            var type = tab.GetProperty("MediaType").GetString()!;
            tabs.Add(type);
            foreach (var level in tab.GetProperty("Levels").EnumerateArray().Select(l => l.GetProperty("Level").GetString()!))
            {
                var page = await _server.Items($"mediaType={type}&level={level}", [.. offers.Keys]);
                Assert.NotEmpty(page.Rows);
                stray.AddRange(offers.Keys.Where(c => !offers[c].Contains(type) && page.Rows.Any(r => !r.Empty(c))).Select(c => $"{type} {level} {c}"));
            }
        }

        Assert.Equal(["Movie", "Series", "MusicAlbum", "MusicVideo", "Video", "Book", "AudioBook", "Photo"], tabs);
        Assert.Empty(stray);
    }

    [Fact]
    public async Task AFolderNamedAfterADiscInFullWidthDigitsIsABookLikeAnyOther()
    {
        var books = await _server.Items("mediaType=AudioBook&level=Folder&search=The Disc Book", ["name", "children", "path"]);
        Assert.Equal(
            ["/media/audiobooks/Ada Author/Disc Book: 3", "/media/audiobooks/Disc １: 2"],
            books.Rows.Select(r => $"{r.Text("path")}: {r.Text("children")}").Order());
    }

    [Fact]
    public async Task AnAlbumWhoseFilesNameNoDiscOpensDiscByDiscTheWayItGoesIntoAPlaylist()
    {
        string[] order = ["CD1/01 Track 1.flac", "CD1/02 Track 2.flac", "Part 2/01 Track 1.flac", "Part 2/02 Track 2.flac"];
        var album = (await _server.Items("mediaType=MusicAlbum", ["name", "path"])).Rows.Single(r => r.Text("path") == "/media/music/The Fixtures/Two Discs");
        var tracks = await _server.Items("mediaType=MusicAlbum&level=Audio&parentIds=" + album.Id, ["name", "path"]);
        Assert.Equal(order, tracks.Rows.Select(File));

        var playlist = await _server.Change(new { Kind = "Playlist", Name = "Two Discs", Ids = new[] { album.Id } });
        Assert.Equal(order, await _server.Playlist(playlist.Id, 2));
    }

    [Fact]
    public Task AlbumsWithTheSameIdAreDuplicatesAndOneWithoutAnIdIsNone()
        => _server.Until("the two albums count each other", async () =>
        {
            var albums = await _server.Items("mediaType=MusicAlbum&sortBy=name", ["name", "duplicates"]);
            return albums.Rows.Select(r => $"{r.Name}={r.Text("duplicates")}").SequenceEqual(["Loose Single=", "Test Pattern=1", "Test Pattern=1", "Volume 1="]);
        });

    [Theory]
    [InlineData("MusicVideo", "Echo Song=1 by Test Band", "Signal Song - 1080p=1 by Test Band")]
    [InlineData("Video", "Harbour Walk=1 by ", "Quay Walk=1 by ")]
    public async Task ClipsAndHomeVideosWithTheSameIdAreDuplicates(string mediaType, params string[] rows)
        => Assert.Equal(rows, (await _server.Items($"mediaType={mediaType}&sortBy=name", ["name", "duplicates", "artists"])).Rows.Select(r => $"{r.Name}={r.Text("duplicates")} by {r.Text("artists")}"));

    [Fact]
    public async Task TheDiscATrackIsTaggedWithWinsOverANumberInTheNameOfItsFolder()
    {
        var album = (await _server.Items("mediaType=MusicAlbum"))["Volume 1"];
        var tracks = await _server.Items("mediaType=MusicAlbum&level=Audio&parentIds=" + album.Id);
        Assert.Equal(["D1T1", "D1T2", "D2T1", "D2T2"], tracks.Names);
    }

    [Theory]
    [InlineData("path")]
    [InlineData("playCount")]
    [InlineData("everyonePlayCount")]
    public async Task AListingPickedWholeGoesIntoAPlaylistInTheOrderItIsSortedBy(string column)
    {
        const string Played = "CD1/02 Track 2.flac";
        var query = $"mediaType=MusicAlbum&level=Audio&sortBy={column}&descending=true";
        var before = await _server.Items(query, ["name", "path"]);
        await _server.Play(before.Rows.Single(r => File(r) == Played).Id);
        var listed = (await _server.Items(query, ["name", "path"])).Rows.Select(File).ToArray();
        if (column != "path")
        {
            Assert.Equal(Played, listed[0]);
        }

        var all = new { MediaType = "MusicAlbum", Level = "Audio", SortBy = column, Descending = true };
        var playlist = await _server.Change(new { Kind = "Playlist", Name = "By " + column, All = all });
        Assert.Equal(listed, await _server.Playlist(playlist.Id, 2));
    }

    private static string File(Row row) => string.Join('/', row.Text("path")!.Split('/')[^2..]);
}
