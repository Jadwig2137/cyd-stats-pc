namespace CydStats;

public sealed record AgentState(string Project, string Status, long Time, int Slot);

public sealed class AgentStateTracker(TimeProvider? clock = null)
{
    const int Capacity = 64;

    readonly record struct Key(bool OpenCode, string Session);
    sealed record Entry(AgentState State, long Received, long? Revision);

    readonly object gate = new();
    readonly Dictionary<Key, Entry> active = [];
    readonly Dictionary<string, LinkedListNode<(string Session, long Revision)>> history = new(StringComparer.Ordinal);
    readonly LinkedList<(string Session, long Revision)> historyOrder = new();
    readonly TimeProvider time = clock ?? TimeProvider.System;
    long lastTime = -1;

    public IReadOnlyList<AgentState> Snapshot()
    {
        lock (gate)
        {
            Expire(Now);
            return active.Values.Select(x => x.State)
                .OrderBy(x => x.Status switch { "needs_you" => 0, "working" => 2, _ => 1 })
                .ThenByDescending(x => x.Time)
                .ThenBy(x => x.Project, StringComparer.Ordinal)
                .DistinctBy(x => x.Project, StringComparer.OrdinalIgnoreCase)
                .Take(16).ToArray();
        }
    }

    public IReadOnlyList<AgentState> Active()
    {
        lock (gate)
        {
            Expire(Now);
            return active.Values.Select(x => x.State).ToArray();
        }
    }

    long Now => time.GetUtcNow().ToUnixTimeMilliseconds();

    internal bool Accept(string session, string project, string status, bool subagent, long? revision)
    {
        lock (gate)
        {
            long now = Now;
            if (revision > now + 60_000)
                return false;
            Expire(now);
            var key = new Key(revision.HasValue, session);
            active.TryGetValue(key, out var previous);
            history.TryGetValue(session, out var inactive);
            if (key.OpenCode && revision <= (previous?.Revision ?? inactive?.Value.Revision))
                return true;

            if (status == "clear" || (subagent && status is "finished" or "failed"))
            {
                active.Remove(key);
                if (revision is long cleared)
                    Remember(session, cleared);
                return true;
            }

            if (key.OpenCode && inactive is not null)
                Forget(session, inactive);
            if (previous?.State is { } state && state.Project == project && state.Status == status)
            {
                active[key] = previous with { Received = now, Revision = revision };
                return true;
            }

            if (active.Count == Capacity && previous is null)
                Remove(active.MinBy(x => (x.Value.Received, x.Value.State.Time)).Key);

            int slot = previous?.State.Slot ?? FirstFreeSlot();
            lastTime = Math.Max(now, lastTime + 1);
            active[key] = new Entry(new AgentState(project, status, lastTime, slot), now, revision);
            return true;
        }
    }

    internal void DropNativeNeedsYou()
    {
        lock (gate)
        {
            foreach (var key in active.Where(x => !x.Key.OpenCode && x.Value.State.Status == "needs_you")
                .Select(x => x.Key).ToArray())
                active.Remove(key);
        }
    }

    void Expire(long now)
    {
        foreach (var item in active.Where(x => now - x.Value.Received >=
            (x.Value.State.Status is "finished" or "failed" ? 300_000 : 86_400_000)).ToArray())
            Remove(item.Key);
    }

    int FirstFreeSlot()
    {
        var used = active.Values.Select(x => x.State.Slot).ToHashSet();
        return Enumerable.Range(16, Capacity).First(slot => !used.Contains(slot));
    }

    void Remove(Key key)
    {
        if (active.Remove(key, out var item) && item.Revision is long revision)
            Remember(key.Session, revision);
    }

    void Remember(string session, long revision)
    {
        if (history.TryGetValue(session, out var old))
            Forget(session, old);
        history.Add(session, historyOrder.AddLast((session, revision)));
        if (historyOrder.Count > Capacity)
            Forget(historyOrder.First!.Value.Session, historyOrder.First);
    }

    void Forget(string session, LinkedListNode<(string Session, long Revision)> node)
    {
        history.Remove(session);
        historyOrder.Remove(node);
    }
}
