using System.Diagnostics;
using System.Reflection;

namespace Jellyfin.Plugin.Inventory.Tests;

/// <summary>
/// Runs the programs the tests need beside .NET, and knows where the repo is.
/// </summary>
public static class Tool
{
    private static readonly Lazy<string> User = new(() => Id("-u") + ":" + Id("-g"));

    public static string Root { get; } = Path.GetFullPath(Built("Root"));

    public static string Plugin { get; } = Path.GetFullPath(Built("Plugin").Replace('\\', '/'));

    public static string Image { get; } = Environment.GetEnvironmentVariable("JELLYFIN_IMAGE") ?? "jellyfin/jellyfin:12.0";

    public static string Node { get; } = "node:26-alpine";

    public static string Cache { get; } = Environment.GetEnvironmentVariable("INVENTORY_TEST_DIR")
        ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".cache", "jellyfin-inventory-tests");

    public static string Source(params string[] path) => File.ReadAllText(Path.Combine([Root, .. path]));

    public static async Task<string> Run(string program, params string[] arguments)
    {
        var (status, output, error) = await Try(program, arguments);
        return status == 0
            ? output
            : throw new InvalidOperationException($"{program} {string.Join(' ', arguments)} ended with {status}: {error}{output}");
    }

    public static async Task<(int Status, string Output, string Error)> Try(string program, params string[] arguments)
    {
        using var process = Process.Start(new ProcessStartInfo(program, arguments)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true
        })!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        return (process.ExitCode, await output, await error);
    }

    public static async Task<string> Container(string image, string[] options, params string[] command)
    {
        var name = "jellyfin-inventory-test-" + Guid.NewGuid().ToString("N")[..8];
        AppDomain.CurrentDomain.ProcessExit += (_, _) => Process.Start("docker", ["rm", "-fv", name]).WaitForExit();
        await Run("docker", ["run", "-d", "--name", name, "--security-opt", "label=disable", "--user", User.Value, .. options, image, .. command]);
        return name;
    }

    /// <summary>
    /// Runs a command in a container of its own and removes that again.
    /// </summary>
    public static Task<string> Contained(string image, string[] options, params string[] command)
        => Run("docker", ["run", "--rm", "--init", "--security-opt", "label=disable", "--user", User.Value, .. options, image, .. command]);

    private static string Id(string part) => Run("id", part).GetAwaiter().GetResult().Trim();

    private static string Built(string key)
        => typeof(Tool).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().First(a => a.Key == key).Value!;
}
