using Xunit;

namespace Jellyfin.Plugin.Inventory.Tests;

/// <summary>
/// A server of its own for the tests of one class, or for those of a collection.
/// </summary>
public class Fresh(Library library) : IAsyncLifetime
{
    public Server Server { get; private set; } = null!;

    public async ValueTask InitializeAsync()
    {
        Server = await library.Start();
        await Arrange();
    }

    public async ValueTask DisposeAsync()
    {
        if (Server is not null)
        {
            await Server.DisposeAsync();
        }

        GC.SuppressFinalize(this);
    }

    /// <summary>
    /// Changes the library before the first test, for a class whose tests all read the same change.
    /// </summary>
    protected virtual Task Arrange() => Task.CompletedTask;
}

/// <summary>
/// A server of its own whose items are known by name.
/// </summary>
public class Known(Library library) : Fresh(library)
{
    private readonly Dictionary<string, string> _ids = [];

    public string this[string name] => _ids[name];

    public string[] Ids(params string[] names) => [.. names.Select(n => _ids[n])];

    protected override async Task Arrange()
    {
        string[] listings =
        [
            "Movie", "Series", "Series&level=Episode", "MusicAlbum", "MusicAlbum&level=Audio", "Book", "AudioBook&level=Folder", "Photo"
        ];
        foreach (var listing in listings)
        {
            foreach (var row in (await Server.Items("mediaType=" + listing)).Rows)
            {
                _ids[row.Name] = row.Id;
            }
        }
    }
}

/// <summary>
/// The tests that leave the library as it is, which share one server.
/// </summary>
[CollectionDefinition]
public sealed class Reading : ICollectionFixture<Fresh>;
