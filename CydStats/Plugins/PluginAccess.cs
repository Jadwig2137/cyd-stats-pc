using CydStats.Plugins;

namespace CydStats;

internal sealed record InstalledPlugin(PluginManifest Manifest, string Source, bool Enabled, JsonElement Settings,
    string Error = "");

// Answers the helper. Every call looks the plugin up again, so it always sees current grants.
internal sealed class PluginAccess(PluginStore store, IPluginSources sources, Func<string, InstalledPlugin?> find,
    Func<PluginWebBroker> openWeb) : IPluginScripts, IPluginData, IPluginStorage, IPluginWeb
{
    // Kept after removal, so that installing again cannot restart the one request per minute limit.
    readonly Dictionary<string, PluginWebBroker> web = [];

    InstalledPlugin Current(string id) =>
        find(id) is { Enabled: true } plugin ? plugin : throw new UnauthorizedAccessException();

    public PluginScript GetScript(string id)
    {
        var plugin = Current(id);
        return new(plugin.Source, plugin.Settings);
    }

    public JsonElement Read(string id, string method)
    {
        var grants = Current(id).Manifest.Permissions;
        bool granted = method switch
        {
            "readings" => grants.Readings,
            "programs" => grants.Programs,
            "agents" => grants.Agents,
            "track" => grants.Track,
            _ => false
        };
        if (!granted) throw new UnauthorizedAccessException();
        return PluginData.Read(sources, method);
    }

    public string? Get(string id, string key)
    {
        Current(id);
        return store.GetStorage(id, key);
    }

    public void Set(string id, string key, string? value)
    {
        Current(id);
        // Every write is flushed to disk. Scripts tend to save the same value each second.
        if (value == null || store.GetStorage(id, key) != value) store.SetStorage(id, key, value);
    }

    public JsonElement Fetch(string id, string url, string? secretKey)
    {
        var hosts = Current(id).Manifest.Permissions.Hosts;
        if (!web.TryGetValue(id, out var broker)) web[id] = broker = openWeb();
        var (value, error) = broker.Fetch(url, secretKey, hosts, key => store.ReadSecret(id, key));
        return error switch
        {
            null => JsonSerializer.SerializeToElement(value),
            "denied" => throw new UnauthorizedAccessException(),
            _ => throw new InvalidDataException()
        };
    }

    public void CancelWeb(string id) => web.GetValueOrDefault(id)?.Cancel();

    public void CancelWeb()
    {
        foreach (var broker in web.Values) broker.Cancel();
    }
}
