using System.Net;
using System.Text;
using System.Text.Json;

namespace CydStats.Tests;

public class CiderLyricsTests
{
    // Stands in for Cider. Nothing here talks to a real one.
    sealed class Server(Func<string, CancellationToken, Task<HttpResponseMessage>> reply) : HttpMessageHandler
    {
        public List<string> Urls { get; } = [];
        public Server(Func<string, HttpResponseMessage> reply) : this((url, _) => Task.FromResult(reply(url))) { }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Urls.Add(request.Method + " " + request.RequestUri!.AbsoluteUri);
            return reply(request.RequestUri!.AbsoluteUri, ct).WaitAsync(ct);
        }
    }

    static readonly TrackQuery Track = new("Test title", "Test artist", "Test album", 200);
    const string NowUrl = "GET http://127.0.0.1:10767/api/v1/playback/now-playing";
    const string LyricsUrl = "GET http://127.0.0.1:10767/api/v2/lyrics/1440?words=true";

    static HttpResponseMessage Json(string body, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
    static string Playing(string name = "Test title", string artist = "Test artist", double? millis = 200000,
        string play = """{"catalogId":"1440","id":"i.Abc","kind":"song"}""") =>
        "{\"status\":\"ok\",\"info\":{\"name\":" + JsonSerializer.Serialize(name) + ",\"artistName\":" + JsonSerializer.Serialize(artist)
        + ",\"albumName\":\"x\"," + (millis == null ? "" : $"\"durationInMillis\":{millis},") + "\"playParams\":" + play + "}}";
    // Every word is "text|start", the line is the words joined by spaces.
    static object Line(double start, double end, string text, params string[] words) => new
    {
        start, end, text, empty = false, isBackground = false,
        words = words.Length == 0 ? null : words.Select(x => x.Split('|')).Select(x => new
        { start = double.Parse(x[1], System.Globalization.CultureInfo.InvariantCulture), end, text = x[0], isBackground = false })
    };
    static object Back(double start, double end, string text) => new { start, end, text, empty = false, isBackground = true };
    static object Empty(double start, double end) => new { start, end, text = "", empty = true };
    static string Song(params object[] lines) => JsonSerializer.Serialize(new { data = new { id = "1440", lines } });
    static readonly string Boats = Song(Line(10, 11.5, "Paper boats go home", "Paper|10", "boats|10.32", "go|10.61", "home|11"));

    static Server Cider(string lyrics, string? now = null) => new(url => Json(url.Contains("now-playing") ? now ?? Playing() : lyrics));
    static CiderLyrics Client(Server server, List<TimeSpan>? delays = null) =>
        new(new HttpClient(server)) { Delay = (time, _) => { delays?.Add(time); return Task.CompletedTask; } };
    static Task<IReadOnlyList<LyricLine>> Find(string lyrics, TrackQuery? track = null) =>
        Client(Cider(lyrics)).Find(track ?? Track, default);

    [Fact]
    public async Task WordTimesBecomeCharacterAndHundredths()
    {
        var server = Cider(Boats);
        Assert.Equal([new LyricLine(10, "Paper boats go home", Words: "0:0,6:32,12:61,15:100")], await Client(server).Find(Track, default));
        Assert.Equal([NowUrl, LyricsUrl], server.Urls);
    }

    [Fact]
    public async Task ASongTimedByLineHasNoWords() => Assert.Equal([new LyricLine(1, "first"), new LyricLine(20.5, "second one")],
        await Find(Song(Line(1, 2, "first"), Line(20.5, 22, "second one"))));

    [Fact]
    public async Task EmptyLinesAreBreaks() => Assert.Equal([(0, ""), (17.411, "some words"), (21.093, ""), (30, "more")],
        (await Find(Song(Empty(0, 17.401), Line(17.411, 21.093, "some words"), Empty(21.093, 30), Line(30, 31, "more"))))
            .Select(x => (x.T, x.Text)));

    [Fact]
    public async Task TheOtherIdIsUsedWithoutACatalogId()
    {
        var server = Cider(Boats, Playing(play: """{"id":"i.Y-_1"}"""));
        Assert.Single(await Client(server).Find(Track, default));
        Assert.EndsWith("/lyrics/i.Y-_1?words=true", server.Urls[1]);
    }

    [Fact]
    public async Task NumbersAreTakenAsIds()
    {
        var server = Cider(Boats, Playing(play: """{"catalogId":1440}"""));
        Assert.Single(await Client(server).Find(Track, default));
        Assert.Equal(LyricsUrl, server.Urls[1]);
    }

    [Fact]
    public async Task ALateCiderIsAskedAgain()
    {
        int looks = 0;
        var delays = new List<TimeSpan>();
        var server = new Server(url => Json(!url.Contains("now-playing") ? Boats : ++looks == 1 ? Playing("Old song") : Playing()));
        Assert.Single(await Client(server, delays).Find(Track, default));
        Assert.Equal([NowUrl, NowUrl, LyricsUrl], server.Urls);
        Assert.Equal([TimeSpan.FromMilliseconds(500)], delays);
    }

    [Theory]
    [InlineData("Other song", "Test artist", 200000)]
    [InlineData("Test title (Live)", "Test artist", 200000)]
    [InlineData("Test title", "Somebody else", 200000)]
    [InlineData("Test title", "Test artist", 203100)]
    [InlineData("Test title", "Test artist", 196900)]
    public async Task AnotherTrackIsLookedAtThreeTimes(string name, string artist, int millis)
    {
        var delays = new List<TimeSpan>();
        var server = Cider(Boats, Playing(name, artist, millis));
        Assert.Empty(await Client(server, delays).Find(Track, default));
        Assert.Equal([NowUrl, NowUrl, NowUrl], server.Urls);
        Assert.Equal(2, delays.Count);
    }

    [Fact]
    public async Task UnknownLengthsDoNotMatter()
    {
        Assert.Single(await Client(Cider(Boats, Playing(millis: null))).Find(Track, default));
        Assert.Single(await Find(Boats, Track with { DurationS = null }));
    }

    [Theory]
    [InlineData("", "Test artist", 200)]
    [InlineData("Test title", " ", 200)]
    [InlineData("Test title", "Test artist", 3601)]
    public async Task SomeTracksAreNotLookedUp(string title, string artist, double length)
    {
        var server = Cider(Boats);
        Assert.Empty(await Client(server).Find(new(title, artist, "", length), default));
        Assert.Empty(server.Urls);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.Redirect)]
    public async Task AnyOtherStatusIsSilent(HttpStatusCode status)
    {
        var server = new Server(_ => Json("{}", status));
        Assert.Empty(await Client(server).Find(Track, default));
        Assert.Single(server.Urls);
        server = new Server(url => url.Contains("now-playing") ? Json(Playing()) : Json(Boats, status));
        Assert.Empty(await Client(server).Find(Track, default));
    }

    [Fact]
    public async Task ARefusedConnectionEndsItAtOnce()
    {
        var server = new Server(_ => throw new HttpRequestException("refused"));
        Assert.Empty(await Client(server).Find(Track, default));
        Assert.Single(server.Urls);
    }

    [Theory]
    [InlineData("")]
    [InlineData("<html>")]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("""{"info":5}""")]
    [InlineData("""{"info":{"name":5,"artistName":"Test artist"}}""")]
    [InlineData("""{"info":{"name":"Test title","artistName":"Test artist","durationInMillis":"200000","playParams":{"catalogId":"1440"}}}""")]
    [InlineData("""{"info":{"name":"Test title","artistName":"Test artist","durationInMillis":-1,"playParams":{"catalogId":"1440"}}}""")]
    [InlineData("""{"info":{"name":"Test title","artistName":"Test artist","playParams":{"catalogId":true}}}""")]
    [InlineData("""{"info":{"name":"Test title","artistName":"Test artist"}}""")]
    public async Task OddNowPlayingIsSilent(string now) => Assert.Empty(await Client(Cider(Boats, now)).Find(Track, default));

    [Theory]
    [InlineData("")]
    [InlineData("{\"data\":{\"lines\":[")]
    [InlineData("null")]
    [InlineData("""{"data":null}""")]
    [InlineData("""{"data":{"lines":"text"}}""")]
    [InlineData("""{"data":{"lines":[5]}}""")]
    [InlineData("""{"data":{"lines":[{"start":"1","text":"a"}]}}""")]
    [InlineData("""{"data":{"lines":[{"text":"a"}]}}""")]
    [InlineData("""{"data":{"lines":[{"start":1,"text":5}]}}""")]
    [InlineData("""{"data":{"lines":[{"start":1,"text":null}]}}""")]
    [InlineData("""{"data":{"lines":[{"start":1,"text":"a","empty":"no"}]}}""")]
    [InlineData("""{"data":{"lines":[{"start":-1,"text":"a"}]}}""")]
    [InlineData("""{"data":{"lines":[{"start":NaN,"text":"a"}]}}""")]
    [InlineData("""{"data":{"lines":[{"start":1e300,"text":"a"}]}}""")]
    [InlineData("""{"data":{"lines":[{"start":1e999,"text":"a"}]}}""")]
    [InlineData("""{"data":{"lines":[{"start":1,"end":-2,"text":"a"}]}}""")]
    [InlineData("""{"data":{"lines":[{"start":1,"text":"a","words":{}}]}}""")]
    [InlineData("""{"data":{"lines":[{"start":1,"text":"a","words":[{"text":"a","start":-1}]}]}}""")]
    [InlineData("""{"data":{"lines":[{"start":1,"text":"\ud800"}]}}""")]
    public async Task OddLyricsAreSilent(string lyrics) => Assert.Empty(await Find(lyrics));

    [Fact]
    public async Task LineTextCannotAddStampsTagsOrLines()
    {
        var line = Assert.Single(await Find(Song(Line(10, 11, "[00:01.00]Hello\n[offset:5000]\r\n[00:02.00]world"))));
        Assert.Equal((10, "[00:01.00]Hello [offset:5000] [00:02.00]world"), (line.T, line.Text));
        var japanese = Assert.Single(await Find(Song(Line(10, 11, "これは\r\n\u2028テスト"))));
        Assert.DoesNotContain(japanese.Original!, x => x is '\r' or '\n' or '\u2028');
    }

    [Theory]
    [InlineData("../../v1/playback/play")]
    [InlineData("..")]
    [InlineData(".")]
    [InlineData("1?x=2")]
    [InlineData("a b")]
    [InlineData("1\n")]
    [InlineData("ż")]
    [InlineData("11111111111111111111111111111111111111111111111111111111111111111")]
    public async Task AHostileIdMakesNoRequest(string id)
    {
        var server = Cider(Boats, Playing(play: "{\"catalogId\":" + JsonSerializer.Serialize(id) + "}"));
        Assert.Empty(await Client(server).Find(Track, default));
        Assert.Equal([NowUrl], server.Urls);
    }

    [Fact]
    public async Task ABodyOverOneMegabyteIsRefused()
    {
        string With(int padding) => "{\"pad\":\"" + new string('x', padding) + "\"," + Boats[1..];
        Assert.Single(await Find(With(1000)));
        Assert.Empty(await Find(With(1 << 20)));
    }

    [Fact]
    public async Task TextAndLineLimitsAreThoseOfLrclib()
    {
        var lines = Enumerable.Range(0, 1500).Select(i => (object)Line(i, i + 1, "n" + i)).ToArray();
        Assert.Equal(1000, (await Find(Song(lines))).Count);
        Assert.Empty(await Find(Song([.. Enumerable.Range(0, 300).Select(i => Line(i, i + 1, new string('x', 1000)))])));
        Assert.Empty(await Find(Song(Line(1, 2, "좋다"))));
    }

    [Fact]
    public async Task ItGivesUpAfterItsOwnLimit()
    {
        var server = new Server(async (_, ct) => { await Task.Delay(Timeout.Infinite, ct); throw new InvalidOperationException(); });
        var client = new CiderLyrics(new HttpClient(server)) { Limit = TimeSpan.FromMilliseconds(100) };
        Assert.Empty(await client.Find(Track, default).WaitAsync(TimeSpan.FromSeconds(30)));
        Assert.Equal(TimeSpan.FromSeconds(5), new CiderLyrics(new HttpClient()).Limit);
    }

    [Fact]
    public async Task TheCallersCancellationIsThrownOn()
    {
        using var stop = new CancellationTokenSource();
        var server = new Server(async (_, ct) => { stop.Cancel(); await Task.Delay(Timeout.Infinite, ct); throw new InvalidOperationException(); });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Client(server).Find(Track, stop.Token));
    }

    [Fact]
    public void TheHandlerStaysOnThisPc()
    {
        var handler = Assert.IsType<SocketsHttpHandler>(CiderLyrics.Handler());
        Assert.False(handler.AllowAutoRedirect);
        Assert.False(handler.UseCookies);
        Assert.False(handler.UseProxy);
        Assert.Equal(TimeSpan.FromMilliseconds(500), handler.ConnectTimeout);
    }

    [Fact]
    public async Task ABackingLineOverTheOneBeforeIsLeftOut()
    {
        var lines = await Find(Song(Line(1, 5, "lead"), Back(3, 6, "over"), Back(4, 7, "still over"), Back(5, 8, "after"), Line(7, 9, "next")));
        Assert.Equal(["lead", "after", "next"], lines.Select(x => x.Text));
        // A lead line stays even if it overlaps, and of two voices that start together the backing one goes.
        lines = await Find(Song(Back(1, 5, "under"), Line(1, 5, "lead"), Line(2, 6, "second")));
        Assert.Equal(["lead", "second"], lines.Select(x => x.Text));
    }

    [Fact]
    public async Task JapaneseIsRomanizedAndKeepsItsScript()
    {
        var line = Assert.Single(await Find(Song(Line(1, 3, "これ は テスト", "これ|1", "は|1.5", "テスト|2"))));
        Assert.Equal(Media.Text("これ は テスト"), line.Text);
        Assert.Equal("これ は テスト", line.Original);
        Assert.Null(line.Words);
    }

    // The two sources together.

    static readonly IReadOnlyList<LyricLine> None = [];
    static IReadOnlyList<LyricLine> Lines(string name, int count, int timed = 0) =>
        [.. Enumerable.Range(0, count).Select(i => new LyricLine(i, name, Words: i < timed ? "0:0" : null))];
    static Func<TrackQuery, CancellationToken, Task<IReadOnlyList<LyricLine>>> Gives(IReadOnlyList<LyricLine> lines) =>
        async (_, _) => { await Task.Yield(); return lines; };
    static Func<TrackQuery, CancellationToken, Task<IReadOnlyList<LyricLine>>> Throws(Exception ex) =>
        async (_, _) => { await Task.Yield(); throw ex; };
    static async Task<IReadOnlyList<LyricLine>> Hangs(TrackQuery track, CancellationToken ct)
    {
        await Task.Delay(Timeout.Infinite, ct);
        return None;
    }
    static Task<IReadOnlyList<LyricLine>> Both(IReadOnlyList<LyricLine> library, IReadOnlyList<LyricLine> player) =>
        new LyricsSources(Gives(library), Gives(player)).Find(Track, default);

    [Fact]
    public async Task LrclibWithWordsDoesNotWaitForCider()
    {
        var library = Lines("lrclib", 4, 3);
        CancellationToken seen = default;
        var sources = new LyricsSources(Gives(library), (t, ct) => Hangs(t, seen = ct));
        Assert.Same(library, await sources.Find(Track, default).WaitAsync(TimeSpan.FromSeconds(30)));
        Assert.True(seen.IsCancellationRequested);
    }

    [Fact]
    public async Task BothAreAskedTogether()
    {
        var asked = new TaskCompletionSource();
        var sources = new LyricsSources(
            async (_, _) => { await asked.Task; return Lines("lrclib", 4); },
            async (_, _) => { asked.SetResult(); await Task.Yield(); return Lines("cider", 4, 4); });
        Assert.Equal("cider", (await sources.Find(Track, default).WaitAsync(TimeSpan.FromSeconds(30)))[0].Text);
    }

    [Theory]
    [InlineData(4, 4, 4, "cider")]
    [InlineData(8, 6, 2, "cider")]
    [InlineData(4, 4, 0, "lrclib")] // Only lines.
    [InlineData(8, 5, 5, "lrclib")] // Fewer than three quarters of the lines.
    [InlineData(8, 8, 1, "lrclib")] // Words for less than a quarter.
    [InlineData(4, 0, 0, "lrclib")]
    [InlineData(0, 4, 0, "cider")]
    [InlineData(0, 4, 4, "cider")]
    public async Task TheBetterAnswerWins(int library, int player, int timed, string winner) =>
        Assert.Equal(winner, (await Both(Lines("lrclib", library), Lines("cider", player, timed)))[0].Text);

    // LRCLIB has songs with word times for only some of the lines.
    [Theory]
    [InlineData(1, 8, "cider")]
    [InlineData(1, 0, "lrclib")]
    [InlineData(3, 4, "cider")]
    [InlineData(5, 5, "lrclib")]
    [InlineData(5, 4, "lrclib")]
    [InlineData(6, 8, "lrclib")] // Enough, so Cider is not waited for.
    public async Task AFewWordTimesAreNotEnough(int library, int player, string winner) =>
        Assert.Equal(winner, (await Both(Lines("lrclib", 8, library), Lines("cider", 8, player)))[0].Text);

    [Fact]
    public async Task NothingFromEitherIsNothing() => Assert.Empty(await Both(None, None));

    [Fact]
    public async Task AFailingLrclibGivesWayToCider()
    {
        var player = Lines("cider", 2);
        Assert.Same(player, await new LyricsSources(Throws(new IOException()), Gives(player)).Find(Track, default));
    }

    [Fact]
    public async Task WhenBothFailTheLrclibExceptionComesThrough()
    {
        var error = new HttpRequestException("down", null, HttpStatusCode.BadGateway);
        foreach (var player in new[] { Gives(None), Throws(new InvalidOperationException()) })
            Assert.Same(error, await Record.ExceptionAsync(() => new LyricsSources(Throws(error), player).Find(Track, default)));
    }

    [Fact]
    public async Task JapaneseStaysWithLrclib()
    {
        IReadOnlyList<LyricLine> library = [new(1, "a", "あ"), new(2, "b", "い")], timed = Lines("cider", 2, 2),
            japanese = [new(1, "c", "う", "0:0"), new(2, "d", "え", "0:0")], plain = Lines("lrclib", 2);
        Assert.Same(library, await Both(library, timed));
        Assert.Same(plain, await Both(plain, japanese));
        Assert.Same(japanese, await Both(None, japanese));
    }

    // LRCLIB may take longer than the feed waits. Cider's answer has been there for a while then.
    [Fact]
    public async Task CidersAnswerSurvivesTheFeedsTimeout()
    {
        var log = new List<string>();
        var player = Lines("cider", 2);
        var feed = new LyricsFeed(new LyricsSources(Hangs, Gives(player)).Find, log.Add, timeout: 200);
        feed.Update(Track, 0, default);
        for (int i = 0; i < 1500 && feed.For(Track).Count == 0; i++) await Task.Delay(20);
        Assert.Same(player, feed.For(Track));
        Assert.Empty(log);
        await feed.Stop();
    }

    [Fact]
    public async Task NothingFromCiderIsSaved()
    {
        var folder = Directory.CreateTempSubdirectory("cyd-lyrics-").FullName;
        try
        {
            var lrclib = new Server(url => Json(url.Contains("/api/get?") ? "{}" : "[]",
                url.Contains("/api/get?") ? HttpStatusCode.NotFound : HttpStatusCode.OK));
            var client = new LyricsClient(new HttpClient(lrclib), store: new LyricsStore(folder)) { Delay = (_, _) => Task.CompletedTask };
            var lines = await new LyricsSources(client.Find, Client(Cider(Boats)).Find).Find(Track, default);
            Assert.Equal("Paper boats go home", Assert.Single(lines).Text);
            var saved = Directory.GetFiles(folder);
            Assert.NotEmpty(saved);
            Assert.All(saved, x => Assert.DoesNotContain("boats", File.ReadAllText(x)));
        }
        finally { Directory.Delete(folder, true); }
    }
}
