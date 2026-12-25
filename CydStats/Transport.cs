using System.Buffers.Binary;
using System.IO.Hashing;
using System.IO.Ports;
using System.Management;
using System.Net.Http.Headers;

namespace CydStats;

public enum Op : byte
{
    Hello = 1, StatusRequest, Telemetry, Display, Artwork, Time, Mode, Ack, Nack, Status, Media, Spectrum
}

public record Frame(Op Type, ushort Sequence, byte[] Body)
{
    public const int Limit = 32768;
    public byte[] Encode()
    {
        if (Body.Length > Limit) throw new InvalidDataException("USB payload exceeds 32 KiB.");
        var bytes = new byte[16 + Body.Length];
        "CYD2"u8.CopyTo(bytes);
        bytes[4] = 1;
        bytes[5] = (byte)Type;
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(6), Sequence);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(8), Body.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(12), Crc32.HashToUInt32(Body));
        Body.CopyTo(bytes, 16);
        return bytes;
    }

    public static Frame? Take(List<byte> buffer)
    {
        while (buffer.Count >= 16)
        {
            var span = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(buffer);
            var length = BinaryPrimitives.ReadInt32LittleEndian(span[8..]);
            if (!span.StartsWith("CYD2"u8) || span[4] != 1 || length is < 0 or > Limit)
            {
                buffer.RemoveAt(0);
                continue;
            }
            if (buffer.Count < 16 + length) return null;
            var frame = new Frame((Op)span[5], BinaryPrimitives.ReadUInt16LittleEndian(span[6..]),
                span.Slice(16, length).ToArray());
            var crc = BinaryPrimitives.ReadUInt32LittleEndian(span[12..]);
            buffer.RemoveRange(0, length + 16);
            if (crc != Crc32.HashToUInt32(frame.Body)) throw new InvalidDataException("USB CRC mismatch.");
            return frame;
        }
        return null;
    }
}

// The board no longer accepts this USB session (it restarted), so the port must be reopened.
public sealed class DeviceSessionLostException(string message) : IOException(message);

public interface IUsb : IDisposable
{
    string Port { get; }
    byte[] Request(Op type, byte[] data, CancellationToken ct);
    // Builds the data right before each write, so a repeated attempt does not send old values.
    byte[] Request(Op type, Func<byte[]> data, CancellationToken ct) => Request(type, data(), ct);
    // Writes a frame that the board never answers.
    void Post(Op type, byte[] data) { }
}

sealed class Usb(SerialPort port, Action<string> command) : IUsb
{
    public string Port => port.PortName;
    readonly List<byte> buffer = [];
    readonly byte[] chunk = new byte[4096];
    ushort sequence;

    static IEnumerable<string> Candidates(string portName)
    {
        if (!portName.Equals("auto", StringComparison.OrdinalIgnoreCase)) return [portName];
        using var search = new ManagementObjectSearcher("SELECT DeviceID, Name FROM Win32_PnPEntity WHERE Name LIKE '%(COM%'");
        using var result = search.Get();
        var ports = new List<string>();
        foreach (ManagementObject item in result)
        {
            var id = item["DeviceID"]?.ToString() ?? "";
            if (!new[] { "VID_1A86&PID_7523", "VID_1A86&PID_55D4", "VID_10C4&PID_EA60" }
                .Any(x => id.Contains(x, StringComparison.OrdinalIgnoreCase))) continue;
            var match = System.Text.RegularExpressions.Regex.Match(item["Name"]?.ToString() ?? "", @"\((COM\d+)\)");
            if (match.Success) ports.Add(match.Groups[1].Value);
        }
        return ports;
    }

    public static IUsb Open(Settings s, Action<string> command, CancellationToken ct)
    {
        Exception? last = null;
        foreach (var name in Candidates(s.Connection.SerialPort))
        {
            ct.ThrowIfCancellationRequested();
            var port = new SerialPort(name, 921600) { ReadTimeout = 80, WriteTimeout = 1500 };
            try
            {
                port.Open();
                port.DiscardInBuffer();
                var usb = new Usb(port, command);
                usb.Request(Op.Hello, Wire.Encode(new { token = s.Security.TelemetryToken }), ct);
                usb.Request(Op.Mode, Encoding.ASCII.GetBytes(s.Connection.Mode), ct);
                usb.Request(Op.Time, Wire.Encode(new { epoch = DateTimeOffset.UtcNow.ToUnixTimeSeconds() }), ct);
                return usb;
            }
            catch (Exception ex)
            {
                Close(port);
                ct.ThrowIfCancellationRequested();
                last = ex;
            }
        }
        throw new IOException(last?.Message ?? "CYD not found. Select a COM port.", last);
    }

    // SerialPort.Dispose releases the handle but throws when the device is already gone.
    public static void Close(IDisposable? port)
    {
        try { port?.Dispose(); }
        catch (Exception) { }
    }

    public byte[] Request(Op type, byte[] data, CancellationToken ct) => Request(type, () => data, ct);
    public byte[] Request(Op type, Func<byte[]> data, CancellationToken ct)
    {
        for (int attempt = 0; attempt < (type == Op.Hello ? 5 : 2); attempt++)
        {
            ct.ThrowIfCancellationRequested();
            if (++sequence == 0) sequence = 1;
            var bytes = new Frame(type, sequence, data()).Encode();
            port.Write(bytes, 0, bytes.Length);
            var deadline = Environment.TickCount64 + (type == Op.Artwork ? 6000 : type == Op.Hello ? 700 : 1500);
            while (Environment.TickCount64 < deadline)
            {
                ct.ThrowIfCancellationRequested();
                if (Frame.Take(buffer) is not { } reply)
                {
                    try
                    {
                        var count = port.Read(chunk, 0, chunk.Length);
                        buffer.AddRange(chunk.AsSpan(0, count));
                    }
                    catch (TimeoutException) { }
                    continue;
                }
                if (reply.Type == Op.Media) { command(Encoding.UTF8.GetString(reply.Body)); continue; }
                if (reply.Sequence != sequence) continue;
                if (reply.Type == Op.Nack) throw Transport.Rejection(type, Encoding.UTF8.GetString(reply.Body));
                if (reply.Type == (type == Op.StatusRequest ? Op.Status : Op.Ack)) return reply.Body;
            }
            buffer.Clear();
        }
        throw new TimeoutException("USB " + type + " timed out.");
    }
    public void Post(Op type, byte[] data)
    {
        var bytes = new Frame(type, 0, data).Encode();
        port.Write(bytes, 0, bytes.Length);
    }
    public void Dispose() => Close(port);
}

// One sender loop owns the connection, including status and artwork operations.
public sealed class Transport : IDisposable
{
    readonly Settings settings;
    readonly HttpClient http;
    readonly Func<CancellationToken, IUsb> open;
    readonly Func<long> clock;
    IUsb? usb;
    bool? spectrum; // Unknown until this USB session's /status has been read.
    int timeouts, failures;
    long nextProbe, primaryRetry, nextCapabilityRead;
    public string Route { get; private set; } = "";
    public string Host => clock() < primaryRetry ? "cyd-pc-stats.local" : settings.Esp32.Ip;

    public Transport(Settings s, Action<string> command, HttpMessageHandler? handler = null,
        Func<CancellationToken, IUsb>? factory = null, Func<long>? time = null)
    {
        clock = time ?? (() => Environment.TickCount64);
        s.Connection.Validate(s.Esp32.Ip);
        settings = s;
        http = new HttpClient(handler ?? new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false })
            { Timeout = TimeSpan.FromSeconds(7) };
        open = factory ?? (ct => Usb.Open(s, command, ct));
    }

    public static Exception Rejection(Op type, string reason)
    {
        var message = "CYD rejected " + type + ": " + reason;
        return reason == "unauthorized" ? new DeviceSessionLostException(message) : new InvalidDataException(message);
    }

    public Task<byte[]> Send(Op type, byte[] data, CancellationToken ct, string? artId = null) =>
        Send(type, () => data, ct, artId);

    // Opening the port or a failed USB attempt can take seconds, so the data is built right before each write.
    public async Task<byte[]> Send(Op type, Func<byte[]> data, CancellationToken ct, string? artId = null)
    {
        ct.ThrowIfCancellationRequested();
        var mode = settings.Connection.Mode;
        if (mode != "wifi_only" && usb == null && (mode == "usb_only" || clock() >= nextProbe))
        {
            try { usb = open(ct); timeouts = 0; spectrum = null; nextCapabilityRead = 0; }
            catch (Exception ex) when (mode == "usb_preferred" && ex is not OperationCanceledException)
            { nextProbe = clock() + 5000; }
        }
        if (usb != null)
        {
            try
            {
                byte[] Payload() => artId == null ? data() : [(byte)artId.Length, ..Encoding.ASCII.GetBytes(artId), ..data()];
                var reply = usb.Request(type, Payload, ct);
                timeouts = 0;
                Route = "USB · " + usb.Port;
                if (type == Op.StatusRequest) spectrum = ListsSpectrum(reply);
                return reply;
            }
            catch (Exception ex) when (UsbFailure(ex, ct))
            {
                if (ex is TimeoutException && ++timeouts < 3) throw;
                CloseUsb();
                if (mode == "usb_only") throw;
            }
        }
        if (mode == "usb_only") throw new IOException("USB unavailable.");
        var host = Host;
        try
        {
            var response = await SendHttp(host, type, data(), artId, ct);
            Route = "Wi-Fi · " + host;
            failures = 0;
            return response;
        }
        catch (Exception ex) when (ex is HttpRequestException { StatusCode: null } or TaskCanceledException && !ct.IsCancellationRequested)
        {
            if (++failures >= 3 && host != "cyd-pc-stats.local")
            {
                primaryRetry = clock() + 60000;
                failures = 0;
            }
            throw;
        }
    }

    // An unplugged port may also report its aborted operation as a cancellation nobody asked for.
    static bool UsbFailure(Exception ex, CancellationToken ct) =>
        ex is IOException or TimeoutException or InvalidOperationException or UnauthorizedAccessException
        || ex is OperationCanceledException && !ct.IsCancellationRequested;

    void CloseUsb()
    {
        Usb.Close(usb);
        usb = null;
        nextProbe = clock() + 5000;
    }

    static bool ListsSpectrum(byte[] status)
    {
        try
        {
            return JsonNode.Parse(status)?["capabilities"] is JsonArray list
                && list.Any(x => x is JsonValue v && v.TryGetValue<string>(out var name) && name == "audio_spectrum");
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException) { return false; }
    }

    // Asks each USB session until it answers, at most every 30 s because a silent board costs 3 s.
    // Any other /status reply over USB counts too.
    public bool SupportsSpectrum(CancellationToken ct)
    {
        if (usb == null) return false;
        if (spectrum is { } known) return known;
        if (clock() < nextCapabilityRead) return false;
        // Telemetry finds a broken session by itself, so its retry counters are left alone.
        try { spectrum = ListsSpectrum(usb.Request(Op.StatusRequest, [], ct)); }
        catch (Exception) when (!ct.IsCancellationRequested) { nextCapabilityRead = clock() + 30000; }
        return spectrum == true;
    }

    // USB only and never answered. A failed write closes the session and the next telemetry reopens it.
    public void SendSpectrum(byte[] levels, CancellationToken ct)
    {
        if (!SupportsSpectrum(ct)) return;
        try { usb!.Post(Op.Spectrum, levels); }
        catch (Exception) when (!ct.IsCancellationRequested) { CloseUsb(); }
    }

    async Task<byte[]> SendHttp(string host, Op type, byte[] data, string? artId, CancellationToken ct)
    {
        var (method, path) = type switch
        {
            Op.StatusRequest => (HttpMethod.Get, "/status"),
            Op.Telemetry => (HttpMethod.Post, "/api/v2/telemetry"),
            Op.Display => (HttpMethod.Put, "/api/v2/display/config"),
            Op.Artwork => (HttpMethod.Post, "/api/v2/media/artwork"),
            _ => throw new InvalidOperationException("USB-only command")
        };
        using var req = new HttpRequestMessage(method, "http://" + host + path);
        if (type != Op.StatusRequest)
        {
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", settings.Security.TelemetryToken);
            req.Content = new ByteArrayContent(data);
            req.Content.Headers.ContentType = new MediaTypeHeaderValue(artId == null ? "application/json" : "image/jpeg");
            if (artId != null) req.Headers.Add("X-Artwork-ID", artId);
        }
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(type == Op.Artwork ? 6500 : 2500);
        using var response = await http.SendAsync(req, timeout.Token);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadAsByteArrayAsync(ct);
    }
    public async Task<JsonObject> Status(CancellationToken ct)
    {
        var status = JsonNode.Parse(await Send(Op.StatusRequest, [], ct))!.AsObject();
        if ((string?)status["device"] != "CYD" || (int?)status["protocol"] != 2)
            throw new InvalidDataException("Expected a CYD protocol 2 device.");
        return status;
    }
    public void Dispose() { Usb.Close(usb); http.Dispose(); }
}
