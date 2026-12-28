namespace CydStats;

// Decides when the display gets the current plugin message. The sender loop calls all of it, nothing here
// waits for a reply, and no failure leaves this class.
internal sealed class PluginDelivery(PluginFeed feed, Transport link, Func<long> clock, Action<string> log)
{
    const int Refresh = 30000, Deadline = 1500;
    const int Longest = 45; // The longest message takes this many ms at 921600 baud.
    const int Busy = 50, Idle = 1000;
    int? connection;
    Task<byte[]>? pending;
    bool probing, sync, held = true, failed;
    long started, refresh, probe;
    byte[]? sent; // Null when the display may not have the message.

    public bool Sending => pending != null;

    // Telemetry always goes first, so everything here waits for the display to accept it.
    public void Accepted(byte[] reply)
    {
        if (connection != link.Connection)
        {
            Drop();
            connection = link.Connection;
            (sent, sync, probe) = (null, false, 0);
        }
        held = false;
        sync |= WantsSync(reply);
    }

    public void Failed()
    {
        Drop();
        (sent, held) = (null, true);
    }

    // Called with the time left before the next scheduled write. Returns when to call again at the latest.
    public int Pump(int free)
    {
        try
        {
            if (pending != null) Finish(pending);
            if (pending == null && !held && connection == link.Connection) Next(free);
        }
        catch (Exception ex)
        {
            Drop();
            (sent, held) = (null, true);
            if (!failed) log($"Plugins: sending failed ({ex.GetType().Name}).");
            failed = true;
        }
        return pending != null ? Busy : Idle;
    }

    // The time on the wire: a 16-byte header and 10 bits per byte, rounded up, with 2 ms to spare.
    internal static int Room(int body) => Math.Min(Longest, (16 + body) * 10_000 / 921_600 + 3);

    void Next(int free)
    {
        long now = clock();
        var features = link.Features;
        if (link.StatusWanted || features == null && now >= probe)
        {
            Probe(free, now);
            return;
        }
        if (features?.Plugins != true) return;
        var message = feed.Current(now);
        if (sync || sent == null || now >= refresh || !message.AsSpan().SequenceEqual(sent))
        {
            if (free < Room(message.Length)) return;
            (sent, sync, refresh) = (message, false, now + Refresh);
            Start(Op.Plugin, message, now);
        }
        // The limits can also be changed on the display, which does not report it. Messages go first.
        else if (now >= probe) Probe(free, now);
    }

    void Probe(int free, long now)
    {
        if (free < Room(0)) return;
        probe = now + Refresh;
        Start(Op.StatusRequest, [], now);
    }

    void Start(Op type, byte[] body, long now)
    {
        (probing, started) = (type == Op.StatusRequest, now);
        pending = link.Begin(type, body);
    }

    void Finish(Task<byte[]> task)
    {
        link.Poll();
        if (!task.IsCompleted && clock() - started < Deadline) return;
        Drop();
        if (task.IsCompletedSuccessfully)
        {
            if (probing) link.Learn(task.Result);
        }
        // A refused message would be refused again. A lost one goes out once more, after the next telemetry.
        else if (!probing && task.Exception?.InnerException is not InvalidDataException) (sent, held) = (null, true);
    }

    void Drop()
    {
        if (pending != null) link.Abandon();
        pending = null;
    }

    static bool WantsSync(byte[] reply)
    {
        if (reply.Length == 0) return false;
        try { return JsonNode.Parse(reply) is JsonObject json && json["plugin_sync"] is JsonValue v && v.TryGetValue<bool>(out var on) && on; }
        catch (Exception ex) when (ex is JsonException or ArgumentException) { return false; }
    }
}
