using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace CydStats;

// Synced lyrics from the Cider music player on this PC, which has them from Apple Music. Only the number of the song is sent.
// Nothing here is saved or logged: most PCs have no Cider, and every failure just means no lyrics from it.
public sealed class CiderLyrics(HttpClient http)
{
    // Windows would try IPv6 first for "localhost", which costs two seconds on each request.
    const string Api = "http://127.0.0.1:10767/api/";
    const double MaxDifference = 3, MaxTime = 1_000_000; // Seconds.
    const int MaxBody = 1 << 20, MaxSeconds = 3600, MaxLines = 1000, MaxLineWords = 200, Looks = 3;
    // The number goes into the address, so it must not be able to lead anywhere else.
    static readonly Regex Id = new(@"^(?!\.+\z)[A-Za-z0-9._-]{1,64}\z");

    // Another program may have the port, so nothing is followed or kept. PCs without Cider must not wait.
    public static SocketsHttpHandler Handler() => new()
    { AllowAutoRedirect = false, UseCookies = false, UseProxy = false, ConnectTimeout = TimeSpan.FromMilliseconds(500) };

    // Cider sometimes does not answer for many seconds.
    public TimeSpan Limit { get; init; } = TimeSpan.FromSeconds(5);

    // Replaceable so that tests do not wait.
    public Func<TimeSpan, CancellationToken, Task> Delay { get; init; } = Task.Delay;

    // Empty when there is nothing usable. Only the caller's own cancellation is thrown.
    public async Task<IReadOnlyList<LyricLine>> Find(TrackQuery track, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(track.Title) || string.IsNullOrWhiteSpace(track.Artist)
            || track.DurationS > MaxSeconds) return [];
        try
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(Limit);
            if (await Playing(track, limit.Token) is not { } id) return [];
            var reply = await Get($"v2/lyrics/{id}?words=true", limit.Token);
            return Lrc.Parse(Read(reply.GetProperty("data").GetProperty("lines")));
        }
        catch (Exception)
        {
            ct.ThrowIfCancellationRequested();
            return [];
        }
    }

    // The number of the playing song, if it is the wanted one. Cider can be late after a track change.
    async Task<string?> Playing(TrackQuery track, CancellationToken ct)
    {
        for (int look = 1; ; look++)
        {
            var info = (await Get("v1/playback/now-playing", ct)).GetProperty("info");
            if (Same(track, info))
            {
                var play = info.GetProperty("playParams");
                var id = Text(play, "catalogId") ?? Text(play, "id");
                return id != null && Id.IsMatch(id) ? id : null;
            }
            if (look == Looks) return null;
            await Delay(TimeSpan.FromMilliseconds(500), ct);
        }
    }

    async Task<JsonElement> Get(string path, CancellationToken ct)
    {
        using var response = await http.GetAsync(Api + path, HttpCompletionOption.ResponseHeadersRead, ct);
        if (response.StatusCode != HttpStatusCode.OK) throw new HttpRequestException("No answer to use.");
        await response.Content.LoadIntoBufferAsync(MaxBody, ct);
        using var body = await response.Content.ReadAsStreamAsync(ct);
        return await JsonSerializer.DeserializeAsync<JsonElement>(body, JsonSerializerOptions.Default, ct);
    }

    static bool Same(TrackQuery track, JsonElement info)
    {
        var length = info.TryGetProperty("durationInMillis", out var millis) ? Seconds(millis.GetDouble() / 1000) : 0;
        return SongName.Same(track, Text(info, "name") ?? "", Text(info, "artistName") ?? "")
            && (length == 0 || track.DurationS is not { } wanted || Math.Abs(length / 1000d - wanted) <= MaxDifference);
    }

    // Null when missing. A number is as good as a string.
    static string? Text(JsonElement at, string name) => !at.TryGetProperty(name, out var value) ? null
        : value.ValueKind == JsonValueKind.Number ? value.GetRawText()
        : value.GetString() is { Length: > 0 } text ? text : null;

    // In milliseconds. Throws for times that no song has.
    static long Seconds(double seconds) => seconds is >= 0 and <= MaxTime
        ? (long)Math.Round(seconds * 1000) : throw new FormatException();

    static bool Flag(JsonElement at, string name) => at.TryGetProperty(name, out var value) && value.GetBoolean();

    // The lines as the lines of a Lyricsfile, so that both go the same way from here.
    static List<WordTimes.Sung> Read(JsonElement lines)
    {
        var read = lines.EnumerateArray().Select(line =>
        {
            bool empty = Flag(line, "empty");
            // A break has no text. Line breaks would end up in the Japanese line, which keeps its spacing.
            var text = empty ? "" : line.GetProperty("text").GetString()?.ReplaceLineEndings(" ") ?? throw new FormatException();
            var words = new List<WordTimes.Word>();
            if (line.TryGetProperty("words", out var list) && list.ValueKind != JsonValueKind.Null
                && list.GetArrayLength() <= MaxLineWords)
                foreach (var word in list.EnumerateArray())
                    words.Add(new(word.GetProperty("text").GetString() ?? throw new FormatException(),
                        Seconds(word.GetProperty("start").GetDouble())));
            long start = Seconds(line.GetProperty("start").GetDouble());
            long? end = line.TryGetProperty("end", out var last) ? Seconds(last.GetDouble()) : null;
            return (Line: new WordTimes.Sung(text, start, end, words), Back: Flag(line, "isBackground"));
        });
        var kept = new List<WordTimes.Sung>();
        // The display shows one current line, so a backing voice over the line before is left out.
        foreach (var (line, back) in read.OrderBy(x => x.Line.Start).ThenBy(x => x.Back))
        {
            if (back && kept.Count > 0 && line.Start < kept[^1].End) continue;
            kept.Add(line);
            if (kept.Count == MaxLines) break;
        }
        return kept;
    }
}

// LRCLIB and the player, asked together. The better answer wins.
public sealed class LyricsSources(Func<TrackQuery, CancellationToken, Task<IReadOnlyList<LyricLine>>> library,
    Func<TrackQuery, CancellationToken, Task<IReadOnlyList<LyricLine>>> player)
{
    // Throws what the library threw, if the player has nothing either.
    public async Task<IReadOnlyList<LyricLine>> Find(TrackQuery track, CancellationToken ct)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var other = Quietly(track, stop.Token);
        IReadOnlyList<LyricLine> first;
        try { first = await library(track, ct); }
        // Also when the caller gave up on a slow LRCLIB: the player has answered long before that.
        catch (Exception)
        {
            if (await other is { Count: > 0 } instead) return instead;
            throw;
        }
        static int Timed(IReadOnlyList<LyricLine> lines) => lines.Count(x => x.Words != null);
        // Some songs there have word times for a few lines only. Three quarters are enough not to wait.
        if (first.Count > 0 && Timed(first) * 4 >= first.Count(x => x.Text.Length > 0) * 3)
        {
            stop.Cancel();
            return first;
        }
        var second = await other;
        if (first.Count == 0) return second;
        // LRCLIB stays for Japanese songs, as when it looks for word times itself.
        if (LyricsClient.Japanese(first) || LyricsClient.Japanese(second)) return first;
        return Timed(second) > Timed(first) && LyricsClient.AsComplete(second, first) ? second : first;
    }

    // Never faults, so it may be left behind.
    async Task<IReadOnlyList<LyricLine>> Quietly(TrackQuery track, CancellationToken ct)
    {
        try { return await player(track, ct); }
        catch (Exception) { return []; }
    }
}
