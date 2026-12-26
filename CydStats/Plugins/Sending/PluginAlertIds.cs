using System.Security.Cryptography;

namespace CydStats;

// Gives every alert occurrence its wire id and slot. The display remembers dismissals by both.
internal sealed class PluginAlertIds
{
    const string AgentStatus = "agent-status";
    const int PluginSlots = 16; // Higher slots belong to agent sessions.
    readonly Dictionary<string, int> slots = [];
    readonly Dictionary<(string Plugin, string Key, long Since), string> ids = [];

    // Null when the agent session behind the alert has ended.
    public (string Id, int Slot)? Find(PluginAlert alert, IReadOnlyList<AgentState> sessions)
    {
        int slot;
        if (alert.Plugin == AgentStatus)
        {
            if (sessions.FirstOrDefault(session => Key(session) == alert.Key) is not { } session) return null;
            slot = session.Slot;
        }
        else if (!slots.TryGetValue(alert.Plugin, out slot))
        {
            slot = Enumerable.Range(0, PluginSlots).FirstOrDefault(free => !slots.ContainsValue(free), -1);
            if (slot < 0) return null;
            slots.Add(alert.Plugin, slot);
        }
        var occurrence = Occurrence(alert);
        if (!ids.TryGetValue(occurrence, out var id))
            ids[occurrence] = id = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));
        return (id, slot);
    }

    // Ended occurrences lose their id. A plugin keeps its slot until it is removed.
    public void Keep(IReadOnlyList<PluginAlert> alerts, IReadOnlyList<string> installed)
    {
        foreach (string plugin in slots.Keys.Except(installed).ToArray()) slots.Remove(plugin);
        var current = alerts.Select(Occurrence).ToHashSet();
        foreach (var old in ids.Keys.Where(x => x.Plugin != AgentStatus && !current.Contains(x)).ToArray()) ids.Remove(old);
    }

    // The script shows one agent alert at a time. Those of other sessions keep their id until the session moves on.
    public void KeepSessions(IReadOnlyList<AgentState> sessions)
    {
        foreach (var old in ids.Keys.Where(x => x.Plugin == AgentStatus && !sessions.Any(s => Key(s) == x.Key)).ToArray())
            ids.Remove(old);
    }

    // The time of an agent state is unique, so it stands for the session even when the alert was away for a while.
    static (string, string, long) Occurrence(PluginAlert alert) =>
        (alert.Plugin, alert.Key, alert.Plugin == AgentStatus ? 0 : alert.Since);

    static string Key(AgentState session) => session.Time.ToString(System.Globalization.CultureInfo.InvariantCulture);
}
