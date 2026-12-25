using System.Text;
using System.Text.Json;
using Xunit;

namespace Jellyfin.Plugin.Inventory.Tests;

public sealed class RouteTests(RouteTests.Visited library) : IClassFixture<RouteTests.Visited>
{
    private readonly Server _server = library.Server;

    [Theory]
    [InlineData("GET", "Schema")]
    [InlineData("GET", "Items?mediaType=Movie")]
    [InlineData("GET", "Export?mediaType=Movie&format=csv")]
    [InlineData("GET", "Targets")]
    [InlineData("POST", "Columns?level=Movie")]
    [InlineData("POST", "PageSize?size=50")]
    [InlineData("POST", "Expand?mediaType=Series&level=Season")]
    [InlineData("POST", "Targets")]
    [InlineData("POST", "Targets/Held")]
    [InlineData("POST", "Targets/Listed")]
    public async Task EveryRouteNeedsAnAdministrator(string method, string route)
    {
        var body = method == "POST" ? """["name"]""" : null;
        Assert.Equal(401, await _server.Status(new(method), "Inventory/" + route, body, new User(string.Empty, string.Empty)));
        Assert.Equal(403, await _server.Status(new(method), "Inventory/" + route, body, library.Viewer));
    }

    [Theory]
    [InlineData("Items?mediaType=Nonsense")]
    [InlineData("Items?mediaType=Movie&columnLevel=Nonsense")]
    [InlineData("Export?mediaType=Movie&format=csv&columnLevel=Nonsense")]
    public async Task ALevelThatIsNotOneIsRefused(string route) => Assert.Equal(400, await _server.Status("Inventory/" + route));

    // Jellyfin resets a configuration file it cannot read back, and a control character makes one.
    [Theory]
    [InlineData("A%01B", "name")]
    [InlineData("Movie", "no-such-column")]
    public async Task ColumnsThatCannotBeStoredAreRefused(string level, string column)
        => Assert.Equal(400, await _server.Status(HttpMethod.Post, "Inventory/Columns?level=" + level, new[] { column }));

    [Fact]
    public async Task ARepeatedColumnIsStoredOnceUnderTheLevelAsTheTableSpellsIt()
    {
        var stored = await _server.Post("Inventory/Columns?level=photo", new[] { "name", "name", "size", "name" });
        Assert.Equal("""{"Level":"Photo","Columns":["name","size"]}""", stored.GetRawText());
        Assert.Equal(["name", "size"], (await _server.Items("mediaType=Photo")).Keys());
        Assert.Equal(["name", "size"], (await _server.Items("mediaType=Photo&columnLevel=")).Keys());
    }

    [Fact]
    public async Task ARowCarriesItsNameWithTheColumnHidden()
    {
        // Screen readers read it out.
        var page = await _server.Items("mediaType=Movie&search=blue harbour", ["size"]);
        Assert.Equal(["size"], page.Keys());
        Assert.Equal(["Blue Harbour (2021)"], page.Names);
    }

    [Fact]
    public async Task AFilterAndASortReadPlaybackThatNoColumnShows()
    {
        Assert.Equal(["Blue Harbour (2021)"], await Films(Filter.Of(("played", "eq", "true"))));
        Assert.Equal(["Blue Harbour (2021)"], await Films(Filter.Of(("everyonePlayCount", "ge", "2"))));
        Assert.Equal(["Blue Harbour (2021)", "Night Signal (2023)"], await Films(Filter.Of(("everyonePlayCount", "ge", "1"))));
        Assert.Equal("Blue Harbour (2021)", (await Films("&sortBy=played"))[^1]);

        async Task<string[]> Films(string query)
        {
            var page = await _server.Items("mediaType=Movie&limit=100" + query, ["name", "size"]);
            Assert.Equal(["name", "size"], page.Keys());
            return page.Names;
        }
    }

    [Theory]
    [InlineData(0, 400)]
    [InlineData(1, 200)]
    [InlineData(10000, 200)]
    [InlineData(10001, 400)]
    [InlineData(20000, 400)]
    public async Task OnlyAPageSizeTheTableOffersIsTaken(int size, int status)
        => Assert.Equal(status, await _server.Status(HttpMethod.Post, "Inventory/PageSize?size=" + size));

    [Fact]
    public async Task ThePageSizeCutsAPageButNoExportAndNoOpenedRow()
    {
        var season = (await _server.Items("mediaType=Series&level=Season&limit=100", ["name", "series"])).Rows.Single(r => r.Text("series") == "Harbour Lights").Id;
        await _server.Post("Inventory/PageSize?size=2");
        var page = await _server.Items("mediaType=Movie");
        Assert.Equal((2, 7), (page.Rows.Length, page.TotalCount));
        Assert.Equal(8, (await _server.Csv("mediaType=Movie")).Length);
        Assert.Equal(["Harbour Lights S01E01", "Harbour Lights S01E02", "Harbour Lights S01E03"], (await _server.Items("mediaType=Series&level=Episode&parentIds=" + season)).Names);
    }

    [Fact]
    public async Task ARenameReachesRowsAlreadyReadAndStaysOneCellInACsvWhateverSplitsIt()
    {
        const string Listing = "mediaType=MusicAlbum&limit=100";
        Assert.Contains("Test Pattern", (await _server.Items(Listing)).Names);
        await _server.Edit(library["Test Pattern"], new() { ["Name"] = "@Renamed;=1+1" });
        await _server.Until("the table shows the new name", async () => (await _server.Items(Listing)).Names.Contains("@Renamed;=1+1"), 10);
        await _server.Columns("MusicVideo", "name");
        var csv = Encoding.UTF8.GetString(await _server.Download("Inventory/Export?mediaType=MusicAlbum&columnLevel=MusicVideo&format=csv"));
        Assert.Contains("\"'@Renamed;=1+1\"", csv.Split("\r\n"));
    }

    /// <summary>
    /// A server where the administrator has played one film and a user without rights that one and another.
    /// </summary>
    public sealed class Visited(Library library) : Known(library)
    {
        public User Viewer { get; private set; } = null!;

        protected override async Task Arrange()
        {
            await base.Arrange();
            Viewer = await Server.AddUser("viewer", new { IsAdministrator = false });
            await Server.Play(this["Blue Harbour (2021)"]);
            await Server.Play(this["Blue Harbour (2021)"], Viewer);
            await Server.Play(this["Night Signal (2023)"], Viewer);
        }
    }
}
