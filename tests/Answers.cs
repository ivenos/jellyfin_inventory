using System.Text.Json;

namespace Jellyfin.Plugin.Inventory.Tests;

public sealed record User(string Id, string Token);

public sealed record Outcome(string Id, string Name, int Count, int Skipped);

public sealed record Column(string Key, string Label);

public sealed record Page(Row[] Rows, int TotalCount, int TotalItems, long TotalSize, double TotalDuration, Column[] Columns)
{
    /// <summary>
    /// Gets the only row of that name.
    /// </summary>
    public Row this[string name] => Rows.Single(r => r.Name == name);

    public string[] Names => [.. Rows.Select(r => r.Name)];
}

public sealed record Row(string Id, string? ParentId, bool Expandable, Dictionary<string, JsonElement> Values, string? Within, string? VersionOf)
{
    public string Name => Text("name")!;

    public string? Text(string column) => Values[column].ValueKind == JsonValueKind.Null ? null : Values[column].ToString();

    public double Number(string column) => Values[column].GetDouble();

    public bool Empty(string column) => Values[column].ValueKind == JsonValueKind.Null;
}

/// <summary>
/// The body of a request about collections and playlists.
/// </summary>
public sealed record Pick(string? Kind = null, string? Name = null, string? Id = null, bool Remove = false, string[]? Ids = null, Listing? All = null);

/// <summary>
/// A whole listing picked instead of single items.
/// </summary>
public sealed record Listing(string MediaType, string? Level = null, string? Search = null, string? Filters = null, string? SortBy = null, string[]? Except = null);

public sealed record Target(string Id, string Name);

public sealed record Targets(Target[] Collections, Target[]? Playlists);

public static class Json
{
    public static string? GetProperty(this JsonElement element, string outer, string inner)
        => element.TryGetProperty(outer, out var held) && held.ValueKind == JsonValueKind.Object ? held.GetProperty(inner).ToString() : null;
}

/// <summary>
/// Writes the conditions of a query, such as <c>Filter.Of(("size", "ge", "1000"))</c>.
/// </summary>
public static class Filter
{
    public static string Json(params (string Column, string Op, string? Value)[] conditions)
        => JsonSerializer.Serialize(conditions.Select(c => new { column = c.Column, op = c.Op, value = c.Value }));

    public static string Of(params (string Column, string Op, string? Value)[] conditions) => "&filters=" + Uri.EscapeDataString(Json(conditions));
}
