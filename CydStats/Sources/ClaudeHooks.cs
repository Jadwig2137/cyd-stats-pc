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
                    !headers.Any(header => header.Key.Equals(Marker, StringComparison.OrdinalIgnoreCase) &&
                        Text(header.Value) == "1"))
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
            StrictUtf8.GetCharCount(json.Span);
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
                        handlers.Any(h => h is not JsonObject hook || !ValidHandler(hook))))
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

    static bool ValidHandler(JsonObject hook)
    {
        if (hook.ContainsKey("if") && Text(hook["if"]) is null ||
            hook.ContainsKey("statusMessage") && Text(hook["statusMessage"]) is null ||
            !OptionalBoolean(hook, "once") ||
            hook.ContainsKey("timeout") && (hook["timeout"] is not JsonValue timeout ||
                !timeout.TryGetValue<double>(out var seconds) || !double.IsFinite(seconds) || seconds <= 0))
            return false;

        return Text(hook["type"]) switch
        {
            "http" => Uri.TryCreate(Text(hook["url"]), UriKind.Absolute, out var url) &&
                url.Scheme is "http" or "https" &&
                (!hook.ContainsKey("headers") || hook["headers"] is JsonObject headers &&
                    headers.All(h => ValidHeader(h.Key, Text(h.Value)))) &&
                OptionalStrings(hook, "allowedEnvVars") && ValidFailureMode(hook),
            "command" => !string.IsNullOrWhiteSpace(Text(hook["command"])) &&
                OptionalStrings(hook, "args") && OptionalBoolean(hook, "async") &&
                OptionalBoolean(hook, "asyncRewake") && ValidFailureMode(hook) &&
                (!hook.ContainsKey("shell") || Text(hook["shell"]) is "bash" or "powershell"),
            "mcp_tool" => !string.IsNullOrWhiteSpace(Text(hook["server"])) &&
                !string.IsNullOrWhiteSpace(Text(hook["tool"])) &&
                (!hook.ContainsKey("input") || hook["input"] is JsonObject) && ValidFailureMode(hook),
            "prompt" or "agent" => Text(hook["prompt"]) is not null &&
                (!hook.ContainsKey("model") || Text(hook["model"]) is not null) &&
                (Text(hook["type"]) != "prompt" || OptionalBoolean(hook, "continueOnBlock")),
            _ => false
        };
    }

    static bool ValidHeader(string name, string? value) =>
        name.Length > 0 && name.All(c => char.IsAsciiLetterOrDigit(c) || "!#$%&'*+-.^_`|~".Contains(c)) &&
        value is not null && value.All(c => c is '\t' or (>= ' ' and <= '~') or (>= '\u0080' and <= '\u00ff'));

    static bool OptionalStrings(JsonObject hook, string name) =>
        !hook.ContainsKey(name) || hook[name] is JsonArray values && values.All(v => Text(v) is not null);

    static bool OptionalBoolean(JsonObject hook, string name) =>
        !hook.ContainsKey(name) || hook[name] is JsonValue value && value.TryGetValue<bool>(out _);

    static bool ValidFailureMode(JsonObject hook) =>
        !hook.ContainsKey("onFailure") || Text(hook["onFailure"]) is "continue" or "block";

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
