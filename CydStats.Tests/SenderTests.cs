using System.Collections.Concurrent;
using System.Text.Json.Nodes;

namespace CydStats.Tests;

public class SenderTests
{
    static readonly TrackQuery first = new("Secret title", "Artist", "Album", 200), second = first with { Title = "Other" };
    static IReadOnlyList<LyricLine> Lines(string text) => [new(1, text)];

    [Fact]
    public async Task LateLyricsOfThePreviousTrackAreDropped()
    {
        var pending = new Dictionary<TrackQuery, TaskCompletionSource<IReadOnlyList<LyricLine>>>
            { [first] = new(), [second] = new() };
        var tokens = new Dictionary<TrackQuery, CancellationToken>();
        var log = new List<string>();
        var feed = new LyricsFeed((q, ct) => { tokens[q] = ct; return pending[q].Task; }, log.Add);
        feed.Update(first, 0, default);
        Assert.Empty(feed.For(first));
        feed.Update(second, 1000, default);
        Assert.True(tokens[first].IsCancellationRequested);
        pending[second].SetResult(Lines("second"));
        pending[first].SetResult(Lines("first"));
        await feed.Stop();
        Assert.Equal("second", Assert.Single(feed.For(second)).Text);
        Assert.Empty(feed.For(first));
        Assert.Empty(log);
    }

    [Fact]
    public async Task LyricsDisappearAsSoonAsTheTrackChanges()
    {
        int calls = 0;
        var feed = new LyricsFeed((q, _) => { calls++; return Task.FromResult(Lines(q.Title)); }, _ => { });
        feed.Update(first, 0, default);
        feed.Update(first, 1000, default);
        Assert.Single(feed.For(first));
        // The sender may already see the next track before the job has looked it up.
        Assert.Empty(feed.For(second));
        Assert.Empty(feed.For(null));
        feed.Update(null, 2000, default);
        feed.Update(second with { Title = " " }, 3000, default);
        feed.Update(second with { Artist = "" }, 4000, default);
        Assert.Equal(1, calls);
        feed.Update(second, 5000, default);
        Assert.Equal("Other", Assert.Single(feed.For(second)).Text);
        await feed.Stop();
    }

    [Fact]
    public async Task FailedLookupsAreRetriedSlowlyAndLoggedOnceWithoutTheTitle()
    {
        int calls = 0;
        bool fail = true;
        var log = new List<string>();
        var feed = new LyricsFeed((q, _) =>
        {
            calls++;
            return fail ? throw new HttpRequestException("GET /api/get?track_name=" + q.Title) : Task.FromResult(Lines("ok"));
        }, log.Add);
        for (long now = 0; now < 90000; now += 1000)
        {
            feed.Update(first, now, default);
            // A player that disappears for a moment does not shorten the wait.
            feed.Update(null, now, default);
        }
        Assert.Equal(3, calls);
        // Another track is tried at once but stays quiet until something works.
        feed.Update(second, 90000, default);
        Assert.Equal(4, calls);
        Assert.StartsWith("Lyrics: ", Assert.Single(log));
        Assert.DoesNotContain("title", log[0], StringComparison.OrdinalIgnoreCase);
        fail = false;
        feed.Update(second, 120000, default);
        Assert.Single(feed.For(second));
        fail = true;
        feed.Update(first, 121000, default);
        Assert.Equal(2, log.Count);
        await feed.Stop();
    }

    [Fact]
    public async Task HungLookupTimesOut()
    {
        var log = new ConcurrentQueue<string>();
        var feed = new LyricsFeed(async (_, ct) => { await Task.Delay(Timeout.Infinite, ct); return []; }, log.Enqueue, 30);
        feed.Update(first, 0, default);
        for (int i = 0; i < 200 && log.IsEmpty; i++) await Task.Delay(20);
        Assert.Contains("in time", Assert.Single(log));
        await feed.Stop();
    }

    [Fact]
    public async Task StopCancelsTheLookupWithoutThrowingOrLogging()
    {
        var log = new List<string>();
        var feed = new LyricsFeed(async (_, ct) => { await Task.Delay(Timeout.Infinite, ct); return []; }, log.Add);
        feed.Update(first, 0, default);
        await feed.Stop().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Empty(log);
    }

    [Fact]
    public async Task ChangingDurationDoesNotFloodTheService()
    {
        var asked = new List<double?>();
        var feed = new LyricsFeed((q, _) => { asked.Add(q.DurationS); return Task.FromResult(Lines("x")); }, _ => { });
        // A player may report the previous track's length first. Jitter below a second is the same track.
        feed.Update(first with { DurationS = 100 }, 0, default);
        feed.Update(first, 1000, default);
        feed.Update(first with { DurationS = 200.4 }, 2000, default);
        Assert.Single(feed.For(first with { DurationS = 200.4 }));
        Assert.Equal([100, 200], asked);
        // Some players report the old length, then none, then the real one.
        feed.Update(second with { DurationS = 180 }, 2100, default);
        feed.Update(second with { DurationS = null }, 2200, default);
        feed.Update(second, 2300, default);
        Assert.Single(feed.For(second));
        feed.Update(first, 2400, default);
        asked.Clear();
        // The length of a live stream never stops growing.
        for (int i = 1; i <= 60; i++) feed.Update(first with { DurationS = 200 + 2 * i }, 2000 + 1000 * i, default);
        Assert.InRange(asked.Count, 2, 4);
        await feed.Stop();
    }

    static async Task<(List<long> Telemetry, List<long> Frames, int Waits)> Simulate(bool spectrum, int seconds, Func<int, int>? blocked = null)
    {
        long now = 5000;
        int waits = 0;
        List<long> telemetry = [], frames = [];
        // Timers wake up a little late.
        var pacer = new Pacer(() => now, (ms, _) => { waits++; now += ms + 7; return Task.CompletedTask; });
        for (int i = 0; now < 5000 + seconds * 1000; i++)
        {
            telemetry.Add(now - 5000);
            now += blocked?.Invoke(i) ?? 20;
            await pacer.Next(() => { if (spectrum) frames.Add(now); return spectrum; }, default);
        }
        return (telemetry, frames, waits);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TelemetryKeepsItsClockWithAndWithoutSpectrum(bool spectrum)
    {
        var (telemetry, frames, waits) = await Simulate(spectrum, 10);
        Assert.Equal(10, telemetry.Count);
        for (int i = 0; i < 10; i++) Assert.InRange(telemetry[i], i * 1000, i * 1000 + 10);
        if (spectrum)
        {
            Assert.InRange(frames.Count, 180, 202);
            Assert.All(frames.Zip(frames.Skip(1)), x => Assert.InRange(x.Second - x.First, 40, 80));
        }
        else Assert.Equal(10, waits);
    }

    [Fact]
    public async Task LongCallIsNotFollowedByABurst()
    {
        var (telemetry, _, _) = await Simulate(true, 8, i => i == 1 ? 3500 : 20);
        Assert.InRange(telemetry[2], 4500, 4520);
        Assert.InRange(telemetry[3], 5500, 5530);
        Assert.InRange(telemetry[4], 6500, 6530);
    }

    [Fact]
    public async Task CancelledPauseEnds()
    {
        using var stop = new CancellationTokenSource(50);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
            var pacer = new Pacer();
            while (true) await pacer.Next(() => false, stop.Token);
        });
    }

    sealed class Board(string capabilities) : IUsb
    {
        public string Port => "COM3";
        public readonly ConcurrentQueue<(Op Type, byte[] Data, long At)> Calls = [];
        public int Count(Op type) => Calls.Count(x => x.Type == type);
        public (JsonNode Media, long At)[] Telemetry => [.. Calls.Where(x => x.Type == Op.Telemetry)
            .Select(x => (JsonNode.Parse(x.Data)!["media"]!, x.At))];
        public byte[] Request(Op type, byte[] data, CancellationToken ct)
        {
            Calls.Enqueue((type, data, Environment.TickCount64));
            return type == Op.StatusRequest
                ? System.Text.Encoding.UTF8.GetBytes($$"""{"device":"CYD","protocol":2,"capabilities":[{{capabilities}}]}""") : [];
        }
        public void Post(Op type, byte[] data) => Calls.Enqueue((type, data, Environment.TickCount64));
        public void Dispose() { }
    }

    // Runs the real loop against a fake board until it has received the given number of packets.
    static async Task<(Board Board, int Levels, List<string> Log)> Run(string capabilities, Music music, string state = "playing",
        int packets = 3, Action<Sender>? started = null)
    {
        var settings = new Settings { Music = music, Connection = { Mode = "usb_only" }, Sensors = { LhmEnabled = false } };
        var board = new Board(capabilities);
        var log = new List<string>();
        int levels = 0;
        var track = new Track(new Song("Title", "Artist", State: state, PositionS: 10, DurationS: 100),
            Query: first, MeasuredAt: Environment.TickCount64);
        var sender = new Sender(settings, _ => { }, text => { lock (log) log.Add(text); }, () => null)
        {
            Player = _ => Task.FromResult(track),
            Connect = command => new Transport(settings, command, factory: _ => board),
            FindLyrics = (_, _) => Task.FromResult(Lines("line")),
            Levels = _ => { levels++; return new byte[32]; }
        };
        using var stop = new CancellationTokenSource();
        var running = Task.Run(() => sender.Run(stop.Token));
        started?.Invoke(sender);
        for (int i = 0; i < 1500 && board.Count(Op.Telemetry) < packets; i++) await Task.Delay(20);
        stop.Cancel();
        await running.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.True(board.Count(Op.Telemetry) >= packets);
        return (board, levels, log);
    }

    [Fact]
    public async Task LoopSendsSpectrumBetweenTelemetry()
    {
        var (board, _, log) = await Run("\"audio_spectrum\"", new() { Lyrics = true }, packets: 4);
        var telemetry = board.Telemetry;
        var elapsed = telemetry[^1].At - telemetry[0].At;
        Assert.InRange(elapsed / (telemetry.Length - 1), 900, 1300);
        Assert.InRange(board.Count(Op.Spectrum), elapsed / 120, elapsed / 40);
        Assert.All(board.Calls.Where(x => x.Type == Op.Spectrum), x => Assert.Equal(32, x.Data.Length));
        Assert.Equal(1, board.Count(Op.StatusRequest));
        Assert.All(telemetry, x => Assert.IsType<JsonArray>(x.Media["lyrics"]));
        // The track is measured once, so its position can only move in the outgoing copy.
        var last = telemetry.Where(x => (double)x.Media["position_s"]! > 10).ToArray();
        Assert.InRange((double)last[^1].Media["position_s"]! - (double)last[^2].Media["position_s"]!
            - (last[^1].At - last[^2].At) / 1000d, -0.2, 0.2);
        Assert.DoesNotContain(log, x => x.StartsWith("Device: "));
    }

    [Theory]
    [InlineData("\"display_config\"", true, "playing", 1)]
    [InlineData("\"audio_spectrum\"", false, "playing", 0)]
    [InlineData("\"audio_spectrum\"", true, "paused", 0)]
    public async Task LoopStaysQuietWithoutSpectrum(string capabilities, bool enabled, string state, int statusReads)
    {
        var (board, levels, _) = await Run(capabilities, new() { Spectrum = enabled }, state);
        Assert.Equal(0, board.Count(Op.Spectrum));
        Assert.Equal(0, levels);
        Assert.Equal(statusReads, board.Count(Op.StatusRequest));
        Assert.All(board.Telemetry, x => Assert.Null(x.Media["lyrics"]));
    }

    [Fact]
    public async Task RequestsAreServedWhileSpectrumRuns()
    {
        Task<JsonObject>? status = null;
        await Run("\"audio_spectrum\"", new(), started: sender => status = sender.Requests.Submit(null, default));
        Assert.True(status!.IsCompletedSuccessfully);
        Assert.Equal("CYD", (string?)(await status)["device"]);
    }

    [Fact]
    public async Task BrokenBackgroundJobDoesNotEscape()
    {
        var log = new List<string>();
        await Sender.Background("Spectrum", _ => throw new InvalidOperationException("no device"), log.Add, default);
        Assert.Equal("Spectrum: no device", Assert.Single(log));
        using var stop = new CancellationTokenSource();
        stop.Cancel();
        await Sender.Background("Spectrum", ct => Task.Delay(Timeout.Infinite, ct), log.Add, stop.Token);
        Assert.Single(log);
    }

    // A board that can be unplugged. Closing its port then throws, as SerialPort.Dispose does.
    sealed class Unpluggable(Action<Unpluggable, Op> called) : IUsb
    {
        public string Port => "COM3";
        public Exception? Gone;
        public byte[] Request(Op type, byte[] data, CancellationToken ct)
        {
            called(this, type);
            if (Gone != null) throw Gone;
            return type == Op.StatusRequest ? """{"device":"CYD","protocol":2,"capabilities":["audio_spectrum"]}"""u8.ToArray() : [];
        }
        public void Post(Op type, byte[] data)
        {
            called(this, type);
            if (Gone != null) throw Gone;
        }
        public void Dispose() { if (Gone != null) throw new UnauthorizedAccessException("Access to the port is denied."); }
    }

    // The real loop with a simulated clock, so that seconds pass at once.
    static Sender Fast(Func<IUsb> open, Action<string> log, Func<long, byte[]?>? levels = null)
    {
        long now = 0;
        var settings = new Settings { Connection = { Mode = "usb_only" }, Sensors = { LhmEnabled = false } };
        return new(settings, _ => { }, log, () => null)
        {
            Player = _ => Task.FromResult(new Track(new Song("Title", "Artist", State: "playing", PositionS: 10, DurationS: 100000),
                Query: first, MeasuredAt: Environment.TickCount64)),
            Connect = command => new Transport(settings, command, factory: _ => open()),
            Levels = levels ?? (_ => new byte[32]),
            Pace = new(() => now, async (ms, ct) => { now += ms; await Task.Delay(1, ct); })
        };
    }

    [Theory]
    [InlineData(Op.Spectrum, false)]
    [InlineData(Op.Spectrum, true)]
    [InlineData(Op.StatusRequest, true)]
    [InlineData(Op.Telemetry, false)]
    [InlineData(Op.Telemetry, true)]
    public async Task UnplugDuringPlaybackDoesNotStopTheSender(Op noticed, bool aborted)
    {
        var boards = new ConcurrentQueue<Unpluggable>();
        var replugged = new TaskCompletionSource();
        var sender = Fast(() =>
        {
            int calls = 0;
            boards.Enqueue(new((board, type) =>
            {
                if (boards.Count > 1) { if (type == Op.Spectrum) replugged.TrySetResult(); return; }
                if (type != noticed || ++calls < (type == Op.StatusRequest ? 1 : 2)) return;
                // Windows reports an aborted write as a cancellation.
                board.Gone = aborted ? new OperationCanceledException() : new IOException("The device does not exist.");
            }));
            return boards.Last();
        }, _ => { });
        using var stop = new CancellationTokenSource();
        var running = Task.Run(() => sender.Run(stop.Token));
        await Task.WhenAny(running, replugged.Task).WaitAsync(TimeSpan.FromSeconds(30));
        Assert.False(running.IsCompleted, "Sender stopped: " + running.Exception);
        // Shutdown closes a port whose board is gone as well.
        boards.Last().Gone = new IOException();
        stop.Cancel();
        await running.WaitAsync(TimeSpan.FromSeconds(10));
    }

    [Fact]
    public async Task BrokenLevelsDoNotStopTheSenderAndAreLoggedOnce()
    {
        var log = new ConcurrentQueue<string>();
        var enough = new TaskCompletionSource();
        int packets = 0;
        var sender = Fast(() => new Unpluggable((_, type) => { if (type == Op.Telemetry && ++packets == 5) enough.SetResult(); }),
            log.Enqueue, _ => throw new InvalidOperationException("Speakers of somebody"));
        using var stop = new CancellationTokenSource();
        var running = Task.Run(() => sender.Run(stop.Token));
        await Task.WhenAny(running, enough.Task).WaitAsync(TimeSpan.FromSeconds(30));
        Assert.False(running.IsCompleted, "Sender stopped: " + running.Exception);
        stop.Cancel();
        await running.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal("Spectrum: sending failed (InvalidOperationException).", Assert.Single(log, x => x.StartsWith("Spectrum")));
    }

    [Fact]
    public async Task CancellationDuringASpectrumWriteEndsTheSender()
    {
        using var stop = new CancellationTokenSource();
        var sender = Fast(() => new Unpluggable((_, type) =>
        {
            if (type != Op.Spectrum) return;
            stop.Cancel();
            stop.Token.ThrowIfCancellationRequested();
        }), _ => { });
        await Task.Run(() => sender.Run(stop.Token)).WaitAsync(TimeSpan.FromSeconds(30));
    }

    [Fact]
    public async Task FirstPacketAfterOpeningThePortHasTheCurrentPosition()
    {
        long opened = 0, measured = Environment.TickCount64;
        var packet = new TaskCompletionSource<double>();
        var settings = new Settings { Connection = { Mode = "usb_only" }, Sensors = { LhmEnabled = false } };
        var sender = new Sender(settings, _ => { }, _ => { }, () => null)
        {
            Player = _ => Task.FromResult(new Track(new Song("Title", State: "playing", PositionS: 0, DurationS: 1000), MeasuredAt: measured)),
            Connect = command => new Transport(settings, command, factory: _ =>
            {
                Thread.Sleep(100);
                opened = Environment.TickCount64;
                return new Recorder(data => packet.TrySetResult((double)JsonNode.Parse(data)!["media"]!["position_s"]!));
            })
        };
        using var stop = new CancellationTokenSource();
        var running = Task.Run(() => sender.Run(stop.Token));
        var position = await packet.Task.WaitAsync(TimeSpan.FromSeconds(30));
        stop.Cancel();
        await running;
        Assert.True(position >= (opened - measured) / 1000d, $"{position} was measured before the port was open.");
    }

    sealed class Recorder(Action<byte[]> telemetry) : IUsb
    {
        public string Port => "COM3";
        public byte[] Request(Op type, byte[] data, CancellationToken ct) { if (type == Op.Telemetry) telemetry(data); return []; }
        public void Dispose() { }
    }
}
