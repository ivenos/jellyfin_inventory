using Xunit;

namespace Jellyfin.Plugin.Inventory.Tests;

[Collection<Reading>]
public sealed class MusicTests(Fresh fresh)
{
    private readonly Server _server = fresh.Server;

    [Fact]
    public async Task AnAlbumSumsUpItsTracksAndOpensToThem()
    {
        var album = (await _server.Items("mediaType=MusicAlbum", ["name", "children", "audioCodec", "genres"]))["Test Pattern"];
        Assert.Equal(["2", "flac", "Ambient, Electronic"], album.Cells("children", "audioCodec", "genres"));
        Assert.True(album.Expandable);
        Assert.Equal(["Track 1", "Track 2"], (await _server.Items("mediaType=MusicAlbum&level=Audio&parentIds=" + album.Id)).Names);
    }

    [Fact]
    public async Task ATrackFiledLooseIsListedWeighedAndExportedWithTheAlbums()
    {
        var albums = await _server.Items("mediaType=MusicAlbum&sortBy=name");
        Assert.Equal(["Loose Single", "Test Pattern"], albums.Names);
        Assert.False(albums["Loose Single"].Expandable);
        Assert.Equal(_server.Bytes("music", "*.flac"), albums.TotalSize);
        Assert.Equal(["Name", "Loose Single", "Test Pattern"], (await _server.Csv("mediaType=MusicAlbum&sortBy=name", ["name"])).Select(row => row[0]));
    }

    [Fact]
    public async Task ATrackFoundByASearchNamesItsAlbum()
        => Assert.Equal(["Track 1 in Test Pattern", "Track 2 in Test Pattern"], (await _server.Items("mediaType=MusicAlbum&search=Track")).Places());

    [Fact]
    public async Task ATrackNamesItsArtistsAndAnAlbumItsAlbumArtists()
    {
        Assert.Equal("The Fixtures", (await _server.Items("mediaType=MusicAlbum&level=Audio", ["name", "artists"]))["Track 1"].Text("artists"));
        Assert.Equal("Fixture Ensemble", (await _server.Items("mediaType=MusicAlbum", ["name", "artists"]))["Test Pattern"].Text("artists"));
    }

    [Fact]
    public async Task AnAlbumHasTheChannelCountItsTracksAgreeOn()
        => Assert.Equal(1, (await _server.Items("mediaType=MusicAlbum", ["name", "audioChannels"]))["Test Pattern"].Number("audioChannels"));
}
