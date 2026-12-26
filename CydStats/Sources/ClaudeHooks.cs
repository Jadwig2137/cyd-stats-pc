using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace CydStats;

public static class ClaudeHooks
{
    const string Marker = "X-CYD-Stats-Hook";
    static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };
    static readonly HashSet<string> SupportedEvents = new(StringComparer.Ordinal)
    {
        "PermissionRequest", "Notification", "UserPromptSubmit", "Stop", "StopFailure",
        "PostToolUse", "PostToolUseFailure", "Interrupt", "SessionEnd"
    };

    public static Edit PreviewConnect(string settingsPath, string address, string token, IEnumerable<string> events)
    {
        if (!Uri.TryCreate(address, UriKind.Absolute, out var url) || url.Port is < 1 or > 65535 ||
            !(address == $"http://127.0.0.1:{url.Port}/agent" || address == "http://127.0.0.1/agent"))
            throw new ArgumentException("Enter an HTTP address on 127.0.0.1 with the /agent path.", nameof(address));
        if (token.Length != 64 || token.Any(c => c is not (>= '0' and <= '9' or >= 'a' and <= 'f')))
            throw new ArgumentException("The agent token must contain 64 lowercase hex characters.", nameof(token));
        return Preview(settingsPath, events, new JsonObject
        {
            ["type"] = "http",
            ["url"] = address,
            ["timeout"] = 2,
            ["onFailure"] = "continue",
            ["headers"] = new JsonObject { ["Authorization"] = $"Bearer {token}", [Marker] = "1" }
        }, address);
    }

    public static Edit PreviewDisconnect(string settingsPath, IEnumerable<string> events) =>
        Preview(settingsPath, events, null, null);

    static Edit Preview(string settingsPath, IEnumerable<string> events, JsonObject? handler, string? address)
    {
        var selected = events.Distinct(StringComparer.Ordinal).ToArray();
        if (selected.Length == 0 || selected.Any(name => !SupportedEvents.Contains(name)))
            throw new ArgumentException("Select supported Claude Code events.", nameof(events));

        var path = Path.GetFullPath(settingsPath);
        var original = Read(path);
        var settings = Parse(original);
        var hooks = (JsonObject?)settings["hooks"];
        if (hooks is null && handler is not null)
            settings["hooks"] = hooks = new JsonObject();

        List<string> changed = [];
        if (hooks is not null)
        {
            foreach (var name in selected)
            {
                var groups = (JsonArray?)hooks[name];
                if (groups is null && handler is not null)
                    hooks[name] = groups = new JsonArray();
                if (groups is not null && Update(groups, handler))
                    changed.Add(name);
            }
        }

        if (changed.Count == 0)
            return new Edit(path, "No Claude Code hooks need to change.", original, null);
        var summary = handler is null
            ? $"Remove CYD Stats HTTP hooks: {string.Join(", ", changed)}."
            : $"Set CYD Stats HTTP hooks to {address}: {string.Join(", ", changed)}.";
        return new Edit(path, summary, original, Encoding.UTF8.GetBytes(settings.ToJsonString(Indented) + "\n"));
    }

    static bool Update(JsonArray groups, JsonObject? handler)
    {
        var kept = false;
        var changed = false;
        for (var i = 0; i < groups.Count; i++)
        {
            var group = (JsonObject)groups[i]!;
            var handlers = (JsonArray)group["hooks"]!;
            var removed = false;
            for (var j = 0; j < handlers.Count; j++)
            {
                var existing = (JsonObject)handlers[j]!;
                if (Text(existing["type"]) != "http" || existing["headers"] is not JsonObject headers ||
                    Text(headers[Marker]) != "1")
                    continue;

                if (!kept && handler is not null && group.Count == 1 && JsonNode.DeepEquals(existing, handler))
                    kept = true;
                else
                {
                    handlers.RemoveAt(j--);
                    removed = changed = true;
                }
            }
            if (removed && handlers.Count == 0 && group.Count == 1)
                groups.RemoveAt(i--);
        }

        if (handler is null || kept)
            return changed;
        groups.Add(new JsonObject { ["hooks"] = new JsonArray(handler.DeepClone()) });
        return true;
    }

    static JsonObject Parse(byte[]? original)
    {
        if (original is null)
            return new JsonObject();
        try
        {
            ReadOnlyMemory<byte> json = original;
            if (json.Span.StartsWith(Encoding.UTF8.Preamble))
                json = json[Encoding.UTF8.Preamble.Length..];
            var settings = JsonNode.Parse(json.Span,
                documentOptions: new JsonDocumentOptions { AllowDuplicateProperties = false }) as JsonObject
                ?? throw new InvalidDataException("Claude Code settings must be a JSON object.");
            if (!settings.ContainsKey("hooks"))
                return settings;
            if (settings["hooks"] is not JsonObject hooks)
                throw new InvalidDataException("Claude Code hooks must be a JSON object.");
            foreach (var entry in hooks)
            {
                if (entry.Value is not JsonArray groups ||
                    groups.Any(item => item is not JsonObject group ||
                        group.ContainsKey("matcher") && Text(group["matcher"]) is null ||
                        group["hooks"] is not JsonArray handlers ||
                        handlers.Any(h => h is not JsonObject hook || string.IsNullOrEmpty(Text(hook["type"])))))
                    throw new InvalidDataException("A Claude Code hook has an invalid structure.");
            }
            return settings;
        }
        catch (JsonException)
        {
            throw new InvalidDataException("Claude Code settings contain invalid JSON.");
        }
    }

    static string? Text(JsonNode? node) =>
        node is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    static byte[]? Read(string path)
    {
        try { return File.ReadAllBytes(path); }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }

    public sealed class Edit
    {
        static readonly object SaveLock = new();
        public string SettingsPath { get; }
        public string Summary { get; }
        public bool HasChanges => replacement is not null;
        readonly byte[]? original;
        readonly byte[]? replacement;

        internal Edit(string path, string summary, byte[]? original, byte[]? replacement)
        {
            SettingsPath = path;
            Summary = summary;
            this.original = original;
            this.replacement = replacement;
        }

        // Call only after the user approves the preview.
        public string? Apply()
        {
            if (replacement is null)
                return null;

            var prefix = $"{SettingsPath}.cydstats-{Guid.NewGuid():N}";
            var backup = prefix + ".bak";
            var staged = prefix + ".tmp";
            Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath)!);
            try
            {
                using (var file = new FileStream(staged, FileMode.CreateNew, FileAccess.Write))
                {
                    file.Write(replacement);
                    file.Flush(flushToDisk: true);
                }
                lock (SaveLock)
                {
                    var current = Read(SettingsPath);
                    if ((current is null) != (original is null) || !current.AsSpan().SequenceEqual(original))
                        throw new IOException("Claude Code settings changed. Preview the changes again.");
                    if (original is not null)
                        File.Replace(staged, SettingsPath, backup);
                    else
                    {
                        // A missing file has no original bytes; an empty object restores the default settings.
                        using (var file = new FileStream(backup, FileMode.CreateNew, FileAccess.Write))
                        {
                            file.Write("{}\n"u8);
                            file.Flush(flushToDisk: true);
                        }
                        File.Move(staged, SettingsPath);
                    }
                }
                return backup;
            }
            finally { File.Delete(staged); }
        }
    }
}
