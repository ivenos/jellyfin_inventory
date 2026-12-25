using Xunit;

namespace Jellyfin.Plugin.Inventory.Tests;

[Collection<Reading>]
public sealed class SearchTests(Fresh fresh)
{
    private readonly Server _server = fresh.Server;

    [Theory]
    [InlineData("mediaType=Series&level=Episode&search=S01E02", "Harbour Lights S01E02")]
    [InlineData("mediaType=Series&search=S01E02", "Harbour Lights S01E02")]
    [InlineData("mediaType=Series&search=long run", "Long Run", "Long Run S01E01", "Long Run S02E01", "Season 1", "Season 2")]
    [InlineData("mediaType=AudioBook&level=Folder&search=bo writer", "Loose Tale")]
    [InlineData("mediaType=AudioBook&level=Folder&search=nick", "Part 1", "Part 2", "Part 3", "The Long Book")]
    [InlineData("mediaType=MusicAlbum&search=ensemble", "Test Pattern")]
    public async Task ASearchFindsRowsByNamePathAndPersonOnEveryLevel(string query, params string[] rows)
        => Assert.Equal(rows, (await _server.Items(query)).Names.Order(StringComparer.Ordinal));

    [Fact]
    public async Task ASearchForANoncharacterIsAnsweredRatherThanRefused()
        => Assert.Empty((await _server.Items("mediaType=Movie&search=%EF%BF%BE")).Names);

    [Fact]
    public async Task ASearchThatFindsABookAndItsFilesCountsTheirBytesOnce()
    {
        var page = await _server.Items("mediaType=AudioBook&level=Folder&search=Long Book");
        Assert.Equal(["Part 1", "Part 2", "Part 3", "The Long Book"], page.Names.Order(StringComparer.Ordinal));
        Assert.Equal(new DirectoryInfo(Path.Combine(_server.Media, "audiobooks/Ada Author/Long Book (2020)")).GetFiles().Sum(f => f.Length), page.TotalSize);
    }

    [Fact]
    public async Task SeveralParentsAnswerWithTheSeasonsOfEachAndTheirParent()
    {
        var series = (await _server.Items("mediaType=Series")).Rows.ToDictionary(r => r.Id, r => r.Name);
        var seasons = await _server.Items("mediaType=Series&level=Season&parentIds=" + string.Join(',', series.Keys));
        Assert.Equal(
            ["Harbour Lights/Season 1", "Long Run/Season 1", "Long Run/Season 2", "Patchy/Season 1"],
            seasons.Rows.Select(r => $"{series[r.ParentId!]}/{r.Name}").Order(StringComparer.Ordinal));
        Assert.Equal(4, seasons.TotalCount);
    }

    [Fact]
    public async Task ParentIdsThatAreNotAllIdsAreRefusedRatherThanAnsweredForTheOthers()
    {
        var show = (await _server.Items("mediaType=Series")).Rows[0].Id;
        Assert.Equal(200, await Asked(show));
        Assert.Equal(400, await Asked("not-an-id"));
        Assert.Equal(400, await Asked(show + ",not-an-id"));

        Task<int> Asked(string parents) => _server.Status("Inventory/Items?mediaType=Series&level=Season&parentIds=" + parents);
    }
}
