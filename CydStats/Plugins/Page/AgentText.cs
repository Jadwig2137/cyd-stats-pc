namespace CydStats;

// What the app says before and after it changes a file of a coding tool.
internal static class AgentText
{
    public static PluginPrompt Connect(AgentConnection tool, AgentEdit edit, string address, bool exists) =>
        new($"Connect {tool.Name}?", "Connect",
        [
            new(exists ? "This file is changed" : "This file is created", [edit.File]),
            new("What is added", tool.Added(address)),
            new("What is sent", tool.Sent),
            new("Backup and undo",
            [
                exists ? "The current file is first copied to a backup in the same folder."
                    : tool.NoFile,
                "To undo, choose Disconnect here. It removes only what CYD Stats added."
            ])
        ],
        ["The file will contain a private key for this PC. Do not share it or its backups, and do not add them to a repository.",
            .. tool.Risks]);

    public static PluginPrompt Disconnect(AgentConnection tool, AgentEdit edit) =>
        new($"Disconnect {tool.Name}?", "Disconnect",
        [
            new(tool.OwnFile ? "This file is removed" : "This file is changed", [edit.File]),
            new("What is removed", [tool.OwnFile ? "Only this file, which CYD Stats added. Everything else stays."
                : "Only what CYD Stats added. Everything else stays."]),
            new("Backup and undo",
            [
                tool.OwnFile ? $"The file is moved to a backup in the same folder, named {Path.GetFileName(edit.File)}.cydstats-<random>.bak."
                    : "The current file is first copied to a backup in the same folder.",
                "The backup contains the old key. Once neither tool is connected, CYD Stats makes a new key and the old one stops working.",
                "To undo, choose Connect here."
            ])
        ], []);

    public static string Done(AgentConnection tool, AgentEdit edit, string? backup, bool connected) =>
        $"{(connected ? "Connected" : "Disconnected")} {tool.Name}. {(!connected && tool.OwnFile ? "Removed" : "Changed")} {edit.File}. " +
        (backup == null ? "" : $"The backup is {backup}. ") +
        (connected ? "Restart open sessions if they do not report. To undo, choose Disconnect." : "To undo, choose Connect.");
}