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
}

public sealed class Media
{
    GlobalSystemMediaTransportControlsSessionManager? manager;
    string? key;
    byte[]? cover;
    string? id;
    ushort? accent;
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
        var session = await Session(ct);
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
        var pos = (timeline.Position - timeline.StartTime).TotalSeconds;
        var age = (DateTimeOffset.UtcNow - timeline.LastUpdatedTime).TotalSeconds;
        var measured = Environment.TickCount64;
        var rate = playback.PlaybackRate is { } reported && double.IsFinite(reported) ? reported : 1;
        if (state == "playing" && age is > 0 and < 3600) pos += age * rate;
        double? length = duration is > 0 and <= 604800 ? duration : null;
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
            state, pos is >= 0 and <= 604800 ? Math.Min(length ?? pos, pos) : null, length, id, accent), cover,
            new(meta.Title ?? "", meta.Artist ?? "", meta.AlbumTitle ?? "", length), measured, rate);
    }

    // A cover without a usable colour is still a cover.
    static ushort? Accent(byte[] cover)
    {
        try { return CoverColor.Pick(cover); }
        catch (Exception) { return null; }
    }

    public static string Text(string? value)
    {
        var text = Regex.Replace((value ?? "").Normalize(), "[–—‘’“”…、。「」『』・〜､｡｢｣･！-～]", match => match.Value[0] switch
        {
            '–' or '—' => "-",
            '‘' or '’' => "'",
            '“' or '”' or '「' or '」' or '『' or '』' or '｢' or '｣' => "\"",
            '…' => "...",
            '、' or '､' => ", ",
            '。' or '｡' => ". ",
            '・' or '･' => " ",
            '〜' => "~",
            // Japanese puts no space after these, romanized words need one.
            '！' or '？' when match.Result("$'") is [var after, ..] && char.IsLetter(after) => match.Value == "！" ? "! " : "? ",
            // The rest is full-width ASCII.
            var wide => ((char)(wide - 0xFEE0)).ToString()
        });
        text = Regex.Replace(text, @"[\u3005\u3040-\u30ff\u3400-\u4dbf\u4e00-\u9fff\uff66-\uff9f]+", match =>
        {
            using var input = new StringReader(match.Value.Normalize(NormalizationForm.FormKC));
            using var tokenizer = new JapaneseTokenizer(input, null, true, JapaneseTokenizerMode.NORMAL);
            using var filter = new JapaneseReadingFormFilter(tokenizer, true);
            var term = filter.AddAttribute<ICharTermAttribute>();
            var words = new List<string>();
            filter.Reset();
            while (filter.IncrementToken()) words.Add(term.ToString()!);
            filter.End();
            return string.Join(" ", words);
        });
        text = Regex.Replace(text, @"\s+", " ");
        return new string(text.Take(180).Select(c => char.IsWhiteSpace(c) ? ' ' : c is >= ' ' and <= '\u017f' ? c : '?').ToArray()).Trim();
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
