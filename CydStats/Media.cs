using System.Globalization;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Media.Imaging;
using Windows.Media.Control;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using System.Text.RegularExpressions;
using Lucene.Net.Analysis.Ja;
using Lucene.Net.Analysis.Ja.TokenAttributes;
using Lucene.Net.Analysis.Ja.Util;
using Lucene.Net.Analysis.TokenAttributes;

namespace CydStats;

public record Song(string Title = "", string Artist = "", string Album = "", string Source = "",
    string State = "none", double? PositionS = null, double? DurationS = null, string? ArtworkId = null,
    ushort? Accent = null, IReadOnlyList<LyricLine>? Lyrics = null);

// MeasuredAt is the Environment.TickCount64 of Song.PositionS. Query keeps the text from before romanization.
public record Track(Song Song, byte[]? Cover = null, TrackQuery? Query = null, long? MeasuredAt = null, double Rate = 1)
{
    // The song with its position moved to now. This track itself stays as measured.
    public Song At(long now) => Song.State == "playing" && Song.PositionS is { } position && MeasuredAt is { } measured
        ? Song with { PositionS = Math.Clamp(position + (now - measured) / 1000d * Rate, 0, Song.DurationS ?? 604800) }
        : Song;

    // True when a display that still shows an older track is wrong until the next regular packet: pause, resume or seek.
    public bool Jumped(Track shown, long now)
    {
        if (Song.State != shown.Song.State) return true;
        var (here, there) = (At(now).PositionS, shown.At(now).PositionS);
        return here is null != there is null || Math.Abs((here ?? 0) - (there ?? 0)) > 0.3;
    }
}

// Wakes a waiting loop. Set may be called from any thread, and calls nobody has waited for yet count as one.
public sealed class Nudge
{
    readonly SemaphoreSlim signal = new(0, 1);
    public void Set()
    {
        try { signal.Release(); }
        catch (SemaphoreFullException) { }
    }
    public Task Wait(int longest, CancellationToken ct) => signal.WaitAsync(longest, ct);
    // A burst of calls ends the wait at most once per shortest.
    public async Task Wait(int shortest, int longest, CancellationToken ct)
    {
        await Task.Delay(shortest, ct);
        await signal.WaitAsync(longest - shortest, ct);
    }
}

// Holds the event handlers on one source at a time. Without them the regular poll still works, so nothing here throws.
public sealed class Subscription<T>(Action<T> attach, Action<T> detach) : IDisposable where T : class
{
    T? source;
    object? id;
    // The key tells whether next is still the same source, because Windows returns a new object every time.
    public void Follow(T? next, object? key)
    {
        if (next != null && source != null && Equals(id, key)) return;
        Dispose();
        if (next == null) return;
        (source, id) = (next, key);
        try { attach(next); }
        catch (Exception) { Dispose(); }
    }
    public void Dispose()
    {
        var old = source;
        source = null;
        // The player may have ended already.
        try { if (old != null) detach(old); }
        catch (Exception) { }
    }
}

public sealed class Media : IDisposable
{
    // Set by Windows on its own threads when the player reports a change.
    public Nudge Changed { get; } = new();
    GlobalSystemMediaTransportControlsSessionManager? manager;
    readonly Subscription<GlobalSystemMediaTransportControlsSessionManager> sessions;
    readonly Subscription<GlobalSystemMediaTransportControlsSession> player;
    int replaced;
    string? key;
    byte[]? cover;
    string? id;
    ushort? accent;

    public Media()
    {
        void Replaced(GlobalSystemMediaTransportControlsSessionManager sender, CurrentSessionChangedEventArgs e)
        {
            Interlocked.Increment(ref replaced);
            Changed.Set();
        }
        void Playback(GlobalSystemMediaTransportControlsSession sender, PlaybackInfoChangedEventArgs e) => Changed.Set();
        void Timeline(GlobalSystemMediaTransportControlsSession sender, TimelinePropertiesChangedEventArgs e) => Changed.Set();
        sessions = new(x => x.CurrentSessionChanged += Replaced, x => x.CurrentSessionChanged -= Replaced);
        player = new(x => { x.PlaybackInfoChanged += Playback; x.TimelinePropertiesChanged += Timeline; }, x =>
        {
            try { x.PlaybackInfoChanged -= Playback; }
            finally { x.TimelinePropertiesChanged -= Timeline; }
        });
    }

    // Called after the last Now. A later Command does not subscribe to anything.
    public void Dispose()
    {
        player.Dispose();
        sessions.Dispose();
    }

    async Task<GlobalSystemMediaTransportControlsSession?> Session(CancellationToken ct)
    {
        manager ??= await GlobalSystemMediaTransportControlsSessionManager.RequestAsync().AsTask(ct);
        return manager?.GetCurrentSession();
    }

    public async Task<bool> Command(string command, CancellationToken ct)
    {
        var session = await Session(ct);
        if (session == null) return false;
        return command switch
        {
            "previous" => await session.TrySkipPreviousAsync().AsTask(ct),
            "next" => await session.TrySkipNextAsync().AsTask(ct),
            "play-pause" => await session.TryTogglePlayPauseAsync().AsTask(ct),
            _ => false
        };
    }

    public async Task<Track> Now(CancellationToken ct)
    {
        // Taken before the session is read, so a change in between is handled by the next poll.
        int current = Volatile.Read(ref replaced);
        var session = await Session(ct);
        sessions.Follow(manager, manager);
        player.Follow(session, (session?.SourceAppUserModelId, current));
        if (session == null) { key = null; return new(new()); }
        var meta = await session.TryGetMediaPropertiesAsync().AsTask(ct);
        var timeline = session.GetTimelineProperties();
        var playback = session.GetPlaybackInfo();
        var state = playback.PlaybackStatus switch
        {
            GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing => "playing",
            GlobalSystemMediaTransportControlsSessionPlaybackStatus.Paused => "paused",
            GlobalSystemMediaTransportControlsSessionPlaybackStatus.Stopped => "stopped",
            GlobalSystemMediaTransportControlsSessionPlaybackStatus.Closed => "none",
            _ => "unknown"
        };
        var duration = (timeline.EndTime - timeline.StartTime).TotalSeconds;
        var measured = Environment.TickCount64;
        // Without a usable date the position cannot be advanced, neither here nor in Track.At.
        var rate = !Dated(timeline.LastUpdatedTime, DateTimeOffset.UtcNow) ? 0
            : playback.PlaybackRate is { } reported && double.IsFinite(reported) ? reported : 1;
        double? length = duration is > 0 and <= 604800 ? duration : null;
        var pos = Position(timeline.StartTime, timeline.EndTime, timeline.Position, timeline.LastUpdatedTime,
            DateTimeOffset.UtcNow, state == "playing" ? rate : 0);
        string identity = string.Join("|", session.SourceAppUserModelId, meta.Title, meta.Artist, meta.AlbumTitle);
        if (key != identity)
        {
            key = identity;
            cover = null;
            id = null;
            accent = null;
        }
        if (cover == null && meta.Thumbnail != null)
        {
            try
            {
                using var thumbnail = await meta.Thumbnail.OpenReadAsync().AsTask(ct);
                if (thumbnail.Size is > 0 and <= 16000000)
                {
                    using var stream = thumbnail.AsStreamForRead();
                    cover = Artwork(stream);
                    id = Convert.ToHexStringLower(SHA256.HashData(cover))[..20];
                    accent = Accent(cover);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException) { cover = null; }
        }
        return new(new Song(Text(meta.Title), Text(meta.Artist), Text(meta.AlbumTitle), Text(session.SourceAppUserModelId),
            state, pos, length, id, accent), cover,
            new(meta.Title ?? "", meta.Artist ?? "", meta.AlbumTitle ?? "", length), measured, rate);
    }

    // Browsers update the timeline only on play and seek, so in a long recording it may be hours old.
    static bool Dated(DateTimeOffset updated, DateTimeOffset now) => (now - updated).TotalDays < 1;

    // Seconds from the start of the track, or null when the player does not report a position.
    public static double? Position(TimeSpan start, TimeSpan end, TimeSpan position, DateTimeOffset updated, DateTimeOffset now, double rate)
    {
        // A player that never sets its timeline leaves zeros and a date like 1601. A real track start has a current date.
        if (end <= start && position == TimeSpan.Zero && updated.Year < 2000) return null;
        var seconds = (position - start).TotalSeconds;
        if (Dated(updated, now)) seconds += Math.Max(0, (now - updated).TotalSeconds) * rate;
        if (seconds is not (>= 0 and <= 604800)) return null;
        var length = (end - start).TotalSeconds;
        return length is > 0 and <= 604800 ? Math.Min(length, seconds) : seconds;
    }

    // A cover without a usable colour is still a cover.
    static ushort? Accent(byte[] cover)
    {
        try { return CoverColor.Pick(cover); }
        catch (Exception) { return null; }
    }

    // Composed text without invisible characters. Normalize throws on lone surrogates and U+FFFE.
    public static string Clean(string? value) => string.Concat((value ?? "").EnumerateRunes().Where(r =>
        r.Value == 0xAD || Rune.IsWhiteSpace(r) || Rune.GetUnicodeCategory(r) is not (UnicodeCategory.Control or UnicodeCategory.Format)
        && r.Value is not (>= 0xFE00 and <= 0xFE0F))).Replace('\uFFFE', '\uFFFD').Normalize();

    public static string Text(string? value)
    {
        var plain = Regex.Replace(Clean(value), "[‐-―−‘-‟…‹›、。〈-】〔〕・〜ẞ､｡｢｣･！-～]", match => match.Value[0] switch
        {
            (>= '‐' and <= '―') or '−' => "-",
            '‘' or '’' or '‚' or '‛' or '‹' or '›' => "'",
            '“' or '”' or '„' or '‟' or (>= '〈' and <= '』') or '｢' or '｣' => "\"",
            '【' or '〔' => "[",
            '】' or '〕' => "]",
            '…' => "...",
            '、' or '､' => ", ",
            '。' or '｡' => ". ",
            '・' or '･' => " ",
            '〜' => "~",
            'ẞ' => "ß",
            // Japanese puts no space after these, romanized words need one.
            '！' or '？' when match.Result("$'") is [var after, ..] && char.IsLetter(after) => match.Value == "！" ? "! " : "? ",
            // The rest is full-width ASCII.
            var wide => ((char)(wide - 0xFEE0)).ToString()
        });
        var text = Regex.Replace(plain, @"[\u3005\u3040-\u30ff\u3400-\u4dbf\u4e00-\u9fff\uff66-\uff9f]+", match =>
        {
            var words = Romanize(match.Value.Normalize(NormalizationForm.FormKC));
            if (words.Length == 0) return "";
            int end = match.Index + match.Length;
            bool before = match.Index > 0 && plain[match.Index - 1] is var left && (char.IsLetterOrDigit(left) || "%)],.!?:;".Contains(left));
            bool after = end < plain.Length && plain[end] is var right && (char.IsLetterOrDigit(right) || "([".Contains(right));
            return (before ? " " : "") + words + (after ? " " : "");
        });
        text = Regex.Replace(text, @"\s+", " ");
        text = string.Concat(text.Select(Shown)).Trim();
        return text.Length > 180 ? text[..180].Trim() : text;
    }

    // The display fonts end at U+017F. Other Latin letters lose their marks.
    static string Shown(char c) => c switch
    {
        >= ' ' and <= '\u017f' => c.ToString(),
        _ when char.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark => "",
        _ when char.IsLetter(c) && c.ToString().Normalize(NormalizationForm.FormD)[0] is <= '\u017f' and var letter => letter.ToString(),
        _ => "?"
    };

    static string Romanize(string japanese)
    {
        using var input = new StringReader(japanese);
        using var tokenizer = new JapaneseTokenizer(input, null, true, JapaneseTokenizerMode.NORMAL);
        var term = tokenizer.AddAttribute<ICharTermAttribute>();
        var reading = tokenizer.AddAttribute<IReadingAttribute>();
        var words = new List<string>();
        tokenizer.Reset();
        while (tokenizer.IncrementToken())
        {
            var word = term.ToString()!;
            // Words missing from the dictionary have no reading, but kana can be read as they are.
            var kana = reading.GetReading() ?? string.Concat(word.Select(c => c is >= 'ぁ' and <= 'ゖ' ? (char)(c + 0x60) : c));
            // The tokenizer splits verbs like 待って after the small tsu, which doubles the next consonant.
            if (words.Count > 0 && words[^1].EndsWith('ッ') && word[0] is >= 'ぁ' and <= 'ゖ') words[^1] += kana;
            else words.Add(kana);
        }
        tokenizer.End();
        return string.Join(" ", words.Select(Romaji));
    }

    static string Romaji(string kana)
    {
        var parts = kana.Split('ッ').Select(part => ToStringUtil.GetRomanization(part)).ToArray();
        for (int i = 1; i < parts.Length; i++)
            if (parts[i] is [>= 'a' and <= 'z' and not ('a' or 'e' or 'i' or 'o' or 'u') and var first, var second, ..])
                parts[i] = (first == 'c' && second == 'h' ? 't' : first) + parts[i];
        return string.Concat(parts);
    }

    public static byte[] Artwork(Stream stream)
    {
        var image = new BitmapImage();
        image.BeginInit();
        image.StreamSource = stream;
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.DecodePixelWidth = 224;
        image.EndInit();
        int side = Math.Min(image.PixelWidth, image.PixelHeight);
        var crop = new CroppedBitmap(image, new Int32Rect((image.PixelWidth - side) / 2, (image.PixelHeight - side) / 2, side, side));
        var resized = new TransformedBitmap(crop, new System.Windows.Media.ScaleTransform(112d / side, 112d / side));
        var jpg = new JpegBitmapEncoder { QualityLevel = 72 };
        jpg.Frames.Add(BitmapFrame.Create(resized));
        using var buffer = new MemoryStream();
        jpg.Save(buffer);
        if (buffer.Length > 24576) throw new InvalidDataException("Cover exceeds the CYD limit.");
        return buffer.ToArray();
    }
}

public static class Remote
{
    public static async Task<WebApplication> Start(Media media, string token, CommandEndpoint endpoint, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(token)) throw new InvalidOperationException("Set a media control token.");
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { Args = [], ContentRootPath = AppContext.BaseDirectory });
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(k =>
        {
            k.Listen(System.Net.IPAddress.Parse(endpoint.CommandBind), endpoint.CommandPort);
            k.Limits.MaxRequestBodySize = 1024;
        });
        var app = builder.Build();
        app.MapPost("/media/command", async (HttpContext context) =>
        {
            if (!CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(context.Request.Headers.Authorization.ToString()),
                Encoding.UTF8.GetBytes("Bearer " + token))) return Results.Unauthorized();
            var body = await context.Request.ReadFromJsonAsync<JsonObject>();
            if (body?["command"]?.ToString() is not ("previous" or "play-pause" or "next")) return Results.BadRequest();
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted);
            timeout.CancelAfter(2000);
            bool ok = await media.Command(body["command"]!.ToString(), timeout.Token);
            return Results.Json(new { ok }, statusCode: ok ? 200 : 503);
        });
        try { await app.StartAsync(ct); return app; }
        catch { await app.DisposeAsync(); throw; }
    }
}
