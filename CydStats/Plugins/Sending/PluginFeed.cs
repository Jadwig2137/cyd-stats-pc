namespace CydStats;

// Chooses the page and the alert for the display and builds the message.
// Show runs on the runner's thread and Current on the sender loop.
internal sealed class PluginFeed(int rotationSeconds, Action alertsChanged, Func<IReadOnlyList<AgentState>> sessions)
{
    const int Limit = 4096;
    readonly Lock gate = new();
    readonly PluginRotation rotation = new(rotationSeconds * 1000);
    readonly PluginAlertIds ids = new();
    PluginSnapshot snapshot = new([], []);
    (PluginPage? Page, int Position, int Count, PluginAlert? Alert, string? Id, int Slot) shown;
    byte[] message = Build(null, null);

    public void Show(PluginSnapshot next, IReadOnlyList<string> installed)
    {
        bool changed;
        lock (gate)
        {
            changed = !next.Alerts.SequenceEqual(snapshot.Alerts);
            snapshot = next;
            ids.Keep(next.Alerts, installed);
        }
        if (changed) alertsChanged();
    }

    public int RotationSeconds
    {
        set { lock (gate) rotation.Interval = value * 1000; }
    }

    // Returns the same array while nothing changes.
    public byte[] Current(long now)
    {
        var active = sessions();
        lock (gate)
        {
            ids.KeepSessions(active);
            var winner = snapshot.Alerts
                .Select(alert => (Alert: alert, Address: ids.Find(alert, active)))
                .Where(x => x.Address != null)
                .OrderBy(x => x.Alert.Level switch { "needs_you" => 0, "slow" => 1, _ => 2 })
                .ThenByDescending(x => x.Alert.Since) // The sort is stable, so the configured order decides ties.
                .FirstOrDefault();
            int index = rotation.Choose(snapshot.Pages, winner.Alert?.Plugin, now);
            var page = index < 0 ? null : snapshot.Pages[index];
            var next = (page, index + 1, snapshot.Pages.Count, winner.Alert, winner.Address?.Id, winner.Address?.Slot ?? 0);
            if (next == shown) return message;
            message = Build(page?.Wire(index + 1, snapshot.Pages.Count),
                winner.Address is { } address ? winner.Alert!.Wire(address.Id, address.Slot) : null);
            shown = next;
            return message;
        }
    }

    static byte[] Build(JsonElement? page, JsonElement? alert)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new { version = 2, page, alert }, PluginDisplay.Json);
        return bytes.Length <= Limit ? bytes : throw new InvalidDataException("The plugin message is too long.");
    }
}
