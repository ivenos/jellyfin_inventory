using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Jellyfin.Plugin.Inventory.Tests;
using Xunit;

[assembly: AssemblyFixture(typeof(Library))]

namespace Jellyfin.Plugin.Inventory.Tests;

/// <summary>
/// A scanned library that every test server starts from. It is made once per Jellyfin image and kept until its recipe changes.
/// </summary>
public sealed class Library : IAsyncLifetime
{
    private static readonly (string Name, string Type, string Folder)[] _libraries =
    [
        ("Movies", "movies", "movies"), ("Shows", "tvshows", "shows"), ("Music", "music", "music"), ("Books", "books", "books"),
        ("Shelf", "books", "shelf"), ("Audiobooks", "books", "audiobooks"), ("Photos", "homevideos", "photos")
    ];

    private readonly string _folder = Path.Combine(Tool.Cache, Tool.Image.Split(':')[^1]);

    private string Kept => Path.Combine(_folder, "library");

    public async ValueTask InitializeAsync()
    {
        var stamp = Stamp();
        var complete = Path.Combine(Kept, "complete");
        if (!File.Exists(complete) || await File.ReadAllTextAsync(complete) != stamp)
        {
            Clear(Kept);
            await new Media(Path.Combine(Kept, "media")).Make();
            await using (var server = await Server.Start(Kept))
            {
                await SetUp(server);
            }

            await File.WriteAllTextAsync(complete, stamp);
        }
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    /// <summary>
    /// Starts a Jellyfin with the plugin on a copy of the library, which the caller may change.
    /// </summary>
    public async Task<Server> Start()
    {
        var folder = Path.Combine(_folder, "run-" + Guid.NewGuid().ToString("N")[..8]);
        await Tool.Run("cp", "-a", Kept, folder);
        var plugin = Path.Combine(folder, "config", "plugins", "Inventory");
        Directory.CreateDirectory(plugin);
        File.Copy(Tool.Plugin, Path.Combine(plugin, Path.GetFileName(Tool.Plugin)));
        File.Copy(Path.Combine(Tool.Root, ".github/assets/thumb.png"), Path.Combine(plugin, "thumb.png"));
        await Tool.Run("python3", Path.Combine(Tool.Root, ".github/scripts/make-meta.py"), "--version", "9.9.9.0", "--root", Tool.Root, "--out", Path.Combine(plugin, "meta.json"));
        return await Server.Start(folder, temporary: true);
    }

    private static async Task SetUp(Server server)
    {
        await server.Post("Startup/Configuration", new { UICulture = "en-US", MetadataCountryCode = "US", PreferredMetadataLanguage = "en" });
        await server.Get("Startup/User");
        await server.Post("Startup/User", new { Name = "admin", Password = "inventorytest" });
        await server.Post("Startup/RemoteAccess", new { EnableRemoteAccess = true, EnableAutomaticPortMapping = false });
        await server.Post("Startup/Complete");
        await server.SignIn();

        // Jellyfin looks up an artist outside a library whichever fetchers the server has disabled.
        await server.Post("Plugins/8c95c4d2-e50c-4fb0-a4f3-6c06ff0f9a1a/Configuration", new { Server = "http://127.0.0.1:9", RateLimit = 0 });

        foreach (var (name, type, folder) in _libraries)
        {
            await server.AddLibrary(name, type, "/media/" + folder);
        }

        await server.Scan();
        await server.Until("every file but the unreadable one was probed", async () =>
        {
            var items = await server.Get("Items?recursive=true&fields=MediaStreams&mediaTypes=Video,Audio");
            return items.GetProperty("Items").EnumerateArray().Count(i => i.TryGetProperty("MediaStreams", out var streams) && streams.GetArrayLength() > 0) == 25;
        });
    }

    // The files that say how the library is made, so an edit to one of them makes it again.
    private static string Stamp()
        => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Tool.Image + Tool.Source("tests", "Media.cs") + Tool.Source("tests", "Library.cs"))));

    private static void Clear(string folder)
    {
        if (Directory.Exists(folder))
        {
            Directory.Delete(folder, true);
        }
    }
}
