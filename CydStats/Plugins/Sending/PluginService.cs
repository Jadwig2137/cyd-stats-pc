using CydStats.Plugins;

namespace CydStats;

// Runs the installed plugins as long as the app runs. The app has one of these, because two runners must not share a store.
// The feed also lives here, so alerts keep their ids when the sender restarts and dismissed ones stay dismissed.
public sealed class PluginService : IAsyncDisposable
{
    readonly string folder;
    readonly SemaphoreSlim single = new(1, 1);
    readonly Lock order = new();
    readonly Sources sources;
    volatile PluginRunner? runner;
    volatile string error = "";
    volatile Attachment? sender;
    bool closed;

    // Creating it touches no files.
    public PluginService(string folder)
    {
        this.folder = folder;
        sources = new(this);
        Feed = new(new PluginOptions().RotationSeconds, () => sender?.AlertsChanged(), () => Agents?.Active() ?? []);
    }

    // Null until Open succeeds. Error then tells why it did not.
    public PluginRunner? Runner => runner;
    public string Error => error;
    public int RotationSeconds { set => Feed.RotationSeconds = value; }
    internal PluginFeed Feed { get; }

    // Raised on a background thread when the runner, its list of plugins or the error changed.
    public event Action? Changed;

    // Sources for the built-in plugins. Until they are set, scripts see empty lists.
    public Func<IReadOnlyList<ProgramUsage>>? Programs { get; init; }
    public AgentStateTracker? Agents { get; init; }

    // Never throws. It can be called again after a failure.
    public Task Open() => Task.Run(async () =>
    {
        await single.WaitAsync();
        try
        {
            if (runner != null || closed) return;
            var opened = new PluginRunner(new PluginStore(folder), sources);
            opened.SnapshotChanged += Show;
            opened.PluginsChanged += Show;
            opened.PluginsChanged += () => Changed?.Invoke();
            (runner, error) = (opened, "");
            Show();
            opened.Start();
        }
        catch (Exception ex) { error = Explain(ex); }
        finally { single.Release(); }
        Changed?.Invoke();
    });

    void Show()
    {
        // Two events may overlap. The later one must not be replaced by an older snapshot.
        lock (order)
            if (runner is { } current)
                Feed.Show(current.Snapshot, [.. current.Plugins.Select(plugin => plugin.Manifest.Id)]);
    }

    static string Explain(Exception ex) => "Plugins could not start. " + ex switch
    {
        JsonException or InvalidDataException => "The saved plugin list is damaged or in the wrong place. To start with " +
            "an empty list, choose Open data folder under Preferences and move the plugins folder somewhere else.",
        _ => "Windows could not open the plugins folder. Another program may be using it, or access was denied."
    };

    // The sender lends its readings while it runs. Without a sender they are missing.
    internal IDisposable Attach(SenderSources readings, Action alertsChanged) =>
        sender = new(this, readings, alertsChanged);

    // Waits for a running call, which can take seconds.
    public async ValueTask DisposeAsync()
    {
        await single.WaitAsync();
        try
        {
            closed = true;
            if (runner is not { } current) return;
            runner = null;
            await current.DisposeAsync();
        }
        finally { single.Release(); }
    }

    sealed class Attachment(PluginService owner, SenderSources readings, Action alertsChanged) : IDisposable
    {
        public SenderSources Readings => readings;
        public Action AlertsChanged => alertsChanged;
        public void Dispose() => Interlocked.CompareExchange(ref owner.sender, null, this);
    }

    sealed class Sources(PluginService owner) : IPluginSources
    {
        public PluginReadings Readings() => owner.sender?.Readings.Readings() ?? new(null, null, null, null, null);
        public PluginTrack? Track() => owner.sender?.Readings.Track();
        public IReadOnlyList<ProgramUsage> Programs() => owner.Programs?.Invoke() ?? [];
        public IReadOnlyList<AgentState> Agents() => owner.Agents?.Snapshot() ?? [];
    }
}

// What the sender already knows, for permitted scripts.
internal sealed class SenderSources(Func<Sample> sample, Func<Track> track, Func<PluginLimits?> limits)
{
    public PluginReadings Readings()
    {
        var (system, gpu) = sample();
        return new(system.CpuPercent, gpu.UtilizationPercent, system.MemoryPercent, gpu.TemperatureC, limits());
    }

    public PluginTrack? Track()
    {
        var song = track().Song;
        return song.State == "none" ? null : new(song.Title, song.Artist, song.Album,
            song.State is "playing" or "paused" ? song.State : "stopped");
    }
}
