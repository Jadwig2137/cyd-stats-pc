namespace CydStats;

// What the connected display said about itself in its status.
public sealed record DisplayFeatures(bool Spectrum = false, bool Plugins = false, PluginLimits? Limits = null, bool CoverPixels = false)
{
    public static DisplayFeatures Read(byte[] status)
    {
        try
        {
            var json = JsonNode.Parse(status);
            var names = json?["capabilities"] is JsonArray list
                ? list.Select(x => x is JsonValue v && v.TryGetValue<string>(out var name) ? name : null).ToArray() : [];
            return new(names.Contains("audio_spectrum"), names.Contains("plugin_pages"), ReadLimits(json), names.Contains("cover_rgb565"));
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException) { return new(); }
    }

    static PluginLimits? ReadLimits(JsonNode? status)
    {
        if (status?["display"] is not JsonObject display || display["alert_thresholds"] is not JsonObject limits) return null;
        return Value("cpu_percent", 100) is { } cpu && Value("gpu_percent", 100) is { } gpu &&
            Value("memory_percent", 100) is { } memory && Value("gpu_temperature_c", 120) is { } temperature
            ? new(cpu, gpu, memory, temperature) : null;

        int? Value(string name, int max) =>
            limits[name] is JsonValue v && v.TryGetValue<int>(out int n) && n >= 1 && n <= max ? n : null;
    }
}
