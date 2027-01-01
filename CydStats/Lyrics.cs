using System.Globalization;
using System.IO.Hashing;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace CydStats;

// Original metadata as reported by the player, before Media.Text romanizes it for the display.
public record TrackQuery(string Title, string Artist, string Album, double? DurationS);

// T is seconds from the start of the track. An empty Text is an instrumental break.
// Original is the line in Japanese script. It stays on the PC, the display knows it by its Id.
// Words are the word times as "character:hundredths after T", joined by commas.
public record LyricLine(double T, string Text, [property: JsonIgnore] string? Original = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Words = null)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public uint? Id => Original == null ? null : Math.Max(1, Crc32.HashToUInt32(Encoding.UTF8.GetBytes(Original)));
}

public static class Lrc
{
    const int MaxBytes = 200 * 1024, MaxLines = 1000, MaxChars = 180;
    const string Time = @"[0-9]{1,3}:[0-9]{2}(?:\.[0-9]{1,3})?";
    static readonly Regex Stamps = new(@"^[\s\uFEFF]*(?:\[(" + Time + @")\]\s*)+");
    static readonly Regex Words = new("<" + Time + ">");
    // U+2669-266F and the emoji U+1F3B5 and U+1F3B6, with an optional variation selector.
    static readonly Regex Notes = new(@"(?:[\u2669-\u266F]|\uD83C[\uDFB5\uDFB6])[\uFE0E\uFE0F]?");
    static readonly Regex Filler = new(@"^[\s.\u2026\u00B7\u30FB\p{Pd}\uFE0E\uFE0F]*$");
    static readonly Regex Offset = new(@"^[\s\uFEFF]*\[offset:\s*([+-]?[0-9]{1,8})\s*\]", RegexOptions.IgnoreCase);
    static readonly Regex Kana = new(@"[\u3041-\u3096\u30A1-\u30FA\uFF66-\uFF9D]");
    static readonly Regex Han = new(@"[\u3005\u3400-\u4DBF\u4E00-\u9FFF\uF900-\uFAFF]");

    // Sorted, display-ready lines. Empty when nothing in the text can be shown.
    public static IReadOnlyList<LyricLine> Parse(string? text) => Parse(text, null);

    // With the Lyricsfile of the same entry, the lines also get word times and unmarked breaks.
    public static IReadOnlyList<LyricLine> Parse(string? text, string? lyricsfile)
    {
        if (string.IsNullOrWhiteSpace(text) || Encoding.UTF8.GetByteCount(text) > MaxBytes) return [];
        long offset = 0;
        var source = text.Split('\n', '\r');
        foreach (var row in source)
            if (Offset.Match(row) is { Success: true } tag) offset = long.Parse(tag.Groups[1].Value, CultureInfo.InvariantCulture);
        // Read one by one, so nothing past the last line kept is looked at.
        var stamped = source.Select(row => (Row: row, Stamps: Stamps.Match(row))).Where(x => x.Stamps.Success)
            .Select(x => new Row(x.Stamps.Groups[1].Captures.Select(stamp => Milliseconds(stamp.Value)), x.Row[x.Stamps.Length..]));
        // The Lyricsfile has the times without the LRC offset, so with one the two cannot be compared safely.
        return Build([.. stamped], offset, (lines, show) => offset == 0 ? WordTimes.Add(lines, lyricsfile, show) : lines);
    }

    // The same steps for lines that come already read, as from Cider, so their text cannot pose as stamps or tags.
    internal static IReadOnlyList<LyricLine> Parse(IReadOnlyList<WordTimes.Sung> sung)
    {
        if (sung.Sum(x => (long)Encoding.UTF8.GetByteCount(x.Text ?? "")) > MaxBytes) return [];
        return Build([.. sung.Select(x => new Row([x.Start ?? 0], x.Text ?? ""))], 0, (lines, show) => WordTimes.Add(lines, sung, show));
    }

    // One text with the times at which it is sung, in milliseconds.
    record Row(IEnumerable<long> At, string Text);

    static IReadOnlyList<LyricLine> Build(IReadOnlyList<Row> source, long offset,
        Func<IReadOnlyList<LyricLine>, Func<string, string>, IReadOnlyList<LyricLine>> addWords)
    {
        var found = new List<(long Ms, string Text, string? Original)>();
        int letters = 0, lost = 0, rows = 0, unreadable = 0;
        // Without any kana the song is not Japanese, and Japanese readings of its characters would be wrong.
        bool japanese = source.Any(row => Kana.IsMatch(row.Text));
        string Show(string words) => Media.Text(japanese ? words : Han.Replace(words, "\uFFFD"));
        string Prepare(string row)
        {
            var raw = Words.Replace(row, "");
            var words = Notes.Replace(raw, "");
            // Media.Text returns at most 180 characters, so the rest needs no romanization.
            words = Media.Clean(words.Length > MaxChars ? words[..MaxChars] : words);
            // Dots and dashes between music symbols are part of an instrumental break.
            return Filler.IsMatch(words) && Notes.IsMatch(raw) ? "" : words;
        }
        foreach (var row in source)
        {
            if (found.Count == MaxLines) break;
            var words = Prepare(row.Text);
            var shown = Show(words);
            // Only letters are compared, so punctuation and genuine question marks do not count as lost.
            var spelled = Regex.Replace(words, @"\P{L}+", " ");
            int all = spelled.Count(char.IsLetter), missing = shown.Contains('?') ? Show(spelled).Count(c => c == '?') : 0;
            letters += all;
            lost += missing;
            if (shown.Length > 0) rows++;
            if (missing * 2 > all) unreadable++;
            var original = japanese && shown.Length > 0 && (Kana.IsMatch(words) || Han.IsMatch(words)) ? words.Trim() : null;
            foreach (var ms in row.At.Take(MaxLines - found.Count)) found.Add((ms, shown, original));
        }
        // Lines count too, because a syllable of some scripts is one letter and a few English lines would outweigh them.
        if (lost * 2 > letters || unreadable * 2 > rows || found.All(l => l.Text.Length == 0)) return [];
        var lines = new List<LyricLine>();
        foreach (var (ms, line, original) in found.OrderBy(l => l.Ms))
        {
            var t = Math.Max(0, ms - offset) / 1000d;
            // The display needs ascending times with two decimals. Of lines moved before the start, the last one counts.
            if (lines.Count > 0 && Math.Round(t, 2) <= Math.Round(lines[^1].T, 2))
            {
                if (lines[^1].Text.Length > 0 && ms > offset) continue;
                lines.RemoveAt(lines.Count - 1);
            }
            if (line.Length > 0 || lines.Count == 0 || lines[^1].Text.Length > 0) lines.Add(new(t, line, original));
        }
        return addWords(lines, x => Show(Prepare(x)));
    }

    static long Milliseconds(string stamp)
    {
        int colon = stamp.IndexOf(':');
        return int.Parse(stamp[..colon], CultureInfo.InvariantCulture) * 60000L
            + (long)(decimal.Parse(stamp[(colon + 1)..], CultureInfo.InvariantCulture) * 1000);
    }

    // Up to six lines starting one before the line current at the position.
    public static IReadOnlyList<LyricLine> Window(IReadOnlyList<LyricLine> lines, double position)
    {
        int next = 0;
        for (int end = lines.Count; next < end;)
        {
            int middle = (next + end) / 2;
            if (lines[middle].T <= position) next = middle + 1; else end = middle;
        }
        return [.. lines.Skip(Math.Max(0, next - 2)).Take(6)];
    }
}

// Players report "Song (feat. B) [Remastered]" by "A, B & C", databases mostly list "Song" by "A".
public static class SongName
{
    const RegexOptions Loose = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    const string Versions = "remix|live|acoustic|instrumental|karaoke|sped|slowed|nightcore|cover|demo";
    static readonly Regex Brackets = new(@"\s*(?:\([^()]*\)|\[[^\[\]]*\]|（[^（）]*）|【[^【】]*】)");
    static readonly Regex Credits = new(@"\s+(?:feat|ft|prod)\b.*$", Loose);
    static readonly Regex Edition = new(@"\s+[-–—]\s+.*\b(?:remaster(?:ed)?|version|edit|mix|" + Versions + @")\b.*$", Loose);
    static readonly Regex Version = new(@"\b(?:" + Versions + @")\b", Loose);
    static readonly Regex Others = new(@"\s*[,;、&＆]\s*|\s+(?:x|×|feat\.?|ft\.?|with)\s+|\s+-\s+Topic$", Loose);

    public static string Title(string title) => Shorten(title, x => Edition.Replace(Credits.Replace(Brackets.Replace(x, ""), ""), ""));
    public static string Artist(string artist) => Shorten(artist, x => Others.Split(Brackets.Replace(x, "")).FirstOrDefault(y => y.Length > 0) ?? "");
    static string Shorten(string text, Func<string, string> change) => change(text).Trim() is { Length: > 0 } plain ? plain : text.Trim();

    // A live or remixed version has other timing, so it only matches the same kind of version.
    public static bool Same(TrackQuery track, string title, string artist) =>
        Squeeze(Title(title)) == Squeeze(Title(track.Title)) && Kinds(title).SetEquals(Kinds(track.Title))
        && (Words(artist).Contains(Words(Artist(track.Artist))) || Squeeze(Artist(artist)) == Squeeze(Artist(track.Artist)));
    static HashSet<string> Kinds(string title) => [..Version.Matches(title).Select(x => x.Value.ToLowerInvariant())];
    // Whole words without case, accents and punctuation. A name made only of signs stays as it is.
    static string Words(string text)
    {
        var letters = string.Concat(Media.Clean(text).Normalize(NormalizationForm.FormKD)
            .Where(c => CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)).ToLowerInvariant();
        var words = Regex.Replace(letters, @"[^\p{L}\p{N}]+", " ").Trim();
        return $" {(words.Length > 0 ? words : letters.Trim())} ";
    }
    static string Squeeze(string text) => Words(text).Replace(" ", "");
}

// What LRCLIB knows about a track, as it was sent. Only instrumentals and tracks without lyrics have no Synced text.
public record Lyrics(string? Synced, string? Lyricsfile, bool Instrumental);

public sealed class LyricsClient(HttpClient http, Func<long>? clock = null, LyricsStore? store = null)
{
    record Reply(long? Id, bool? Instrumental, string? SyncedLyrics, string? Lyricsfile, bool? HasSyncedLyrics, bool? HasWordSync,
        string? TrackName, string? ArtistName, double? Duration);
    // Final is false when a search for word times failed, so it is worth asking again soon.
    record Answer(Lyrics Raw, IReadOnlyList<LyricLine> Lines, bool Final = true);
    // Misses counts the answers without lyrics in a row, 0 for any other entry.
    record Cached(string Url, IReadOnlyList<LyricLine> Lines, long Until, int Misses);

    const double MaxDifference = 3; // Seconds. Other lengths are other recordings.
    const double SameCut = 1; // Word times of another entry only fit a recording this close.
    const int CacheSize = 20, MaxBody = 1 << 20, MaxSeconds = 3600, FirstPause = 30000, LongestPause = 600000, Tries = 3;
    // A track without lyrics is asked again soon, in case they were just added, and then once a day.
    public const int FirstMiss = 600000, LaterMiss = 86400000;
    static readonly ProductInfoHeaderValue Agent = new(
        new ProductHeaderValue("CydStats", typeof(LyricsClient).Assembly.GetName().Version!.ToString(3)));
    readonly Func<long> clock = clock ?? (() => Environment.TickCount64);
    readonly SemaphoreSlim gate = new(1);
    // Most recently used last.
    readonly List<Cached> cache = [];
    long blockedUntil = long.MinValue;
    int pause = FirstPause;

    // Redirects would pass the metadata on to another address.
    public static HttpClientHandler Handler() => new() { AllowAutoRedirect = false, UseCookies = false };

    // Lyrics are already there while the app looks for word times, so that search gets little time.
    public TimeSpan UpgradeLimit { get; init; } = TimeSpan.FromSeconds(3);

    // Replaceable so that tests do not wait.
    public Func<TimeSpan, CancellationToken, Task> Delay { get; init; } = Task.Delay;

    // Empty when the track has no synced lyrics. Throws IOException or HttpRequestException when it is worth retrying.
    public async Task<IReadOnlyList<LyricLine>> Find(TrackQuery track, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(track.Title) || string.IsNullOrWhiteSpace(track.Artist)
            || track.DurationS > MaxSeconds) return [];
        bool album = !string.IsNullOrWhiteSpace(track.Album);
        var url = Url(track, album);
        await gate.WaitAsync(ct);
        try
        {
            var known = cache.Find(e => e.Url == url);
            if (known != null && clock() < known.Until)
            {
                cache.Remove(known);
                cache.Add(known);
                return known.Lines;
            }
            var saved = store?.Load(track);
            if (saved != null && saved.Left > TimeSpan.Zero && Restore(saved.Lyrics) is { } kept)
                return Remember(url, known, kept, saved.Misses, saved.Misses > 0 ? saved.Left.TotalMilliseconds : null);
            Answer answer;
            try { answer = await Ask(track, album, url, ct); }
            // Only an unfinished answer grows old with lyrics in it. They are still better than nothing.
            catch (Exception) when (known is { Lines.Count: > 0 }) { return Remember(url, known, known.Lines, 0, FirstMiss); }
            if (answer.Final) store?.Write(track, answer.Raw);
            int misses = answer.Lines.Count == 0 && !answer.Raw.Instrumental
                ? Math.Max(known?.Misses ?? 0, saved?.Misses ?? 0) + 1 : 0;
            return Remember(url, known, answer.Lines, misses,
                misses > 1 ? LaterMiss : misses == 1 || !answer.Final ? FirstMiss : null);
        }
        catch (OperationCanceledException ex) when (!ct.IsCancellationRequested) { throw new IOException("LRCLIB timed out.", ex); }
        finally { gate.Release(); }
    }

    // Misses and unfinished answers grow old in memory, after the given milliseconds. Null keeps the entry.
    IReadOnlyList<LyricLine> Remember(string url, Cached? known, IReadOnlyList<LyricLine> lines, int misses, double? left)
    {
        if (known != null) cache.Remove(known);
        else if (cache.Count == CacheSize) cache.RemoveAt(0);
        cache.Add(new(url, lines, left is { } time ? clock() + (long)time : long.MaxValue, misses));
        return lines;
    }

    // Null when saved lyrics give nothing to show, as after a change to the parser.
    static IReadOnlyList<LyricLine>? Restore(Lyrics saved)
    {
        if (saved.Instrumental || string.IsNullOrEmpty(saved.Synced)) return [];
        return Lrc.Parse(saved.Synced, saved.Lyricsfile) is { Count: > 0 } lines ? lines : null;
    }

    // LRCLIB asks for 200-500 ms between requests.
    Task Pause(CancellationToken ct) => Delay(TimeSpan.FromMilliseconds(300), ct);

    async Task<Answer> Ask(TrackQuery track, bool album, string url, CancellationToken ct)
    {
        var reply = await Get<Reply>(url, ct);
        if (reply == null && album)
        {
            await Pause(ct);
            reply = await Get<Reply>(Url(track, false), ct);
        }
        if (reply is { Instrumental: true }) return new(new(null, null, true), []);
        var first = reply == null ? null : Read(reply);
        if (first == null) return await Search(track, ct) ?? new(new(null, null, false), []);
        // Another entry of the same song may have the time of each word.
        if (!(track.DurationS >= 1) || Japanese(first.Lines) || WordTimes.HasWords(first.Raw.Lyricsfile)) return first;
        try
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(UpgradeLimit);
            return await Upgrade(track, first.Lines, limit.Token) ?? first;
        }
        // The lyrics already found are shown, whatever happens here, a timeout of the whole lookup included.
        catch (Exception) { return first with { Final = false }; }
    }

    internal static bool Japanese(IReadOnlyList<LyricLine> lines) => lines.Any(x => x.Original != null);

    // Null when the reply has nothing that the display can show.
    static Answer? Read(Reply reply) =>
        Lrc.Parse(reply.SyncedLyrics, reply.Lyricsfile) is { Count: > 0 } lines
            ? new(new(reply.SyncedLyrics, reply.Lyricsfile, false), lines) : null;

    async Task<Answer?> Fetch(long id, CancellationToken ct, bool optional = false)
    {
        await Pause(ct);
        return await Get<Reply>("https://lrclib.net/api/get/" + id.ToString(CultureInfo.InvariantCulture), ct, optional)
            is { Instrumental: not true } reply ? Read(reply) : null;
    }

    static double Difference(TrackQuery track, Reply x) =>
        track.DurationS is { } wanted ? Math.Abs((x.Duration ?? double.MaxValue) - wanted) : 0;

    // Entries of the same song. Null when LRCLIB refuses this kind of search.
    async Task<IEnumerable<Reply>?> Matches(string search, TrackQuery track, double within, CancellationToken ct)
    {
        await Pause(ct);
        var found = await Get<Reply?[]>($"https://lrclib.net/{search}?track_name={Uri.EscapeDataString(SongName.Title(track.Title))}"
            + $"&artist_name={Uri.EscapeDataString(SongName.Artist(track.Artist))}", ct, search == "api/v2/search");
        return found?.OfType<Reply>().Where(x => Difference(track, x) <= within && SongName.Same(track, x.TrackName ?? "", x.ArtistName ?? ""));
    }

    // The new search names the entries without their texts, so it stays small.
    static bool Fetchable(Reply x) => x is { Id: not null, HasSyncedLyrics: true };

    // The exact lookup needs the same spelling and may also return an entry without synced lyrics.
    async Task<Answer?> Search(TrackQuery track, CancellationToken ct)
    {
        List<Reply>? best = null;
        try
        {
            best = (await Matches("api/v2/search", track, MaxDifference, ct))?.Where(Fetchable)
                .OrderBy(x => !(x.HasWordSync == true && Difference(track, x) <= SameCut))
                .ThenBy(x => Difference(track, x)).Take(Tries).ToList();
        }
        // The new search is a beta. Whatever goes wrong with it, the old one is asked, unless LRCLIB wants quiet.
        catch (Exception ex) when (ex is not RateLimited && !ct.IsCancellationRequested) { }
        if (best != null)
        {
            foreach (var entry in best)
                if (await Fetch(entry.Id!.Value, ct) is { } answer) return answer;
            // With fewer there is nothing that was left untried.
            if (best.Count < Tries) return null;
        }
        // The old search sends the texts along.
        var found = await Matches("api/search", track, MaxDifference, ct) ?? [];
        return found.Where(x => x.SyncedLyrics != null).OrderBy(x => Difference(track, x)).Select(Read).FirstOrDefault(x => x != null);
    }

    // One search and one fetch at most. Null when there is no entry with word times that is as good otherwise.
    async Task<Answer?> Upgrade(TrackQuery track, IReadOnlyList<LyricLine> first, CancellationToken ct)
    {
        var entry = (await Matches("api/v2/search", track, SameCut, ct))?.Where(x => Fetchable(x) && x.HasWordSync == true)
            .MinBy(x => Difference(track, x));
        if (entry == null) return null;
        if (await Fetch(entry.Id!.Value, ct, true) is not { } answer || Japanese(answer.Lines)) return null;
        return AsComplete(answer.Lines, first) ? answer : null;
    }

    // At least three quarters of the lines of the first answer, and word times for a quarter of the own ones.
    internal static bool AsComplete(IReadOnlyList<LyricLine> timed, IReadOnlyList<LyricLine> first)
    {
        static int Sung(IReadOnlyList<LyricLine> lines) => lines.Count(x => x.Text.Length > 0);
        int sung = Sung(timed);
        return sung * 4 >= Sung(first) * 3 && timed.Count(x => x.Words != null) * 4 >= sung;
    }

    static string Url(TrackQuery track, bool album)
    {
        var url = $"https://lrclib.net/api/get?track_name={Uri.EscapeDataString(track.Title)}&artist_name={Uri.EscapeDataString(track.Artist)}";
        if (album) url += "&album_name=" + Uri.EscapeDataString(track.Album);
        if (track.DurationS is { } s && Math.Round(s) is >= 1 and var seconds)
            url += "&duration=" + seconds.ToString(CultureInfo.InvariantCulture);
        return url;
    }

    sealed class RateLimited() : IOException("LRCLIB rate limit reached.");

    // Null when LRCLIB does not know the track or refuses the query for good.
    // A failure of an optional request makes no pause for the others, except for the rate limit.
    async Task<T?> Get<T>(string url, CancellationToken ct, bool optional = false) where T : class
    {
        if (clock() < blockedUntil) throw new IOException("LRCLIB asked for a pause.");
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.UserAgent.Add(Agent);
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        bool limited = response.StatusCode == HttpStatusCode.TooManyRequests;
        bool refused = (int)response.StatusCode is >= 400 and < 500 && !limited && response.StatusCode != HttpStatusCode.RequestTimeout;
        if (!response.IsSuccessStatusCode && !refused)
        {
            if (optional && !limited) response.EnsureSuccessStatusCode();
            var retry = response.Headers.RetryAfter;
            // The server's own date keeps a wrong PC clock out of the calculation.
            var wait = retry?.Delta ?? retry?.Date - (response.Headers.Date ?? DateTimeOffset.UtcNow)
                ?? TimeSpan.FromMilliseconds(limited ? 60000 : pause);
            blockedUntil = clock() + (long)Math.Clamp(wait.TotalMilliseconds, 0, 3600000);
            if (limited) throw new RateLimited();
            pause = Math.Min(pause * 2, LongestPause);
            response.EnsureSuccessStatusCode();
        }
        if (!(optional && refused)) pause = FirstPause;
        if (refused) return null;
        await response.Content.LoadIntoBufferAsync(MaxBody, ct);
        try
        {
            using var body = await response.Content.ReadAsStreamAsync(ct);
            return await JsonSerializer.DeserializeAsync<T>(body, JsonSerializerOptions.Web, ct)
                ?? throw new IOException("LRCLIB returned no data.");
        }
        catch (JsonException ex) { throw new IOException("LRCLIB returned malformed data.", ex); }
    }
}
