using System.Text.Json;

namespace Jellyfin.Plugin.Inventory.Tests;

public static class Reads
{
    /// <summary>
    /// Adds up the files on disk that match a pattern, in a folder of the test library and below it.
    /// </summary>
    public static long Bytes(this Server server, string folder, string pattern = "*.mkv")
        => new DirectoryInfo(Path.Combine(server.Media, folder)).EnumerateFiles(pattern, SearchOption.AllDirectories).Sum(f => f.Length);

    public static string[] Keys(this Page page) => [.. page.Columns.Select(c => c.Key)];

    /// <summary>
    /// Gets a column of the rows in their order.
    /// </summary>
    public static string?[] Cells(this Page page, string column) => [.. page.Rows.Select(r => r.Text(column))];

    /// <summary>
    /// Gets some cells of a row.
    /// </summary>
    public static string?[] Cells(this Row row, params string[] columns) => [.. columns.Select(row.Text)];

    /// <summary>
    /// Gets the names of the rows with the title each says it is in, sorted.
    /// </summary>
    public static string[] Places(this Page page) => [.. page.Rows.Select(r => $"{r.Name} in {r.Within ?? "none"}").Order(StringComparer.Ordinal)];

    /// <summary>
    /// Names an episode and waits until the table shows it.
    /// </summary>
    public static async Task Rename(this Server server, string episode, string name)
    {
        await server.Edit(episode, new() { ["Name"] = name });
        await server.Until("the new name is listed", async () => (await server.Items("mediaType=Series&level=Episode")).Rows.Single(r => r.Id == episode).Name == name, 15);
    }

    public static JsonElement[] List(this JsonElement element, string property) => [.. element.GetProperty(property).EnumerateArray()];

    /// <summary>
    /// Keeps the names a test gave, out of those other tests gave as well.
    /// </summary>
    public static string[] Named(this Target[] targets, string start) => [.. targets.Select(t => t.Name).Where(n => n.StartsWith(start, StringComparison.Ordinal))];

    public static string[] Collections(this Row row, string start)
        => [.. (row.Text("collections") ?? string.Empty).Split(", ").Where(n => n.StartsWith(start, StringComparison.Ordinal))];
}
