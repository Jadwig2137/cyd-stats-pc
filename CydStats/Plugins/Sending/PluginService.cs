using CydStats.Plugins;

namespace CydStats;

// Runs the installed plugins while the sender runs. The app has one of these, because two runners must not share a store.
public sealed class PluginService(string folder)
{
    readonly SemaphoreSlim single = new(1, 1);
    volatile PluginRunner? runner;

    // Null while the sender is off or when the store cannot be read.
    public PluginRunner? Runner => runner;

    // Opening reads files and closing may wait seconds for a stuck script, so the sender does not wait for this to end.
    public async Task Run(IPluginSources sources, Action<PluginSnapshot, IReadOnlyList<string>> show, CancellationToken ct)
    {
        await single.WaitAsync(ct);
        try
        {
            await using var current = new PluginRunner(new PluginStore(folder), sources);
            var order = new Lock();
            void Changed()
            {
                // Two events may overlap. The later one must not be replaced by an older snapshot.
                lock (order) show(current.Snapshot, [.. current.Plugins.Select(plugin => plugin.Manifest.Id)]);
            }
            current.SnapshotChanged += Changed;
            current.PluginsChanged += Changed;
            runner = current;
            Changed();
            current.Start();
            await Task.Delay(Timeout.Infinite, ct).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            runner = null;
        }
        finally { single.Release(); }
    }
}

// What the sender already knows, for permitted scripts. Programs and agents are filled in by whoever measures them.
internal sealed class SenderSources(Func<Sample> sample, Func<Track> track, Func<PluginLimits?> limits,
    Func<IReadOnlyList<ProgramUsage>>? programs, AgentStateTracker? agents) : IPluginSources
{
    public PluginReadings Readings()
    {
        var (system, gpu) = sample();
        return new(system.CpuPercent, gpu.UtilizationPercent, system.MemoryPercent, gpu.TemperatureC, limits());
    }

    public IReadOnlyList<ProgramUsage> Programs() => programs?.Invoke() ?? [];
    public IReadOnlyList<AgentState> Agents() => agents?.Snapshot() ?? [];

    public PluginTrack? Track()
    {
        var song = track().Song;
        return song.State == "none" ? null : new(song.Title, song.Artist, song.Album,
            song.State is "playing" or "paused" ? song.State : "stopped");
    }
}
