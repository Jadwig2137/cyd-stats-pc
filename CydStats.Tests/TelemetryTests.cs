using System.Text.Json.Nodes;
using System.Windows.Media.Imaging;

namespace CydStats.Tests;

public class TelemetryTests
{
    sealed class SlowMonitor : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            await Task.Delay(Timeout.Infinite, ct);
            throw new InvalidOperationException();
        }
    }

    [Fact]
    public async Task SensorHttpTimeoutLeavesTimeForWmi()
    {
        using var http = new HttpClient(new SlowMonitor());
        using var deadline = new CancellationTokenSource(2500);
        var readings = await MonitorSensors.Read(http, new(), deadline.Token, t =>
        {
            t.ThrowIfCancellationRequested();
            return new Readings(46);
        });
        Assert.Equal(46, readings.CpuTemperature);
    }

    [Fact]
    public void SensorFailureYieldsEmptySampleAndLogsOnce()
    {
        var log = new List<string>();
        string? last = null;
        Sample Fail() => throw new System.ComponentModel.Win32Exception(5);
        Assert.Equal(Sample.Empty, Hardware.PollSafely(Fail, ref last, log.Add));
        Assert.Equal(Sample.Empty, Hardware.PollSafely(Fail, ref last, log.Add));
        Assert.StartsWith("Local sensors: ", Assert.Single(log));
        var good = Sample.Empty with { Gpu = new(15) };
        Assert.Equal(good, Hardware.PollSafely(() => good, ref last, log.Add));
        Hardware.PollSafely(Fail, ref last, log.Add);
        Assert.Equal(2, log.Count);
        Hardware.PollSafely(() => throw new InvalidOperationException("another failure"), ref last, log.Add);
        Assert.Equal("Local sensors: another failure", log[^1]);
        Assert.Equal(3, log.Count);
    }

    [Theory]
    [InlineData("Mötley Crüe – déjà vu", "Mötley Crüe - déjà vu")]
    [InlineData("Żółć gęślą jaźń", "Żółć gęślą jaźń")]
    [InlineData("Line 1\r\nLine\t2", "Line 1 Line 2")]
    [InlineData("Song ♫", "Song ?")]
    public void NormalizesForDisplayFonts(string title, string expected) => Assert.Equal(expected, Media.Text(title));

    [Fact]
    public void RomanizesJapanese()
    {
        Assert.Contains("yoru", Media.Text("夜に駆ける"));
        Assert.DoesNotContain("?", Media.Text("ｱｲﾄﾞﾙ"));
    }

    [Theory]
    [InlineData("今日は、天気がいい。", "kyō ha, tenki ga ii.")]
    [InlineData("夜、　夜。 夜", "yoru, yoru. yoru")]
    [InlineData("「夜」 『夜』", "\"yoru\" \"yoru\"")]
    [InlineData("夜！？", "yoru!?")]
    [InlineData("夜！夜？", "yoru! yoru?")]
    [InlineData("ジョン・レノン", "jon renon")]
    [InlineData("A〜B～C…", "A~B~C...")]
    [InlineData("‘a’ “b” – —", "'a' \"b\" - -")]
    [InlineData("Ｔｅｓｔ　１２３　（ＯＫ）＆：", "Test 123 (OK)&:")]
    [InlineData("｢夜｣､夜｡", "\"yoru\", yoru.")]
    [InlineData("What? No, (really) \"yes\"!Go", "What? No, (really) \"yes\"!Go")]
    public void JapanesePunctuationAndFullWidthTextStayReadable(string title, string expected) =>
        Assert.Equal(expected, Media.Text(title));

    [Theory]
    [InlineData("待って", "matte")]
    [InlineData("走った。", "hashitta.")]
    [InlineData("笑って歩いた", "waratte arui ta")]
    [InlineData("行っちゃった", "itchatta")]
    [InlineData("きっと学校", "kitto gakkō")]
    [InlineData("ベッド", "beddo")]
    [InlineData("あっ", "a")]
    public void DoubledConsonantsSurviveWordBoundaries(string title, string expected) => Assert.Equal(expected, Media.Text(title));

    [Theory]
    [InlineData("今日はSunnyな日", "kyō ha Sunny na hi")]
    [InlineData("ずっとLoveだ", "zutto Love da")]
    [InlineData("3時、2026年", "3 toki, 2026 toshi")]
    [InlineData("100％の空！", "100% no sora!")]
    [InlineData("【MV】夜（Live）", "[MV] yoru (Live)")]
    [InlineData("Love「夜」Love", "Love\"yoru\"Love")]
    public void LatinAndJapaneseWordsAreSeparated(string title, string expected) => Assert.Equal(expected, Media.Text(title));

    [Theory]
    [InlineData("„Cicha noc”", "\"Cicha noc\"")]
    [InlineData("‚ja‘ ‹oui›", "'ja' 'oui'")]
    [InlineData("a‐b‑c−d―e", "a-b-c-d-e")]
    [InlineData("《A》〈B〉〔C〕", "\"A\"\"B\"[C]")]
    [InlineData("Buổi tối trở về nhà", "Buoi toi tro ve nhà")]
    [InlineData("Bună ziua și țara", "Bună ziua si tara")]
    [InlineData("x\u030c e\u0301", "x é")]
    [InlineData("zero\u200bwidth \u200eleft\ufeff", "zerowidth left")]
    [InlineData("a\0b\u007fc\u0092d\u0085e", "abcd e")]
    [InlineData("좋다 мир ≠", "?? ??? ?")]
    public void CharactersOutsideTheFontHaveReadableReplacements(string title, string expected) => Assert.Equal(expected, Media.Text(title));

    [Fact]
    public void LatinLettersOfTheFontStayUnchanged()
    {
        var letters = string.Concat(Enumerable.Range(0xA1, 0x180 - 0xA1).Select(c => (char)c));
        Assert.Equal(letters[..100], Media.Text(letters[..100]));
        Assert.Equal(letters[100..], Media.Text(letters[100..]));
    }

    // Not a theory, because attributes cannot store lone surrogates.
    [Fact]
    public void BrokenUnicodeDoesNotThrow()
    {
        Assert.Equal("Title?", Media.Text("Title\ud83c"));
        Assert.Equal("?Title", Media.Text("\udc00Title"));
        Assert.Equal("Title??", Media.Text("Title\ufffe\uffff"));
    }

    [Fact]
    public void ExpandedPunctuationStaysWithinTheTextLimit() =>
        Assert.InRange(Media.Text(new string('…', 100)).Length, 180, 180);

    [Fact]
    public void LiveWindowsSampleProducesFirmwareFields()
    {
        using var hw = new Hardware();
        var sample = hw.Poll(new(50));
        var json = JsonNode.Parse(Sender.Payload(sample, new Song(PositionS: 45), new(), 1, 8765))!;
        Assert.Equal(2, (int)json["version"]!);
        Assert.True((long)json["system"]!["memory_total_bytes"]! > 0);
        Assert.Equal(50, (double)json["system"]!["cpu_temperature_c"]!);
        Assert.True(json["gpu"]!.AsObject().ContainsKey("utilization_percent"));
        Assert.Equal(45, (double)json["media"]!["position_s"]!);
        Assert.Equal(8765, (int)json["sender"]!["media_command_port"]!);
    }

    static Track Playing(double? position = 60, double? duration = 200, string state = "playing", double rate = 1) =>
        new(new Song("Title", "Artist", State: state, PositionS: position, DurationS: duration), MeasuredAt: 10000, Rate: rate);

    [Theory]
    [InlineData("playing", 60d, 200d, 1, 61.5)]
    [InlineData("playing", 60d, 200d, 2, 63d)]
    [InlineData("playing", 60d, null, 1, 61.5)]
    [InlineData("playing", 199d, 200d, 1, 200d)]
    [InlineData("playing", 1d, 200d, -1, 0d)]
    [InlineData("playing", null, 200d, 1, null)]
    [InlineData("paused", 60d, 200d, 1, 60d)]
    [InlineData("stopped", 60d, 200d, 1, 60d)]
    [InlineData("unknown", 60d, 200d, 1, 60d)]
    public void PositionIsMovedToTheMomentOfSending(string state, double? position, double? duration, double rate, double? expected)
    {
        var track = Playing(position, duration, state, rate);
        Assert.Equal(expected, track.At(11500).PositionS);
        // Moving the outgoing copy must not add up over several packets.
        Assert.Equal(expected, track.At(11500).PositionS);
        Assert.Equal(position, track.Song.PositionS);
    }

    [Fact]
    public void PositionWithoutMeasurementTimeIsSentAsIs()
    {
        Assert.Equal(60, new Track(new Song(State: "playing", PositionS: 60)).At(99999).PositionS);
        Assert.Null(new Track(new()).At(99999).PositionS);
    }

    static JsonNode Sent(Song song) => JsonNode.Parse(Sender.Payload(Sample.Empty, song, new(), 1, null))!["media"]!;

    [Fact]
    public void LyricsAreNullWhenDisabledAndEmptyWhenMissing()
    {
        IReadOnlyList<LyricLine> All(IReadOnlyList<LyricLine> lines, double position) => lines;
        var off = Sent(Sender.Outgoing(Playing(), null, 0, 10000, All)).AsObject();
        Assert.True(off.ContainsKey("lyrics") && off["lyrics"] == null);
        Assert.True(off.ContainsKey("accent") && off["accent"] == null);
        Assert.Empty(Sent(Sender.Outgoing(Playing(), [], 0, 10000, All))["lyrics"]!.AsArray());
        // Lines cannot follow a player that does not report its position.
        Assert.Empty(Sent(Sender.Outgoing(Playing(position: null), [new(1, "a")], 0, 10000, All))["lyrics"]!.AsArray());
        // A broken window must not cost the whole packet.
        Assert.Empty(Sent(Sender.Outgoing(Playing(), [new(1, "a")], 0, 10000, (_, _) => throw new ArgumentException()))["lyrics"]!.AsArray());
        Assert.Equal(63519, (int)Sent(new Song(Accent: 63519))["accent"]!);
    }

    [Theory]
    [InlineData("Chrome", true)]
    [InlineData("Chrome._crx_abcdef", true)]
    [InlineData("MSEdge", true)]
    [InlineData("Microsoft.MicrosoftEdge.Stable_8wekyb3d8bbwe!App", true)]
    [InlineData("firefox.exe", true)]
    [InlineData("308046B0AF4A39CB", true)] // Firefox names an installation by a hash.
    [InlineData("Mozilla.Firefox_n80bbvh6b1yt2!App", true)]
    [InlineData("OperaSoftware.OperaWebBrowser.1700000000", true)]
    [InlineData("Brave", true)]
    [InlineData("Vivaldi.ABCDEF", true)]
    [InlineData("Spotify.exe", false)]
    [InlineData("Cider", false)]
    [InlineData("vlc.exe", false)]
    [InlineData("", false)]
    [InlineData("308046B0AF4A39C", false)] // 15 digits.
    [InlineData("308046B0AF4A39CB0", false)] // 17 digits.
    [InlineData("308046B0AF4A39CG", false)] // G is not hexadecimal.
    public void BrowsersAreRecognised(string source, bool browser) => Assert.Equal(browser, MusicSource.IsBrowser(source));

    [Theory]
    [InlineData("Spotify.exe", -1, true)] // -1: lyrics are turned off.
    [InlineData("Spotify.exe", 0, true)]
    [InlineData("Chrome", -1, false)]
    [InlineData("Chrome", 0, false)]
    [InlineData("Chrome", 1, true)]
    public void BrowsersCountOnlyWithLyrics(string source, int lines, bool follow)
    {
        var track = Playing();
        track = track with { Song = track.Song with { Source = source } };
        LyricLine[]? lyrics = lines < 0 ? null : [.. Enumerable.Range(0, lines).Select(i => new LyricLine(i, "a"))];
        // The window is empty on purpose: all lyrics of the track count, not only the lines that are sent.
        Assert.Equal(follow, (bool)Sent(Sender.Outgoing(track, lyrics, 0, 10000, (_, _) => []))["follow"]!);
    }

    [Theory]
    [InlineData(0, 61.5, "12.35")]
    [InlineData(1500, 60, "13.85")]
    [InlineData(-5000, 66.5, "7.35")]
    public void LyricsOffsetMovesTheWindowAndTheTimes(int offset, double expectedPosition, string expectedTime)
    {
        double asked = -1;
        var song = Sender.Outgoing(Playing(), [new(12.3456, "Line"), new(20, "")], offset, 11500, (lines, position) =>
        {
            asked = position;
            return lines;
        });
        Assert.Equal(expectedPosition, asked, 6);
        var media = Sent(song);
        Assert.Equal(61.5, (double)media["position_s"]!);
        var first = media["lyrics"]![0]!.AsObject();
        Assert.Equal(["t", "text"], first.Select(x => x.Key));
        Assert.Equal(expectedTime, first["t"]!.ToJsonString());
        Assert.Equal("Line", (string?)first["text"]);
        Assert.Equal("", (string?)media["lyrics"]![1]!["text"]);
    }

    [Theory]
    [InlineData("both", true, false)]
    [InlineData("original", true, true)]
    [InlineData("romaji", false, false)]
    public void JapaneseLinesCarryAnIdForTheirPicture(string japanese, bool ids, bool hidden)
    {
        var media = Sent(Sender.Outgoing(Playing(), [new(1, "yoru", "夜"), new(2, "Hi")], 0, 10000, (all, _) => all, japanese)).AsObject();
        var line = media["lyrics"]![0]!.AsObject();
        Assert.Equal(ids ? ["t", "text", "id"] : ["t", "text"], line.Select(x => x.Key));
        if (ids) Assert.Equal(new LyricLine(5, "", "夜").Id, (uint)line["id"]!);
        Assert.Equal(["t", "text"], media["lyrics"]![1]!.AsObject().Select(x => x.Key));
        Assert.Equal(hidden, media.ContainsKey("romaji"));
        if (hidden) Assert.False((bool)media["romaji"]!);
        Assert.DoesNotContain("夜", (string)line["text"]!);
    }

    [Fact]
    public void SendsAtMostSixtyFourWordsStartingWithTheCurrentLine()
    {
        static string Words(int count) => string.Join(',', Enumerable.Range(0, count).Select(i => $"{2 * i}:{i}"));
        LyricLine[] lines = [new(1, "previous", Words: Words(20)), new(9, "current", Words: Words(32)), new(20, "next", Words: Words(32)),
            new(30, "after", Words: Words(3)), new(40, "none"), new(50, "last", Words: Words(29))];
        string?[] Sent() => [.. Sender.Outgoing(Playing(10), lines, 0, 10000, (all, _) => all).Lyrics!.Select(x => x.Words)];
        Assert.Equal(6, Sent().Length);
        Assert.Equal(new[] { null, lines[1].Words, lines[2].Words, null, null, null }, Sent());
        // With fewer words ahead, the previous line keeps its own.
        lines[2] = lines[2] with { Words = Words(3) };
        Assert.Equal(new[] { lines[0].Words, lines[1].Words, lines[2].Words, lines[3].Words, null, null }, Sent());
        lines[5] = lines[5] with { Words = Words(26) };
        Assert.Equal(new[] { null, lines[1].Words, lines[2].Words, lines[3].Words, null, lines[5].Words }, Sent());
    }

    [Fact]
    public void LongestPacketStaysBelowTheFirmwareDocument()
    {
        // Every character is escaped as six bytes.
        var text = new string('ź', 180);
        var track = new Track(new Song(text, text, text, text, "playing", 604799.123456, 604800, new string('f', 20), 65535), MeasuredAt: 0);
        var words = string.Join(',', Enumerable.Range(0, 32).Select(i => $"{148 + i}:{65504 + i}"));
        var lines = Enumerable.Range(0, 9).Select(i => new LyricLine(604000.123 + i, new string('ź', 400), "夜" + i, words)).ToArray();
        var song = Sender.Outgoing(track, lines, 5000, 333, (all, _) => all, "original");
        Assert.Equal(3, song.Lyrics!.Count);
        Assert.All(song.Lyrics, x => Assert.Equal(180, x.Text.Length));
        var weather = new JsonObject { ["temperature"] = -12.34, ["apparent_temperature"] = -12.34, ["wind_kmh"] = 123.45,
            ["is_day"] = true, ["units"] = "fahrenheit", ["location"] = text, ["weather_code"] = 45, ["description"] = "Thunderstorm" };
        const double x = 99.123456789012345;
        const long bytes = 999999999999999;
        var sample = new Sample(new(x, x, x, bytes, bytes, x * 1e9, x * 1e9, x * 1e9, x * 1e9), new(x, x, bytes, bytes, x, x));
        var at = DateTimeOffset.FromUnixTimeSeconds(1798842600);
        var packet = Sender.Payload(sample, song, new(weather, [new(at.ToUnixTimeSeconds() + 3600, true)]), 123456789.123, 65535, now: at);
        Assert.Equal("snow", (string?)JsonNode.Parse(packet)!["weather"]!["precipitation"]!["kind"]);
        // The board's document of 12288 bytes keeps the text decoded, two bytes for each six sent here.
        Assert.InRange(packet.Length, 8000, 11264);

        var normal = Sender.Outgoing(track, lines.Select(l => l with { Text = new string('a', 60) }).ToArray(), 0, 333, (all, _) => all);
        Assert.Equal(6, normal.Lyrics!.Count);
    }

    [Fact]
    public void ParsesLocalizedLhmSensors()
    {
        var values = MonitorSensors.Parse(JsonNode.Parse("""
            {"Children":[{"Text":"CPU Package","Value":"46,5 °C"},
              {"Text":"GPU","Children":[{"Text":"Load","Children":[{"Text":"GPU Core","Value":"48 %"}]},
              {"Text":"GPU Memory Used","Value":"1024 MB"}]}]}
            """)!);
        Assert.Equal(46.5, values.CpuTemperature);
        Assert.Equal(48, values.Graphics!.UtilizationPercent);
        Assert.Equal(1073741824L, values.Graphics.MemoryUsedBytes);
    }

    static readonly DateTimeOffset now = new(2026, 12, 25, 12, 0, 0, TimeSpan.Zero);
    static double? Position(double start, double end, double position, DateTimeOffset updated, double rate = 1) =>
        Media.Position(TimeSpan.FromSeconds(start), TimeSpan.FromSeconds(end), TimeSpan.FromSeconds(position), updated, now, rate);

    [Fact]
    public void PlayerWithoutATimelineHasNoPosition()
    {
        Assert.Null(Position(0, 0, 0, DateTimeOffset.FromFileTime(0)));
        Assert.Null(Position(0, 0, 0, default));
        // Any sign of a real timeline is enough.
        Assert.Equal(0, Position(0, 200, 0, DateTimeOffset.FromFileTime(0)));
        Assert.Equal(12, Position(0, 0, 12, DateTimeOffset.FromFileTime(0)));
    }

    [Theory]
    [InlineData(0, 200, 0, 0, 1, 0d)]
    // Right after a track change the length may still be unknown.
    [InlineData(0, 0, 0, 0, 1, 0d)]
    [InlineData(0, 0, 0, 2, 1, 2d)]
    [InlineData(0, 200, 30, 10, 1, 40d)]
    [InlineData(0, 200, 30, 10, 2, 50d)]
    [InlineData(0, 200, 30, 10, 0, 30d)]
    [InlineData(100, 300, 130, 10, 1, 40d)]
    [InlineData(0, 200, 195, 10, 1, 200d)]
    [InlineData(0, 200, 30, -10, 1, 30d)]
    [InlineData(0, 200, 5, 10, -1, null)]
    // Browsers do not update a two-hour recording on the way.
    [InlineData(0, 7200, 100, 5000, 1, 5100d)]
    [InlineData(0, 7200, 100, 100000, 1, 100d)]
    public void PositionFollowsTheTimeline(double start, double end, double position, double age, double rate, double? expected) =>
        Assert.Equal(expected, Position(start, end, position, now.AddSeconds(-age), rate));

    [Theory]
    [InlineData("playing", 61.5, false)]
    [InlineData("playing", 61.7, false)]
    [InlineData("playing", 61.3, false)]
    [InlineData("playing", 62d, true)]
    [InlineData("playing", 20d, true)]
    [InlineData("playing", null, true)]
    [InlineData("paused", 61.5, true)]
    public void OnlyAChangeOfStateOrASeekIsAJump(string state, double? position, bool expected)
    {
        // The display has shown 60 s at 10000 and has reached 61.5 s by itself.
        var polled = Playing(position, state: state) with { MeasuredAt = 11500 };
        Assert.Equal(expected, polled.Jumped(Playing(), 11500));
        Assert.Equal(expected, polled.Jumped(Playing(), 11900));
        Assert.False(polled.Jumped(polled, 20000));
    }

    [Fact]
    public void QuietPlayersDoNotJump()
    {
        Assert.False(new Track(new()).Jumped(new Track(new()), 5000));
        // Both have reached the end of the track.
        Assert.False(Playing(190).Jumped(Playing(199), 60000));
        Assert.False(Playing(60, state: "paused").Jumped(Playing(60, state: "paused") with { MeasuredAt = 1 }, 60000));
        Assert.True(Playing(90, state: "paused").Jumped(Playing(60, state: "paused"), 60000));
    }

    [Fact]
    public void SentLyricTimesAscendAfterRounding()
    {
        LyricLine[] lines = [new(1.01, "a"), new(1.02, "b"), new(1.03, "c"), new(1.034, "d"), new(1.5, "e")];
        for (int offset = -5000; offset <= 5000; offset++)
        {
            var sent = Sender.Outgoing(Playing(), lines, offset, 10000, (all, _) => all).Lyrics!;
            Assert.Equal(lines.Select(x => x.Text), sent.Select(x => x.Text));
            for (int i = 0; i < sent.Count; i++)
            {
                if (i > 0) Assert.True(sent[i].T > sent[i - 1].T, $"{sent[i - 1].T} and {sent[i].T} with {offset} ms");
                Assert.InRange(sent[i].T - lines[i].T - offset / 1000d, -0.03, 0.03);
                Assert.Equal(Math.Round(sent[i].T, 2), sent[i].T);
            }
        }
    }
}
