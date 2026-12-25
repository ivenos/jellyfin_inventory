using Xunit;

namespace Jellyfin.Plugin.Inventory.Tests;

[Collection<Reading>]
public sealed class AudiobookTests(Fresh fresh)
{
    private static readonly string[] _columns = ["name", "year", "genres", "artists", "authors", "narrators", "children", "size", "duration", "container", "dateAdded"];

    private readonly Server _server = fresh.Server;

    [Fact]
    public async Task ABookInSeveralFilesIsOneRowAndNamesSortWithoutTheArticleInFront()
        => Assert.Equal(["The Disc Book", "The Long Book", "Loose Tale", "A Second Story", "A Short Story"], (await _server.Items("mediaType=AudioBook&level=Folder&sortBy=name")).Names);

    [Fact]
    public async Task ARequestThatNamesNoLevelGetsTheFiles()
        => Assert.Equal(
            ["A Second Story", "A Short Story", "Disc 1 Part 1", "Disc 1 Part 2", "Disc 2 Part 1", "Loose Tale", "Part 1", "Part 2", "Part 3"],
            (await _server.Items("mediaType=AudioBook")).Names.Order(StringComparer.Ordinal));

    [Theory]
    [InlineData("A Short Story")]
    [InlineData("A Second Story")]
    public async Task ABookAloneInItsFolderDoesNotOpenThoughItsAuthorHasAnother(string name)
    {
        var book = (await Books())[name];
        Assert.False(book.Expandable);
        Assert.True(book.Empty("children"));
        Assert.Equal("m4b", book.Text("container"));
    }

    [Theory]
    [InlineData("The Long Book", "Part 1", "Part 2", "Part 3")]
    [InlineData("The Disc Book", "Disc 1 Part 1", "Disc 1 Part 2", "Disc 2 Part 1")]
    public async Task ABookOpensToItsFilesInTheOrderTheyPlay(string name, params string[] files)
    {
        var book = (await Books())[name];
        Assert.True(book.Expandable);
        Assert.Equal(files.Length, book.Number("children"));
        Assert.Equal(files, (await Files(book)).Names);
    }

    [Fact]
    public async Task ABookTakesWhatItsFilesCarry()
    {
        var book = (await Books())["The Long Book"];
        Assert.Equal(["2020", "Mystery", "Ada Author", "Nick Narrator", null], new[] { "year", "genres", "authors", "narrators", "artists" }.Select(book.Text));
        Assert.Equal(new DirectoryInfo(Path.Combine(_server.Media, "audiobooks/Ada Author/Long Book (2020)")).GetFiles().Sum(f => f.Length), book.Number("size"));
        Assert.Equal(18, Math.Round(book.Number("duration")));

        // Jellyfin dates a folder by the scan that found it, and a file by the file itself.
        Assert.Equal((await Files(book)).Rows.Min(r => r.Text("dateAdded")), book.Text("dateAdded"));
    }

    [Fact]
    public async Task AFileOfABookLeavesItsArtistsToTheAuthorsColumn()
    {
        var file = (await Files((await Books())["The Long Book"]))["Part 1"];
        Assert.True(file.Empty("artists"));
        Assert.Equal("Ada Author", file.Text("authors"));
    }

    [Fact]
    public async Task AnEbookNamesTheAuthorJellyfinReadFromIt()
        => Assert.Equal("A. Tester", (await _server.Items("mediaType=Book", _columns))["The Fixture Manual"].Text("authors"));

    private Task<Page> Books() => _server.Items("mediaType=AudioBook&level=Folder", _columns);

    private Task<Page> Files(Row book) => _server.Items("mediaType=AudioBook&level=AudioBook&parentIds=" + book.Id, _columns);
}
