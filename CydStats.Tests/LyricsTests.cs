using System.Net;
using System.Text;
using System.Text.Json;

namespace CydStats.Tests;

public class LrcLyricsTests
{
    static (double, string)[] Parse(string? text) => [.. Lrc.Parse(text).Select(l => (l.T, l.Text))];

    // The display accepts only ascending times with two decimals, so it would drop the second line.
    [Theory]
    [InlineData("[00:05.00]\n[00:05.00]First", "First")]
    [InlineData("[00:05.00]First\n[00:05.00]", "First")]
    [InlineData("[00:05.001]First\n[00:05.004]Second", "First")]
    [InlineData("[offset:9000]\n[00:05.00]First\n[00:06.00]Second", "Second")]
    public void LinesWithOneTimeBecomeOneLine(string text, string expected) =>
        Assert.Equal(expected, Assert.Single(Lrc.Parse(text)).Text);

    [Fact]
    public void ReadsEveryTimestampForm() => Assert.Equal(
        [(1, "whole"), (2.5, "tenths"), (3.25, "hundredths"), (64.125, "thousandths"), (6000, "long")],
        Parse("[00:01]whole\r\n[00:02.5]tenths\n[00:03.25] hundredths \r[01:04.125]thousandths\n[100:00.00]long"));

    [Fact]
    public void RepeatsLinesWithSeveralTimestampsAndSortsByTime() => Assert.Equal(
        [(5, "chorus"), (10, "verse"), (20, "chorus")],
        Parse("[00:20.00][00:05.00]chorus\n[00:10.00]verse"));

    [Fact]
    public void KeepsFirstOfLinesWithEqualTimes() => Assert.Equal(
        [(1, "b"), (2, "last")],
        Parse("[00:02.00]last\n[00:01.00]b\n[00:01.00]a\n[00:01.00]c"));

    [Fact]
    public void SkipsMetadataAndUntimedText() => Assert.Equal(
        [(1, "line")],
        Parse("\ufeff[ar:Somebody]\n[ti:Something]\n[length:03:20]\n[by:]\nplain text\n[00:01.00]line\n"));

    [Fact]
    public void ReadsFirstLineAfterByteOrderMark() => Assert.Equal([(1, "line")], Parse("\ufeff[00:01.00]line"));

    [Theory]
    [InlineData("[offset:+250]\n[00:10.00]line", 9.75)]
    [InlineData("[offset:250]\n[00:10.00]line", 9.75)]
    [InlineData("[Offset: -250 ]\n[00:10.00]line", 10.25)]
    [InlineData("[00:10.00]line\n[offset:1000]", 9)]
    [InlineData("[offset:5000]\n[00:01.00]line", 0)]
    [InlineData("[offset:soon]\n[00:10.00]line", 10)]
    [InlineData("[offset:99999999999999999999]\n[00:10.00]line", 10)]
    public void PositiveOffsetShowsLyricsEarlier(string text, double expected) =>
        Assert.Equal([(expected, "line")], Parse(text));

    [Fact]
    public void StripsWordTimestamps() => Assert.Equal(
        [(1, "one two three"), (2, "a < b <3")],
        Parse("[00:01.00]<00:01.00>one <00:01.40> two <00:01.80>th<00:01.900>ree\n[00:02.00]a < b <3"));

    [Fact]
    public void PreparesTextForTheDisplay()
    {
        Assert.Equal([(1, "It's déjà vu - ?")], Parse("[00:01.00]It’s  déjà vu – ж"));
        var line = Assert.Single(Parse("[00:01.00]今日は天気がいい")).Item2;
        Assert.Contains("tenki", line);
        Assert.DoesNotContain("?", line);
    }

    [Fact]
    public void KeepsOneEmptyLinePerBreak() => Assert.Equal(
        [(1, "a"), (2, ""), (5, "b"), (6, "")],
        Parse("[00:01.00]a\n[00:02.00]\n[00:04.00]\n[00:05.00]b\n[00:06.00]  \n[00:03.00]"));

    [Theory]
    [InlineData("♪ one ♫ two ♬", "one two")]
    [InlineData("🎵 one 🎶\ufe0f two ♪\ufe0e", "one two")]
    [InlineData("♩♭♮♯one", "one")]
    [InlineData("♪ ... one - two", "... one - two")]
    [InlineData("♪", "")]
    [InlineData("♪♫ 🎵\ufe0f 🎶", "")]
    [InlineData("♪ ... ♪", "")]
    [InlineData("– ♪… — ・♫·-", "")]
    [InlineData("...", "...")]
    [InlineData("-", "-")]
    public void RemovesMusicSymbols(string text, string expected) => Assert.Equal(
        [(1, "before"), (2, expected), (3, "after")],
        Parse($"[00:01.00]before\n[00:02.00]{text}\n[00:03.00]after"));

    [Fact]
    public void MusicSymbolsAreInstrumentalBreaks()
    {
        Assert.Equal([(1, "a"), (2, ""), (5, "b")],
            Parse("[00:01.00]a\n[00:02.00]♪\n[00:03.00]\n[00:04.00]🎶 ♪\n[00:05.00]b"));
        Assert.Empty(Parse("[00:01.00]♪\n[00:02.00]♫ ♫"));
    }

    [Fact]
    public void MusicSymbolsDoNotCountAsLetters()
    {
        Assert.Equal([(1, "ok")], Parse("[00:01.00]♪♪♪♪♪♪♪♪♪♪ ok 🎵🎵🎵"));
        Assert.Empty(Parse("[00:01.00]♪♪♪♪♪♪♪♪♪♪\n[00:02.00]♪ погода ♪"));
        Assert.Equal([(1, new string('x', 180))], Parse("[00:01.00]" + string.Concat(Enumerable.Repeat("🎵", 200)) + new string('x', 200)));
    }

    [Theory]
    [InlineData("[00:01.00]오늘은 날씨가 좋다\n[00:02.00]산책하러 가자")]
    [InlineData("[00:01.00]Сегодня хорошая погода\n[00:02.00]Пойдём гулять\n[00:03.00]ok")]
    [InlineData("[00:01.00]\n[00:02.00]")]
    public void SongThatCannotBeShownIsEmpty(string text) => Assert.Empty(Parse(text));

    // Kuromoji would read these as Japanese.
    [Theory]
    [InlineData("[00:01.00]今天天氣很好\n[00:02.00]我們一起去公園散步\n[00:03.00]晚上回家吃飯")]
    [InlineData("[ti:の]\n[00:01.00]今天天气很好\n[00:02.00]桌子上有一本书\n[00:03.00]ok")]
    public void ChineseSongIsEmpty(string text) => Assert.Empty(Parse(text));

    [Fact]
    public void ChineseCreditsDoNotHideAnotherSong() => Assert.Equal(
        [(1, "?? : Somebody"), (2, "Plain words"), (3, "come after it")],
        Parse("[00:01.00]作曲 : Somebody\n[00:02.00]Plain words\n[00:03.00]come after it"));

    [Fact]
    public void KanjiLinesOfJapaneseSongsAreRead() => Assert.Equal(
        [(1, "tenki yohō"), (2, "ame ga furu")], Parse("[00:01.00]天気予報\n[00:02.00]雨が降る"));

    // A Korean syllable is one letter, so a few English lines could outweigh them.
    [Fact]
    public void SongWithMostLinesMissingIsEmpty()
    {
        const string korean = "[00:01.00]산책하러 가자\n[00:02.00]창문을 열어\n", english = "[00:03.00]Walking slowly through the green park today\n";
        Assert.Empty(Parse(korean + english));
        Assert.Equal(4, Parse(korean + english + "[00:04.00]Everything is quiet").Length);
        Assert.Equal(3, Parse("[00:01.00]산책하러 가자\n[00:02.00]♪\n" + english).Length);
    }

    [Fact]
    public void GenuineQuestionMarksAreNotMissingLetters() => Assert.Equal(
        [(1, "???"), (2, "Why??????????"), (3, "?!")],
        Parse("[00:01.00]???\n[00:02.00]Why??????????\n[00:03.00]?!"));

    [Fact]
    public void QuestionMarksDoNotHideMissingLetters() =>
        Assert.Empty(Parse("[00:01.00]오늘은 날씨가 좋다??????????????????????"));

    [Fact]
    public void LongLinesAreCutToTheDisplayLimit()
    {
        Assert.Equal([(1, new string('x', 180))], Parse("[00:01.00]" + new string('x', 500)));
        Assert.Empty(Parse("[00:01.00]" + new string('좋', 500)));
    }

    [Fact]
    public void KeepsPartlyUnsupportedLines() => Assert.Equal(
        [(1, "Plain words come first"), (2, "then ??? again"), (3, "??")],
        Parse("[00:01.00]Plain words come first\n[00:02.00]then мир again\n[00:03.00]좋다"));

    [Fact]
    public void GarbageNeverThrows()
    {
        foreach (var text in new[] { null, "", " \r\n\t", "no timestamps", "[", "[]", "[aa:bb.cc]x", "[00:1]x", "[00:01.0000]x",
            "[00:01.00", "[٠٠:٠١.٠٠]x", "\0\u0001\ud800", "<html><body>502</body></html>", "{\"a\":[1]}" })
            Assert.Empty(Parse(text));
        Assert.Equal([(1, "ab?")], Parse("[00:01.00]ab\ud800"));
        Assert.Equal([(1, "ab?")], Parse("[00:01.00]ab\udc00"));
        Assert.Equal([(1, "ab?")], Parse("[00:01.00]ab\ufffe"));
    }

    [Fact]
    public void IgnoresOversizedInput()
    {
        const string line = "[00:01.00]line\n";
        Assert.Equal([(1, "line")], Parse(line + new string('x', 200 * 1024 - line.Length)));
        Assert.Empty(Parse(line + new string('x', 200 * 1024 - line.Length + 1)));
        Assert.Empty(Parse(line + new string('é', 100 * 1024)));
    }

    [Fact]
    public void StopsAfterThousandLines()
    {
        var rows = Parse(string.Join('\n', Enumerable.Range(0, 1500).Select(i => $"[{i / 60:00}:{i % 60:00}.00]n{i}")));
        Assert.Equal(1000, rows.Length);
        Assert.Equal((999, "n999"), rows[^1]);
        Assert.Equal(1000, Parse("[00:00.00]first\n" + string.Concat(Enumerable.Range(1, 5000).Select(i => $"[{i / 60:00}:{i % 60:00}.00]")) + "again").Length);
    }

    [Theory]
    [InlineData(-3, 10, 60)]
    [InlineData(0, 10, 60)]
    [InlineData(10, 10, 60)]
    [InlineData(19.9, 10, 60)]
    [InlineData(20, 10, 60)]
    [InlineData(30, 20, 70)]
    [InlineData(45, 30, 80)]
    [InlineData(65, 50, 80)]
    [InlineData(500, 70, 80)]
    public void WindowStartsOneLineBeforeTheCurrentOne(double position, double first, double last)
    {
        var lines = Enumerable.Range(1, 8).Select(i => new LyricLine(i * 10, "n" + i)).ToArray();
        var window = Lrc.Window(lines, position);
        Assert.Equal(Enumerable.Range((int)first / 10, (int)(last - first) / 10 + 1).Select(i => lines[i - 1]), window);
    }

    [Fact]
    public void WindowHandlesShortSongs()
    {
        Assert.Empty(Lrc.Window([], 10));
        Assert.Equal(new LyricLine(5, "only"), Assert.Single(Lrc.Window([new(5, "only")], 10)));
        // The last of several lines with the same time is the current one.
        Assert.Equal(["b", "c", "d"], Lrc.Window([new(1, "a"), new(2, "b"), new(2, "c"), new(9, "d")], 2).Select(l => l.Text));
    }
}

public class LyricsTests
{
    sealed class Server(Func<HttpRequestMessage, Task<HttpResponseMessage>> reply) : HttpMessageHandler
    {
        public List<string> Urls { get; } = [];
        public List<string> Headers { get; } = [];
        public Server(Func<string, HttpResponseMessage> reply) : this(r => Task.FromResult(reply(r.RequestUri!.AbsoluteUri))) { }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Urls.Add(request.Method + " " + request.RequestUri!.AbsoluteUri);
            Headers.AddRange(request.Headers.Select(h => h.Key + ": " + string.Join(" ", h.Value)));
            return reply(request).WaitAsync(ct);
        }
    }

    // Counts what the client accepts and does not announce its length.
    sealed class Endless : HttpContent
    {
        public long Sent;
        protected override bool TryComputeLength(out long length) { length = 0; return false; }
        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context)
        {
            await stream.WriteAsync("{\"plainLyrics\":\""u8.ToArray());
            for (var block = Encoding.ASCII.GetBytes(new string('x', 65536)); Sent < 8 << 20; Sent += block.Length)
                await stream.WriteAsync(block);
            await stream.WriteAsync("\"}"u8.ToArray());
        }
    }

    static readonly TrackQuery Track = new("Test title", "Test artist", "Test album", 200);
    static readonly TrackQuery Single = Track with { Album = "" };

    static HttpResponseMessage Json(string body, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
    static HttpResponseMessage Found(string? synced = "[00:01.00]found", bool instrumental = false) =>
        Json(JsonSerializer.Serialize(new { id = 1, name = "n", trackName = "n", artistName = "a", albumName = "b", duration = 200.0,
            instrumental, plainLyrics = synced == null ? null : "found", syncedLyrics = synced }));
    static HttpResponseMessage Missing() =>
        Json("""{"code":404,"name":"TrackNotFound","message":"Failed to find specified track"}""", HttpStatusCode.NotFound);
    static object Hit(string title, string artist, double? duration, string? synced) =>
        new { trackName = title, artistName = artist, duration, instrumental = false, syncedLyrics = synced };
    static HttpResponseMessage Hits(params object[] hits) => Json(JsonSerializer.Serialize(hits));
    static HttpResponseMessage Hits() => Hits(Hit("Test title", "Test artist", 200, "[00:01.00]found"));
    static HttpResponseMessage Limited(string? retryAfter = null, DateTimeOffset? date = null)
    {
        var response = Json("{}", HttpStatusCode.TooManyRequests);
        if (retryAfter != null) response.Headers.TryAddWithoutValidation("Retry-After", retryAfter);
        response.Headers.Date = date;
        return response;
    }

    static LyricsClient Client(Server server, Func<long>? clock = null, List<TimeSpan>? delays = null) =>
        new(new HttpClient(server), clock) { Delay = (time, ct) => { delays?.Add(time); return Task.CompletedTask; } };

    static async Task<Exception> Fails(LyricsClient client, TrackQuery track)
    {
        var error = await Record.ExceptionAsync(() => client.Find(track, default));
        Assert.True(error is IOException or HttpRequestException, error?.ToString() ?? "No exception");
        Assert.DoesNotContain(track.Title, error!.ToString());
        return error;
    }

    [Fact]
    public async Task SendsEncodedOriginalMetadata()
    {
        var server = new Server(_ => Found());
        var lines = await Client(server).Find(new("Łąka & rzeka?", "A/B + #1", "x=y 今日", 215.4), default);
        Assert.Equal([new LyricLine(1, "found")], lines);
        Assert.Equal("GET https://lrclib.net/api/get?track_name=%C5%81%C4%85ka%20%26%20rzeka%3F&artist_name=A%2FB%20%2B%20%231" +
            "&album_name=x%3Dy%20%E4%BB%8A%E6%97%A5&duration=215", Assert.Single(server.Urls));
    }

    [Theory]
    [InlineData(null, "")]
    [InlineData(double.NaN, "")]
    [InlineData(-5.0, "")]
    [InlineData(0.4, "")]
    [InlineData(1.0, "&duration=1")]
    [InlineData(3600.0, "&duration=3600")]
    public async Task LeavesOutMissingAlbumAndDuration(double? duration, string expected)
    {
        var server = new Server(_ => Found());
        await Client(server).Find(new("t", "a", " ", duration), default);
        Assert.Equal("GET https://lrclib.net/api/get?track_name=t&artist_name=a" + expected, Assert.Single(server.Urls));
    }

    // Films and long mixes only match other recordings by name.
    [Theory]
    [InlineData(3601.0)]
    [InlineData(double.PositiveInfinity)]
    public async Task SendsNothingForTracksLongerThanAnHour(double duration)
    {
        var server = new Server(_ => Found());
        Assert.Empty(await Client(server).Find(Track with { DurationS = duration }, default));
        Assert.Empty(server.Urls);
    }

    [Fact]
    public void ConnectionKeepsMetadataAtTheService()
    {
        using var handler = LyricsClient.Handler();
        Assert.False(handler.AllowAutoRedirect);
        Assert.False(handler.UseCookies);
    }

    [Fact]
    public async Task IdentifiesOnlyTheAppVersion()
    {
        var server = new Server(_ => Found());
        await Client(server).Find(Track, default);
        var header = Assert.Single(server.Headers);
        Assert.Matches(@"^User-Agent: CydStats/\d+\.\d+\.\d+$", header);
        Assert.EndsWith("/" + typeof(LyricsClient).Assembly.GetName().Version!.ToString(3), header);
    }

    [Theory]
    [InlineData("", "artist")]
    [InlineData("title", "")]
    [InlineData(" ", "artist")]
    [InlineData(null, null)]
    public async Task SendsNothingWithoutTitleOrArtist(string? title, string? artist)
    {
        var server = new Server(_ => Found());
        Assert.Empty(await Client(server).Find(new(title!, artist!, "album", 200), default));
        Assert.Empty(server.Urls);
    }

    [Fact]
    public async Task InstrumentalOrUnsyncedTrackIsEmptyAndCached()
    {
        foreach (var (reply, requests) in new[] { (() => Found(instrumental: true), 1), (() => Found(null), 2), ((Func<HttpResponseMessage>)(() => Json("{}")), 2) })
        {
            var server = new Server(url => url.Contains("/search") ? Json("[]") : reply());
            var client = Client(server);
            Assert.Empty(await client.Find(Track, default));
            Assert.Empty(await client.Find(Track, default));
            Assert.Equal(requests, server.Urls.Count);
        }
    }

    [Fact]
    public async Task UnknownTrackIsSearchedAfterTheExactLookups()
    {
        var delays = new List<TimeSpan>();
        var server = new Server(url => url.Contains("/search") ? Hits() : Missing());
        var client = Client(server, delays: delays);
        Assert.Equal("found", Assert.Single(await client.Find(Track, default)).Text);
        Assert.Equal(["GET https://lrclib.net/api/get?track_name=Test%20title&artist_name=Test%20artist&album_name=Test%20album&duration=200",
            "GET https://lrclib.net/api/get?track_name=Test%20title&artist_name=Test%20artist&duration=200",
            "GET https://lrclib.net/api/search?track_name=Test%20title&artist_name=Test%20artist"], server.Urls);
        Assert.Equal([TimeSpan.FromMilliseconds(300), TimeSpan.FromMilliseconds(300)], delays);
        await client.Find(Track, default);
        Assert.Equal(3, server.Urls.Count);
    }

    [Fact]
    public async Task UnknownAlbumIsRetriedOnceWithoutAlbum()
    {
        var delays = new List<TimeSpan>();
        var server = new Server(url => url.Contains("album_name") ? Missing() : Found());
        var client = Client(server, delays: delays);
        Assert.Equal("found", Assert.Single(await client.Find(Track, default)).Text);
        Assert.Equal(["GET https://lrclib.net/api/get?track_name=Test%20title&artist_name=Test%20artist&album_name=Test%20album&duration=200",
            "GET https://lrclib.net/api/get?track_name=Test%20title&artist_name=Test%20artist&duration=200"], server.Urls);
        Assert.Equal([TimeSpan.FromMilliseconds(300)], delays);
        await client.Find(Track, default);
        Assert.Equal(2, server.Urls.Count);
    }

    // LRCLIB lists a song mostly under its plain title and first artist, players report all of them.
    [Theory]
    [InlineData("Song", "First, Second & Third", "Song", "First")]
    [InlineData("Song (feat. Second & Third)", "First & Second", "Song", "First")]
    [InlineData("Song feat. Second", "First", "Song", "First")]
    [InlineData("Song prod. SOMEBODY", "First x Second", "Song", "First")]
    [InlineData("Song [Live] (from The Film: The Album)", "First", "Song", "First")]
    [InlineData("Song - Remastered 2011", "First", "Song", "First")]
    [InlineData("歌 (2021 Remastered Version)", "歌手 (CV. Voice)", "歌", "歌手")]
    [InlineData("Song", "Name(CV.Voice)", "Song", "Name")]
    [InlineData("Song", "A/BC, First", "Song", "A/BC")]
    [InlineData("(Song)", "&", "(Song)", "&")]
    [InlineData("Prod - Left & Right", "Featherweight", "Prod - Left & Right", "Featherweight")]
    public async Task SearchUsesThePlainTitleAndFirstArtist(string title, string artist, string plain, string first)
    {
        var server = new Server(url => url.Contains("/search") ? Json("[]") : Missing());
        await Client(server).Find(new(title, artist, "", 200), default);
        Assert.Equal($"GET https://lrclib.net/api/search?track_name={Uri.EscapeDataString(plain)}&artist_name={Uri.EscapeDataString(first)}", server.Urls[1]);
    }

    [Fact]
    public async Task SearchTakesTheClosestReadableVersionOfTheSameSong()
    {
        async Task<string?> Pick(TrackQuery track, params object[] hits) =>
            (await Client(new Server(url => url.Contains("/search") ? Hits(hits) : Found(null))).Find(track, default)).FirstOrDefault()?.Text;
        var track = new TrackQuery("Song (feat. Second)", "First & Second", "", 200);
        const string good = "[00:01.00]good", wrong = "[00:01.00]wrong";
        Assert.Equal("good", await Pick(track, Hit("Song", "First", 203, wrong), Hit("SONG", "first - Topic", 201, good), Hit("Song", "First", 198, wrong)));
        Assert.Equal("good", await Pick(track, Hit("Song", "First", 200, null), Hit("Song", "First", 200, "[00:01.00]오늘은"), Hit("Song (feat. Second)", "First, Second", 202, good)));
        Assert.Equal("good", await Pick(track with { DurationS = null }, Hit("Song", "First", null, good)));
        Assert.Equal("good", await Pick(new("Café (Remix)", "Béla", "", 200), Hit("Cafe", "Bela", 200, wrong), Hit("Cafe - Remix", "Bela", 200, good)));
        Assert.Equal("good", await Pick(new("Song", "Fir-St", "", 200), Hit("Song", "Firsty", 200, wrong), Hit("Song", "FirSt", 200, good)));
        Assert.Null(await Pick(new("Song", "Name", "", 200), Hit("Song", "Surname", 200, wrong)));
        Assert.Null(await Pick(new("???", "!!!", "", 200), Hit("...", "!!!", 200, wrong), Hit("???", "First", 200, wrong)));
        // Another singer, another song, another version, another length.
        Assert.Null(await Pick(track, Hit("Song", "Other", 200, wrong), Hit("Song Two", "First", 200, wrong), Hit("Song (Live)", "First", 200, wrong),
            Hit("Song (Sped Up)", "First", 200, wrong), Hit("Song", "First", 204, wrong), Hit("Song", "First", null, wrong)));
    }

    [Fact]
    public async Task MissingTrackIsEmptyAndCached()
    {
        var delays = new List<TimeSpan>();
        var server = new Server(_ => Missing());
        var client = Client(server, delays: delays);
        Assert.Empty(await client.Find(Single, default));
        Assert.Equal(2, server.Urls.Count);
        Assert.Single(delays);
        Assert.Empty(await client.Find(Track, default));
        Assert.Equal(5, server.Urls.Count);
        Assert.Empty(await client.Find(Single, default));
        Assert.Empty(await client.Find(Track, default));
        Assert.Equal(5, server.Urls.Count);
    }

    [Theory]
    [InlineData("30", 30)]
    [InlineData(null, 60)]
    [InlineData("later", 60)]
    [InlineData("7200", 3600)]
    [InlineData("Fri, 25 Dec 2026 12:02:00 GMT", 120)]
    [InlineData("Sat, 26 Dec 2026 12:00:00 GMT", 3600)]
    public async Task RateLimitBlocksUntilRetryAfter(string? header, int seconds)
    {
        long now = 5000;
        var server = new Server(url => url.Contains("busy") ? Limited(header, new(2026, 12, 25, 12, 0, 0, TimeSpan.Zero)) : Found());
        var client = Client(server, () => now);
        await client.Find(Track, default);
        Assert.IsAssignableFrom<IOException>(await Fails(client, Single with { Title = "busy" }));
        Assert.Equal(2, server.Urls.Count);

        now += seconds * 1000 - 1;
        Assert.IsAssignableFrom<IOException>(await Fails(client, Single with { Title = "other" }));
        Assert.Equal("found", Assert.Single(await client.Find(Track, default)).Text);
        Assert.Empty(await client.Find(Single with { Title = "" }, default));
        Assert.Equal(2, server.Urls.Count);

        now++;
        Assert.Single(await client.Find(Single with { Title = "other" }, default));
        Assert.Equal(3, server.Urls.Count);
    }

    [Fact]
    public async Task RetryDateWithoutServerDateUsesTheSystemTime()
    {
        long now = 0;
        var server = new Server(url => url.Contains("busy") ? Limited(DateTimeOffset.UtcNow.AddMinutes(30).ToString("r")) : Found());
        var client = Client(server, () => now);
        await Fails(client, Single with { Title = "busy" });
        now = 25 * 60000;
        await Fails(client, Single);
        now = 31 * 60000;
        Assert.Single(await client.Find(Single, default));
    }

    [Fact]
    public async Task RateLimitDuringSearchBlocksWithTheDefaultClock()
    {
        var server = new Server(url => url.Contains("/search") ? Limited("3000") : Missing());
        var client = Client(server);
        await Fails(client, Track);
        await Fails(client, Track);
        await Fails(client, Single);
        Assert.Equal(3, server.Urls.Count);
    }

    [Fact]
    public async Task FailuresAreNotCached()
    {
        foreach (var fail in new Func<HttpResponseMessage>[] { () => throw new HttpRequestException("offline"),
            () => Json("<html>gateway</html>"), () => Json(""), () => Json("null"), () => Json("[]"), () => Json("\"text\""),
            () => Json("{\"syncedLyrics\":5}"), () => Json("{\"syncedLyrics\":\"[00:01.00]cut"),
            () => Json("{\"syncedLyrics\":\"[00:01.00]\\ud800\"}"), () => new(HttpStatusCode.NoContent) })
        {
            bool broken = true;
            var server = new Server(_ => broken ? fail() : Found());
            var client = Client(server);
            await Fails(client, Track);
            Assert.Single(server.Urls);
            broken = false;
            Assert.Single(await client.Find(Track, default));
        }
    }

    [Fact]
    public async Task FailedSearchIsNotCached()
    {
        var replies = new Queue<HttpResponseMessage>([Missing(), Missing(), Json("{}", HttpStatusCode.BadGateway), Missing(), Missing(), Hits()]);
        long now = 0;
        var client = Client(new Server(_ => replies.Dequeue()), () => now);
        await Fails(client, Track);
        now = 30000;
        Assert.Single(await client.Find(Track, default));
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest)]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.Gone)]
    public async Task PermanentRejectionIsCachedLikeAMissingTrack(HttpStatusCode code)
    {
        var server = new Server(_ => Json("{}", code));
        var client = Client(server);
        Assert.Empty(await client.Find(Single, default));
        Assert.Empty(await client.Find(Single, default));
        Assert.Equal(2, server.Urls.Count);
    }

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    [InlineData(HttpStatusCode.RequestTimeout)]
    [InlineData(HttpStatusCode.Redirect)]
    public async Task ServerFailuresBackOffUntilTheServiceAnswers(HttpStatusCode code)
    {
        long now = 0;
        bool broken = false;
        var server = new Server(_ => broken ? Json("{}", code) : Found());
        var client = Client(server, () => now);
        await client.Find(Single, default);
        broken = true;
        async Task Expect(int seconds)
        {
            int sent = server.Urls.Count;
            Assert.IsType<HttpRequestException>(await Fails(client, Track));
            now += seconds * 1000 - 1;
            await Fails(client, Track);
            Assert.Equal(sent + 1, server.Urls.Count);
            // Known tracks do not need the service.
            Assert.Single(await client.Find(Single, default));
            now++;
        }
        foreach (int seconds in new[] { 30, 60, 120, 240, 480, 600, 600 }) await Expect(seconds);
        broken = false;
        Assert.Single(await client.Find(Single with { Title = "other" }, default));
        broken = true;
        await Expect(30);
    }

    [Fact]
    public async Task ServerFailureHonoursRetryAfter()
    {
        long now = 0;
        var server = new Server(_ =>
        {
            var response = Json("{}", HttpStatusCode.ServiceUnavailable);
            response.Headers.TryAddWithoutValidation("Retry-After", "1800");
            return response;
        });
        var client = Client(server, () => now);
        await Fails(client, Single);
        now = 1799999;
        await Fails(client, Single);
        Assert.Single(server.Urls);
        now++;
        await Fails(client, Single);
        Assert.Equal(2, server.Urls.Count);
    }

    [Fact]
    public async Task StopsReadingAfterOneMegabyte()
    {
        var body = new Endless();
        await Fails(Client(new Server(_ => new(HttpStatusCode.OK) { Content = body })), Single);
        Assert.InRange(body.Sent, 0, 1 << 20);
        await Fails(Client(new Server(_ => Json("{\"plainLyrics\":\"" + new string('x', 1 << 20) + "\"}"))), Single);
        Assert.Empty(await Client(new Server(url => Json(url.Contains("/search") ? "[]" : "{\"plainLyrics\":\"" + new string('x', 1000000) + "\"}"))).Find(Single, default));
    }

    [Fact]
    public async Task RemembersTheTwentyMostRecentlyUsedQueries()
    {
        var server = new Server(_ => Found());
        var client = Client(server);
        Task Find(int i) => client.Find(Single with { Title = "t" + i }, default);
        for (int i = 0; i < 20; i++) await Find(i);
        await Find(0);
        Assert.Equal(20, server.Urls.Count);
        await Find(20);
        Assert.Equal(21, server.Urls.Count);
        await Find(0);
        await Find(2);
        Assert.Equal(21, server.Urls.Count);
        await Find(1);
        Assert.Equal(22, server.Urls.Count);
    }

    [Fact]
    public async Task CancellationIsNotCached()
    {
        using var cancel = new CancellationTokenSource();
        var server = new Server(url => url.Contains("album_name") ? Missing() : Found());
        var client = new LyricsClient(new HttpClient(server)) { Delay = (_, ct) => { cancel.Cancel(); return Task.Delay(Timeout.Infinite, ct); } };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.Find(Track, cancel.Token));
        Assert.Single(server.Urls);
        Assert.Single(await client.Find(Single, default));
    }

    [Fact]
    public async Task HttpTimeoutIsAnOrdinaryFailure()
    {
        var server = new Server(_ => new TaskCompletionSource<HttpResponseMessage>().Task);
        using var http = new HttpClient(server) { Timeout = TimeSpan.FromMilliseconds(20) };
        await Fails(new LyricsClient(http), Track);
    }

    [Fact]
    public async Task SendsOneRequestAtATime()
    {
        var pending = new TaskCompletionSource<HttpResponseMessage>();
        var server = new Server(_ => pending.Task);
        var client = Client(server);
        var first = client.Find(Track, default);
        var second = client.Find(Track, default);
        Assert.Single(server.Urls);
        pending.SetResult(Found());
        Assert.Equal(await first, await second);
        Assert.Single(server.Urls);
    }
}
