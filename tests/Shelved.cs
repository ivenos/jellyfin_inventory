using System.Text.Json;
using Xunit;

namespace Jellyfin.Plugin.Inventory.Tests;

/// <summary>
/// A server that has got its first collection. Its tests share the films, so each names its collections in its own way
/// and looks only at those, and each keeps its playlists with a user of its own.
/// </summary>
public sealed class Shelved(Library library) : Known(library)
{
    public string ScanBefore { get; private set; } = string.Empty;

    public async Task<string> LastScan()
    {
        var task = (await Server.Get("ScheduledTasks")).EnumerateArray().Single(t => t.GetProperty("Key").GetString() == "RefreshLibrary");
        return $"{task.GetProperty("State")} {task.GetProperty("LastExecutionResult", "EndTimeUtc")}";
    }

    public Task<Outcome> Collect(string name, params string[] items) => Server.Change(new Pick("Collection", name, Ids: Ids(items)));

    public Task<Outcome> Queue(User user, string name, params string[] items) => Server.Change(new Pick("Playlist", name, Ids: Ids(items)), user);

    public Task<int> Status(Pick pick, User? user = null) => Server.Status(HttpMethod.Post, "Inventory/Targets", pick, user);

    public async Task<Targets> Offered(User? user = null) => (await Server.Get("Inventory/Targets", user)).Deserialize<Targets>()!;

    public async Task<Targets> Holding(Pick pick, User? user = null) => (await Server.Post("Inventory/Targets/Held", pick, user)).Deserialize<Targets>()!;

    /// <summary>
    /// Lists rows with the collections and playlists they are in.
    /// </summary>
    public Task<Page> Rows(string listing, User? user = null) => Server.Items("mediaType=" + listing, ["name", "series", "collections", "playlists"], user);

    public async Task<string[]> Films(Outcome collection)
        => [.. Names(await Server.Get($"Items?parentId={collection.Id}&userId={Server.Admin.Id}")).Order(StringComparer.Ordinal)];

    public async Task<string[]> Entries(Outcome playlist, User user) => Names(await Server.Get($"Playlists/{playlist.Id}/Items?userId={user.Id}", user));

    protected override async Task Arrange()
    {
        await base.Arrange();
        await Server.Idle();
        ScanBefore = await LastScan();
        await Collect("First", "Blue Harbour (2021)");
        await StayOffline();
    }

    // The library Jellyfin keeps collections in looks them up on TMDb by default.
    private async Task StayOffline()
    {
        var library = (await Server.Get("Library/VirtualFolders")).EnumerateArray().Single(f => f.GetProperty("Name").GetString() == "Collections");
        var options = library.GetProperty("LibraryOptions").Deserialize<Dictionary<string, object>>()!;
        options["TypeOptions"] = new[] { new { Type = "BoxSet", MetadataFetchers = Array.Empty<string>(), ImageFetchers = Array.Empty<string>() } };
        await Server.Post("Library/VirtualFolders/LibraryOptions", new { Id = library.GetProperty("ItemId").GetString(), LibraryOptions = options });
    }

    private static string[] Names(JsonElement answer)
        => [.. answer.GetProperty("Items").EnumerateArray().Select(i => i.GetProperty("Name").GetString()!)];
}

/// <summary>
/// The tests of collections and playlists, which share one server.
/// </summary>
[CollectionDefinition]
public sealed class Shelves : ICollectionFixture<Shelved>;
