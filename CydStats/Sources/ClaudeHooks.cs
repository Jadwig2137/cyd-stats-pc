using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;

namespace CydStats;

public static class ClaudeHooks
{
    const string Marker = "X-CYD-Stats-Hook";
    // Other notifications, such as the idle reminder after a finished turn, do not wait for an answer.
    internal const string WaitingNotifications = "permission_prompt|elicitation_dialog|elicitation_url_dialog|agent_needs_input";
    static readonly UTF8Encoding StrictUtf8 = new(false, true);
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
        CheckPath(path);
        var original = Read(path);
        var settings = Parse(original, selected);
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
                if (groups is null || !Update(groups, handler, name == "Notification" ? WaitingNotifications : null))
                    continue;
                changed.Add(name);
                if (handler is null && groups.Count == 0)
                    hooks.Remove(name);
            }
        }

        if (handler is null && changed.Count > 0 && hooks!.Count == 0)
            settings.Remove("hooks");

        if (changed.Count == 0)
            return new Edit(path, "No Claude Code hooks need to change.", original, null);
        var summary = handler is null
            ? $"Remove CYD Stats HTTP hooks: {string.Join(", ", changed)}."
            : $"Set CYD Stats HTTP hooks to {address}: {string.Join(", ", changed)}.";
        return new Edit(path, summary, original, Encoding.UTF8.GetBytes(settings.ToJsonString(Indented) + "\n"));
    }

    static void CheckPath(string path) => LinkedPath.Refuse(Path.GetDirectoryName(path)!, path,
        "The Claude Code settings file or its folder is a symbolic link or junction. CYD Stats does not change linked settings.");

    static bool Update(JsonArray groups, JsonObject? handler, string? matcher)
    {
        // A group the user extended with other fields is not ours to remove.
        bool Own(JsonObject group) => matcher is null ? group.Count == 1
            : group.Count == 2 && Text(group["matcher"]) == matcher;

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
                    !headers.Any(header => header.Key.Equals(Marker, StringComparison.OrdinalIgnoreCase) &&
                        Text(header.Value) == "1"))
                    continue;

                if (!kept && handler is not null && Own(group) && JsonNode.DeepEquals(existing, handler))
                    kept = true;
                else
                {
                    handlers.RemoveAt(j--);
                    removed = changed = true;
                }
            }
            if (removed && handlers.Count == 0 && (group.Count == 1 || Own(group)))
                groups.RemoveAt(i--);
        }

        if (handler is null || kept)
            return changed;
        var added = new JsonObject();
        if (matcher is not null)
            added["matcher"] = matcher;
        added["hooks"] = new JsonArray(handler.DeepClone());
        groups.Add(added);
        return true;
    }

    static JsonObject Parse(byte[]? original, string[] selected)
    {
        if (original is null)
            return new JsonObject();
        try
        {
            ReadOnlyMemory<byte> json = original;
            if (json.Span.StartsWith(Encoding.UTF8.Preamble))
                json = json[Encoding.UTF8.Preamble.Length..];
            StrictUtf8.GetCharCount(json.Span);
            var settings = JsonNode.Parse(json.Span,
                documentOptions: new JsonDocumentOptions { AllowDuplicateProperties = false }) as JsonObject
                ?? throw new InvalidDataException("Claude Code settings must be a JSON object.");
            if (!settings.ContainsKey("hooks"))
                return settings;
            if (settings["hooks"] is not JsonObject hooks)
                throw new InvalidDataException("Claude Code hooks must be a JSON object.");
            // Only check the containers we edit. Other hook data belongs to Claude Code.
            foreach (var name in selected)
            {
                if (!hooks.TryGetPropertyValue(name, out var entry))
                    continue;
                if (entry is not JsonArray groups ||
                    groups.Any(item => item is not JsonObject group ||
                        group["hooks"] is not JsonArray handlers ||
                        handlers.Any(h => h is not JsonObject)))
                    throw new InvalidDataException("A Claude Code hook has an invalid structure.");
            }
            return settings;
        }
        catch (JsonException)
        {
            throw new InvalidDataException("Claude Code settings contain invalid JSON.");
        }
        catch (DecoderFallbackException)
        {
            throw new InvalidDataException("Claude Code settings must use valid UTF-8.");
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

            var key = OperatingSystem.IsWindows() ? SettingsPath.ToUpperInvariant() : SettingsPath;
            using var saveLock = new Mutex(false, "CydStats.ClaudeHooks." +
                Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key))));
            try
            {
                if (!saveLock.WaitOne(TimeSpan.FromSeconds(5)))
                    throw new IOException("Claude Code settings are being edited. Try again.");
            }
            catch (AbandonedMutexException) { } // The lock was acquired after a previous edit stopped.
            try
            {
                return Save(replacement);
            }
            finally { saveLock.ReleaseMutex(); }
        }

        string Save(byte[] content)
        {
            CheckPath(SettingsPath);
            var directory = Path.GetDirectoryName(SettingsPath)!;
            var namePrefix = Path.GetFileName(SettingsPath) + ".cydstats-";
            Directory.CreateDirectory(directory);
            var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            foreach (var abandoned in Directory.EnumerateFiles(directory, "*.tmp"))
            {
                var name = Path.GetFileName(abandoned);
                if (name.Length == namePrefix.Length + 36 && name.StartsWith(namePrefix, comparison) &&
                    name.EndsWith(".tmp", comparison) &&
                    Guid.TryParseExact(name.AsSpan(namePrefix.Length, 32), "N", out _))
                    File.Delete(abandoned);
            }

            var prefix = Path.Combine(directory, namePrefix + Guid.NewGuid().ToString("N"));
            var backup = prefix + ".bak";
            var staged = prefix + ".tmp";
            try
            {
                WriteNew(staged, content);
                var current = Read(SettingsPath);
                if ((current is null) != (original is null) || !current.AsSpan().SequenceEqual(original))
                    throw new IOException("Claude Code settings changed. Preview the changes again.");
                if (original is not null)
                    File.Replace(staged, SettingsPath, backup);
                else
                {
                    // A missing file has no original bytes; an empty object restores the default settings.
                    WriteNew(backup, "{}\n"u8);
                    File.Move(staged, SettingsPath);
                }
                return backup;
            }
            finally { File.Delete(staged); }
        }

        static void WriteNew(string path, ReadOnlySpan<byte> content)
        {
            using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
            file.Write(content);
            file.Flush(flushToDisk: true);
        }
    }
}
