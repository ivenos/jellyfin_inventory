using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Xunit;

namespace Jellyfin.Plugin.Inventory.Tests;

[Collection<Reading>]
public sealed class MenuTests(Fresh fresh)
{
    private readonly Server _server = fresh.Server;

    [Fact]
    public async Task TheConfigurationPageCarriesTheTableItIsSupposedToDraw()
        => Assert.Equal(2, Encoding.UTF8.GetString(await _server.Download("web/ConfigurationPage?name=Inventory")).Split("id=\"invBody\"").Length);

    // Taken by weight, less what is ruled out with a weight of 0, and past the languages the plugin does not have.
    [Theory]
    [InlineData("", "Inventory")]
    [InlineData("de-DE,de;q=0.9,en;q=0.8", "Inventar")]
    [InlineData("de;q=0.3, fr;q=0.9", "Inventaire")]
    [InlineData("nl,en-GB;q=0.5", "Inventory")]
    [InlineData("en-US,en;q=0.9,de;q=0.8", "Inventory")]
    [InlineData("nl,de;q=0", "Inventory")]
    [InlineData("nl,de;q=0.9", "Inventar")]
    public async Task TheDashboardMenuNamesTheTableInTheLanguageTheBrowserAsksIn(string languages, string name)
    {
        using var response = await _server.Send(HttpMethod.Get, "web/ConfigurationPages?enableInMainMenu=true", languages: languages);
        var pages = await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
        Assert.Equal(name, pages.EnumerateArray().Single(p => p.GetProperty("Name").GetString() == "Inventory").GetProperty("DisplayName").GetString());
    }
}
