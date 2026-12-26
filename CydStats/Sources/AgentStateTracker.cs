namespace CydStats;

public sealed record AgentState(string Project, string Status, long Time, int Slot);

public sealed class AgentStateTracker(TimeProvider? clock = null)
{
    // Claude Code repeats an open request as a notification, which does not say whose request it is.
    internal const string Reminder = "reminder";
    const int Capacity = 64;

    readonly record struct Key(bool OpenCode, string Session);
    sealed record Entry(AgentState State, long Received, long? Revision, ClaudeSession? Claude = null);

    // What the main session does, kept apart from requests of its subagents.
    sealed class ClaudeSession
    {
        public string? Status;
        public long Time, Received;
        public readonly HashSet<string> Waiting = new(StringComparer.Ordinal);
    }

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

    internal bool Accept(string session, string project, string status, string? subagent, long? revision)
    {
        lock (gate)
        {
            long now = Now;
            if (revision > now + 60_000)
                return false;
            Expire(now);
            if (revision is null)
            {
                AcceptClaude(session, project, status, subagent, now);
                return true;
            }
            var key = new Key(true, session);
            active.TryGetValue(key, out var previous);
            history.TryGetValue(session, out var inactive);
            if (revision <= (previous?.Revision ?? inactive?.Value.Revision))
                return true;

            if (status == "clear" || subagent is not null && status is "finished" or "failed")
            {
                active.Remove(key);
                Remember(session, revision.Value);
                return true;
            }

            if (inactive is not null)
                Forget(session, inactive);
            if (previous?.State is { } state && state.Project == project && state.Status == status)
            {
                active[key] = previous with { Received = now, Revision = revision };
                return true;
            }

            int slot = previous?.State.Slot ?? TakeSlot();
            active[key] = new Entry(new AgentState(project, status, NextTime(now), slot), now, revision);
            return true;
        }
    }

    void AcceptClaude(string session, string project, string status, string? subagent, long now)
    {
        var key = new Key(false, session);
        active.TryGetValue(key, out var previous);
        if (subagent is null && status == "clear")
        {
            active.Remove(key);
            return;
        }

        var claude = previous?.Claude ?? new ClaudeSession();
        if (subagent is not null)
        {
            if (status is "needs_you" or Reminder)
            {
                if (claude.Waiting.Count < Capacity) claude.Waiting.Add(subagent);
            }
            else if (!claude.Waiting.Remove(subagent))
                return;
        }
        else if (status != Reminder || claude.Waiting.Count == 0)
        {
            if (status == Reminder) status = "needs_you";
            // A denied subagent request has no event of its own, so the end of the turn also ends it.
            if (status is "finished" or "failed") claude.Waiting.Clear();
            if (claude.Status != status) (claude.Status, claude.Time) = (status, NextTime(now));
            claude.Received = now;
        }

        var shown = claude.Waiting.Count > 0 ? "needs_you" : claude.Status;
        if (shown is null)
            active.Remove(key);
        else if (previous?.State.Status == shown)
            active[key] = previous with { Received = now };
        else
        {
            // Going back to the main session continues its old state, including the time a finished one has left.
            bool ended = shown is "finished" or "failed";
            int slot = previous?.State.Slot ?? TakeSlot();
            // The folder follows every cd of the agent. The first name stays, so the page does not jump between folders.
            active[key] = new Entry(new AgentState(previous?.State.Project ?? project, shown,
                shown == claude.Status ? claude.Time : NextTime(now), slot), ended ? claude.Received : now, null, claude);
        }
    }

    long NextTime(long now) => lastTime = Math.Max(now, lastTime + 1);

    internal void DropNativeNeedsYou()
    {
        lock (gate)
        {
            foreach (var key in active.Where(x => !x.Key.OpenCode && x.Value.State.Status == "needs_you")
                .Select(x => x.Key).ToArray())
                active.Remove(key);
        }
    }

    // Nobody listens from here on, so a request may be answered or a run may end unnoticed.
    internal void DropUnfinished()
    {
        lock (gate)
        {
            foreach (var key in active.Where(x => x.Value.State.Status is "needs_you" or "working").Select(x => x.Key).ToArray())
                Remove(key);
        }
    }

    void Expire(long now)
    {
        foreach (var item in active.Where(x => now - x.Value.Received >=
            (x.Value.State.Status is "finished" or "failed" ? 300_000 : 86_400_000)).ToArray())
            Remove(item.Key);
    }

    int TakeSlot()
    {
        if (active.Count == Capacity)
            Remove(active.MinBy(x => (x.Value.Received, x.Value.State.Time)).Key);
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
