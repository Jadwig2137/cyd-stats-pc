using System.Text.Json.Serialization;

namespace CydStats;

sealed record PluginWebResult([property: JsonPropertyName("status")] int Status,
                              [property: JsonPropertyName("body")] string Body);

// Keep one instance per plugin, including across helper restarts.
sealed class PluginWebBroker
{
    static readonly TimeSpan Interval = TimeSpan.FromMinutes(1);
    static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);
    readonly PluginHttp http;
    readonly TimeProvider clock;
    readonly Lock gate = new();
    long generation;
    CancellationTokenSource? active;
    long? started;
    record Cache(string Url, string? Key, PluginWebResult Result, long Completed);
    Cache? cache;
    Task pending = Task.CompletedTask;

    public PluginWebBroker() : this(new PluginHttp(), TimeProvider.System) { }

    internal PluginWebBroker(PluginHttp http, TimeProvider clock)
    {
        this.http = http;
        this.clock = clock;
    }

    internal Task Pending { get { lock (gate) return pending; } }

    public (PluginWebResult? Value, string? Error) Fetch(string url, string? secretKey,
        IEnumerable<string> hosts, Func<string, string?> readSecret)
    {
        long current;
        lock (gate) current = generation;
        var allowed = hosts.ToHashSet(StringComparer.Ordinal);
        var uri = PluginHttp.Parse(url);
        if (uri == null) return (null, "invalid");
        if (!allowed.Contains(uri.Host)) return (null, "denied");

        string? secret = null;
        if (secretKey != null)
        {
            try { secret = readSecret(secretKey); }
            catch { return (null, "denied"); }
            if (secret is not { Length: >= 1 and <= 512 } || secret.Any(c => c is < '!' or > '~'))
                return (null, "denied");
        }

        lock (gate)
        {
            if (current != generation) return (null, "denied");
            if (cache is { } hit && hit.Url == url && hit.Key == secretKey &&
                clock.GetElapsedTime(hit.Completed) < Interval)
                return (hit.Result, null);
            if (active != null || started is long last && clock.GetElapsedTime(last) < Interval)
                return default;

            var start = clock.GetTimestamp();
            started = start;
            var source = active = new CancellationTokenSource(Timeout, clock);
            void CheckDeadline()
            {
                source.Token.ThrowIfCancellationRequested();
                if (clock.GetElapsedTime(start) >= Timeout) throw new TimeoutException();
            }
            pending = Task.Run(async () =>
            {
                PluginWebResult? result = null;
                try { result = await http.Get(uri, allowed, secret, CheckDeadline, source.Token); }
                catch { /* Network failures are misses. Never forward diagnostics. */ }
                lock (gate)
                {
                    var completed = clock.GetTimestamp();
                    if (result != null && !source.IsCancellationRequested &&
                        clock.GetElapsedTime(start, completed) < Timeout)
                        cache = new(url, secretKey, result, completed);
                    active = null;
                    source.Dispose();
                }
            });
            return default;
        }
    }

    public void Cancel()
    {
        lock (gate)
        {
            generation++;
            cache = null;
            active?.Cancel();
        }
    }
}
