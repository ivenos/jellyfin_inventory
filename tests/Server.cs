using System.Net;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using Xunit;

namespace Jellyfin.Plugin.Inventory.Tests;

/// <summary>
/// A running Jellyfin and what the tests ask of it.
/// </summary>
public sealed class Server : IAsyncDisposable
{
    // The library holds no music videos, so setting the columns of that level changes no table another test reads.
    private const string Spare = "MusicVideo";

    private static readonly string[] _kinds =
    [
        "Movie", "Series", "Season", "Episode", "MusicArtist", "MusicAlbum", "Audio", "Book", "Photo", "PhotoAlbum", "Video", "MusicVideo", "BoxSet", "Trailer"
    ];

    // The names in the test library match real films and series, and a lookup online would rename them.
    private static readonly object _offline = new
    {
        LibraryOptions = new
        {
            TypeOptions = _kinds.Select(kind => new { Type = kind, MetadataFetchers = Array.Empty<string>(), MetadataFetcherOrder = Array.Empty<string>(), ImageFetchers = Array.Empty<string>(), ImageFetcherOrder = Array.Empty<string>() })
        }
    };

    private readonly string _folder;

    private readonly string _container;

    private readonly bool _temporary;

    private HttpClient _client = new();

    private Server(string folder, string container, bool temporary)
    {
        _folder = folder;
        _container = container;
        _temporary = temporary;
    }

    public User Admin { get; private set; } = new(string.Empty, string.Empty);

    /// <summary>
    /// Gets the folder the libraries read their files from.
    /// </summary>
    public string Media => Path.Combine(_folder, "media");

    public static async Task<Server> Start(string folder, bool temporary = false)
    {
        Directory.CreateDirectory(Path.Combine(folder, "config"));
        Directory.CreateDirectory(Path.Combine(folder, "cache"));
        var container = await Tool.Container(
            Tool.Image,
            ["-p", "127.0.0.1::8096", "-v", folder + "/config:/config", "-v", folder + "/cache:/cache", "-v", folder + "/media:/media:ro"]);
        var server = new Server(folder, container, temporary);
        if (temporary)
        {
            // Ctrl+C ends the run without DisposeAsync.
            AppDomain.CurrentDomain.ProcessExit += (_, _) => server.Clear();
        }

        try
        {
            await server.Connect();
            if (temporary)
            {
                await server.SignIn();
            }

            return server;
        }
        catch
        {
            await server.DisposeAsync();
            throw;
        }
    }

    public async Task Restart()
    {
        await Tool.Run("docker", "restart", _container);
        await Connect();
    }

    public async ValueTask DisposeAsync()
    {
        _client.Dispose();

        // Stopped rather than killed, or the database keeps its last writes in a journal beside it.
        await Tool.Run("docker", "stop", _container);
        await Tool.Run("docker", "rm", "-fv", _container);
        if (_temporary)
        {
            Clear();
        }
    }

    private void Clear()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, true);
        }
    }

    public async Task<HttpResponseMessage> Send(HttpMethod method, string path, object? body = null, User? user = null, string languages = "")
    {
        using var request = new HttpRequestMessage(method, path);
        var token = (user ?? Admin).Token;
        request.Headers.TryAddWithoutValidation(
            "Authorization",
            "MediaBrowser Client=\"test\", Device=\"cli\", DeviceId=\"inventory-test\", Version=\"1.0.0\"" + (token.Length > 0 ? $", Token=\"{token}\"" : string.Empty));
        request.Headers.TryAddWithoutValidation("Accept-Language", languages);
        if (body is not null)
        {
            request.Content = new StringContent(body as string ?? JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
        }

        return await _client.SendAsync(request, TestContext.Current.CancellationToken);
    }

    public async Task<int> Status(HttpMethod method, string path, object? body = null, User? user = null)
    {
        using var response = await Send(method, path, body, user);
        return (int)response.StatusCode;
    }

    public Task<int> Status(string path, User? user = null) => Status(HttpMethod.Get, path, null, user);

    public Task<JsonElement> Get(string path, User? user = null) => Answer(HttpMethod.Get, path, null, user);

    public Task<JsonElement> Post(string path, object? body = null, User? user = null) => Answer(HttpMethod.Post, path, body, user);

    public async Task<byte[]> Download(string path, User? user = null)
    {
        using var response = await Send(HttpMethod.Get, path, null, user);
        await Accepted(response, path);
        return await response.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Asks for a page of rows, such as <c>mediaType=Movie&amp;search=blue harbour</c>.
    /// </summary>
    public async Task<Page> Items(string query, User? user = null)
        => (await Get("Inventory/Items?" + query, user)).Deserialize<Page>()!;

    /// <summary>
    /// Asks for a page of rows with the given columns, whichever its table shows.
    /// </summary>
    public async Task<Page> Items(string query, string[] columns, User? user = null)
    {
        await Columns(Spare, columns);
        return await Items(query + "&columnLevel=" + Spare, user);
    }

    public async Task<JsonElement> Schema(string query = "") => await Get("Inventory/Schema?" + query);

    public Task Columns(string level, params string[] columns) => Post("Inventory/Columns?level=" + level, columns);

    public async Task<string[][]> Csv(string query, string[]? columns = null)
        => Csv(await Download(await Exported(query, columns) + "&format=csv"));

    public async Task<XDocument> Ods(string query, string[]? columns = null)
    {
        using var book = new System.IO.Compression.ZipArchive(new MemoryStream(await Download(await Exported(query, columns) + "&format=ods")));
        await using var content = await book.GetEntry("content.xml")!.OpenAsync(TestContext.Current.CancellationToken);
        return XDocument.Load(content);
    }

    /// <summary>
    /// Changes a collection or playlist.
    /// </summary>
    public async Task<Outcome> Change(object change, User? user = null) => (await Post("Inventory/Targets", change, user)).Deserialize<Outcome>()!;

    /// <summary>
    /// Gets the paths of the files in a playlist, in its order, each cut to its last parts.
    /// </summary>
    public async Task<string[]> Playlist(string id, int parts = 1)
        => (await Get($"Playlists/{id}/Items?userId={Admin.Id}&fields=Path")).GetProperty("Items").EnumerateArray()
            .Select(i => string.Join('/', i.GetProperty("Path").GetString()!.Split('/')[^parts..])).ToArray();

    public Task Play(string item, User? user = null) => Play(item, "2024-05-01", user);

    public Task Play(string item, string day, User? user = null) => Post($"UserPlayedItems/{item}?datePlayed={day}T12:00:00Z", new { }, user);

    /// <summary>
    /// Saves an item the way a client does, which sends it back whole with some fields changed.
    /// </summary>
    public async Task Edit(string item, Dictionary<string, object?> changes)
    {
        var fields = (await Get($"Users/{Admin.Id}/Items/{item}")).Deserialize<Dictionary<string, object?>>()!;
        foreach (var (key, value) in changes)
        {
            fields[key] = value;
        }

        await Post("Items/" + item, fields);
    }

    public async Task<User> AddUser(string name, object? policy = null)
    {
        var id = (await Post("Users/New", new { Name = name, Password = "inventorytest" })).GetProperty("Id").GetString()!;
        var rights = (await Get("Users/" + id)).GetProperty("Policy").Deserialize<Dictionary<string, object?>>()!;
        rights["IsAdministrator"] = true;
        foreach (var (key, value) in JsonSerializer.SerializeToElement(policy ?? new { }).Deserialize<Dictionary<string, object?>>()!)
        {
            rights[key] = value;
        }

        await Post($"Users/{id}/Policy", rights);
        return await Authenticate(name);
    }

    /// <summary>
    /// Makes an API key, which has the rights of an administrator and belongs to no user.
    /// </summary>
    public async Task<User> AddKey()
    {
        var app = Guid.NewGuid().ToString("N");
        await Post("Auth/Keys?app=" + app);
        var keys = (await Get("Auth/Keys")).GetProperty("Items").EnumerateArray();
        return new User(string.Empty, keys.Single(k => k.GetProperty("AppName").GetString() == app).GetProperty("AccessToken").GetString()!);
    }

    public async Task AddLibrary(string name, string type, params string[] paths)
    {
        // A scan running meanwhile reads the new library before its options are saved.
        await Idle();
        await Post($"Library/VirtualFolders?name={name}&collectionType={type}&{string.Join('&', paths.Select(p => "paths=" + p))}&refreshLibrary=false", _offline);
    }

    /// <summary>
    /// Scans the libraries and waits until that is done.
    /// </summary>
    public async Task Scan()
    {
        await Idle();
        var before = (await ScanTask()).GetProperty("LastExecutionResult", "EndTimeUtc");
        await Post("Library/Refresh");
        await Until("the scan ended", async () =>
        {
            var task = await ScanTask();
            return task.GetProperty("State").GetString() == "Idle" && task.GetProperty("LastExecutionResult", "EndTimeUtc") != before;
        });
    }

    public Task Idle() => Until("no scan is running", async () => (await ScanTask()).GetProperty("State").GetString() == "Idle");

    public async Task Until(string what, Func<Task<bool>> reached, int seconds = 180)
    {
        for (var end = DateTime.UtcNow.AddSeconds(seconds); !await reached(); await Task.Delay(300, TestContext.Current.CancellationToken))
        {
            if (DateTime.UtcNow > end)
            {
                throw new TimeoutException($"Not after {seconds} s: {what}.\n{await Log()}");
            }
        }
    }

    public async Task SignIn() => Admin = await Authenticate("admin");

    private static string[][] Csv(byte[] file)
    {
        var text = Encoding.UTF8.GetString(file).TrimStart('\uFEFF');
        var rows = new List<string[]>();
        var row = new List<string>();
        var cell = new StringBuilder();
        var separator = text.AsSpan(0, Math.Max(0, text.IndexOf('\n', StringComparison.Ordinal))).Contains(';') ? ';' : ',';
        for (int at = 0, quoted = 0; at < text.Length; at++)
        {
            var mark = text[at];
            if (mark == '"')
            {
                if (quoted == 1 && at + 1 < text.Length && text[at + 1] == '"')
                {
                    cell.Append(text[at++]);
                }
                else
                {
                    quoted ^= 1;
                }
            }
            else if (quoted == 0 && (mark == separator || mark == '\n'))
            {
                row.Add(cell.ToString().TrimEnd('\r'));
                cell.Clear();
                if (mark == '\n')
                {
                    rows.Add([.. row]);
                    row.Clear();
                }
            }
            else
            {
                cell.Append(mark);
            }
        }

        return [.. rows];
    }

    private async Task<string> Exported(string query, string[]? columns)
    {
        if (columns is null)
        {
            return "Inventory/Export?" + query;
        }

        await Columns(Spare, columns);
        return $"Inventory/Export?{query}&columnLevel={Spare}";
    }

    private async Task<User> Authenticate(string name)
    {
        var answer = await Post("Users/AuthenticateByName", new { Username = name, Pw = "inventorytest" }, new User(string.Empty, string.Empty));
        return new User(answer.GetProperty("User").GetProperty("Id").GetString()!, answer.GetProperty("AccessToken").GetString()!);
    }

    private async Task<JsonElement> Answer(HttpMethod method, string path, object? body, User? user)
    {
        using var response = await Send(method, path, body, user);
        await Accepted(response, path);
        var text = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        return text.Length == 0 ? default : JsonDocument.Parse(text).RootElement;
    }

    private async Task Accepted(HttpResponseMessage response, string path)
    {
        if (!response.IsSuccessStatusCode)
        {
            var said = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
            throw new HttpRequestException($"{path} was answered with {(int)response.StatusCode} {said}\n{await Log()}");
        }
    }

    private async Task<JsonElement> ScanTask()
        => (await Get("ScheduledTasks")).EnumerateArray().First(t => t.GetProperty("Key").GetString() == "RefreshLibrary");

    private async Task Connect()
    {
        _client.Dispose();
        var address = (await Tool.Run("docker", "port", _container, "8096/tcp")).Split('\n')[0];
        _client = new HttpClient { BaseAddress = new Uri($"http://{address}/"), Timeout = TimeSpan.FromMinutes(5) };

        // The port answers before the server is ready, with 503, or with 401 on a route that asks for a user.
        await Until("Jellyfin started", async () =>
        {
            try
            {
                return await Status("Users/Public") == (int)HttpStatusCode.OK;
            }
            catch (HttpRequestException)
            {
                return false;
            }
        });
    }

    private async Task<string> Log()
    {
        var (_, output, error) = await Tool.Try("docker", "logs", "--tail", "30", _container);
        return output + error;
    }
}
