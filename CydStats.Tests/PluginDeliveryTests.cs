using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using static CydStats.Tests.PluginSelectionTests;

namespace CydStats.Tests;

public class PluginDeliveryTests
{
    const string Capable = """
        {"device":"CYD","protocol":2,"capabilities":["audio_spectrum","plugin_pages"],"display":{"alert_thresholds":
         {"cpu_percent":91,"gpu_percent":92,"memory_percent":93,"gpu_temperature_c":80}}}
        """;
    const string Sync = """{"ok":true,"plugin_sync":true}""";

    // Answers like the firmware, over either transport.
    sealed class Device : HttpMessageHandler, IUsb
    {
        public string Port => "COM3";
        public string Status = Capable, Reply = "{}";
        public bool SilentPlugin, SilentStatus, Refuses, TelemetryFails;
        public int Abandoned;
        public Action<int>? Wire; // Gets the body length of each message that Begin writes.
        public Func<long> Clock = () => 0;
        public readonly List<(Op Type, string Data, long At)> Calls = [];
        public string[] Messages => [.. Calls.Where(x => x.Type == Op.Plugin).Select(x => x.Data)];
        public int Count(Op type) => Calls.Count(x => x.Type == type);

        public byte[] Request(Op type, byte[] data, CancellationToken ct)
        {
            Calls.Add((type, "", Clock()));
            if (type == Op.Telemetry && TelemetryFails) throw new TimeoutException();
            return Encoding.UTF8.GetBytes(type == Op.StatusRequest ? Status : Reply);
        }
        public void Post(Op type, byte[] data) => Calls.Add((type, "", Clock()));
        public Task<byte[]> Begin(Op type, byte[] data)
        {
            Calls.Add((type, Encoding.UTF8.GetString(data), Clock()));
            Wire?.Invoke(data.Length);
            if (type == Op.Plugin ? SilentPlugin : SilentStatus) return new TaskCompletionSource<byte[]>().Task;
            return type == Op.Plugin && Refuses ? Task.FromException<byte[]>(Transport.Rejection(type, "invalid plugin"))
                : Task.FromResult(Encoding.UTF8.GetBytes(type == Op.StatusRequest ? Status : "{}"));
        }
        public void Abandon() => Abandoned++;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) => TelemetryFails
            ? Task.FromException<HttpResponseMessage>(new HttpRequestException("offline"))
            : Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Request(Op.Telemetry, [], ct)) });
        public Task<byte[]> Exchange(string host, byte[] request, CancellationToken ct)
        {
            string text = Encoding.UTF8.GetString(request);
            return text.StartsWith("GET /status ") ? Begin(Op.StatusRequest, [])
                : Begin(Op.Plugin, request[(text.IndexOf("\r\n\r\n") + 4)..]);
        }
    }

    sealed class Rig : IDisposable
    {
        public long Now = 1000;
        public int Opens;
        public readonly Device Device = new();
        public readonly List<string> Log = [];
        public readonly PluginFeed Feed = new(15, () => { }, () => []);
        public readonly Transport Link;
        public readonly PluginDelivery Delivery;

        public Rig(string mode)
        {
            var settings = new Settings { Connection = { Mode = mode }, Security = { TelemetryToken = "secret" } };
            Link = new(settings, _ => { }, Device, _ => { Opens++; return Device; }, () => Now, Device.Exchange);
            Delivery = new(Feed, Link, () => Now, Log.Add);
        }

        public async Task Second()
        {
            try { Delivery.Accepted(await Link.Send(Op.Telemetry, [], default)); }
            catch (Exception) { Delivery.Failed(); }
            for (int left = 980; left > 0; left -= 50)
            {
                // Wi-Fi replies come from another thread.
                if (Delivery.Pump(left) == 50 && Link.Route.StartsWith("Wi-Fi")) await Task.Delay(1);
                Now += 50;
            }
        }
        public async Task Seconds(int count) { for (int i = 0; i < count; i++) await Second(); }
        public void Dispose() => Link.Dispose();
    }

    [Theory]
    [InlineData("usb_only")]
    [InlineData("wifi_only")]
    public async Task SendsChangesRefreshesAndClearsOnce(string mode)
    {
        using var rig = new Rig(mode);
        await rig.Seconds(5);
        Assert.Equal([Op.Telemetry, Op.StatusRequest, Op.Plugin], rig.Device.Calls.Take(3).Select(x => x.Type));
        Assert.Equal("""{"version":2,"page":null,"alert":null}""", Assert.Single(rig.Device.Messages));
        Assert.Equal(new PluginLimits(91, 92, 93, 80), rig.Link.Features!.Limits);
        rig.Feed.Show(new([], [Alert("a", detail: "old")]), ["a"]);
        rig.Feed.Show(new([Page("a")], [Alert("a", detail: "new")]), ["a"]);
        await rig.Seconds(2);
        Assert.Equal(2, rig.Device.Messages.Length);
        Assert.Contains("new", rig.Device.Messages[^1]);
        rig.Feed.Show(new([Page("a")], []), ["a"]);
        await rig.Second();
        Assert.EndsWith("\"alert\":null}", rig.Device.Messages[^1]);
        await rig.Seconds(29);
        Assert.Equal(3, rig.Device.Messages.Length);
        await rig.Seconds(2);
        Assert.Equal(4, rig.Device.Messages.Length);
        Assert.Equal(2, rig.Device.Count(Op.StatusRequest));
        Assert.Empty(rig.Log);
    }

    [Theory]
    [InlineData("usb_only", """{"device":"CYD","protocol":2,"capabilities":["audio_spectrum"]}""")]
    [InlineData("wifi_only", """{"device":"CYD","protocol":2}""")]
    [InlineData("wifi_only", "not json")]
    public async Task OldFirmwareGetsNoPluginMessages(string mode, string status)
    {
        using var rig = new Rig(mode);
        // The flag alone does not mean support.
        (rig.Device.Status, rig.Device.Reply) = (status, Sync);
        rig.Feed.Show(new([Page("a")], [Alert("a")]), ["a"]);
        await rig.Seconds(70);
        Assert.Empty(rig.Device.Messages);
        Assert.Equal(1, rig.Device.Count(Op.StatusRequest));
    }

    [Theory]
    [InlineData("usb_only")]
    [InlineData("wifi_only")]
    public async Task ResendsAfterReconnectAndOnRequest(string mode)
    {
        using var rig = new Rig(mode);
        await rig.Seconds(3);
        Assert.Single(rig.Device.Messages);
        rig.Device.Reply = Sync;
        await rig.Second();
        rig.Device.Reply = "{}";
        await rig.Seconds(3);
        Assert.Equal(2, rig.Device.Messages.Length);

        rig.Device.TelemetryFails = true;
        await rig.Seconds(4);
        Assert.Equal(2, rig.Device.Messages.Length);
        rig.Device.TelemetryFails = false;
        rig.Device.Calls.Clear();
        // The port is probed again only after a pause.
        for (int i = 0; i < 8 && rig.Device.Messages.Length == 0; i++) await rig.Second();
        Assert.Equal([Op.Telemetry, Op.StatusRequest, Op.Plugin], rig.Device.Calls.Take(3).Select(x => x.Type));
        if (mode == "usb_only") Assert.Equal(2, rig.Opens);
    }

    [Fact]
    public async Task EveryTransportIsAskedAnew()
    {
        using var rig = new Rig("usb_preferred");
        await rig.Seconds(2);
        rig.Device.TelemetryFails = true;
        await rig.Seconds(3);
        rig.Device.Calls.Clear();
        (rig.Device.TelemetryFails, rig.Device.Status) = (false, "{}");
        await rig.Seconds(2);
        Assert.StartsWith("Wi-Fi", rig.Link.Route);
        Assert.Equal(1, rig.Device.Count(Op.StatusRequest));
        Assert.Empty(rig.Device.Messages);
    }

    [Theory]
    [InlineData("usb_only")]
    [InlineData("wifi_only")]
    public async Task MissingRepliesReleaseTheOperation(string mode)
    {
        using var rig = new Rig(mode);
        rig.Device.SilentStatus = true;
        await rig.Seconds(29);
        Assert.Equal(1, rig.Device.Count(Op.StatusRequest));
        await rig.Seconds(3);
        Assert.Equal(2, rig.Device.Count(Op.StatusRequest));
        Assert.Empty(rig.Device.Messages);
        (rig.Device.SilentStatus, rig.Device.SilentPlugin) = (false, true);
        await rig.Seconds(40);
        // One at a time: each waits for its deadline and for the next telemetry.
        var sent = rig.Device.Calls.Where(x => x.Type == Op.Plugin).Select(x => x.Data).ToArray();
        Assert.Single(sent.Distinct());
        Assert.InRange(rig.Device.Messages.Length, 5, 21);
        int connection = rig.Link.Connection;
        rig.Feed.Show(new([Page("a")], []), ["a"]);
        rig.Device.SilentPlugin = false;
        await rig.Seconds(4);
        Assert.Contains("\"id\":\"a\"", rig.Device.Messages[^1]);
        Assert.Equal(connection, rig.Link.Connection);
        Assert.Equal(mode == "usb_only" ? 1 : 0, rig.Opens);
        Assert.Equal(76, rig.Device.Count(Op.Telemetry));
    }

    [Fact]
    public async Task RefusedMessageIsNotRepeatedUntilTheRefresh()
    {
        using var rig = new Rig("usb_only");
        rig.Device.Refuses = true;
        await rig.Seconds(25);
        Assert.Single(rig.Device.Messages);
        await rig.Seconds(8);
        Assert.Equal(2, rig.Device.Messages.Length);
    }

    [Fact]
    public async Task ChangedDisplaySettingsAreReadAgain()
    {
        using var rig = new Rig("usb_only");
        await rig.Seconds(2);
        rig.Device.Status = Capable.Replace("91", "50");
        await rig.Link.Send(Op.Display, [], default);
        Assert.Null(rig.Link.Features!.Limits);
        await rig.Second();
        Assert.Equal(50, rig.Link.Features!.Limits!.CpuPercent);
    }

    [Fact]
    public async Task NothingStartsWithoutRoomOrBeforeTelemetry()
    {
        using var rig = new Rig("usb_only");
        rig.Delivery.Pump(900);
        Assert.Empty(rig.Device.Calls);
        rig.Delivery.Accepted(await rig.Link.Send(Op.Telemetry, [], default));
        rig.Delivery.Pump(2);
        Assert.Equal(0, rig.Device.Count(Op.StatusRequest));
        rig.Delivery.Pump(3);
        Assert.Equal(1, rig.Device.Count(Op.StatusRequest));
    }

    static PluginPage Long(int text) =>
        new("a", "T", JsonSerializer.SerializeToElement(new[] { new { type = "text", text = new string('x', text) } }));

    [Theory]
    [InlineData(1000, 15)]
    [InlineData(3950, 45)]
    public async Task MessageNeedsOnlyItsOwnTimeOnTheWire(int text, int room)
    {
        using var rig = new Rig("usb_only");
        await rig.Seconds(2);
        rig.Device.Calls.Clear();
        rig.Feed.Show(new([Long(text)], []), ["a"]);
        rig.Delivery.Pump(room - 1);
        Assert.Empty(rig.Device.Calls);
        rig.Delivery.Pump(room);
        Assert.Single(rig.Device.Messages);
    }

    // Spectrum frames every 50 ms, a system that wakes up late and writes that take their real time.
    static async Task<(long[] Writes, long[] Messages)> WithSpectrum(int text, params int[] late)
    {
        using var rig = new Rig("usb_only");
        await rig.Seconds(2);
        rig.Device.Calls.Clear();
        rig.Device.Clock = () => rig.Now;
        rig.Device.Wire = body => rig.Now += ((16 + body) * 10_000 + 921_599) / 921_600;
        int pauses = 0;
        var pacer = new Pacer(() => rig.Now, (ms, _) =>
        {
            rig.Now += ms + late[pauses++ % late.Length];
            return Task.CompletedTask;
        });
        long shown = 0;
        for (int second = 0; second < 6; second++)
        {
            if (second == 1 && text > 0)
            {
                rig.Feed.Show(new([Long(text)], []), ["a"]);
                shown = rig.Now;
            }
            rig.Delivery.Accepted(await rig.Link.Send(Op.Telemetry, [], default));
            await pacer.Next(() => { rig.Device.Post(Op.Spectrum, []); return true; }, default, null, rig.Delivery.Pump);
        }
        return ([.. rig.Device.Calls.Where(x => x.Type is Op.Telemetry or Op.Spectrum).Select(x => x.At)],
            [.. rig.Device.Calls.Where(x => x.Type == Op.Plugin).Select(x => x.At - shown)]);
    }

    [Fact]
    public async Task MessagesFitBetweenSpectrumFramesWithoutMovingThem()
    {
        var small = await WithSpectrum(1000, 12);
        Assert.InRange(Assert.Single(small.Messages), 0, 100);
        Assert.Equal((await WithSpectrum(0, 12)).Writes, small.Writes);
        // A full message waits for a frame that went out nearly on time.
        var large = await WithSpectrum(3950, 12, 3, 8);
        Assert.Single(large.Messages);
        Assert.Equal((await WithSpectrum(0, 12, 3, 8)).Writes, large.Writes);
    }

    [Theory]
    [InlineData("usb_only")]
    [InlineData("wifi_only")]
    public async Task LimitsChangedOnTheDisplayAreReadWithinHalfAMinute(string mode)
    {
        using var rig = new Rig(mode);
        await rig.Seconds(3);
        rig.Device.Status = Capable.Replace("91", "50");
        await rig.Seconds(31);
        Assert.Equal(50, rig.Link.Features!.Limits!.CpuPercent);
        await rig.Seconds(60);
        Assert.InRange(rig.Device.Count(Op.StatusRequest), 3, 4);
        // A display that ignores the question keeps its plugin messages.
        rig.Device.SilentStatus = true;
        await rig.Seconds(32);
        rig.Feed.Show(new([Page("a")], []), ["a"]);
        await rig.Seconds(3);
        Assert.Contains("\"id\":\"a\"", rig.Device.Messages[^1]);
        Assert.Equal(129, rig.Device.Count(Op.Telemetry));
    }

    // The whole sender loop in simulated time.
    static async Task<Device> Loop(Device device, string mode, bool spectrum,
        PluginService? plugins, List<string>? log = null)
    {
        long now = 0;
        device.Clock = () => now;
        var settings = new Settings { Connection = { Mode = mode }, Sensors = { LhmEnabled = false }, Security = { TelemetryToken = "secret" } };
        using var stop = new CancellationTokenSource();
        bool first = true;
        var sender = new Sender(settings, _ => { }, text => { lock (settings) log?.Add(text); }, () => null)
        {
            Player = _ => Task.FromResult(new Track(new Song("T", "A", State: spectrum ? "playing" : "paused"))),
            Connect = command => new Transport(settings, command, device, _ => device, pluginWifi: device.Exchange),
            Levels = _ => new byte[32],
            Plugins = plugins,
            Pace = new(() => now, async (ms, ct) =>
            {
                now += ms;
                await Task.Delay(first ? 200 : 1, ct); // The player and the plugins start on other threads.
                first = false;
                if (now >= 12_000) stop.Cancel();
            })
        };
        await sender.Run(stop.Token).WaitAsync(TimeSpan.FromSeconds(60));
        return device;
    }

    [Theory]
    [InlineData("usb_only", true, "none")]
    [InlineData("usb_only", true, "silent")]
    [InlineData("usb_only", true, "refused")]
    [InlineData("usb_only", false, "silent status")]
    [InlineData("wifi_only", false, "silent")]
    [InlineData("wifi_only", false, "silent status")]
    public async Task PluginFaultsLeaveTelemetryAndSpectrumOnTime(string mode, bool spectrum, string fault)
    {
        var device = new Device
        {
            SilentPlugin = fault == "silent", SilentStatus = fault == "silent status", Refuses = fault == "refused"
        };
        var log = new List<string>();
        var plugins = new PluginService("unused");
        plugins.Feed.Show(new([Page("a"), Page("b")], [Alert("b")]), ["a", "b"]);
        await Loop(device, mode, spectrum, plugins, log);
        var telemetry = device.Calls.Where(x => x.Type == Op.Telemetry).Select(x => x.At).ToArray();
        Assert.Equal(Enumerable.Range(0, telemetry.Length).Select(i => i * 1000L), telemetry);
        Assert.InRange(telemetry.Length, 12, 13);
        var frames = device.Calls.Where(x => x.Type == Op.Spectrum).Select(x => x.At).ToArray();
        if (spectrum) Assert.InRange(frames.Length, 200, 245);
        Assert.All(frames.Zip(frames.Skip(1)), x => Assert.Equal(50, x.Second - x.First));
        Assert.Equal(fault != "silent status", device.Messages.Length > 0);
        Assert.DoesNotContain(log, x => x.StartsWith("Plugins: "));
        Assert.DoesNotContain(log, x => x.StartsWith("Device: "));
    }

    [Fact]
    public async Task RestartedSenderKeepsTheAlertAndItsId()
    {
        var plugins = new PluginService("unused");
        plugins.Feed.Show(new([], [Alert("a")]), ["a"]);
        var first = await Loop(new(), "usb_only", false, plugins);
        var second = await Loop(new(), "usb_only", false, plugins);
        Assert.Contains("\"id\":\"", first.Messages[0]);
        Assert.Equal(first.Messages[0], second.Messages[0]);
    }

    [Fact]
    public async Task LoopWithoutPluginsSendsNothingNew()
    {
        var device = await Loop(new(), "usb_only", false, null);
        Assert.All(device.Calls, x => Assert.Equal(Op.Telemetry, x.Type));
    }

    // Bytes on the wire below the real USB code.
    sealed class Serial : ISerial
    {
        public readonly Queue<byte> Input = [];
        public readonly List<Frame> Sent = [];
        public Action<Frame>? OnWrite;
        public string Name => "COM3";
        public int Waiting => Input.Count;
        public int Read(byte[] buffer, int count)
        {
            if (Input.Count == 0) { Thread.Sleep(5); throw new TimeoutException(); }
            int n = 0;
            while (n < count && Input.TryDequeue(out byte b)) buffer[n++] = b;
            return n;
        }
        public void Write(byte[] data)
        {
            Sent.Add(Frame.Take([.. data])!);
            OnWrite?.Invoke(Sent[^1]);
        }
        public void Answer(Op type, ushort sequence, string body = "", bool damaged = false)
        {
            var bytes = new Frame(type, sequence, Encoding.UTF8.GetBytes(body)).Encode();
            if (damaged) bytes[^1]++;
            foreach (byte b in bytes) Input.Enqueue(b);
        }
        public void Dispose() { }
    }

    [Fact]
    public async Task UsbKeepsRepliesApart()
    {
        var serial = new Serial();
        var commands = new List<string>();
        var usb = new Usb(serial, commands.Add);
        var plugin = usb.Begin(Op.Plugin, "{}"u8.ToArray());
        ushort sequence = Assert.Single(serial.Sent).Sequence;
        Assert.Equal(13, (int)serial.Sent[0].Type);
        Assert.NotEqual(0, sequence);
        usb.Poll();
        Assert.False(plugin.IsCompleted);
        // Telemetry reads the plugin reply and a command on its way to its own.
        serial.OnWrite = frame =>
        {
            serial.Answer(Op.Media, 0, "next");
            serial.Answer(Op.Ack, sequence, "plugin");
            serial.Answer(Op.Ack, frame.Sequence, "telemetry");
        };
        Assert.Equal("telemetry"u8.ToArray(), usb.Request(Op.Telemetry, [], default));
        Assert.Equal("plugin"u8.ToArray(), await plugin);
        Assert.Equal(["next"], commands);

        serial.OnWrite = null;
        plugin = usb.Begin(Op.Plugin, []);
        ushort late = serial.Sent[^1].Sequence;
        usb.Abandon();
        // A late reply satisfies neither the next message nor telemetry.
        var next = usb.Begin(Op.Plugin, []);
        serial.Answer(Op.Ack, late);
        serial.Answer(Op.Media, 0, "pause");
        usb.Poll();
        Assert.False(plugin.IsCompleted || next.IsCompleted);
        Assert.Equal(["next", "pause"], commands);
        serial.OnWrite = frame => { serial.Answer(Op.Ack, late, "late"); serial.Answer(Op.Ack, frame.Sequence, "own"); };
        Assert.Equal("own"u8.ToArray(), usb.Request(Op.Telemetry, [], default));

        serial.OnWrite = null;
        serial.Answer(Op.Nack, serial.Sent[^2].Sequence, "invalid plugin");
        usb.Poll();
        await Assert.ThrowsAsync<InvalidDataException>(() => next);

        _ = usb.Begin(Op.StatusRequest, []);
        ushort damaged = serial.Sent[^1].Sequence;
        serial.OnWrite = frame => { serial.Answer(Op.Status, damaged, "x", true); serial.Answer(Op.Ack, frame.Sequence, "own"); };
        Assert.Equal("own"u8.ToArray(), usb.Request(Op.Telemetry, [], default));
    }

    static async Task<(string Request, byte[]? Reply, Exception? Error)> Serve(byte[] request, string reply, int timeout = 5000)
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        using var limit = new CancellationTokenSource(timeout);
        var call = PluginWifi.Exchange("127.0.0.1", ((IPEndPoint)listener.LocalEndpoint).Port, request, limit.Token);
        using var client = await listener.AcceptTcpClientAsync();
        var stream = client.GetStream();
        var buffer = new byte[request.Length];
        await stream.ReadExactlyAsync(buffer);
        // The connection stays open, as the display waits for the app to hang up.
        await stream.WriteAsync(Encoding.ASCII.GetBytes(reply));
        try { return (Encoding.UTF8.GetString(buffer), await call, null); }
        catch (Exception ex) { return (Encoding.UTF8.GetString(buffer), null, ex); }
    }

    [Fact]
    public async Task WifiRequestMatchesTheContract()
    {
        var body = Encoding.UTF8.GetBytes("""{"version":2,"page":null,"alert":null}""");
        var request = PluginWifi.Request("192.168.1.5", Op.Plugin, body, "secret");
        var (text, reply, _) = await Serve(request, "HTTP/1.1 200 OK\r\ncontent-length: 2\r\n\r\n{}");
        Assert.Equal("{}"u8.ToArray(), reply);
        Assert.StartsWith("POST /api/v2/plugin HTTP/1.1\r\nHost: 192.168.1.5\r\n", text);
        Assert.Contains("\r\nAuthorization: Bearer secret\r\n", text);
        Assert.Contains("\r\nContent-Type: application/json\r\n", text);
        Assert.EndsWith("\r\nContent-Length: 38\r\n\r\n" + Encoding.UTF8.GetString(body), text);
        Assert.DoesNotContain("secret", Encoding.UTF8.GetString(PluginWifi.Request("h", Op.StatusRequest, [], "secret")));

        Assert.IsType<InvalidDataException>((await Serve(request, "HTTP/1.1 400 Bad Request\r\nContent-Length: 0\r\n\r\n")).Error);
        Assert.IsAssignableFrom<OperationCanceledException>((await Serve(request, "HTTP/1.1 200 OK\r\nContent-Length: 9\r\n\r\n{", 300)).Error);
    }
}
