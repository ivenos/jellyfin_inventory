namespace Jellyfin.Plugin.Inventory.Tests;

/// <summary>
/// Changes the files of the libraries, each path relative to the media folder.
/// </summary>
public static class Files
{
    /// <summary>
    /// Copies a file, or a folder with everything in it.
    /// </summary>
    public static void Copy(this Server server, string from, string to)
    {
        var (source, target) = (Path.Combine(server.Media, from), Path.Combine(server.Media, to));
        if (Directory.Exists(source))
        {
            foreach (var entry in Directory.EnumerateFileSystemEntries(source).Select(Path.GetFileName))
            {
                server.Copy($"{from}/{entry}", $"{to}/{entry}");
            }
        }
        else
        {
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(source, target);
        }
    }

    public static void Write(this Server server, string path, string text)
    {
        var target = Path.Combine(server.Media, path);
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        File.WriteAllText(target, text);
    }

    public static void Delete(this Server server, string folder) => Directory.Delete(Path.Combine(server.Media, folder), true);
}
