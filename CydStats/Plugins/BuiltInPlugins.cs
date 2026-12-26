using System.Reflection;
using CydStats.Plugins;

namespace CydStats;

// Plugins shipped inside the app. Each one is a folder under Plugins/BuiltIn.
internal static class BuiltInPlugins
{
    public static readonly string[] Ids = ["agent-status", "slow-pc"];
    static readonly Assembly App = typeof(BuiltInPlugins).Assembly;

    // Null when this build does not contain the plugin.
    public static PluginPackage? Read(string id) =>
        Resource($"BuiltIn/{id}/manifest.json") is { } manifest && Resource($"BuiltIn/{id}/main.js") is { } script
            ? PluginPackage.FromBytes(manifest, script) : null;

    public static byte[] OpenCodeAdapter() => Resource("opencode-adapter.ts")
        ?? throw new InvalidDataException("This copy of CYD Stats does not include the OpenCode connection.");

    // Each plugin is on its own, so a bad one cannot keep the next one from starting.
    public static async Task InstallAsync(PluginRunner runner, Action<string> log, Func<string, PluginPackage?>? read = null)
    {
        foreach (string id in Ids)
        {
            try
            {
                if ((read ?? Read)(id) is { } package) await runner.InstallBundledAsync(package);
            }
            catch (ObjectDisposedException) { return; } // The app is closing.
            catch (Exception ex) { log($"The built-in plugin {id} could not be installed. {ex.Message}"); }
        }
    }

    static byte[]? Resource(string name)
    {
        // MSBuild writes the folder with a backslash.
        string? actual = App.GetManifestResourceNames().FirstOrDefault(item => item.Replace('\\', '/') == name);
        if (actual == null) return null;
        using var stream = App.GetManifestResourceStream(actual)!;
        var bytes = new byte[stream.Length];
        stream.ReadExactly(bytes);
        return bytes;
    }
}