namespace CydStats;

public partial class MainWindow
{
    const string AgentStatusId = "agent-status";
    readonly AgentService? agents;
    bool? agentsOn;

    static AgentService CreateAgents() => new(Path.Combine(Store.Folder, "agent-token.bin"),
        ClaudeConnection.DefaultFolder, OpenCodeLink.DefaultFolder);

    async Task OpenPlugins()
    {
        await plugins.Open();
        if (plugins.Runner is { } runner) await BuiltInPlugins.InstallAsync(runner, Log);
    }

    void WatchAgents()
    {
        if (agents == null) return;
        agents.Changed += () => Dispatcher.InvokeAsync(() =>
        {
            if (closed) return;
            if (agents.Error != "") Log(agents.Error);
            foreach (var card in pluginCards.Values) card.ShowAgentError();
        });
    }

    // The receiver runs only while the plugin is on.
    void ShowAgents(IReadOnlyList<PluginStatus> list)
    {
        bool on = list.Any(plugin => plugin.Manifest.Id == AgentStatusId && plugin.Enabled);
        if (agents == null || quitting || on == agentsOn) return;
        agentsOn = on;
        FollowAgents();
    }

    void FollowAgents() => _ = agents?.SetEnabledAsync(agentsOn == true);
}