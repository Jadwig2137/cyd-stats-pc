using System.Net;
using System.Text;
using System.Text.Json;

namespace CydStats.Tests;

public sealed class LyricsStoreTests : IDisposable
{
    readonly string root = Directory.CreateTempSubdirectory("cyd-lyrics-").FullName;
    string Folder => Path.Combine(root, "lyrics");
    DateTimeOffset time = new(2026, 12, 28, 12, 0, 0, TimeSpan.Zero);
    long ticks;
    public void Dispose() => Directory.Delete(root, true);

    static readonly TrackQuery Track = new("Secret title", "Hidden artist", "", 200);
    static readonly Lyrics Hit = new("[00:01.00]found", null, false), Miss = new(null, null, false);
    const string Timed = "version: \"1.0\"\nlines:\n- text: found\n  start_ms: 1000\n  words:\n  - {text: found, start_ms: 1000}\n";

    sealed class Server(Func<string, HttpResponseMessage> reply) : HttpMessageHandler
    {
        public int Requests;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests++;
            return Task.FromResult(reply(request.RequestUri!.AbsoluteUri));
        }
    }
    static HttpResponseMessage Json(object body, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(body as string ?? JsonSerializer.Serialize(body), Encoding.UTF8, "application/json") };
    static Server Knows(string synced = "[00:01.00]found", string? lyricsfile = Timed, bool instrumental = false) =>
        new(_ => Json(new { id = 1, instrumental, syncedLyrics = synced, lyricsfile }));
    static Server Unknown() => new(url => url.Contains("/search") ? Json("[]") : Json("{}", HttpStatusCode.NotFound));

    LyricsStore Store() => new(Folder, () => time);
    LyricsClient Client(Server server) => new(new HttpClient(server), () => ticks, Store()) { Delay = (_, _) => Task.CompletedTask };
    void Pass(TimeSpan span) { time += span; ticks += (long)span.TotalMilliseconds; }
    string[] Files() => Directory.Exists(Folder) ? Directory.GetFiles(Folder) : [];
    static async Task<string?> Text(LyricsClient client, TrackQuery? track = null) =>
        (await client.Find(track ?? Track, default)).FirstOrDefault()?.Text;

    [Fact]
    public async Task ASecondClientNeedsNoRequest()
    {
        Assert.Equal("found", await Text(Client(Knows())));
        var server = Unknown();
        Assert.Equal("found", await Text(Client(server)));
        Assert.Equal(0, server.Requests);
    }

    [Fact]
    public async Task LyricsAreAskedAgainAfterThirtyDays()
    {
        await Text(Client(Knows()));
        Pass(TimeSpan.FromDays(30) - TimeSpan.FromMinutes(1));
        var server = Knows("[00:01.00]new");
        Assert.Equal("found", await Text(Client(server)));
        Assert.Equal(0, server.Requests);
        // Being used does not make lyrics any younger.
        Pass(TimeSpan.FromMinutes(2));
        Assert.Equal("new", await Text(Client(server)));
        Assert.Equal(1, server.Requests);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AMissIsAskedAgainAfterTenMinutesAndThenOnceADay(bool sameClient)
    {
        var server = Unknown();
        var client = Client(server);
        async Task<int> After(TimeSpan span)
        {
            Pass(span);
            Assert.Null(await Text(sameClient ? client : Client(server)));
            return server.Requests;
        }
        Assert.Equal(2, await After(default));
        Assert.Equal(2, await After(TimeSpan.FromMinutes(9)));
        Assert.Equal(4, await After(TimeSpan.FromMinutes(2)));
        Assert.Equal(4, await After(TimeSpan.FromHours(23)));
        Assert.Equal(6, await After(TimeSpan.FromHours(2)));
        Assert.Equal(6, await After(TimeSpan.FromHours(23)));
    }

    [Fact]
    public async Task ARestartDoesNotMakeAMissYounger()
    {
        await Text(Client(Unknown()));
        Pass(TimeSpan.FromMinutes(9));
        var server = Unknown();
        var client = Client(server);
        Assert.Null(await Text(client));
        Assert.Equal(0, server.Requests);
        Pass(TimeSpan.FromMinutes(2));
        Assert.Null(await Text(client));
        Assert.Equal(2, server.Requests);
    }

    [Fact]
    public async Task AnInstrumentalIsNotAskedAgain()
    {
        await Text(Client(Knows(instrumental: true)));
        Pass(TimeSpan.FromDays(29));
        var server = Unknown();
        Assert.Null(await Text(Client(server)));
        Assert.Equal(0, server.Requests);
    }

    [Theory]
    [InlineData("")]
    [InlineData("{\"format\":1,")]
    [InlineData("[1]")]
    [InlineData("null")]
    [InlineData("{\"format\":2,\"saved\":\"2026-12-28T11:00:00+00:00\",\"synced\":\"[00:01.00]old\"}")]
    [InlineData("{\"format\":1,\"saved\":\"2026-12-29T12:00:00+00:00\",\"synced\":\"[00:01.00]old\"}")]
    [InlineData("{\"format\":1,\"saved\":\"2026-12-28T11:00:00+00:00\",\"synced\":\"no lines\"}")]
    [InlineData("large")]
    public async Task ADamagedOrForeignFileCountsAsAbsent(string content)
    {
        await Text(Client(Knows()));
        var file = Assert.Single(Files());
        if (content == "large") content = File.ReadAllText(file) + new string(' ', 1 << 20);
        File.WriteAllText(file, content);
        var server = Knows("[00:01.00]new");
        Assert.Equal("new", await Text(Client(server)));
        Assert.Equal(1, server.Requests);
        Assert.Equal("new", await Text(Client(Unknown())));
    }

    [Fact]
    public async Task ALyricsfileIsKeptOnlyWithWordTimes()
    {
        await Text(Client(Knows()));
        Assert.Equal(Timed, Store().Read(Track)!.Lyricsfile);
        await Text(Client(Knows(lyricsfile: "version: \"1.0\"\nlines:\n- text: found\n  start_ms: 1000\n")), Track with { Title = "Other", DurationS = null });
        Assert.Null(Store().Read(Track with { Title = "Other", DurationS = null })!.Lyricsfile);
    }

    [Fact]
    public async Task AResultThatIsNotFinalIsNotWritten()
    {
        var server = new Server(url => url.Contains("/search") ? throw new HttpRequestException("offline")
            : Json(new { syncedLyrics = "[00:01.00]plain" }));
        Assert.Equal("plain", await Text(Client(server)));
        Assert.Empty(Files());
    }

    [Fact]
    public async Task AFailedRequestIsNotWritten()
    {
        await Assert.ThrowsAnyAsync<HttpRequestException>(() => Client(new Server(_ => throw new HttpRequestException("offline"))).Find(Track, default));
        Assert.Empty(Files());
    }

    [Fact]
    public void TheNameAndContentDoNotTellTheSong()
    {
        Store().Write(Track with { Album = "Private album" }, Hit);
        var file = Assert.Single(Files());
        Assert.Matches("^[0-9a-f]{64}\\.json$", Path.GetFileName(file));
        var content = File.ReadAllText(file);
        foreach (var name in new[] { "Secret", "Hidden", "Private" }) Assert.DoesNotContain(name, content);
    }

    [Fact]
    public void TitleArtistAlbumAndRoundedLengthMakeTheName()
    {
        Store().Write(Track, Hit);
        Assert.Equal(Hit, Store().Read(Track with { DurationS = 200.4 }));
        foreach (var other in new[] { Track with { Title = "x" }, Track with { Artist = "x" }, Track with { Album = "x" },
            Track with { DurationS = 201 }, Track with { DurationS = null }, Track with { Title = "Secret title\nHidden", Artist = "artist" } })
            Assert.Null(Store().Read(other));
    }

    [Fact]
    public void KeepsTheFiveHundredUsedMostRecently()
    {
        static TrackQuery Numbered(int i) => Track with { Title = "t" + i };
        for (int i = 0; i < 500; i++) { Pass(TimeSpan.FromSeconds(1)); Store().Write(Numbered(i), Hit); }
        Pass(TimeSpan.FromSeconds(1));
        Assert.NotNull(Store().Read(Numbered(0)));
        Pass(TimeSpan.FromSeconds(1));
        Store().Write(Numbered(500), Hit);
        Assert.Equal(500, Files().Length);
        Assert.Null(Store().Read(Numbered(1)));
        Assert.NotNull(Store().Read(Numbered(0)));
        Assert.NotNull(Store().Read(Numbered(500)));
    }

    [Fact]
    public void TheWriteTimeSaysWhenSavedAndTheAccessTimeWhenUsed()
    {
        var saved = time.UtcDateTime;
        Store().Write(Track, Hit);
        var file = Assert.Single(Files());
        Pass(TimeSpan.FromDays(3));
        Assert.NotNull(Store().Read(Track));
        Assert.Equal((saved, time.UtcDateTime), (File.GetLastWriteTimeUtc(file), File.GetLastAccessTimeUtc(file)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OldFilesLeaveTheDisk(bool write)
    {
        Store().Write(Track, Hit);
        var old = Assert.Single(Files());
        var stale = Path.Combine(Folder, "stale.tmp");
        var fresh = Path.Combine(Folder, "fresh.tmp");
        foreach (var file in new[] { stale, fresh }) File.WriteAllText(file, "");
        Pass(TimeSpan.FromDays(30) - TimeSpan.FromMinutes(1));
        // Being used does not keep it.
        Store().Read(Track);
        File.SetLastWriteTimeUtc(stale, time.UtcDateTime - TimeSpan.FromHours(25));
        File.SetLastWriteTimeUtc(fresh, time.UtcDateTime - TimeSpan.FromHours(23));
        Store().Prune();
        Assert.Equal((true, false, true), (File.Exists(old), File.Exists(stale), File.Exists(fresh)));
        Pass(TimeSpan.FromMinutes(2));
        if (write) Store().Write(Track with { Title = "Other" }, Hit);
        else Store().Prune();
        Assert.False(File.Exists(old));
    }

    [Fact]
    public void AFolderThatIsALinkIsLeftAlone()
    {
        var target = Directory.CreateDirectory(Path.Combine(root, "elsewhere")).FullName;
        var mine = Path.Combine(target, "mine.json");
        var temp = Path.Combine(target, "mine.tmp");
        foreach (var file in new[] { mine, temp })
        {
            File.WriteAllText(file, "mine");
            File.SetLastWriteTimeUtc(file, time.UtcDateTime.AddYears(-1));
        }
        using (var link = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd", ["/c", "mklink", "/J", Folder, target])
            { CreateNoWindow = true, RedirectStandardOutput = true })!)
        {
            link.WaitForExit();
            Assert.Equal(0, link.ExitCode);
        }
        try
        {
            Store().Write(Track, Hit);
            Store().Prune();
            Store().Clear();
            Assert.Equal([mine, temp], Directory.GetFiles(target).Order());
            Assert.True(Directory.Exists(Folder));
        }
        finally { Directory.Delete(Folder); }
    }

    [Fact]
    public void ClearRemovesTheFolderOfLyrics()
    {
        Store().Clear();
        Store().Write(Track, Hit);
        File.WriteAllText(Path.Combine(Folder, "left.tmp"), "");
        Store().Clear();
        Assert.False(Directory.Exists(Folder));
    }

    [Fact]
    public void ClearKeepsAForeignFile()
    {
        Store().Write(Track, Hit);
        var foreign = Path.Combine(Folder, "notes.txt");
        File.WriteAllText(foreign, "mine");
        Store().Clear();
        Assert.Equal([foreign], Files());
    }

    [Fact]
    public async Task AFolderThatCannotBeWrittenStillGivesLyrics()
    {
        // A file stands where the folder belongs.
        File.WriteAllText(Folder, "in the way");
        Assert.Equal("found", await Text(Client(Knows())));
        Store().Write(Track, Miss);
        Assert.Null(Store().Read(Track));
        Store().Clear();
        Assert.Equal("in the way", File.ReadAllText(Folder));
    }

    [Fact]
    public async Task AFileInUseStillGivesLyrics()
    {
        await Text(Client(Knows()));
        using var held = new FileStream(Assert.Single(Files()), FileMode.Open, FileAccess.Read, FileShare.None);
        Assert.Equal("new", await Text(Client(Knows("[00:01.00]new"))));
    }
}
