using System.Text.Json;

namespace CydStats;

// Runner adapters check current grants and configuration on every call.
public sealed record PluginScript(string Source, JsonElement Settings);
public interface IPluginScripts
{
    PluginScript GetScript(string id);
}

public interface IPluginData
{
    JsonElement Read(string id, string method);
}

public interface IPluginWeb
{
    JsonElement Fetch(string id, string url, string? secretKey);
}

public interface IPluginStorage
{
    string? Get(string id, string key);
    void Set(string id, string key, string? value);
}

// Undefined preserves the previous output; JSON null clears it. The first update after a load is never undefined.
public sealed record PluginOutput(JsonElement Page, JsonElement Alert);
// Count is a row of failures. Kills counts how often the plugin took the helper down, also between good updates.
public sealed record PluginFailure(string Code, int Count, long RetryAt, int Kills = 0)
{
    public bool Disabled => Count >= 3 || Kills >= 3;
}
