namespace CydStats;

// Gives scripts the latest program list. Sampling costs CPU time, so it runs only while scripts keep asking.
// ProgramSampler already applies the limits of the plugin format to names and to the length of the list.
public sealed class ProgramSource : IDisposable
{
    internal static readonly TimeSpan Idle = TimeSpan.FromSeconds(15);
    readonly object gate = new();
    readonly IProgramSampler sampler;
    readonly ITimer idle;
    bool disposed;

    public ProgramSource() : this(new ProgramSampler(), TimeProvider.System) { }

    // Takes over the sampler and disposes it.
    internal ProgramSource(IProgramSampler sampler, TimeProvider clock)
    {
        this.sampler = sampler;
        idle = clock.CreateTimer(_ => Stop(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
    }

    // Never waits for a sample. The list is empty until the first one is ready.
    public IReadOnlyList<ProgramUsage> Read()
    {
        lock (gate)
        {
            if (disposed) return [];
            // Does nothing while sampling runs, and starts it again if it broke down.
            sampler.Start();
            idle.Change(Idle, Timeout.InfiniteTimeSpan);
            return sampler.Latest;
        }
    }

    void Stop()
    {
        lock (gate)
            if (!disposed) sampler.Stop();
    }

    public void Dispose()
    {
        lock (gate)
        {
            if (disposed) return;
            disposed = true;
            idle.Dispose();
            sampler.Dispose();
        }
    }
}
