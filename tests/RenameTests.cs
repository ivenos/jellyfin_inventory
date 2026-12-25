using Xunit;

namespace Jellyfin.Plugin.Inventory.Tests;

public sealed class RenameTests(RenameTests.Renamed fresh) : IClassFixture<RenameTests.Renamed>
{
    // An accent kept as a character of its own.
    private const string NewName = "Aaa Renamed Episode\u0301";

    private const string Episodes = "mediaType=Series&level=Episode";

    private readonly Server _server = fresh.Server;

    [Theory]
    [InlineData("renamed episod\u00e9")]
    [InlineData("renamed episode\u0301")]
    [InlineData("renamed episode")]
    public async Task ASearchFindsANameNoPathHoldsHoweverItsAccentIsTyped(string search)
        => Assert.Equal([NewName], (await _server.Items("mediaType=Series&search=" + Uri.EscapeDataString(search))).Names);

    [Theory]
    [InlineData("contains", "episod\u00e9", true)]
    [InlineData("contains", "Aaa renamed episode", true)]
    [InlineData("notContains", "Aaa renamed episode", false)]
    [InlineData("eq", "Aaa renamed episode", false)]
    public async Task ANameContainsATextWithoutItsAccentsButIsNotEqualToIt(string op, string value, bool found)
        => Assert.Equal(found, (await _server.Items(Episodes + Filter.Of(("name", op, value)))).Names.Contains(NewName));

    [Theory]
    [InlineData("", new[] { "Harbour Lights S01E01", "Harbour Lights S01E02", NewName })]
    [InlineData("&sortBy=name", new[] { NewName, "Harbour Lights S01E01", "Harbour Lights S01E02" })]
    public async Task AnExpansionKeepsTheOrderOfTheEpisodesUnlessAskedForASort(string sort, string[] names)
    {
        var season = (await _server.Items("mediaType=Series&level=Season")).Rows.Single(r => r.Text("series") == "Harbour Lights").Id;
        Assert.Equal(names, (await _server.Items($"{Episodes}&parentIds={season}&columnLevel=Series{sort}")).Names);
    }

    [Fact]
    public async Task ANameGivenBackIsTheOneTheTableShowsAgain()
    {
        const string Before = "Long Run S01E01";
        const string After = "Zzz Renamed";
        var id = (await _server.Items(Episodes))[Before].Id;
        await _server.Rename(id, After);
        Assert.Equal(["Long Run S02E01", After], await LongRun());
        await _server.Rename(id, Before);
        Assert.Equal([Before, "Long Run S02E01"], await LongRun());

        async Task<string[]> LongRun() => [.. (await _server.Items(Episodes + "&sortBy=name" + Filter.Of(("series", "eq", "Long Run")))).Names];
    }

    public sealed class Renamed(Library library) : Fresh(library)
    {
        protected override async Task Arrange() => await Server.Rename((await Server.Items(Episodes))["Harbour Lights S01E03"].Id, NewName);
    }
}
