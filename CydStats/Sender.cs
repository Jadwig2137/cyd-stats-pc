using System.Diagnostics;
using System.Threading.Channels;
using Microsoft.AspNetCore.Builder;

namespace CydStats;

public static class Weather
{
    public static async Task<JsonObject> Get(HttpClient http, Forecast f, CancellationToken ct)
    {
        var name = Uri.EscapeDataString(f.Location.Split(',')[0].Trim());
        var locations = JsonNode.Parse(await http.GetStringAsync(
            $"https://geocoding-api.open-meteo.com/v1/search?name={name}&count=10&language=en", ct))?["results"]?.AsArray();
        if (locations == null || locations.Count == 0) throw new InvalidDataException("Weather location not found.");
        var country = f.Location.Split(',').Last().Trim();
        var place = locations.FirstOrDefault(x => string.Equals((string?)x?["country"], country, StringComparison.OrdinalIgnoreCase)) ?? locations[0]!;
        string url = $"https://api.open-meteo.com/v1/forecast?latitude={place["latitude"]}&longitude={place["longitude"]}" +
            "&current=temperature_2m,apparent_temperature,weather_code,wind_speed_10m,is_day&temperature_unit=" + f.Units;
        var current = JsonNode.Parse(await http.GetStringAsync(url, ct))!["current"]!;
        int code = (int)current["weather_code"]!;
        return new JsonObject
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

public sealed class Sender(Settings settings, Action<Live> update, Action<string> log, Func<double?> cpuTemperature)
{
    public DeviceRequests Requests { get; } = new();
    public bool Matches(Settings other) => other.Connection.Mode == settings.Connection.Mode
        && other.Connection.SerialPort == settings.Connection.SerialPort && other.Esp32.Ip == settings.Esp32.Ip
        && other.Security.TelemetryToken == settings.Security.TelemetryToken;
    volatile Readings readings = new();
    volatile Track track = new(new());
    volatile JsonObject weather = new();
    readonly Media media = new();
    readonly Stopwatch clock = Stopwatch.StartNew();

    public static byte[] Payload(Sample sample, Song media, JsonObject weather, double uptime, int? commandPort)
    {
        // With no explicit host the firmware uses the request's source IP.
        var data = new
        {
            version = 2, sent_at = DateTime.UtcNow, uptime_ms = Environment.TickCount64,
            sender = new { hostname = Environment.MachineName, uptime_s = uptime,
                media_command_port = commandPort, media_command_path = "/media/command" },
            sample.System, sample.Gpu, media, weather
        };
        return Wire.Encode(data);
    }

    async Task Refresh(string label, Func<CancellationToken, Task> action, TimeSpan interval, CancellationToken ct)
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
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                if (!failed) log(label + ": " + ex.Message);
                failed = true;
                if (label == "Media") track = new(new());
                if (label == "Sensors") readings = new();
            }
            var retry = label switch { "Weather" => 60, "Sensors" => 15, _ => 5 };
            await Task.Delay(failed ? TimeSpan.FromSeconds(retry) : interval, ct);
        }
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
        using var hw = new Hardware();
        using var link = new Transport(settings, cmd => _ = Execute(cmd));
        WebApplication? remote = null;
        var endpoint = settings.Media ?? new CommandEndpoint();
        var jobs = new List<Task>();
        try
        {
            if (settings.Connection.Mode != "usb_only" && settings.Security.MediaControlToken.Length > 0)
            {
                try { remote = await Remote.Start(media, settings.Security.MediaControlToken, endpoint, ct); }
                catch (Exception ex) { log("Wi-Fi media controls unavailable: " + ex.Message); }
            }
            jobs.Add(Refresh("Media", async t => track = await media.Now(t), TimeSpan.FromSeconds(2), ct));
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
            using var ticks = new PeriodicTimer(TimeSpan.FromSeconds(1));
            string? cached = null, lastError = null, sensorError = null, confirmedCpuRoute = null, route = null;
            long check = 0;
            var artwork = new ArtworkRetry();
            do
            {
                await Requests.Process(link, ct);
                var localCpu = cpuTemperature();
                if (localCpu == null) confirmedCpuRoute = null;
                var sample = Hardware.PollSafely(() => hw.Poll(readings.WithCpu(localCpu)), ref sensorError, log);
                var song = track;
                string? error = null;
                long start = Environment.TickCount64;
                long latency = 0;
                try
                {
                    await link.Send(Op.Telemetry, Payload(sample, song.Song, weather, clock.Elapsed.TotalSeconds,
                        remote == null ? null : endpoint.CommandPort), ct);
                    latency = Environment.TickCount64 - start;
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
                        if (Environment.TickCount64 >= check)
                        {
                            check = Environment.TickCount64 + 60000;
                            cached = (string?)(await link.Status(ct))["cached_artwork_id"];
                        }
                        if (cached != id)
                        {
                            await link.Send(Op.Artwork, song.Cover, ct, id);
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
                update(new(sample, song, weather, link.Route, latency, error));
            } while (await ticks.WaitForNextTickAsync(ct));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        finally
        {
            Requests.Stop();
            lifetime.Cancel();
            if (remote != null) await remote.DisposeAsync();
            try { await Task.WhenAll(jobs); }
            catch (OperationCanceledException) { }
        }
    }
}
