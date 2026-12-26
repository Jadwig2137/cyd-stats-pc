using System.Runtime.CompilerServices;

[assembly: InternalsVisibleTo("CydStats.Tests")]

namespace CydStats;

public sealed record ProgramUsage(string Name, double? CpuPercent, double? GpuPercent, long? MemoryBytes);

public interface IProgramSampler : IDisposable
{
    IReadOnlyList<ProgramUsage> Latest { get; }
    void Start();
    void Stop();
}

public sealed class ProgramSampler : IProgramSampler
{
    static readonly TimeSpan Interval = TimeSpan.FromSeconds(2);
    readonly object gate = new();
    readonly Func<IProgramProbe> open;
    readonly TimeProvider time;
    readonly int processorCount;
    volatile IReadOnlyList<ProgramUsage> latest = [];
    CancellationTokenSource? active;
    Task worker = Task.CompletedTask;
    bool disposed;

    public ProgramSampler() : this(() => new WindowsProgramProbe(), TimeProvider.System, WindowsProgramProbe.ProcessorCount) { }

    internal ProgramSampler(Func<IProgramProbe> open, TimeProvider time, int processorCount)
    {
        this.open = open;
        this.time = time;
        this.processorCount = processorCount;
    }

    public IReadOnlyList<ProgramUsage> Latest => latest;

    public void Start()
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (active != null) return;
            var run = active = new CancellationTokenSource();
            var previous = worker;
            worker = Task.Run(() => Sample(previous, run));
        }
    }

    async Task Sample(Task previous, CancellationTokenSource run)
    {
        try
        {
            // Native collection can't be cancelled mid-call. A restart waits off the caller's thread.
            await previous.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            if (run.IsCancellationRequested) return;
            using var probe = open();
            using var timer = new PeriodicTimer(Interval, time);
            var totals = new ProgramTotals(time.TimestampFrequency, processorCount);
            do
            {
                run.Token.ThrowIfCancellationRequested();
                var sample = probe.Read(run.Token);
                run.Token.ThrowIfCancellationRequested();
                var result = totals.Combine(sample, time.GetTimestamp());
                lock (gate)
                {
                    if (active != run) break;
                    latest = result;
                }
            } while (await timer.WaitForNextTickAsync(run.Token));
        }
        catch (OperationCanceledException) when (run.IsCancellationRequested) { }
        finally
        {
            lock (gate)
            {
                if (active == run) Clear();
                run.Dispose();
            }
        }
    }

    void Clear()
    {
        active = null;
        latest = [];
    }

    public void Stop()
    {
        lock (gate)
        {
            var run = active;
            Clear();
            run?.Cancel();
        }
    }

    public void Dispose()
    {
        lock (gate) disposed = true;
        Stop();
    }
}

internal interface IProgramProbe : IDisposable
{
    ProgramSample Read(CancellationToken ct);
}

internal record struct ProgramProcess(int Id, long Started, string Name, long CpuTicks, long WorkingSet);
internal record struct ProgramEngine(int ProcessId, string Engine, double Percent);
internal sealed record ProgramSample(IReadOnlyList<ProgramProcess> Processes, IReadOnlyList<ProgramEngine>? Engines);
