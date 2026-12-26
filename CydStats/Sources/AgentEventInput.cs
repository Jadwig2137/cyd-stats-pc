using System.Text;
using System.Text.Json;

namespace CydStats;

internal sealed record AgentEventInput(string Session, string Project, string Status, bool Subagent, long? Revision)
{
    static readonly UTF8Encoding StrictUtf8 = new(false, true);

    // Unknown or incomplete native hook events are successful no-ops.
    internal static AgentEventInput? Parse(ReadOnlyMemory<byte> body)
    {
        StrictUtf8.GetCharCount(body.Span);
        using var document = JsonDocument.Parse(body, new JsonDocumentOptions { MaxDepth = 32 });
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
            throw new JsonException();
        return root.TryGetProperty("hook_event_name", out _) ? Native(root) : OpenCode(root);
    }

    static AgentEventInput OpenCode(JsonElement root)
    {
        var status = Text(root, "status", 16);
        var session = Text(root, "session", 128);
        var project = Text(root, "project", 96);
        bool subagent = false;
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var property in root.EnumerateObject())
        {
            if (!keys.Add(property.Name) || property.Name is not ("status" or "session" or "project" or "subagent" or "revision"))
                throw new JsonException();
        }
        if (root.TryGetProperty("subagent", out var flag))
            subagent = flag.ValueKind switch
            {
                JsonValueKind.True => true,
                JsonValueKind.False => false,
                _ => throw new JsonException()
            };
        if (session is null || !Basename(project) ||
            status is not ("working" or "needs_you" or "finished" or "failed" or "clear") ||
            !root.TryGetProperty("revision", out var value) || value.ValueKind != JsonValueKind.Number ||
            !value.TryGetInt64(out long revision) || revision is < 0 or > 9_007_199_254_740_991)
            throw new JsonException();
        return new AgentEventInput(session, project!, status, subagent, revision);
    }

    static AgentEventInput? Native(JsonElement root)
    {
        var status = Text(root, "hook_event_name", 64) switch
        {
            "PermissionRequest" or "Notification" => "needs_you",
            "UserPromptSubmit" => "working",
            "Stop" => "finished",
            "StopFailure" => "failed",
            "PostToolUse" or "PostToolUseFailure" or "Interrupt" or "SessionEnd" => "clear",
            _ => null
        };
        var session = Text(root, "session_id", 128);
        var cwd = Text(root, "cwd", 4096)?.TrimEnd('/', '\\');
        var project = cwd is null ? null : cwd[(cwd.LastIndexOfAny(['/', '\\']) + 1)..];
        if (status is null || session is null || !Basename(project) ||
            project is { Length: 2 } && project[1] == ':' && char.IsAsciiLetter(project[0]))
            return null;
        bool subagent = root.TryGetProperty("agent_id", out var agent) &&
            agent.ValueKind == JsonValueKind.String && agent.GetString() is { Length: > 0 };
        return new AgentEventInput(session, project!, status, subagent, null);
    }

    static bool Basename(string? text) => text is not (null or "" or "." or "..") &&
        !text.Contains('/') && !text.Contains('\\') && Encoding.UTF8.GetByteCount(text) <= 96;

    static string? Text(JsonElement root, string name, int maximum)
    {
        if (!root.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.String)
            return null;
        var text = value.GetString();
        return text is { Length: > 0 } && !text.Any(c => c < ' ' || c == '\x7f') &&
            Encoding.UTF8.GetByteCount(text) <= maximum ? text : null;
    }
}
