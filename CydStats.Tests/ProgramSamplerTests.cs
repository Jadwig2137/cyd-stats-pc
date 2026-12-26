using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace CydStats.Tests;

public sealed class ProgramSamplerTests
{
    static ProgramProcess ProcessAt(int id, string name, int cpuSeconds = 0, long memory = 100, long started = 1) =>
        new(id, started, name, (long)cpuSeconds * TimeSpan.TicksPerSecond, memory);

    [Fact]
    public void GroupsByNameIgnoringCaseAndUsesBusiestGpuEngine()
    {
        var totals = new ProgramTotals(timestampFrequency: 1, processorCount: 2);
        ProgramProcess[] first = [ProcessAt(1, "Browser"), ProcessAt(2, "browser")];
        var initial = Assert.Single(totals.Combine(new(first, null), 1));
        Assert.Null(initial.CpuPercent);
        Assert.Null(initial.GpuPercent);

        ProgramProcess[] next = [ProcessAt(1, "Browser", 1, 200), ProcessAt(2, "browser", 2, 300)];
        ProgramEngine[] engines = [new(1, "render", 35), new(1, "copy", 50), new(2, "render", 55)];
        var result = Assert.Single(totals.Combine(new(next, engines), 3));
        Assert.Equal("Browser", result.Name);
        Assert.Equal(500, result.MemoryBytes);
        Assert.Equal(75, result.CpuPercent);
        Assert.Equal(90, result.GpuPercent);

        var capped = Assert.Single(totals.Combine(new(
            [ProcessAt(1, "Browser", 5), ProcessAt(2, "browser", 5)], [new(1, "render", 65), new(2, "render", 55)]), 5));
        Assert.Equal(100, capped.CpuPercent);
        Assert.Equal(100, capped.GpuPercent);
    }

    [Fact]
    public void ExecutableNamesWithLeadingSpacesKeepSeparateUsage()
    {
        var totals = new ProgramTotals(timestampFrequency: 1, processorCount: 1);
        totals.Combine(new([ProcessAt(1, "SamplerFixture"), ProcessAt(2, " SamplerFixture")], null), 1);

        var programs = totals.Combine(new(
            [ProcessAt(1, "SamplerFixture", 1, 200), ProcessAt(2, " SamplerFixture", 0, 300)],
            [new(1, "render", 20), new(2, "render", 65)]), 3);

        Assert.Equal(2, programs.Count);
        Assert.Contains(new ProgramUsage("SamplerFixture", 50, 20, 200), programs);
        Assert.Contains(new ProgramUsage(" SamplerFixture", 0, 65, 300), programs);
    }

    [Fact]
    public void ExitedProcessesDisappearAndNewOrReusedPidsNeedABaseline()
    {
        var totals = new ProgramTotals(timestampFrequency: 1, processorCount: 1);
        totals.Combine(new([ProcessAt(1, "Old", 1), ProcessAt(2, "Reused", 1), ProcessAt(3, "Stable")], null), 1);
        var next = totals.Combine(new(
            [ProcessAt(2, "Reused", 10, started: 2), ProcessAt(3, "Stable", 1), ProcessAt(4, "New", 4)],
            [new(1, "render", 95), new(2, "render", 95), new(3, "render", 20), new(4, "render", 95)]), 3);

        Assert.DoesNotContain(next, p => p.Name == "Old");
        Assert.All(next.Where(p => p.Name is "New" or "Reused"), p =>
        {
            Assert.Null(p.CpuPercent);
            Assert.Null(p.GpuPercent);
            Assert.Equal(100, p.MemoryBytes);
        });
        Assert.Equal(50, next.Single(p => p.Name == "Stable").CpuPercent);
        Assert.Equal(20, next.Single(p => p.Name == "Stable").GpuPercent);

        var following = totals.Combine(new([ProcessAt(2, "Reused", 11, started: 2)], [new(2, "render", 15)]), 5);
        Assert.Equal(new ProgramUsage("Reused", 50, 15, 100), Assert.Single(following));
    }

    [Fact]
    public void InaccessibleProcessesAreSkipped()
    {
        using var fake = new Process();
        Assert.Null(WindowsProgramProbe.ReadProcess(fake, 1, _ => new SafeProcessHandle(IntPtr.Zero, true)));
        Assert.Null(WindowsProgramProbe.ReadProcess(fake, 1, _ => throw new Win32Exception(5)));
        Assert.Null(WindowsProgramProbe.ReadProcess(fake, 1, _ => throw new UnauthorizedAccessException()));
        Assert.Null(WindowsProgramProbe.ReadProcess(fake, 1, _ => throw new InvalidOperationException()));
    }

    [Fact]
    public void MissingGpuCountersDoNotRepeatAnOldReadingOrBecomeZero()
    {
        var totals = new ProgramTotals(timestampFrequency: 1, processorCount: 1);
        totals.Combine(new([ProcessAt(20, "Game")], null), 1);
        var engines = new ProgramEngine[] { new(20, "render", 70) };
        Assert.Equal(70, Assert.Single(totals.Combine(new([ProcessAt(20, "Game", 1)], engines), 3)).GpuPercent);
        var next = Assert.Single(totals.Combine(new([ProcessAt(20, "Game", 2)], null), 5));
        Assert.Null(next.GpuPercent);
        Assert.Equal(50, next.CpuPercent);
        Assert.Equal(100, next.MemoryBytes);
    }

    [Fact]
    public void GpuInstancesKeepAdapterAndEngineNumbers()
    {
        Assert.Equal(new ProgramEngine(20, "luid_0x00000000_0x0000f0aa_phys_0_eng_1", 50),
            GpuEngineCounters.Parse("pid_20_luid_0x00000000_0x0000f0aa_phys_0_eng_1_engtype_3D#1", 50));
        Assert.Null(GpuEngineCounters.Parse("pid_99999999999_luid_0x0_0x0_phys_0_eng_1_engtype_3D", 10));
        Assert.Null(GpuEngineCounters.Parse("display_20_luid_0x0_0x0_phys_0_eng_1_engtype_3D", 10));
    }

    [Fact]
    public void BoundedListKeepsLeadersAndShortensNamesOnCharacterBoundaries()
    {
        var totals = new ProgramTotals(timestampFrequency: 1, processorCount: 1);
        var processes = Enumerable.Range(1, 40).Select(id => ProcessAt(id, $"Program{id}", memory: id)).ToList();
        processes.Add(ProcessAt(41, string.Concat(Enumerable.Repeat("🟢", 26)), memory: 50));
        totals.Combine(new(processes, null), 1);
        processes[0] = ProcessAt(1, "Program1", 1, 1);
        var programs = totals.Combine(new(processes, [new(2, "render", 70)]), 3);

        Assert.Equal(32, programs.Count);
        Assert.Contains(programs, p => p.Name == "Program1" && p.CpuPercent == 50);
        Assert.Contains(programs, p => p.Name == "Program2" && p.GpuPercent == 70);
        var memoryLeader = programs.Single(p => p.MemoryBytes == 50);
        Assert.Equal(string.Concat(Enumerable.Repeat("🟢", 24)), memoryLeader.Name);
        Assert.Equal(96, Encoding.UTF8.GetByteCount(memoryLeader.Name));
    }

    [Fact]
    public async Task SamplerStartsOnDemandAndClearsWhenStopped()
    {
        var probe = new Probe();
        int opens = 0;
        using var sampler = new ProgramSampler(() =>
        {
            Interlocked.Increment(ref opens);
            return probe;
        }, TimeProvider.System, 1);

        Assert.Empty(sampler.Latest);
        Assert.Equal(0, opens);
        sampler.Start();
        sampler.Start();
        Assert.True(SpinWait.SpinUntil(() => sampler.Latest.Count == 1, TimeSpan.FromSeconds(5)));
        sampler.Stop();
        Assert.Empty(sampler.Latest);
        await probe.Disposed.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(1, opens);
        Assert.True(probe.Token.IsCancellationRequested);
    }

    [Fact]
    public async Task StopDiscardsInFlightResultsAndRestartWaitsForCleanup()
    {
        using var release = new ManualResetEventSlim();
        var old = new Probe(release);
        var fresh = new Probe();
        using var sampler = new ProgramSampler(
            () => old.Disposed.Task.IsCompleted ? fresh : old, TimeProvider.System, 1);

        sampler.Start();
        try
        {
            await old.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            sampler.Stop();
            Assert.Empty(sampler.Latest);
            Assert.True(old.Token.IsCancellationRequested);
            sampler.Start();
        }
        finally { release.Set(); }
        await fresh.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(old.Disposed.Task.IsCompleted);
        Assert.True(SpinWait.SpinUntil(() => sampler.Latest.Count == 1, TimeSpan.FromSeconds(5)));
        sampler.Dispose();
        await fresh.Disposed.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Empty(sampler.Latest);
    }

    sealed class Probe(ManualResetEventSlim? release = null) : IProgramProbe
    {
        public readonly TaskCompletionSource Entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource Disposed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public CancellationToken Token { get; private set; }

        public ProgramSample Read(CancellationToken ct)
        {
            Token = ct;
            Entered.TrySetResult();
            release?.Wait(TimeSpan.FromSeconds(5));
            return new([ProcessAt(1, "Browser")], null);
        }

        public void Dispose() => Disposed.TrySetResult();
    }
}
