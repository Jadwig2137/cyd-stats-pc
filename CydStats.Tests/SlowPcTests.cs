using System.IO;
using System.Text;
using CydStats.Plugins;

namespace CydStats.Tests;

// The bundled script in the real helper process, with a fake clock, readings and programs.
public sealed class SlowPcTests : IPluginSources, IAsyncLifetime
{
    sealed class Clock : TimeProvider
    {
        sealed class Timer(Clock owner, TimerCallback callback, object? state) : ITimer
        {
            public long Due = long.MaxValue;
            public void Fire() { Due = long.MaxValue; callback(state); }
            public bool Change(TimeSpan due, TimeSpan period)
            {
                Due = due == Timeout.InfiniteTimeSpan ? long.MaxValue : owner.Ms + (long)due.TotalMilliseconds;
                return true;
            }
            public void Dispose() => owner.timers.Remove(this);
            public ValueTask DisposeAsync() { Dispose(); return default; }
        }

        readonly List<Timer> timers = [];
        public long Ms = 1_000_000_000;
        public int Timers => timers.Count;
        public override long TimestampFrequency => 1000;
        public override long GetTimestamp() => Ms;
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.FromUnixTimeMilliseconds(Ms);
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan due, TimeSpan period)
        {
            var timer = new Timer(this, callback, state);
            timer.Change(due, period);
            timers.Add(timer);
            return timer;
        }
        public void Advance(long ms)
        {
            Ms += ms;
            foreach (var timer in timers.Where(x => x.Due <= Ms).ToArray()) timer.Fire();
        }
    }

    sealed class Sampler : IProgramSampler
    {
        public IReadOnlyList<ProgramUsage> List = [];
        public bool Running, Disposed;
        public int Starts, Asks;
        public IReadOnlyList<ProgramUsage> Latest => Running ? List : [];
        public void Start()
        {
            Asks++;
            if (!Running) Starts++;
            Running = true;
        }
        public void Stop() => Running = false;
        public void Dispose() { Stop(); Disposed = true; }
    }

    sealed class Probe(ProgramSample sample) : IProgramProbe
    {
        public ProgramSample Read(CancellationToken ct) => sample;
        public void Dispose() { }
    }

    const long GB = 1L << 30;
    static readonly PluginLimits Limits = new(90, 90, 85, 80);
    static readonly PluginReadings Calm = new(20, 10, 50, 50, Limits);
    readonly string root = Path.Combine(Path.GetTempPath(), "cyd-slow-" + Guid.NewGuid().ToString("N"));
    readonly Clock clock = new();
    readonly Sampler sampler = new()
    {
        List = [new("Browser", 12, 3, 11 * GB + GB / 5), new("Game", 60, 80, 3 * GB), new("Editor", 5, null, GB / 2)]
    };
    ProgramSource source = null!;
    PluginRunner runner = null!;
    PluginReadings now = Calm;

    public PluginReadings Readings() => now;
    public IReadOnlyList<ProgramUsage> Programs() => source.Read();
    public IReadOnlyList<AgentState> Agents() => throw new InvalidOperationException();
    public PluginTrack? Track() => throw new InvalidOperationException();

    static PluginPackage Bundled()
    {
        for (var folder = new DirectoryInfo(AppContext.BaseDirectory); folder != null; folder = folder.Parent)
        {
            string path = Path.Combine(folder.FullName, "CydStats", "Plugins", "BuiltIn", "slow-pc");
            if (Directory.Exists(path)) return PluginPackage.ReadFolder(path);
        }
        throw new DirectoryNotFoundException("The tests need the repository above their output folder.");
    }

    public async Task InitializeAsync()
    {
        source = new(sampler, clock);
        runner = new(new PluginStore(Path.Combine(root, "store")), this, clock);
        await runner.InstallBundledAsync(Bundled());
    }

    public async Task DisposeAsync()
    {
        await runner.DisposeAsync();
        source.Dispose();
        Directory.Delete(root, true);
    }

    PluginAlert? Alert => runner.Snapshot.Alerts.SingleOrDefault();
    PluginPage Page => Assert.Single(runner.Snapshot.Pages);
    string[] Rows => [.. Page.Rows.EnumerateArray().Select(row => row.GetProperty("type").GetString() switch
    {
        "pair" => row.GetProperty("label").GetString() + "|" + row.GetProperty("value").GetString(),
        "text" => row.GetProperty("text").GetString()!,
        _ => "-"
    })];

    async Task Tick(PluginReadings readings, long ms = 1000)
    {
        now = readings;
        clock.Advance(ms);
        await runner.TickAsync();
        var plugin = Assert.Single(runner.Plugins);
        Assert.True(plugin.State == PluginState.Running, plugin.Error);
    }

    // Ticks once a second and checks that nothing changes about the alert on the way.
    async Task Hold(PluginReadings readings, int seconds)
    {
        string? key = Alert?.Key;
        for (int i = 0; i < seconds; i++)
        {
            await Tick(readings);
            Assert.Equal(key, Alert?.Key);
        }
    }

    // The first tick over the limit starts the count, so the alert comes 30 seconds after it.
    async Task<PluginAlert> Activate(PluginReadings readings)
    {
        await Hold(readings, 30);
        await Tick(readings);
        return Assert.IsType<PluginAlert>(Alert);
    }

    [Fact]
    public async Task CalmPageNamesTheTopProgramsAndFitsTheScreen()
    {
        sampler.List = [];
        await Tick(Calm);
        Assert.Equal(["Waiting for program data"], Rows);
        sampler.List = [new("Browser", null, null, 11 * GB), new("Game", null, null, 300L << 20)];
        await Tick(Calm);
        Assert.Equal(["CPU|No data", "-", "GPU|No data", "-", "Browser|11.0 GB", "Game|300 MB"], Rows);
        sampler.List = [new("Browser", 12, 0, 11 * GB + GB / 5), new("Game", 60, 80, 3 * GB), new("Editor", 5, null, GB / 2)];
        await Tick(Calm);
        Assert.Equal("Busiest programs", Page.Title);
        Assert.Equal(["Game|60% CPU", "Browser|12% CPU", "-", "Game|80% GPU", "-", "Browser|11.2 GB", "Game|3.0 GB"], Rows);
        Assert.Null(Alert);
    }

    [Fact]
    public async Task AlertComesAtExactlyThirtySecondsAndNotAfterShortSpikes()
    {
        var high = Calm with { MemoryPercent = 91 };
        await Hold(high, 30);
        await Hold(Calm, 1);
        await Tick(high);
        await Tick(high, 5000);
        for (int i = 0; i < 4; i++) await Tick(high, 5000);
        await Tick(high, 4999);
        Assert.Null(Alert);
        await Tick(high, 1);
        Assert.Equal(("slow", "Browser is using 11.2 GB", "Memory use is over the 85% limit.", true),
            (Alert!.Level, Alert.Title, Alert.Detail, Alert.Wake));
        Assert.Equal("Slowing the PC", Page.Title);
        Assert.Equal(["Browser is using 11.2 GB", "Memory use is over the 85% limit.", "-",
            "Game|60% CPU", "Game|80% GPU", "Browser|11.2 GB"], Rows);
    }

    [Fact]
    public async Task EqualToTheLimitIsNotOver()
    {
        await Hold(new(90, 90, 85, 80, Limits), 40);
        var alert = await Activate(new(90.1, 90, 85, 80, Limits));
        Assert.Equal(("Game is using 60% CPU", "CPU use is over the 90% limit."), (alert.Title, alert.Detail));
        await Tick(new(90, 90, 85, 80, Limits));
        Assert.Null(Alert);
    }

    [Fact]
    public async Task RecoveryClearsAndQuietTimeRunsFromTheActivation()
    {
        var high = Calm with { GpuPercent = 97 };
        var first = await Activate(high);
        Assert.Equal("Game is using 80% GPU", first.Title);
        long start = clock.Ms;
        await Hold(high, 10);
        Assert.Equal(first.Since, Alert!.Since);
        await Tick(Calm);
        Assert.Null(Alert);
        Assert.Equal("Busiest programs", Page.Title);

        // Another resource waits as well.
        var other = high with { CpuPercent = 99 };
        while (clock.Ms < start + 595_000) await Tick(other, 1000);
        await Tick(other, 4999);
        Assert.Null(Alert);
        await Tick(other, 1);
        Assert.NotEqual(first.Key, Alert!.Key);
        Assert.Equal(start + 600_000, Alert.Since);
    }

    [Fact]
    public async Task QuietTimeSurvivesARestartAndAClockSetBack()
    {
        var high = Calm with { MemoryPercent = 91 };
        await Activate(high);
        await runner.SetEnabledAsync("slow-pc", false);
        await runner.SetEnabledAsync("slow-pc", true);
        Assert.Null(Alert);
        await Hold(high, 60);
        clock.Ms -= 7_200_000;
        for (int i = 0; i < 120; i++) await Tick(high, 5000);
        Assert.Null(Alert);
        await Tick(high, 5000);
        Assert.NotNull(Alert);
    }

    [Fact]
    public async Task MissingReadingsRestartTheCountButKeepAnActiveAlert()
    {
        var high = Calm with { MemoryPercent = 91 };
        await Hold(high, 29);
        await Hold(Calm with { MemoryPercent = null }, 1);
        var alert = await Activate(high);
        await Hold(Calm with { MemoryPercent = null }, 40);
        await Hold(new(null, null, null, null, null), 10);
        await Hold(high with { Limits = null }, 10);
        await Hold(high, 10);
        Assert.Equal(alert, Alert);
        await Hold(new(null, null, null, null, null), 5);
        await Tick(Calm);
        Assert.Null(Alert);
    }

    [Fact]
    public async Task ALongTimeWithoutReadingsEndsTheAlertButNotTheQuietTime()
    {
        var high = Calm with { MemoryPercent = 91 };
        await Activate(high);
        long start = clock.Ms;
        await Hold(Calm with { MemoryPercent = null }, 64);
        await Tick(Calm with { MemoryPercent = null });
        Assert.Null(Alert);
        Assert.Equal("Busiest programs", Page.Title);
        while (clock.Ms < start + 599_000) await Hold(high, 1);
        await Tick(high);
        Assert.NotNull(Alert);

        // The PC slept, so no update came at all.
        await Tick(high, 3_600_000);
        Assert.Null(Alert);
        await Hold(high, 29);
        await Tick(high);
        Assert.NotNull(Alert);
    }

    [Fact]
    public async Task AlertEndsAfterTheHelperWasKilled()
    {
        await Activate(Calm with { MemoryPercent = 91 });
        using var helper = System.Diagnostics.Process.GetProcessById(runner.HelperId!.Value);
        helper.Kill();
        helper.WaitForExit();
        await Tick(Calm);
        await Tick(Calm);
        Assert.Null(Alert);
    }

    [Fact]
    public async Task ALongPauseRestartsTheCount()
    {
        var high = Calm with { CpuPercent = 99 };
        await Hold(high, 29);
        await Tick(high, 5001);
        await Hold(high, 29);
        await Tick(high);
        Assert.NotNull(Alert);
    }

    [Fact]
    public async Task UnknownLimitsShowThePageOnlyAndChangedLimitsApply()
    {
        var high = Calm with { CpuPercent = 75, Limits = null };
        await Hold(high, 60);
        Assert.Equal("Game|60% CPU", Rows[0]);
        await Hold(high with { Limits = Limits }, 40);
        var strict = high with { Limits = Limits with { CpuPercent = 60 } };
        await Hold(strict, 20);
        // Still over the new limit, so the count goes on.
        var stricter = high with { Limits = Limits with { CpuPercent = 70 } };
        await Hold(stricter, 10);
        await Tick(stricter);
        Assert.Equal("CPU use is over the 70% limit.", Alert!.Detail);
        await Tick(high with { Limits = Limits });
        Assert.Null(Alert);
    }

    [Fact]
    public async Task GpuHeatIsOnlyLikelyCausedByAProgram()
    {
        var alert = await Activate(Calm with { GpuTemperatureC = 87 });
        Assert.Equal(("GPU is hot: 87 °C", "Likely cause: Game, using 80% GPU."), (alert.Title, alert.Detail));
        // A hot but idle GPU.
        sampler.List = [new("Game", 60, 4, 3 * GB)];
        await Hold(Calm with { GpuTemperatureC = 87 }, 5);
        Assert.Equal("No single program stands out.", Alert!.Detail);
    }

    [Theory]
    [InlineData(40, 38, "No single program stands out.")]
    [InlineData(20, 2, "No single program stands out.")]
    [InlineData(null, null, "No program data, so the cause is unknown.")]
    public async Task UnclearCauseBlamesNoProgram(int? first, int? second, string detail)
    {
        sampler.List = first == null ? [] : [new("Game", first, null, GB), new("Browser", second, null, GB)];
        var alert = await Activate(Calm with { CpuPercent = 96 });
        Assert.Equal(("CPU use is high: 96%", detail), (alert.Title, alert.Detail));
    }

    [Fact]
    public async Task AnyProgramNameFits()
    {
        string[] names = [new('W', 96), string.Concat(Enumerable.Repeat("志", 32)), "ー", " ", "\u200b", "Игра",
            string.Concat(Enumerable.Repeat("😀", 24)), new('…', 32), new('é', 48)];
        await Hold(Calm with { MemoryPercent = 91, GpuTemperatureC = 90 }, 30);
        foreach (var name in names)
        {
            sampler.List = [new(name, 90, 90, 9 * GB)];
            await Hold(Calm with { MemoryPercent = 91 }, Alert == null ? 0 : 5);
            if (Alert == null) await Tick(Calm with { MemoryPercent = 91 });
            Assert.EndsWith(" is using 9.0 GB", Alert!.Title);
        }
        await runner.SetEnabledAsync("slow-pc", false);
        await runner.SetEnabledAsync("slow-pc", true);
        foreach (var name in names)
        {
            sampler.List = [new(name, 90, 90, 9 * GB)];
            for (int i = 0; i < 5; i++) await Tick(Calm);
            Assert.EndsWith("|9.0 GB", Rows[^1]);
        }
    }

    [Fact]
    public async Task SamplingRunsOnlyWhileThePluginIsOn()
    {
        Assert.Equal((0, false), (sampler.Starts, sampler.Running));
        await Hold(Calm, 60);
        Assert.Equal((1, true), (sampler.Starts, sampler.Running));
        Assert.InRange(sampler.Asks, 10, 14);
        await runner.SetEnabledAsync("slow-pc", false);
        for (int i = 0; i < 15; i++)
        {
            clock.Advance(1000);
            await runner.TickAsync();
        }
        Assert.False(sampler.Running);
        await runner.SetEnabledAsync("slow-pc", true);
        await Tick(Calm);
        Assert.Equal((2, true), (sampler.Starts, sampler.Running));
    }

    [Fact]
    public void SourceStopsWhenIdleAndAfterDispose()
    {
        source.Read();
        clock.Advance(14_999);
        Assert.Equal(3, source.Read().Count);
        clock.Advance(14_999);
        Assert.True(sampler.Running);
        clock.Advance(1);
        Assert.False(sampler.Running);
        source.Read();
        source.Dispose();
        source.Dispose();
        Assert.Equal((true, 0), (sampler.Disposed, clock.Timers));
        int asks = sampler.Asks;
        Assert.Empty(source.Read());
        Assert.Equal(asks, sampler.Asks);
    }

    [Fact]
    public void SourceKeepsTheLimitsOfTheFormat()
    {
        // The biggest program comes last and its long name must be cut between characters.
        var processes = Enumerable.Range(1, 40).Select(id => new ProgramProcess(id, 1, $"Program{id}", 0, id)).ToList();
        processes.Add(new(41, 1, new string('é', 60) + "\n", 0, 1000));
        using var real = new ProgramSource(new ProgramSampler(
            () => new Probe(new(processes, null)), TimeProvider.System, 1), TimeProvider.System);
        Assert.Empty(real.Read());
        Assert.True(SpinWait.SpinUntil(() => real.Read().Count > 0, TimeSpan.FromSeconds(5)));
        var list = real.Read();
        Assert.Equal(32, list.Count);
        Assert.Equal((new string('é', 48), 1000L), (list[0].Name, list[0].MemoryBytes));
        Assert.All(list, program => Assert.InRange(Encoding.UTF8.GetByteCount(program.Name), 1, 96));
    }
}
