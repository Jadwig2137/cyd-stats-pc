namespace CydStats;

// A rejected cover is retried after 5 s, doubling to 60 s; another cover is tried at once.
public sealed class ArtworkRetry
{
    string? failed;
    long delay, next;

    public bool Ready(string id, long now) => id != failed || now >= next;

    public void Failed(string id, long now)
    {
        delay = id == failed ? Math.Min(delay * 2, 60000) : 5000;
        failed = id;
        next = now + delay;
    }

    public void Succeeded() => failed = null;
}
