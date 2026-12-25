using Xunit;

namespace Jellyfin.Plugin.Inventory.Tests;

[Collection<Reading>]
public sealed class BookTests(Fresh fresh)
{
    private readonly Server _server = fresh.Server;

    [Fact]
    public async Task ARowNamesTheLibraryItWasFoundIn()
    {
        var books = await _server.Items("mediaType=Book&sortBy=name");
        Assert.Equal(["The Fixture Manual", "The Second Shelf"], books.Names);
        Assert.Equal(["Books", "Shelf"], books.Cells("library"));
    }

    // Jellyfin keeps the scale of the reading progress in a book's runtime.
    [Fact]
    public async Task ABookHasNoRuntimeAndNothingReadOffAStream()
    {
        var books = await _server.Items("mediaType=Book", ["name", "duration", "videoCodec", "audioTracks"]);
        Assert.Equal(0, books.TotalDuration);
        Assert.All(books.Rows, book => Assert.Equal([null, null, null], book.Cells("duration", "videoCodec", "audioTracks")));
    }

    // Jellyfin records no container for either.
    [Fact]
    public async Task ABookAndAPhotoNameTheirContainerAfterTheFile()
    {
        Assert.Equal(["epub", "epub"], (await _server.Items("mediaType=Book")).Cells("container"));
        Assert.Equal(["jpg", "jpg", "jpg"], (await _server.Items("mediaType=Photo")).Cells("container"));
    }

    [Fact]
    public async Task APhotoReportsTheDimensionsOfItsFile()
    {
        var photos = await _server.Items("mediaType=Photo&sortBy=name", ["name", "resolution", "height"]);
        Assert.Equal(["4032x3024", "800x600", "700x1200"], photos.Cells("resolution"));
        Assert.Equal(["3024", "600", "1200"], photos.Cells("height"));
    }

    [Fact]
    public async Task PhotosSortByTheirPixelsRatherThanByTheTextOfTheirResolution()
        => Assert.Equal(["800x600", "700x1200", "4032x3024"], (await _server.Items("mediaType=Photo&sortBy=resolution", ["name", "resolution"])).Cells("resolution"));

    [Fact]
    public async Task AFileFoundByASearchNamesItsBook()
        => Assert.Equal(
            [
                "Disc 1 Part 1 in The Disc Book", "Disc 1 Part 2 in The Disc Book", "Disc 2 Part 1 in The Disc Book",
                "Part 1 in The Long Book", "Part 2 in The Long Book", "Part 3 in The Long Book"
            ],
            (await _server.Items("mediaType=AudioBook&level=Folder&search=Part")).Places());
}
