using System.Collections.Frozen;
using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;

namespace CydStats.Plugins;

public sealed record PluginPermissions
{
    public bool Readings { get; init; }
    public bool Programs { get; init; }
    public bool Agents { get; init; }
    public bool Track { get; init; }
    public bool Wake { get; init; }
    public IReadOnlySet<string> Hosts { get; internal init; } = Array.Empty<string>().ToFrozenSet();
    public bool IsEmpty => !Readings && !Programs && !Agents && !Track && !Wake && Hosts.Count == 0;

    public PluginPermissions AddedTo(PluginPermissions old) => new()
    {
        Readings = Readings && !old.Readings,
        Programs = Programs && !old.Programs,
        Agents = Agents && !old.Agents,
        Track = Track && !old.Track,
        Wake = Wake && !old.Wake,
        Hosts = Hosts.Except(old.Hosts, StringComparer.Ordinal).ToFrozenSet(StringComparer.Ordinal)
    };
}

public enum PluginSettingType { Text, Boolean, Integer, Secret }

public sealed record PluginSettingField(string Key, string Label, PluginSettingType Type,
    JsonElement Default, int Min = -1000000, int Max = 1000000)
{
    public void Validate(JsonElement value)
    {
        switch (Type)
        {
            case PluginSettingType.Text:
                PluginManifest.Text(value, 256, allowEmpty: true);
                break;
            case PluginSettingType.Boolean:
                PluginManifest.Boolean(value);
                break;
            case PluginSettingType.Integer:
                PluginManifest.Integer(value, Min, Max);
                break;
            default:
                throw new InvalidDataException("Use the secret input for this setting.");
        }
    }
}

public sealed class PluginManifest
{
    internal const int MaxBytes = 16384;
    internal static readonly UTF8Encoding Utf8 = new(false, true);
    static readonly Regex IdPattern = new(@"\A[a-z][a-z0-9-]{0,31}\z", RegexOptions.CultureInvariant);
    static readonly Regex KeyPattern = new(@"\A[a-z][a-z0-9_]{0,31}\z", RegexOptions.CultureInvariant);
    static readonly Regex DeviceName = new(@"\A(?:con|prn|aux|nul|com[1-9]|lpt[1-9])\z", RegexOptions.CultureInvariant);
    static readonly Regex VersionPattern = new(@"\A(?:0|[1-9][0-9]{0,4})(?:\.(?:0|[1-9][0-9]{0,4})){2}\z",
        RegexOptions.CultureInvariant);
    static readonly Regex HostLabel = new(@"\A[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?\z", RegexOptions.CultureInvariant);

    public int Format => 1;
    public string Id { get; }
    public string Name { get; }
    public string Author { get; }
    public Version Version { get; }
    public PluginPermissions Permissions { get; }
    public IReadOnlyList<PluginSettingField> Settings { get; }
    public bool IsBuiltIn => Id is "agent-status" or "slow-pc";

    PluginManifest(string id, string name, string author, Version version,
        PluginPermissions permissions, List<PluginSettingField> settings)
    {
        Id = id;
        Name = name;
        Author = author;
        Version = version;
        Permissions = permissions;
        Settings = settings.AsReadOnly();
    }

    // Stands in for a manifest that cannot be read or trusted. It grants nothing.
    internal static PluginManifest Damaged(string id) => new(id, id, "", new Version(0, 0, 0), new(), []);

    public static PluginManifest Parse(ReadOnlyMemory<byte> bytes)
    {
        if (bytes.Length is < 1 or > MaxBytes)
            throw new InvalidDataException("The plugin manifest must be between 1 and 16384 bytes.");
        try
        {
            Utf8.GetCharCount(bytes.Span);
            using var json = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 5 });
            var fields = Object(json.RootElement, "format", "id", "name", "author", "version", "permissions", "settings");
            Integer(fields.GetValueOrDefault("format"), 1, 1);
            string id = Text(fields.GetValueOrDefault("id"), 32);
            RequireId(id);
            string versionText = Text(fields.GetValueOrDefault("version"), 17);
            if (!VersionPattern.IsMatch(versionText) ||
                versionText.Split('.').Any(part => !ushort.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out _)))
                throw new InvalidDataException("Use a plugin version such as 1.0.0.");
            var permissions = fields.TryGetValue("permissions", out var grants) ? ReadPermissions(grants) : new();
            var settings = fields.TryGetValue("settings", out var settingsJson) ? ReadSettings(settingsJson) : [];
            if (permissions.Hosts.Count == 0 && settings.Any(field => field.Type == PluginSettingType.Secret))
                throw new InvalidDataException("Secret settings require a web host.");
            return new PluginManifest(id, Text(fields.GetValueOrDefault("name"), 64),
                Text(fields.GetValueOrDefault("author"), 64), Version.Parse(versionText), permissions, settings);
        }
        catch (Exception ex) when (ex is JsonException or DecoderFallbackException or InvalidOperationException)
        {
            throw new InvalidDataException("The plugin manifest is not valid UTF-8 JSON.");
        }
    }

    public static bool IsValidId(string id) => IdPattern.IsMatch(id) && !DeviceName.IsMatch(id);
    public static bool IsValidKey(string key) => KeyPattern.IsMatch(key) && key is not ("constructor" or "prototype");
    public static bool IsValidHost(string host)
    {
        if (host.Length > 253 || IPAddress.TryParse(host, out _)) return false;
        var labels = host.Split('.');
        return labels.Length >= 2 && labels.All(HostLabel.IsMatch);
    }

    internal static void RequireId(string id)
    {
        if (!IsValidId(id)) throw new InvalidDataException("Invalid plugin ID.");
    }

    static PluginPermissions ReadPermissions(JsonElement value)
    {
        var fields = Object(value, "readings", "programs", "agents", "track", "wake", "hosts");
        var hosts = new HashSet<string>(StringComparer.Ordinal);
        if (fields.TryGetValue("hosts", out var list))
        {
            RequireArray(list, 8);
            foreach (var item in list.EnumerateArray())
            {
                var host = Text(item, 253);
                if (!IsValidHost(host) || !hosts.Add(host))
                    throw new InvalidDataException("Use distinct lowercase DNS names for plugin web hosts.");
            }
        }

        return new PluginPermissions
        {
            Readings = Flag("readings"), Programs = Flag("programs"), Agents = Flag("agents"),
            Track = Flag("track"), Wake = Flag("wake"), Hosts = hosts.ToFrozenSet(StringComparer.Ordinal)
        };
        bool Flag(string key) => fields.TryGetValue(key, out var item) && Boolean(item);
    }

    static List<PluginSettingField> ReadSettings(JsonElement list)
    {
        RequireArray(list, 16);
        var settings = new List<PluginSettingField>();
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in list.EnumerateArray())
        {
            var fields = Object(item, "key", "label", "type", "default", "min", "max");
            string key = Text(fields.GetValueOrDefault("key"), 32);
            if (!IsValidKey(key) || !keys.Add(key))
                throw new InvalidDataException("Use distinct valid plugin setting keys.");
            string label = Text(fields.GetValueOrDefault("label"), 64);
            string type = Text(fields.GetValueOrDefault("type"), 7);
            var defaultValue = fields.GetValueOrDefault("default");
            if (type != "integer" && (fields.ContainsKey("min") || fields.ContainsKey("max")))
                throw new InvalidDataException("Only integer settings can have a range.");
            var field = type switch
            {
                "text" => new PluginSettingField(key, label, PluginSettingType.Text,
                    Default(defaultValue, "")),
                "boolean" => new PluginSettingField(key, label, PluginSettingType.Boolean,
                    Default(defaultValue, false)),
                "integer" => new PluginSettingField(key, label, PluginSettingType.Integer,
                    Default(defaultValue, 0), Bound("min", -1000000), Bound("max", 1000000)),
                "secret" when !fields.ContainsKey("default") => new PluginSettingField(key, label,
                    PluginSettingType.Secret, default),
                _ => throw new InvalidDataException("Invalid plugin setting type or default.")
            };
            if (field.Type != PluginSettingType.Secret) field.Validate(field.Default);
            settings.Add(field);

            int Bound(string name, int fallback) => fields.TryGetValue(name, out var bound)
                ? Integer(bound, -1000000, 1000000) : fallback;
        }
        return settings;
    }

    static JsonElement Default<T>(JsonElement value, T fallback) => value.ValueKind == JsonValueKind.Undefined
        ? JsonSerializer.SerializeToElement(fallback) : value.Clone();

    static Dictionary<string, JsonElement> Object(JsonElement value, params string[] allowed)
    {
        var fields = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        if (value.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("Expected a plugin manifest object.");
        foreach (var field in value.EnumerateObject())
            if (!allowed.Contains(field.Name, StringComparer.Ordinal) || !fields.TryAdd(field.Name, field.Value))
                throw new InvalidDataException("Unknown or duplicate plugin manifest field.");
        return fields;
    }

    static void RequireArray(JsonElement value, int max)
    {
        if (value.ValueKind != JsonValueKind.Array || value.GetArrayLength() > max)
            throw new InvalidDataException("Invalid plugin manifest list.");
    }

    internal static int Integer(JsonElement value, int min, int max)
    {
        if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out int n) || n < min || n > max)
            throw new InvalidDataException("Plugin manifest integer is invalid or out of range.");
        return n;
    }

    internal static bool Boolean(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        _ => throw new InvalidDataException("Expected a plugin manifest boolean.")
    };

    internal static string Text(JsonElement value, int max, bool allowEmpty = false)
    {
        if (value.ValueKind != JsonValueKind.String)
            throw new InvalidDataException("Expected plugin manifest text.");
        return CheckText(value.GetString()!, max, allowEmpty);
    }

    internal static string CheckText(string text, int max, bool allowEmpty)
    {
        try
        {
            if ((allowEmpty || text.Length != 0) && Utf8.GetByteCount(text) <= max &&
                !text.Any(c => c < 32 || c is '\u007f' or '\u0085' or '\u2028' or '\u2029'))
                return text;
        }
        catch (EncoderFallbackException) { }
        throw new InvalidDataException("Plugin text is invalid or too long.");
    }
}
