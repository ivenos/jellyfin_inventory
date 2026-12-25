using System.Net;
using Xunit;

namespace Jellyfin.Plugin.Inventory.Tests;

public sealed class RestartTests(Fresh fresh) : IClassFixture<Fresh>
{
    private readonly Server _server = fresh.Server;

    [Fact]
    public async Task TheColumnsHowFarATabIsExpandedAndThePageSizeSurviveARestart()
    {
        await _server.Columns("Book", "name", "container");
        await _server.Post("Inventory/Expand?mediaType=Series&level=Season");
        await _server.Post("Inventory/PageSize?size=250");
        await _server.Restart();

        Assert.Equal(["name", "container"], (await _server.Items("mediaType=Book")).Keys());
        var schema = await _server.Schema();
        Assert.Equal("Season", schema.GetProperty("MediaTypes").EnumerateArray().Single(t => t.GetProperty("MediaType").GetString() == "Series").GetProperty("ExpandedTo").GetString());
        Assert.Equal(250, schema.GetProperty("PageSize").GetInt32());
    }

    [Fact]
    public async Task AConfigurationStoredWithEmptyListsThroughJellyfinsOwnEndpointStillAnswersEverywhere()
    {
        var plugin = (await _server.Get("Plugins")).EnumerateArray().Single(p => p.GetProperty("Name").GetString() == "Inventory").GetProperty("Id").GetString();
        await _server.Post($"Plugins/{plugin}/Configuration", new { Presets = (string[]?)null, Expanded = (string[]?)null, PageSize = 100 });
        foreach (var route in new[] { "Schema", "Items?mediaType=Series", "Export?mediaType=Series&format=csv" })
        {
            Assert.Equal((int)HttpStatusCode.OK, await _server.Status("Inventory/" + route));
        }
    }
}
