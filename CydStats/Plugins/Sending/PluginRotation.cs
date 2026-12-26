namespace CydStats;

// Walks through the pages in the configured order.
internal sealed class PluginRotation(int intervalMs)
{
    public int Interval { get; set; } = intervalMs;
    string? current;
    int index;
    long since;

    // Returns the index of the page to show, or -1 without pages. The winner of an alert keeps its page in front.
    public int Choose(IReadOnlyList<PluginPage> pages, string? winner, long now)
    {
        if (pages.Count == 0)
        {
            (current, index) = (null, 0);
            return -1;
        }
        int found = Find(pages, current);
        if (found >= 0) index = found;
        else
        {
            // The next page has moved into the place of the withdrawn one.
            index %= pages.Count;
            since = now;
        }
        int pinned = Find(pages, winner);
        // Time spent alone or behind an alert does not count, so the next page never follows at once.
        if (pinned >= 0 || pages.Count == 1) since = now;
        else if (now - since >= Interval)
        {
            index = (index + 1) % pages.Count;
            since = now;
        }
        current = pages[index].Id;
        return pinned >= 0 ? pinned : index;
    }

    static int Find(IReadOnlyList<PluginPage> pages, string? id)
    {
        for (int i = 0; i < pages.Count; i++)
            if (pages[i].Id == id) return i;
        return -1;
    }
}
