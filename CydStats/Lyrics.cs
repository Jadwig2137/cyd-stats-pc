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
public record LyricLine(double T, string Text, [property: JsonIgnore] string? Original = null)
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
    public static IReadOnlyList<LyricLine> Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text) || Encoding.UTF8.GetByteCount(text) > MaxBytes) return [];
        var found = new List<(long Ms, string Text, string? Original)>();
        long offset = 0;
        int letters = 0, lost = 0, rows = 0, unreadable = 0;
        var source = text.Split('\n', '\r');
        // Without any kana the song is not Japanese, and Japanese readings of its characters would be wrong.
        bool japanese = source.Any(row => Kana.IsMatch(row) && Stamps.IsMatch(row));
        string Show(string words) => Media.Text(japanese ? words : Han.Replace(words, "\uFFFD"));
        foreach (var row in source)
        {
            if (Offset.Match(row) is { Success: true } tag) offset = long.Parse(tag.Groups[1].Value, CultureInfo.InvariantCulture);
            if (found.Count == MaxLines || Stamps.Match(row) is not { Success: true } stamps) continue;
            var raw = Words.Replace(row[stamps.Length..], "");
            var words = Notes.Replace(raw, "");
            // Media.Text returns at most 180 characters, so the rest needs no romanization.
            words = Media.Clean(words.Length > MaxChars ? words[..MaxChars] : words);
            // Dots and dashes between music symbols are part of an instrumental break.
            if (Filler.IsMatch(words) && Notes.IsMatch(raw)) words = "";
            var shown = Show(words);
            // Only letters are compared, so punctuation and genuine question marks do not count as lost.
            var spelled = Regex.Replace(words, @"\P{L}+", " ");
            int all = spelled.Count(char.IsLetter), missing = shown.Contains('?') ? Show(spelled).Count(c => c == '?') : 0;
            letters += all;
            lost += missing;
            if (shown.Length > 0) rows++;
            if (missing * 2 > all) unreadable++;
            var original = japanese && shown.Length > 0 && (Kana.IsMatch(words) || Han.IsMatch(words)) ? words.Trim() : null;
            foreach (Capture stamp in stamps.Groups[1].Captures.Take(MaxLines - found.Count)) found.Add((Milliseconds(stamp.Value), shown, original));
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
        return lines;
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

public sealed class LyricsClient(HttpClient http, Func<long>? clock = null)
{
    record Reply(bool? Instrumental, string? SyncedLyrics, string? TrackName, string? ArtistName, double? Duration);

    const double MaxDifference = 3; // Seconds. Other lengths are other recordings.
    const int CacheSize = 20, MaxBody = 1 << 20, MaxSeconds = 3600, FirstPause = 30000, LongestPause = 600000;
    static readonly ProductInfoHeaderValue Agent = new(
        new ProductHeaderValue("CydStats", typeof(LyricsClient).Assembly.GetName().Version!.ToString(3)));
    readonly Func<long> clock = clock ?? (() => Environment.TickCount64);
    readonly SemaphoreSlim gate = new(1);
    // Most recently used last.
    readonly List<(string Url, IReadOnlyList<LyricLine> Lines)> cache = [];
    long blockedUntil = long.MinValue;
    int pause = FirstPause;

    // Redirects would pass the metadata on to another address.
    public static HttpClientHandler Handler() => new() { AllowAutoRedirect = false, UseCookies = false };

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
            int hit = cache.FindIndex(e => e.Url == url);
            if (hit >= 0)
            {
                var entry = cache[hit];
                cache.RemoveAt(hit);
                cache.Add(entry);
                return entry.Lines;
            }
            // LRCLIB asks for 200-500 ms between requests.
            Task Pause() => Delay(TimeSpan.FromMilliseconds(300), ct);
            var reply = await Get<Reply>(url, ct);
            if (reply == null && album)
            {
                await Pause();
                reply = await Get<Reply>(Url(track, false), ct);
            }
            var lines = reply is { Instrumental: not true } ? Lrc.Parse(reply.SyncedLyrics) : [];
            if (lines.Count == 0 && reply is not { Instrumental: true })
            {
                await Pause();
                lines = await Search(track, ct);
            }
            if (cache.Count == CacheSize) cache.RemoveAt(0);
            cache.Add((url, lines));
            return lines;
        }
        catch (OperationCanceledException ex) when (!ct.IsCancellationRequested) { throw new IOException("LRCLIB timed out.", ex); }
        finally { gate.Release(); }
    }

    // The exact lookup needs the same spelling and may also return an entry without synced lyrics.
    async Task<IReadOnlyList<LyricLine>> Search(TrackQuery track, CancellationToken ct)
    {
        var found = await Get<Reply?[]>($"https://lrclib.net/api/search?track_name={Uri.EscapeDataString(SongName.Title(track.Title))}"
            + $"&artist_name={Uri.EscapeDataString(SongName.Artist(track.Artist))}", ct) ?? [];
        double Difference(Reply x) => track.DurationS is { } wanted ? Math.Abs((x.Duration ?? double.MaxValue) - wanted) : 0;
        return found.OfType<Reply>().Where(x => x.SyncedLyrics != null && Difference(x) <= MaxDifference
                && SongName.Same(track, x.TrackName ?? "", x.ArtistName ?? ""))
            .OrderBy(Difference).Select(x => Lrc.Parse(x.SyncedLyrics)).FirstOrDefault(x => x.Count > 0) ?? [];
    }

    static string Url(TrackQuery track, bool album)
    {
        var url = $"https://lrclib.net/api/get?track_name={Uri.EscapeDataString(track.Title)}&artist_name={Uri.EscapeDataString(track.Artist)}";
        if (album) url += "&album_name=" + Uri.EscapeDataString(track.Album);
        if (track.DurationS is { } s && Math.Round(s) is >= 1 and var seconds)
            url += "&duration=" + seconds.ToString(CultureInfo.InvariantCulture);
        return url;
    }

    // Null when LRCLIB does not know the track or refuses the query for good.
    async Task<T?> Get<T>(string url, CancellationToken ct) where T : class
    {
        if (clock() < blockedUntil) throw new IOException("LRCLIB asked for a pause.");
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.UserAgent.Add(Agent);
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        bool limited = response.StatusCode == HttpStatusCode.TooManyRequests;
        bool refused = (int)response.StatusCode is >= 400 and < 500 && !limited && response.StatusCode != HttpStatusCode.RequestTimeout;
        if (!response.IsSuccessStatusCode && !refused)
        {
            var retry = response.Headers.RetryAfter;
            // The server's own date keeps a wrong PC clock out of the calculation.
            var wait = retry?.Delta ?? retry?.Date - (response.Headers.Date ?? DateTimeOffset.UtcNow)
                ?? TimeSpan.FromMilliseconds(limited ? 60000 : pause);
            blockedUntil = clock() + (long)Math.Clamp(wait.TotalMilliseconds, 0, 3600000);
            if (limited) throw new IOException("LRCLIB rate limit reached.");
            pause = Math.Min(pause * 2, LongestPause);
            response.EnsureSuccessStatusCode();
        }
        pause = FirstPause;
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
