using System.Diagnostics;
using System.Threading.Channels;
using Microsoft.AspNetCore.Builder;

namespace CydStats;

// A 15-minute interval with rain or snow, Start in unix seconds.
public sealed record Wet(long Start, bool Snow);
public sealed record Precipitation(int Minutes, string Kind);
// What the display gets as the weather, and what stays here to announce rain from.
public sealed record Conditions(JsonObject Current, IReadOnlyList<Wet> Rain)
{
    public Conditions() : this(new JsonObject(), []) { }
}

public static class Weather
{
    const int Step = 900;

    public static async Task<Conditions> Get(HttpClient http, Forecast f, CancellationToken ct)
    {
        var name = Uri.EscapeDataString(f.Location.Split(',')[0].Trim());
        var locations = JsonNode.Parse(await http.GetStringAsync(
            $"https://geocoding-api.open-meteo.com/v1/search?name={name}&count=10&language=en", ct))?["results"]?.AsArray();
        if (locations == null || locations.Count == 0) throw new InvalidDataException("Weather location not found.");
        var country = f.Location.Split(',').Last().Trim();
        var place = locations.FirstOrDefault(x => string.Equals((string?)x?["country"], country, StringComparison.OrdinalIgnoreCase)) ?? locations[0]!;
        string url = $"https://api.open-meteo.com/v1/forecast?latitude={place["latitude"]}&longitude={place["longitude"]}" +
            "&current=temperature_2m,apparent_temperature,weather_code,wind_speed_10m,is_day&temperature_unit=" + f.Units +
            // Enough to look an hour ahead until the next refresh. The first value is about the past, and its time up to 15 minutes old.
            $"&minutely_15=precipitation,snowfall&forecast_minutely_15={Math.Clamp((f.RefreshMinutes + 105 + 14) / 15, 8, 96)}&timeformat=unixtime";
        var answer = JsonNode.Parse(await http.GetStringAsync(url, ct))!;
        var current = answer["current"]!;
        int code = (int)current["weather_code"]!;
        var now = new JsonObject
        {
            ["temperature"] = current["temperature_2m"]?.DeepClone(),
            ["apparent_temperature"] = current["apparent_temperature"]?.DeepClone(),
            ["wind_kmh"] = current["wind_speed_10m"]?.DeepClone(),
            ["is_day"] = (int?)current["is_day"] == 1, ["units"] = f.Units,
            ["location"] = Media.Text($"{place["name"]}, {place["country"]}"),
            ["weather_code"] = code,
            ["description"] = code switch
            {
                0 => "Clear", 1 => "Mostly clear", 2 => "Partly cloudy", 3 => "Overcast",
                45 or 48 => "Fog", >= 51 and <= 57 => "Drizzle", >= 61 and <= 67 => "Rain",
                >= 71 and <= 77 or 85 or 86 => "Snow", >= 80 and <= 82 => "Showers",
                >= 95 => "Thunderstorm", _ => "Weather"
            }
        };
        return new(now, Rain(answer));
    }

    // The forecast is an extra: anything unexpected in it leaves the list empty.
    static IReadOnlyList<Wet> Rain(JsonNode answer)
    {
        try
        {
            var data = answer["minutely_15"]!;
            JsonArray times = data["time"]!.AsArray(), amounts = data["precipitation"]!.AsArray();
            var snow = data["snowfall"]?.AsArray();
            var wet = new List<Wet>();
            for (int i = 0; i < times.Count; i++)
                // A value is the sum of the 15 minutes before its time.
                if ((double?)amounts[i] >= 0.1) wet.Add(new((long)times[i]! - Step, (double?)snow?[i] > 0));
            return [.. wet.OrderBy(x => x.Start)];
        }
        catch (Exception) { return []; }
    }

    // Rain or snow that starts within an hour. Nothing while it already falls.
    public static Precipitation? Soon(IReadOnlyList<Wet> rain, int code, long now)
    {
        if (code >= 51) return null;
        // The first interval that is not over yet. It covers (Start, Start + Step].
        if (rain.FirstOrDefault(x => x.Start + Step >= now) is not { } next) return null;
        long ahead = next.Start - now;
        if (ahead is < 0 or > 3600) return null;
        return new(ahead < 300 ? 0 : (int)((ahead + 150) / 300) * 5, next.Snow ? "snow" : "rain");
    }
}

public record Live(Sample Stats, Track Track, JsonObject Weather, string Route, long Latency, string? Error);

// All device operations run on the sender loop so USB framing has one reader.
public sealed class DeviceRequests
{
    record Request(Display? Display, TaskCompletionSource<JsonObject> Completion);
    readonly Channel<Request> pending = Channel.CreateUnbounded<Request>();

    public Task<JsonObject> Submit(Display? display, CancellationToken ct)
    {
        var result = new TaskCompletionSource<JsonObject>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!pending.Writer.TryWrite(new(display, result)))
            throw new IOException("Sender stopped.");
        return result.Task.WaitAsync(ct);
    }

    public async Task Process(Transport link, CancellationToken ct)
    {
        if (!pending.Reader.TryRead(out var request)) return;
        try
        {
            if (request.Display == null)
                request.Completion.TrySetResult(await link.Status(ct));
            else
            {
                await link.Send(Op.Display, request.Display.Payload(), ct);
                request.Completion.TrySetResult(new());
            }
        }
        catch (Exception ex) { request.Completion.TrySetException(ex); }
    }

    public void Stop()
    {
        pending.Writer.TryComplete();
        while (pending.Reader.TryRead(out var request)) request.Completion.TrySetCanceled();
    }
}

// Keeps the lyrics of the playing track. Its problems are logged and never reach telemetry.
public sealed class LyricsFeed(Func<TrackQuery, CancellationToken, Task<IReadOnlyList<LyricLine>>> find,
    Action<string> log, int timeout = 15000)
{
    const int Retry = 30000;
    record Result(TrackQuery Query, IReadOnlyList<LyricLine> Lines, long At);
    readonly Lock gate = new();
    readonly List<Task> replaced = [];
    volatile Result? found;
    TrackQuery? wanted;
    CancellationTokenSource? request;
    Task lookup = Task.CompletedTask;
    long next;
    int lengths;
    bool failed;

    static bool SameNames(TrackQuery? a, TrackQuery? b) =>
        a?.Title == b?.Title && a?.Artist == b?.Artist && a?.Album == b?.Album;
    static bool Same(TrackQuery? a, TrackQuery? b) => SameNames(a, b)
        && a?.DurationS is null == b?.DurationS is null && Math.Abs((a?.DurationS ?? 0) - (b?.DurationS ?? 0)) < 1;

    public IReadOnlyList<LyricLine> For(TrackQuery? query) =>
        query != null && found is { } result && Same(result.Query, query) ? result.Lines : [];

    // Called after every media poll.
    public void Update(TrackQuery? query, long now, CancellationToken ct)
    {
        if (query == null || string.IsNullOrWhiteSpace(query.Title) || string.IsNullOrWhiteSpace(query.Artist)) return;
        lock (gate)
        {
            if (!Same(query, wanted))
            {
                // Players may correct a new track's length twice (old, unknown, real), but a live stream never stops growing.
                lengths = SameNames(query, wanted) ? lengths + 1 : 0;
                if (lengths < 3) next = now;
                wanted = query;
                request?.Cancel();
                replaced.RemoveAll(x => x.IsCompleted);
                replaced.Add(lookup);
                lookup = Task.CompletedTask;
            }
            // Lyrics may be added while the song plays, so an empty result does not stay for ever.
            if (found is { } result && Same(result.Query, query) && (result.Lines.Count > 0 || now - result.At < LyricsClient.FirstMiss)
                || !lookup.IsCompleted || now < next) return;
            next = now + Retry;
            request?.Dispose();
            request = CancellationTokenSource.CreateLinkedTokenSource(ct);
            request.CancelAfter(timeout);
            lookup = Lookup(query, now, request.Token, ct);
        }
    }

    async Task Lookup(TrackQuery query, long asked, CancellationToken limited, CancellationToken ct)
    {
        try
        {
            var lines = await find(query, limited);
            lock (gate)
            {
                if (!Same(query, wanted)) return;
                // The time of the first empty answer stays. From ten minutes on the feed then keeps asking, and the client,
                // which answers from memory until then, decides when LRCLIB is asked again.
                found = new(query, lines, found is { Lines.Count: 0 } before && Same(before.Query, query) ? before.At : asked);
                failed = false;
            }
        }
        catch (Exception ex)
        {
            lock (gate)
            {
                if (ct.IsCancellationRequested || !Same(query, wanted) || failed) return;
                failed = true;
            }
            // The exception text may contain the request, and with it the title.
            log("Lyrics: " + ex switch
            {
                OperationCanceledException => "lrclib.net did not answer in time.",
                HttpRequestException { StatusCode: { } code } => $"lrclib.net returned HTTP {(int)code}.",
                _ => $"lrclib.net is unavailable ({ex.GetType().Name})."
            });
        }
    }

    public async Task Stop()
    {
        Task last;
        lock (gate)
        {
            wanted = null;
            request?.Cancel();
            last = Task.WhenAll([..replaced, lookup]);
        }
        await last;
        request?.Dispose();
    }
}

// Telemetry has its own one-second deadline. Spectrum frames and urgent packets only fill the time in between.
public sealed class Pacer(Func<long>? time = null, Func<int, CancellationToken, Task>? delay = null)
{
    const int Telemetry = 1000, Frame = 50, Urgent = 340;
    readonly Func<long> clock = time ?? (() => Environment.TickCount64);
    readonly Func<int, CancellationToken, Task> pause = delay ?? Task.Delay;
    public long Now => clock();
    long next = time?.Invoke() ?? Environment.TickCount64, frame, extra;
    bool early;

    // Returns true when telemetry is due and false for an urgent packet, which leaves the regular clock alone.
    // When send returns false it is not asked again before that. The delay may end early.
    // Spare gets the time left before the next scheduled write and returns when it wants to be called again.
    public async Task<bool> Next(Func<bool> send, CancellationToken ct, Func<bool>? urgent = null,
        Func<int, int>? spare = null)
    {
        ct.ThrowIfCancellationRequested();
        // After a long call telemetry goes out once and the clock starts again from there.
        if (!early) next = Math.Max(next + Telemetry, clock());
        early = false;
        bool sending = true;
        while (clock() is var now && now < next)
        {
            long wake = next;
            if (urgent?.Invoke() == true)
            {
                if (now >= extra)
                {
                    extra = now + Urgent;
                    early = true;
                    return false;
                }
                wake = Math.Min(wake, extra);
            }
            if (sending && now >= frame)
            {
                if (sending = send()) frame = frame + Frame > now ? frame + Frame : now + Frame;
            }
            if (sending) wake = Math.Min(wake, frame);
            if (spare != null) wake = Math.Min(wake, spare((int)(wake - clock())) + clock());
            int wait = (int)(wake - clock());
            if (wait > 0) await pause(wait, ct);
        }
        return true;
    }
}

public sealed class Sender(Settings settings, Action<Live> update, Action<string> log, Func<double?> cpuTemperature)
{
    public DeviceRequests Requests { get; } = new();
    public bool Matches(Settings other) => other.Connection.Mode == settings.Connection.Mode
        && other.Connection.SerialPort == settings.Connection.SerialPort && other.Esp32.Ip == settings.Esp32.Ip
        && other.Security.TelemetryToken == settings.Security.TelemetryToken;
    volatile Readings readings = new();
    volatile Track track = new(new());
    volatile Conditions weather = new();
    volatile Sample measured = Sample.Empty;
    readonly Media media = new(settings.Music.CoverTone);
    readonly Stopwatch clock = Stopwatch.StartNew();

    // Replaced by tests.
    public Func<CancellationToken, Task<Track>>? Player { get; init; }
    public Func<Action<string>, Transport>? Connect { get; init; }
    public Func<TrackQuery, CancellationToken, Task<IReadOnlyList<LyricLine>>>? FindLyrics { get; init; }
    public Func<long, byte[]?>? Levels { get; init; }
    public Pacer? Pace { get; init; }

    // Belongs to the app and outlives the sender. Without it the display gets no plugin messages.
    public PluginService? Plugins { get; init; }
    // Lyrics kept on disk, in the app's folder. Without it they are only kept in memory.
    public LyricsStore? LyricsStore { get; init; }
    // Belongs to the app too. Without it the PC counts as unlocked.
    public SessionLock? Session { get; init; }
    public Nudge PlayerChanged => media.Changed;

    // The song at the moment of sending. Null lines mean that lyrics are disabled.
    // Japanese is one of the values of Music.JapaneseLyrics.
    public static Song Outgoing(Track track, IReadOnlyList<LyricLine>? lines, int offsetMs, long now,
        Func<IReadOnlyList<LyricLine>, double, IReadOnlyList<LyricLine>>? window = null, string japanese = "both")
    {
        var song = track.At(now);
        // In a browser only a track with lyrics counts as music.
        song = song with { Follow = !MusicSource.IsBrowser(song.Source) || lines is { Count: > 0 } };
        if (lines == null) return song;
        var lyrics = new List<LyricLine>();
        int current = 0;
        double offset = offsetMs / 1000d;
        // The previous, current and next line always fit. The display gets the rest a second later.
        int room = 3 * 180;
        try
        {
            if (song.PositionS is { } position)
                foreach (var line in (window ?? Lrc.Window)(lines, position - offset).Take(6))
                {
                    var text = line.Text.Length > 180 ? line.Text[..180] : line.Text;
                    if ((room -= text.Length) < 0) break;
                    // The display drops a line that is not later than the one before it.
                    var t = Math.Round(line.T + offset, 2);
                    if (lyrics.Count > 0 && t <= lyrics[^1].T) t = Math.Round(lyrics[^1].T + 0.01, 2);
                    if (line.T <= position - offset) current = lyrics.Count;
                    lyrics.Add(new(t, text, japanese == "romaji" ? null : line.Original, line.Words));
                }
        }
        // Telemetry goes out even if the lyrics cannot be used.
        catch (Exception) { lyrics.Clear(); }
        // The display's memory for one message holds this many word times. The current line counts most, then those ahead.
        int words = 64;
        for (int n = 0; n < lyrics.Count; n++)
        {
            int i = (current + n) % lyrics.Count;
            if (lyrics[i].Words is not { } times) continue;
            int count = times.AsSpan().Count(',') + 1;
            if (count <= words) words -= count;
            else lyrics[i] = lyrics[i] with { Words = null };
        }
        return song with { Lyrics = lyrics, Romaji = japanese == "original" ? false : null };
    }

    public static byte[] Payload(Sample sample, Song media, Conditions weather, double uptime, int? commandPort, bool locked = false,
        DateTimeOffset? now = null)
    {
        var shown = weather.Current;
        if (Weather.Soon(weather.Rain, (int?)shown["weather_code"] ?? 0, (now ?? DateTimeOffset.UtcNow).ToUnixTimeSeconds()) is { } soon)
        {
            // The weather task shares the object, so the announcement goes into a copy.
            shown = shown.DeepClone().AsObject();
            shown["precipitation"] = new JsonObject { ["minutes"] = soon.Minutes, ["kind"] = soon.Kind };
        }
        // With no explicit host the firmware uses the request's source IP.
        var data = new
        {
            version = 2, sent_at = DateTime.UtcNow, uptime_ms = Environment.TickCount64,
            sender = new { hostname = Environment.MachineName, uptime_s = uptime,
                media_command_port = commandPort, media_command_path = "/media/command" },
            sample.System, sample.Gpu, media, weather = shown, locked
        };
        return Wire.Encode(data);
    }

    async Task Refresh(string label, Func<CancellationToken, Task> action, TimeSpan interval, CancellationToken ct, Nudge? nudge = null)
    {
        bool failed = false;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(label == "Weather" ? 8000 : 2500);
                await action(timeout.Token);
                failed = false;
            }
            catch (Exception ex)
            {
                if (ct.IsCancellationRequested) return;
                if (!failed) log(label + ": " + ex.Message);
                failed = true;
                if (label == "Media") track = new(new());
                if (label == "Sensors") readings = new();
            }
            var retry = label switch { "Weather" => 60, "Sensors" => 15, _ => 5 };
            // A player may report many changes at once, so there are at most five polls per second.
            if (nudge != null && !failed) await nudge.Wait(200, (int)interval.TotalMilliseconds, ct);
            else await Task.Delay(failed ? TimeSpan.FromSeconds(retry) : interval, ct);
        }
    }

    // Runs an optional job whose failure must not stop the sender.
    public static async Task Background(string label, Func<CancellationToken, Task> job, Action<string> log, CancellationToken ct)
    {
        try { await Task.Run(() => job(ct), ct); }
        catch (Exception ex) { if (!ct.IsCancellationRequested) log(label + ": " + ex.Message); }
    }

    async Task Execute(string command)
    {
        try
        {
            using var timeout = new CancellationTokenSource(2000);
            await media.Command(command, timeout.Token);
        }
        catch (Exception ex) { log("Media command: " + ex.Message); }
    }

    public async Task Run(CancellationToken cancellation)
    {
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        var ct = lifetime.Token;
        using var http = new HttpClient();
        using var lyricsHttp = new HttpClient(LyricsClient.Handler());
        using var playerHttp = new HttpClient(CiderLyrics.Handler());
        using var hw = new Hardware();
        void Command(string name) => _ = Execute(name);
        using var link = Connect?.Invoke(Command) ?? new Transport(settings, Command);
        WebApplication? remote = null;
        var endpoint = settings.Media ?? new CommandEndpoint();
        var jobs = new List<Task>();
        if (!settings.Music.Lyrics) LyricsStore?.Clear();
        var lyrics = settings.Music.Lyrics
            ? new LyricsFeed(FindLyrics ?? new LyricsSources(new LyricsClient(lyricsHttp, store: LyricsStore).Find,
                new CiderLyrics(playerHttp).Find).Find, log) : null;
        var levels = Levels;
        // Old lyrics leave the disk even if no new song comes along.
        if (lyrics != null && LyricsStore is { } kept)
            jobs.Add(Background("Lyrics", _ => { kept.Prune(); return Task.CompletedTask; }, log, ct));
        var jump = new Nudge();
        if (Session != null) Session.Changed += jump.Set;
        try
        {
            if (settings.Connection.Mode != "usb_only" && settings.Security.MediaControlToken.Length > 0)
            {
                try { remote = await Remote.Start(media, settings.Security.MediaControlToken, endpoint, ct); }
                catch (Exception ex) { log("Wi-Fi media controls unavailable: " + ex.Message); }
            }
            Track shown = track; // In the last packet.
            bool shownLocked = false; // In the last packet too.
            bool Locked() => settings.Time.WhileLocked && Session?.Locked == true;
            bool Jumped() => track.Jumped(Volatile.Read(ref shown), Environment.TickCount64) || Locked() != Volatile.Read(ref shownLocked);
            jobs.Add(Refresh("Media", async t =>
            {
                track = await (Player ?? media.Now)(t);
                if (Jumped()) jump.Set();
                lyrics?.Update(track.Query, Environment.TickCount64, ct);
            }, TimeSpan.FromSeconds(1), ct, media.Changed));
            bool showSpectrum = settings.Music.Spectrum && settings.Connection.Mode != "wifi_only";
            if (showSpectrum && levels == null)
            {
                var spectrum = new Spectrum(log, player: () => track.Song.Source, chosen: settings.Music.SpectrumDevice);
                levels = spectrum.Levels;
                jobs.Add(Background("Spectrum", spectrum.Run, log, ct));
            }
            bool levelsFailed = false;
            bool SendLevels()
            {
                if (!showSpectrum || track.Song.State != "playing") return false;
                try
                {
                    if (!link.SupportsSpectrum(ct)) return false;
                    if (levels!(Environment.TickCount64) is { } bands) link.SendSpectrum(bands, ct);
                    return true;
                }
                // The spectrum is optional, so nothing in it may stop the sender.
                catch (Exception ex) when (!ct.IsCancellationRequested)
                {
                    if (!levelsFailed) log($"Spectrum: sending failed ({ex.GetType().Name}).");
                    levelsFailed = true;
                    return false;
                }
            }
            if (settings.Sensors.LhmEnabled)
                jobs.Add(Refresh("Sensors", async t =>
                {
                    readings = await MonitorSensors.Read(http, settings.Sensors, t);
                    if (readings == new Readings())
                        throw new IOException("Optional HTTP/WMI readings unavailable. Built-in sensors remain active.");
                }, TimeSpan.FromSeconds(5), ct));
            if (settings.Weather.Enabled)
                jobs.Add(Refresh("Weather", async t => weather = await Weather.Get(http, settings.Weather, t),
                    TimeSpan.FromMinutes(settings.Weather.RefreshMinutes), ct));
            var pacer = Pace ?? new Pacer(delay: jump.Wait);
            PluginDelivery? plugins = null;
            using var attached = Plugins?.Attach(
                new SenderSources(() => measured, () => track, () => link.Features?.Limits), jump.Set);
            if (Plugins != null) plugins = new(Plugins.Feed, link, () => pacer.Now, log);
            using var pictures = new PictureDelivery(link, () => pacer.Now, log);
            // The connection carries one unanswered message at a time. Lyrics cannot wait, plugins can.
            int Spare(int free)
            {
                if (pictures.Busy || pictures.Ready && plugins?.Sending != true) return pictures.Pump(free);
                int wait = plugins?.Pump(free) ?? 1000;
                return pictures.Waiting ? Math.Min(wait, 50) : wait;
            }
            var sample = Sample.Empty;
            bool regular = true;
            string? cached = null, lastError = null, sensorError = null, confirmedCpuRoute = null, route = null;
            long check = 0;
            var artwork = new ArtworkRetry();
            while (true)
            {
                await Requests.Process(link, ct);
                var localCpu = cpuTemperature();
                if (localCpu == null) confirmedCpuRoute = null;
                if (regular) Session?.Refresh();
                // CPU and network load are averages since the previous poll, which need the whole second.
                if (regular) measured = sample = Hardware.PollSafely(() => hw.Poll(readings.WithCpu(localCpu)), ref sensorError, log);
                var song = track;
                // Also when sending fails, so that it is not repeated as urgent.
                Volatile.Write(ref shown, song);
                Volatile.Write(ref shownLocked, Locked());
                string? error = null;
                long start = Environment.TickCount64;
                long latency = 0;
                try
                {
                    var reply = await link.Send(Op.Telemetry, () =>
                    {
                        // Opening the port may have taken seconds, in which the player may have paused.
                        Volatile.Write(ref shown, song = track);
                        bool locked = Locked();
                        Volatile.Write(ref shownLocked, locked);
                        return Payload(sample,
                            Outgoing(song, lyrics?.For(song.Query), settings.Music.LyricsOffsetMs, Environment.TickCount64,
                                japanese: settings.Music.JapaneseLyrics),
                            weather, clock.Elapsed.TotalSeconds, remote == null ? null : endpoint.CommandPort, locked);
                    }, ct);
                    latency = Environment.TickCount64 - start;
                    plugins?.Accepted(reply);
                    pictures.Accepted(reply, lyrics?.For(song.Query));
                    // A restart hidden by the Wi-Fi fallback loses the cover too, so read the cache again.
                    if (route != link.Route) (cached, check) = (null, 0);
                    route = link.Route;
                    if (localCpu is > 0 and <= 150 && sample.System.CpuTemperatureC != null
                        && confirmedCpuRoute != link.Route)
                    {
                        confirmedCpuRoute = link.Route;
                        log($"CYD acknowledged telemetry with built-in CPU temperature {localCpu:0.0} °C over {link.Route}.");
                    }
                }
                catch (Exception ex) when (!ct.IsCancellationRequested)
                {
                    error = ex.Message;
                    plugins?.Failed();
                    pictures.Failed();
                    if (error != lastError) log("Device: " + error);
                    // The board may have restarted and lost its cover, so read its cache again.
                    (cached, check) = (null, 0);
                    artwork.Reset();
                }
                if (error == null && song.Cover != null && song.Song.ArtworkId is { } id
                    && artwork.Ready(id, Environment.TickCount64))
                {
                    try
                    {
                        // The answer also tells whether the display takes finished pixels.
                        if (Environment.TickCount64 >= check || link.Features == null)
                        {
                            check = Environment.TickCount64 + 60000;
                            cached = (string?)(await link.Status(ct))["cached_artwork_id"];
                        }
                        if (cached != id)
                        {
                            await link.Send(Op.Artwork, link.Features?.CoverPixels == true && song.Pixels is { } pixels ? pixels : song.Cover, ct, id);
                            cached = id;
                        }
                        artwork.Reset();
                    }
                    catch (Exception ex) when (!ct.IsCancellationRequested)
                    {
                        artwork.Failed(id, Environment.TickCount64);
                        log("Artwork: " + ex.Message);
                        (cached, check) = (null, 0);
                    }
                }
                lastError = error;
                update(new(sample, song, weather.Current, link.Route, latency, error));
                regular = await pacer.Next(SendLevels, ct, Jumped, Spare);
            }
        }
        catch (Exception) when (ct.IsCancellationRequested) { }
        finally
        {
            Requests.Stop();
            if (Session != null) Session.Changed -= jump.Set;
            lifetime.Cancel();
            if (remote != null) await remote.DisposeAsync();
            try { await Task.WhenAll(jobs); }
            catch (OperationCanceledException) { }
            media.Dispose();
            if (lyrics != null) await lyrics.Stop();
        }
    }
}
