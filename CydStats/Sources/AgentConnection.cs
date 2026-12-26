namespace CydStats;

public enum AgentLinkState { Missing, Off, Connected, Outdated, Problem }
public sealed record AgentLinkStatus(AgentLinkState State, string Message);

// A change that was only read so far. Apply writes it and returns the path of the backup, if it made one.
internal sealed record AgentEdit(string File, bool HasChanges, Func<string?> Apply);

// One coding tool that can report to CYD Stats. Every call reads the tool's file again.
internal abstract class AgentConnection(string folder)
{
    public abstract string Name { get; }
    protected string Folder => folder;

    // What Connect adds, for the question. It never contains the key.
    public abstract IReadOnlyList<string> Added(string address);
    public abstract IReadOnlyList<string> Sent { get; }
    // What Connect says about the backup when the file does not exist yet.
    public virtual string NoFile => "There is no such file yet, so there is nothing to back up.";
    // What Connect warns about, besides the key.
    public virtual IReadOnlyList<string> Risks => [];
    // Whether Disconnect removes the whole file instead of editing it.
    public virtual bool OwnFile => false;
    protected abstract AgentEdit Connect(string address, string token);
    protected abstract AgentEdit Disconnect();

    public AgentEdit PreviewConnect(string address, string token)
    {
        RequireFolder();
        return Connect(address, token);
    }

    public AgentEdit PreviewDisconnect()
    {
        RequireFolder();
        return Disconnect();
    }

    public AgentLinkStatus Status(string address, string token)
    {
        try
        {
            if (!Directory.Exists(folder)) return new(AgentLinkState.Missing, NotFound);
            if (!Connect(address, token).HasChanges) return new(AgentLinkState.Connected, "Connected");
            return Disconnect().HasChanges
                ? new(AgentLinkState.Outdated, "The connection is out of date. Choose Reconnect to repair it.")
                : new(AgentLinkState.Off, "Not connected");
        }
        catch (Exception ex) { return new(AgentLinkState.Problem, ex.Message); }
    }

    // Also true when the file cannot be read, because it may still hold the key.
    public bool MayHoldKey
    {
        get
        {
            if (!Directory.Exists(folder)) return false;
            try { return Disconnect().HasChanges; }
            catch (Exception) { return true; }
        }
    }

    string NotFound => $"{Name} was not found. Start it once on this PC and try again. Expected folder: {folder}";

    void RequireFolder()
    {
        if (!Directory.Exists(folder)) throw new DirectoryNotFoundException(NotFound);
    }
}

internal sealed class ClaudeConnection(string folder) : AgentConnection(folder)
{
    static readonly string[] Events =
    [
        "PermissionRequest", "Notification", "UserPromptSubmit", "Stop", "StopFailure",
        "PostToolUse", "PostToolUseFailure", "Interrupt", "SessionEnd"
    ];

    // Claude Code moves its folder when this variable is set.
    public static string DefaultFolder => Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR") is { Length: > 0 } custom
        ? custom : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude");

    public override string Name => "Claude Code";
    public override string NoFile =>
        "There is no such file yet, so the backup in the same folder only contains empty settings: {}";
    string SettingsPath => Path.Combine(Folder, "settings.json");

    public override IReadOnlyList<string> Added(string address) =>
    [
        "One HTTP hook for each of these events: " + string.Join(", ", Events),
        $"Each hook sends its event to {address} with a private key and waits at most 2 seconds. Without an answer Claude Code continues",
        "Notification is limited to requests that wait for you: " + ClaudeHooks.WaitingNotifications.Replace("|", ", "),
        "Your other settings and hooks stay as they are"
    ];

    public override IReadOnlyList<string> Sent =>
        ["Claude Code sends each whole event to this address on this PC. It can include prompts and tool contents.",
            "CYD Stats keeps only the project folder name and status, with session numbers and times to tell them apart. " +
            "It drops the rest at once and never answers a request for you."];

    // An HTTP hook can answer with a decision: https://code.claude.com/docs/en/hooks
    public override IReadOnlyList<string> Risks =>
        ["While CYD Stats is closed or Agent status is off, another program on this PC could use this address instead. " +
            "It would receive these events, and Claude Code can act on its answer, for example allow a permission request. " +
            "Choose Disconnect when you do not use this. Do not connect on a PC you share."];

    protected override AgentEdit Connect(string address, string token) =>
        Wrap(ClaudeHooks.PreviewConnect(SettingsPath, address, token, Events));
    protected override AgentEdit Disconnect() => Wrap(ClaudeHooks.PreviewDisconnect(SettingsPath, Events));
    static AgentEdit Wrap(ClaudeHooks.Edit edit) => new(edit.SettingsPath, edit.HasChanges, edit.Apply);
}

internal sealed class OpenCodeLink(string folder) : AgentConnection(folder)
{
    // OpenCode uses the XDG folders on Windows too.
    public static string DefaultFolder => Path.Combine(
        Environment.GetEnvironmentVariable("XDG_CONFIG_HOME") is { Length: > 0 } custom ? custom
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config"), "opencode");

    public override string Name => "OpenCode";
    public override bool OwnFile => true;

    public override IReadOnlyList<string> Added(string address) =>
    [
        "This one file, a small OpenCode plugin made by CYD Stats, with a private key",
        $"It listens for permission requests, forms and the start and end of a run, and reports to {address}",
        "Your OpenCode settings and other plugins stay as they are"
    ];

    public override IReadOnlyList<string> Sent =>
        ["The project folder name, session number, status and time. Prompts and code are never sent."];

    // The adapter has the address built in.
    protected override AgentEdit Connect(string address, string token) =>
        Wrap(OpenCodeConnection.PreviewConnect(Folder, token, BuiltInPlugins.OpenCodeAdapter()));
    protected override AgentEdit Disconnect() => Wrap(OpenCodeConnection.PreviewDisconnect(Folder));
    static AgentEdit Wrap(OpenCodeConnection.Edit edit) => new(edit.PluginPath, edit.HasChanges, edit.Apply);
}