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
    public async Task AnEmptyResultIsAskedAgainAfterTenMinutes()
    {
        int calls = 0;
        var feed = new LyricsFeed((q, _) => { calls++; return Task.FromResult<IReadOnlyList<LyricLine>>(calls < 3 ? [] : Lines("late")); }, _ => { });
        feed.Update(first, 0, default);
        feed.Update(first, 599999, default);
        Assert.Equal(1, calls);
        feed.Update(first, 600000, default);
        // From then on the client, which answers from memory, decides when to ask LRCLIB.
        feed.Update(first, 629999, default);
        Assert.Equal(2, calls);
        feed.Update(first, 630000, default);
        feed.Update(first, 3600000, default);
        Assert.Equal(3, calls);
        Assert.Single(feed.For(first));
        await feed.Stop();
    }

    sealed class SlowServer(Func<System.Net.Http.HttpResponseMessage> reply) : System.Net.Http.HttpMessageHandler
    {
        protected override Task<System.Net.Http.HttpResponseMessage> SendAsync(System.Net.Http.HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(reply());
    }

    // The client counts from the answer and the feed from the question, so the first try after ten minutes is too early.
    [Fact]
    public async Task AMissThatTookAWhileIsStillAskedAgainSoon()
    {
        long now = 0;
        int requests = 0;
        using var http = new System.Net.Http.HttpClient(new SlowServer(() =>
        {
            requests++;
            now += 2000;
            return new(System.Net.HttpStatusCode.NotFound);
        }));
        var client = new LyricsClient(http, () => now) { Delay = (_, _) => Task.CompletedTask };
        var feed = new LyricsFeed(client.Find, _ => { });
        var track = first with { Album = "" };
        for (long poll = 0; poll <= 660000; poll += 1000)
        {
            now = Math.Max(now, poll);
            feed.Update(track, poll, default);
            if (poll == 599000) Assert.Equal(3, requests);
        }
        Assert.Equal(6, requests);
        await feed.Stop();
    }

    // The search path makes several requests.
    [Fact]
    public void ALookupHasFifteenSeconds() =>
        Assert.Equal(15000, Assert.Single(typeof(LyricsFeed).GetConstructors()).GetParameters()[2].DefaultValue);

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

    // At is the clock of the pacer, Real the one of the player's position.
    sealed class Board(string capabilities, Func<long> clock) : IUsb
    {
        public string Port => "COM3";
        public readonly ConcurrentQueue<(Op Type, byte[] Data, long At, long Real)> Calls = [];
        public int Count(Op type) => Calls.Count(x => x.Type == type);
        public string Answer = "";
        public Task<byte[]> Begin(Op type, byte[] data)
        {
            Calls.Enqueue((type, data, clock(), Environment.TickCount64));
            return Task.FromResult("{}"u8.ToArray());
        }
        public (JsonNode Media, long At, long Real)[] Telemetry => [.. Calls.Where(x => x.Type == Op.Telemetry)
            .Select(x => (JsonNode.Parse(x.Data)!["media"]!, x.At, x.Real))];
        public byte[] Request(Op type, byte[] data, CancellationToken ct)
        {
            Calls.Enqueue((type, data, clock(), Environment.TickCount64));
            return type == Op.StatusRequest
                ? System.Text.Encoding.UTF8.GetBytes($$"""{"device":"CYD","protocol":2,"capabilities":[{{capabilities}}]}""")
                : type == Op.Telemetry ? System.Text.Encoding.UTF8.GetBytes(Answer) : [];
        }
        public void Post(Op type, byte[] data) => Calls.Enqueue((type, data, clock(), Environment.TickCount64));
        public void Dispose() { }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SavedLyricsGoWhenTheSenderStartsWithLyricsOff(bool lyrics)
    {
        var folder = Directory.CreateTempSubdirectory("cyd-lyrics-").FullName;
        try
        {
            var store = new LyricsStore(folder);
            store.Write(first, new("[00:01.00]saved", null, false));
            // Lyrics that are too old go as soon as the sender starts, without a new song.
            var old = Path.Combine(folder, new string('a', 64) + ".json");
            File.WriteAllText(old, "{}");
            File.SetLastWriteTimeUtc(old, DateTime.UtcNow.AddDays(-31));
            await Run("", new() { Lyrics = lyrics }, packets: 3, store: store);
            Assert.False(File.Exists(old));
            Assert.Equal(lyrics, store.Read(first) != null);
        }
        finally { if (Directory.Exists(folder)) Directory.Delete(folder, true); }
    }

    // Runs the real loop against a fake board until it has received the given number of packets.
    // Seconds are simulated unless real is set, so a busy machine does not change the times.
    static async Task<(Board Board, int Levels, List<string> Log)> Run(string capabilities, Music music, string state = "playing",
        int packets = 3, Action<Sender>? started = null, bool real = false, Track? playing = null,
        Func<TrackQuery, CancellationToken, Task<IReadOnlyList<LyricLine>>>? find = null, string answer = "", LyricsStore? store = null)
    {
        long now = 0;
        var settings = new Settings { Music = music, Connection = { Mode = "usb_only" }, Sensors = { LhmEnabled = false } };
        var board = new Board(capabilities, real ? () => Environment.TickCount64 : () => now) { Answer = answer };
        var log = new List<string>();
        int levels = 0;
        var track = playing ?? new Track(new Song("Title", "Artist", State: state, PositionS: 10, DurationS: 100),
            Query: first, MeasuredAt: Environment.TickCount64);
        var sender = new Sender(settings, _ => { }, text => { lock (log) log.Add(text); }, () => null)
        {
            Player = _ => Task.FromResult(track),
            Connect = command => new Transport(settings, command, factory: _ => board),
            FindLyrics = find ?? ((_, _) => Task.FromResult(Lines("line"))),
            Levels = _ => { levels++; return new byte[32]; },
            LyricsStore = store,
            Pace = real ? null : new(() => now, async (ms, ct) => { now += ms; await Task.Delay(1, ct); })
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

    [Theory]
    [InlineData("\"cover_rgb565\"", true)]
    [InlineData("\"media_artwork\"", false)]
    public async Task CoversAreSentInTheBestFormatTheDisplayTakes(string capabilities, bool pixels)
    {
        byte[] jpeg = [255, 216, 1], finished = [1, 2, 3, 4];
        var (board, _, _) = await Run(capabilities, new() { Spectrum = false }, playing: new Track(
            new Song("Title", "Artist", State: "playing", ArtworkId: "id"), jpeg, Pixels: finished));
        var sent = Assert.Single(board.Calls, x => x.Type == Op.Artwork).Data;
        Assert.Equal([2, .. "id"u8, .. pixels ? finished : jpeg], sent);
    }

    sealed class LyricsServer(ConcurrentQueue<string> urls) : System.Net.Http.HttpMessageHandler
    {
        protected override Task<System.Net.Http.HttpResponseMessage> SendAsync(System.Net.Http.HttpRequestMessage request, CancellationToken ct)
        {
            urls.Enqueue(request.RequestUri!.AbsoluteUri);
            return Task.FromResult(new System.Net.Http.HttpResponseMessage
            { Content = new System.Net.Http.StringContent("""{"syncedLyrics":"[00:01.00]これはテスト"}""") });
        }
    }

    // LRCLIB knows Japanese songs by their Japanese names. Only the display needs Latin letters.
    [Fact]
    public async Task LyricsAreLookedUpByTheOriginalNamesAndShownInRomaji()
    {
        const string title = "試験の歌", artist = "試験歌手 (CV. 見本)", album = "見本";
        var urls = new ConcurrentQueue<string>();
        using var http = new System.Net.Http.HttpClient(new LyricsServer(urls));
        var client = new LyricsClient(http);
        var (board, _, _) = await Run("", new() { Lyrics = true }, packets: 4, find: client.Find, playing: new Track(
            new Song(Media.Text(title), Media.Text(artist), Media.Text(album), State: "playing", PositionS: 1, DurationS: 100),
            Query: new(title, artist, album, 100), MeasuredAt: Environment.TickCount64));
        Assert.Equal("https://lrclib.net/api/get?track_name=" + Uri.EscapeDataString(title) + "&artist_name=" + Uri.EscapeDataString(artist)
            + "&album_name=" + Uri.EscapeDataString(album) + "&duration=100", Assert.Single(urls));
        var media = board.Telemetry[^1].Media;
        string line = (string)media["lyrics"]!.AsArray()[0]!["text"]!;
        foreach (var shown in new[] { (string)media["title"]!, (string)media["artist"]!, (string)media["album"]!, line })
        {
            Assert.NotEmpty(shown);
            Assert.All(shown, c => Assert.InRange(c, ' ', 'ū')); // Long vowels keep their macron.
        }
    }

    [Fact]
    public async Task OrderedPicturesGoOutBetweenTheSpectrumFrames()
    {
        var line = new LyricLine(1, "yoru", "夜の窓");
        var (board, _, log) = await Run("\"audio_spectrum\"", new() { Lyrics = true }, packets: 12,
            find: (_, _) => Task.FromResult<IReadOnlyList<LyricLine>>([line]), answer: "{\"ok\":true,\"lyric_pictures\":{\"set\":1,\"width\":296," +
                $"\"size\":28,\"height\":52,\"small\":16,\"center\":false,\"need\":[[{line.Id},0],[{line.Id},1]]}}}}");
        Assert.Equal([0, 1], board.Calls.Where(x => x.Type == Op.Lyric).Select(x => (int)x.Data[5]).Distinct());
        // Telemetry keeps its second and the spectrum its pace.
        var times = board.Telemetry.Select(x => x.At).ToArray();
        Assert.All(times.Zip(times.Skip(1)), x => Assert.Equal(1000, x.Second - x.First));
        Assert.InRange(board.Count(Op.Spectrum), 19 * (times.Length - 1), 20 * times.Length);
        Assert.Empty(log);
    }

    [Fact]
    public async Task LoopSendsSpectrumBetweenTelemetry()
    {
        long started = Environment.TickCount64;
        var (board, _, log) = await Run("\"audio_spectrum\"", new() { Lyrics = true }, packets: 4);
        var telemetry = board.Telemetry;
        Assert.Equal(Enumerable.Range(0, telemetry.Length).Select(i => i * 1000L), telemetry.Select(x => x.At));
        var frames = board.Calls.Where(x => x.Type == Op.Spectrum).Select(x => x.At).ToArray();
        Assert.Equal(Enumerable.Range(0, frames.Length).Select(i => i * 50L), frames);
        Assert.InRange(frames.Length, 60, 80);
        Assert.All(board.Calls.Where(x => x.Type == Op.Spectrum), x => Assert.Equal(32, x.Data.Length));
        Assert.Equal(1, board.Count(Op.StatusRequest));
        Assert.All(telemetry, x => Assert.IsType<JsonArray>(x.Media["lyrics"]));
        // The track is measured once, so its position can only move in the outgoing copy.
        // Each position was taken after the previous packet and before its own arrived.
        var taken = telemetry.Select(x => (double)x.Media["position_s"]! * 1000).ToArray();
        for (int i = 1; i < telemetry.Length; i++)
            for (int j = 0; j < i; j++)
                Assert.InRange(taken[i] - taken[j], telemetry[i - 1].Real - telemetry[j].Real - 1, telemetry[i].Real - (j == 0 ? started : telemetry[j - 1].Real) + 1);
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
        long started = Environment.TickCount64;
        // Also the only run of the default pacer with spectrum: a busy machine makes it late, but it is never early.
        var (board, _, _) = await Run("\"audio_spectrum\"", new(), started: sender => status = sender.Requests.Submit(null, default), real: true);
        var telemetry = board.Telemetry;
        for (int i = 0; i < telemetry.Length; i++) Assert.True(telemetry[i].At - started >= i * 1000);
        Assert.InRange(board.Calls.Count(x => x.Type == Op.Spectrum && x.At <= telemetry[^1].At), 1, (telemetry[^1].At - started) / 50 + 2);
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

    // Runs the pacer for ten seconds. Playback jumps at the given times, and a packet clears the jump.
    static async Task<(List<long> Regular, List<long> Extra, List<long> Frames)> Jumps(bool spectrum, Func<long, bool> jumped, int packetTime = 20)
    {
        long now = 0;
        List<long> regular = [], extra = [], frames = [];
        var pacer = new Pacer(() => now, (ms, _) =>
        {
            // The nudge ends the pause early.
            for (int i = 0; i < ms; i++) if (jumped(++now)) break;
            return Task.CompletedTask;
        });
        bool due = true;
        while (now < 10000)
        {
            (due ? regular : extra).Add(now);
            long sent = now;
            now += packetTime;
            due = await pacer.Next(() => { if (spectrum) frames.Add(now); return spectrum; }, default,
                () => { for (long t = sent + 1; t <= now; t++) if (jumped(t)) return true; return false; });
        }
        return (regular, extra, frames);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task JumpIsSentAtOnceAndTheRegularClockContinues(bool spectrum)
    {
        var (regular, extra, frames) = await Jumps(spectrum, t => t is 2300 or 5650);
        Assert.Equal(2, extra.Count);
        Assert.InRange(extra[0], 2300, 2300 + 50);
        Assert.InRange(extra[1], 5650, 5650 + 50);
        Assert.Equal(Enumerable.Range(0, 10).Select(i => i * 1000L), regular);
        if (spectrum) Assert.All(frames.Zip(frames.Skip(1)), x => Assert.InRange(x.Second - x.First, 20, 80));
        else Assert.Empty(frames);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ConstantJumpsAreLimitedToThreePerSecond(bool spectrum)
    {
        var (regular, extra, frames) = await Jumps(spectrum, _ => true);
        Assert.Equal(Enumerable.Range(0, 10).Select(i => i * 1000L), regular);
        Assert.InRange(extra.Count, 20, 30);
        Assert.All(extra.Zip(extra.Skip(3)), x => Assert.True(x.Second - x.First >= 1000));
        if (spectrum) Assert.InRange(frames.Count, 180, 202);
    }

    [Fact]
    public async Task JumpDuringALongPacketDoesNotShiftTheClock()
    {
        var (regular, extra, _) = await Jumps(false, t => t % 1000 == 990, packetTime: 100);
        // The extra packet ends after the regular one was due, which then follows at once.
        Assert.All(regular.Zip(regular.Skip(1)), x => Assert.InRange(x.Second - x.First, 1000, 1100));
        Assert.All(extra, x => Assert.InRange(x % 1000, 990, 999));
    }

    [Fact]
    public async Task BurstOfPlayerEventsCausesFewPolls()
    {
        var nudge = new Nudge();
        using var stop = new CancellationTokenSource();
        // Events from several foreign threads never wait and never fail.
        var events = Enumerable.Range(0, 3).Select(_ => Task.Run(() => { while (!stop.IsCancellationRequested) { nudge.Set(); Thread.Yield(); } })).ToArray();
        long start = Environment.TickCount64;
        int polls = 0;
        for (; polls < 4; polls++) await nudge.Wait(100, 60000, default);
        Assert.True(Environment.TickCount64 - start >= 300);
        stop.Cancel();
        await Task.WhenAll(events).WaitAsync(TimeSpan.FromSeconds(10));
        // Everything left over counts as one event, and without events the wait lasts until the regular poll.
        for (int i = 0; i < 3; i++) nudge.Set();
        await nudge.Wait(60000, default).WaitAsync(TimeSpan.FromSeconds(10));
        start = Environment.TickCount64;
        await nudge.Wait(10, 200, default);
        Assert.True(Environment.TickCount64 - start >= 150);
    }

    sealed class Source { public int Handlers; public bool Broken; }

    [Fact]
    public void HandlersStayOnOneSourceOnly()
    {
        int attached = 0;
        var watch = new Subscription<Source>(x => { attached++; x.Handlers++; if (x.Broken) throw new InvalidOperationException(); },
            x => { x.Handlers--; if (x.Broken) throw new InvalidOperationException(); });
        Source first = new(), again = new(), second = new() { Broken = true }, third = new();
        watch.Follow(first, ("player", 0));
        // The same session in a new object.
        for (int i = 0; i < 100; i++) watch.Follow(again, ("player", 0));
        Assert.Equal((1, 0, 1), (first.Handlers, again.Handlers, attached));
        // The player was restarted.
        watch.Follow(again, ("player", 1));
        Assert.Equal((0, 1), (first.Handlers, again.Handlers));
        // A session that fails is tried again by the next poll and leaves nothing behind.
        watch.Follow(second, ("other", 2));
        watch.Follow(second, ("other", 2));
        Assert.Equal((0, 0, 4), (again.Handlers, second.Handlers, attached));
        watch.Follow(third, ("third", 3));
        watch.Follow(null, (null as string, 3));
        Assert.Equal(0, third.Handlers);
        watch.Follow(third, ("third", 3));
        watch.Dispose();
        watch.Dispose();
        Assert.Equal(0, third.Handlers);
    }

    // The next regular packet would come a full second after the last one.
    [Fact]
    public async Task PauseReachesTheBoardBeforeTheNextRegularPacket()
    {
        var settings = new Settings { Connection = { Mode = "usb_only" }, Sensors = { LhmEnabled = false }, Music = { Spectrum = false } };
        var packets = System.Threading.Channels.Channel.CreateUnbounded<(string State, long At)>();
        Track Playing(string state) => new(new Song("Title", State: state, PositionS: 10, DurationS: 100000), MeasuredAt: Environment.TickCount64, Rate: 0);
        var current = Playing("playing");
        var sender = new Sender(settings, _ => { }, _ => { }, () => null)
        {
            Player = _ => Task.FromResult(Volatile.Read(ref current)),
            Connect = command => new Transport(settings, command, factory: _ => new Recorder(data =>
                packets.Writer.TryWrite(((string)JsonNode.Parse(data)!["media"]!["state"]!, Environment.TickCount64))))
        };
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var running = Task.Run(() => sender.Run(stop.Token));
        // Starting takes time, so only the first packet is closer to its successor.
        await packets.Reader.ReadAsync(stop.Token);
        long fastest = long.MaxValue;
        // A busy machine may delay some of the attempts.
        for (int i = 0; i < 8 && fastest > 700; i++)
        {
            var state = i % 2 == 0 ? "paused" : "playing";
            var last = await packets.Reader.ReadAsync(stop.Token);
            Volatile.Write(ref current, Playing(state));
            sender.PlayerChanged.Set();
            while (last.State != state)
            {
                var packet = await packets.Reader.ReadAsync(stop.Token);
                if (packet.State == state) fastest = Math.Min(fastest, packet.At - last.At);
                last = packet;
            }
        }
        stop.Cancel();
        await running;
        Assert.InRange(fastest, 0, 700);
    }

    [Fact]
    public async Task MissingBoardIsNotSearchedMoreOftenWhenThePlayerChanges()
    {
        int searches = 0, updates = 0;
        long now = 0;
        var settings = new Settings { Connection = { Mode = "usb_only" }, Sensors = { LhmEnabled = false } };
        using var stop = new CancellationTokenSource();
        var sender = new Sender(settings, _ => { if (++updates == 8) stop.Cancel(); }, _ => { }, () => null)
        {
            Player = _ => Task.FromResult(new Track(new Song("Title", State: "playing", PositionS: 0), MeasuredAt: 0)),
            Connect = command => new Transport(settings, command, factory: _ => { searches++; throw new IOException("CYD not found."); }),
            Pace = new(() => now, (ms, _) => { now += ms; return Task.CompletedTask; })
        };
        await Task.Run(() => sender.Run(stop.Token)).WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Equal(8, searches);
        Assert.InRange(now, 7000, 8000);
    }

    [Fact]
    public async Task PauseDuringASlowProbeIsInTheFirstPacket()
    {
        var current = new Track(new Song("Title", State: "playing", PositionS: 0), MeasuredAt: Environment.TickCount64);
        var polled = new TaskCompletionSource();
        bool pausing = false;
        var packet = new TaskCompletionSource<string>();
        var settings = new Settings { Connection = { Mode = "usb_only" }, Sensors = { LhmEnabled = false } };
        Sender sender = null!;
        sender = new Sender(settings, _ => { }, _ => { }, () => null)
        {
            Player = _ =>
            {
                // The second poll after the pause proves that the first one is stored.
                if (Volatile.Read(ref pausing) && current.Song.State == "paused") polled.TrySetResult();
                if (Volatile.Read(ref pausing)) current = current with { Song = current.Song with { State = "paused" } };
                return Task.FromResult(current);
            },
            Connect = command => new Transport(settings, command, factory: _ =>
            {
                Volatile.Write(ref pausing, true);
                polled.Task.Wait(TimeSpan.FromSeconds(30));
                return new Recorder(data => packet.TrySetResult((string)JsonNode.Parse(data)!["media"]!["state"]!));
            })
        };
        using var stop = new CancellationTokenSource();
        var running = Task.Run(() => sender.Run(stop.Token));
        Assert.Equal("paused", await packet.Task.WaitAsync(TimeSpan.FromSeconds(40)));
        stop.Cancel();
        await running;
    }
}
