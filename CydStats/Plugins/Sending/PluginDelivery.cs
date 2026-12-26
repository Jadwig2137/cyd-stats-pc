namespace CydStats;

// Decides when the display gets the current plugin message. The sender loop calls all of it, nothing here
// waits for a reply, and no failure leaves this class.
internal sealed class PluginDelivery(PluginFeed feed, Transport link, Func<long> clock, Action<string> log)
{
    const int Refresh = 30000, Deadline = 1500;
    const int Room = 45; // The longest message takes this many ms at 921600 baud.
    const int Busy = 50, Idle = 1000;
    int? connection;
    Task<byte[]>? pending;
    bool probing, sync, held = true, failed;
    long started, refresh, probe;
    byte[]? sent; // Null when the display may not have the message.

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
            if (pending == null && free >= Room && !held && connection == link.Connection) Next();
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

    void Next()
    {
        long now = clock();
        var features = link.Features;
        // Without limits the status is read again, for example after the display settings were changed.
        if (link.StatusWanted || (features == null || features.Plugins && features.Limits == null) && now >= probe)
        {
            probe = now + Refresh;
            Start(Op.StatusRequest, [], now);
            return;
        }
        if (features?.Plugins != true) return;
        var message = feed.Current(now);
        if (!sync && sent != null && now < refresh && message.AsSpan().SequenceEqual(sent)) return;
        (sent, sync, refresh) = (message, false, now + Refresh);
        Start(Op.Plugin, message, now);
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
