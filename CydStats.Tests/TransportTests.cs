using System.Net;
namespace CydStats.Tests;

public class TransportTests
{
    sealed class ConnectedBoard : IUsb
    {
        public string Port => "COM3";
        public List<Op> Calls = [];
        public byte[] Request(Op type, byte[] data, CancellationToken ct)
        {
            Calls.Add(type);
            return type == Op.StatusRequest ? """{"device":"CYD","protocol":2}"""u8.ToArray() : [];
        }
        public void Dispose() { }
    }

    [Fact]
    public async Task DiagnosticsAndDisplayWritesReuseTheStreamingPort()
    {
        var board = new ConnectedBoard();
        var s = new Settings();
        s.Connection.Mode = "usb_only";
        int opens = 0;
        using var transport = new Transport(s, _ => { }, factory: _ => { opens++; return board; });
        var requests = new DeviceRequests();
        await transport.Send(Op.Telemetry, [], default);
        var status = requests.Submit(null, default);
        var write = requests.Submit(new Display(), default);
        await requests.Process(transport, default);
        Assert.Equal("CYD", (string?)(await status)["device"]);
        await requests.Process(transport, default);
        await write;
        await transport.Send(Op.Telemetry, [], default);
        Assert.Equal(1, opens);
        Assert.Equal([Op.Telemetry, Op.StatusRequest, Op.Display, Op.Telemetry], board.Calls);
        var pending = requests.Submit(null, default);
        requests.Stop();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
    }

    sealed class FirmwareStub : HttpMessageHandler
    {
        public readonly List<string> Calls = [];
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
        {
            string path = req.RequestUri!.AbsolutePath;
            Calls.Add($"{req.Method} {path}");
            if (path == "/status")
            {
                Assert.Null(req.Headers.Authorization);
                return new(HttpStatusCode.OK) { Content = new StringContent("""
                    {"device":"CYD","protocol":2,"display":{"theme":"monochrome","trend_seconds":300}}
                    """) };
            }
            Assert.Equal("Bearer example", req.Headers.Authorization!.ToString());
            var data = await req.Content!.ReadAsByteArrayAsync(ct);
            if (path.EndsWith("artwork"))
            {
                Assert.Equal("image/jpeg", req.Content.Headers.ContentType!.MediaType);
                Assert.Equal("cover", Assert.Single(req.Headers.GetValues("X-Artwork-ID")));
                Assert.Equal(new byte[] { 255, 216, 0, 255, 217 }, data);
            }
            else
            {
                var json = System.Text.Json.Nodes.JsonNode.Parse(data)!;
                Assert.Equal(2, (int)json["version"]!);
                if (path.EndsWith("config")) Assert.Equal("monochrome", (string?)json["theme"]);
                else Assert.NotNull(json["system"]);
            }
            return new(HttpStatusCode.OK);
        }
    }

    [Fact]
    public async Task WifiUsesCurrentFirmwareMethodsAndBinaryArtwork()
    {
        var stub = new FirmwareStub();
        var s = new Settings();
        s.Security.TelemetryToken = "example";
        using var link = new Transport(s, _ => { }, stub);
        var status = await link.Status(default);
        var display = Wire.Parse<Display>(status["display"]!.ToJsonString());
        Assert.Equal(300, display.TrendSeconds);
        await link.Send(Op.Display, display.Payload(), default);
        var sample = new Sample(new(50, null, 25, 100, 400, 0, 0, 0, 0), new());
        await link.Send(Op.Telemetry, Sender.Payload(sample, new(), new(), 1, null), default);
        await link.Send(Op.Artwork, [255,216,0,255,217], default, "cover");
        Assert.Equal(["GET /status", "PUT /api/v2/display/config", "POST /api/v2/telemetry",
            "POST /api/v2/media/artwork"], stub.Calls);
    }

    [Fact]
    public void LittleEndianHeaderAndCrcMatchPython()
    {
        var packet = new Frame(Op.Telemetry, 0x1234, "123456789"u8.ToArray()).Encode();
        Assert.Equal("4359443201033412090000002639F4CB", Convert.ToHexString(packet[..16]));
        List<byte> buffer = [1, 2, 3, ..packet[..18]];
        Assert.Null(Frame.Take(buffer));
        buffer.AddRange(packet[18..]);
        Assert.Equal(0x1234, Frame.Take(buffer)!.Sequence);
        packet[^1]++;
        Assert.Throws<InvalidDataException>(() => Frame.Take([..packet]));
    }

    sealed class Serial : IUsb
    {
        public string Port => "COM3";
        public byte[] Request(Op type, byte[] data, CancellationToken ct) =>
            type == Op.Telemetry ? throw new TimeoutException() : data;
        public void Dispose() { }
    }
    sealed class Http : HttpMessageHandler
    {
        public List<string> Calls = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
        {
            Calls.Add($"{req.Method} {req.RequestUri!.AbsolutePath} {req.Headers.Authorization}");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
        }
    }

    [Theory]
    [InlineData(Op.StatusRequest)]
    [InlineData(Op.Artwork)]
    [InlineData(Op.Display)]
    public async Task OnlyConsecutiveTimeoutsSwitchToWifi(Op success)
    {
        var s = new Settings();
        s.Connection.Mode = "usb_preferred";
        s.Security.TelemetryToken = "test";
        var http = new Http();
        using var link = new Transport(s, _ => { }, http, _ => new Serial());
        Task Timeout() => Assert.ThrowsAsync<TimeoutException>(() => link.Send(Op.Telemetry, [], default));
        await Timeout();
        await Timeout();
        await link.Send(success, [], default);
        await Timeout();
        await Timeout();
        Assert.Empty(http.Calls);
        await link.Send(Op.Telemetry, [], default);
        Assert.Equal("POST /api/v2/telemetry Bearer test", Assert.Single(http.Calls));
    }

    [Fact]
    public async Task UsbOnlyNeverUsesWifi()
    {
        var s = new Settings();
        s.Connection.Mode = "usb_only";
        var http = new Http();
        using var link = new Transport(s, _ => { }, http, _ => new Serial());
        for (int i = 0; i < 4; i++)
            await Assert.ThrowsAsync<TimeoutException>(() => link.Send(Op.Telemetry, [], default));
        Assert.Empty(http.Calls);
    }

    sealed class RebootedBoard : IUsb
    {
        public string Port => "COM3";
        public bool Authenticated = true;
        public byte[] Request(Op type, byte[] data, CancellationToken ct) =>
            Authenticated ? [] : throw Transport.Rejection(type, "unauthorized");
        public void Dispose() { }
    }

    [Theory]
    [InlineData(Op.Telemetry)]
    [InlineData(Op.Artwork)]
    public async Task BoardRestartReopensUsbSession(Op interrupted)
    {
        var s = new Settings();
        s.Connection.Mode = "usb_only";
        var boards = new List<RebootedBoard>();
        using var link = new Transport(s, _ => { }, factory: _ => { boards.Add(new()); return boards[^1]; });
        await link.Send(Op.Telemetry, [], default);
        boards[0].Authenticated = false;
        await Assert.ThrowsAsync<DeviceSessionLostException>(() => link.Send(interrupted, [], default));
        await link.Send(Op.Telemetry, [], default);
        Assert.Equal(2, boards.Count);
    }

    [Fact]
    public async Task LostSessionFallsBackToWifi()
    {
        var s = new Settings();
        s.Connection.Mode = "usb_preferred";
        s.Security.TelemetryToken = "test";
        var http = new Http();
        var board = new RebootedBoard();
        using var link = new Transport(s, _ => { }, http, _ => board);
        await link.Send(Op.Telemetry, [], default);
        board.Authenticated = false;
        await link.Send(Op.Telemetry, [], default);
        Assert.Single(http.Calls);
    }

    [Fact]
    public async Task WrongTokenAfterRestartIsReported()
    {
        var s = new Settings();
        s.Connection.Mode = "usb_only";
        var http = new Http();
        var board = new RebootedBoard { Authenticated = false };
        int opens = 0;
        using var link = new Transport(s, _ => { }, http,
            _ => ++opens == 1 ? board : throw new IOException("CYD rejected Hello: unauthorized"));
        await Assert.ThrowsAsync<DeviceSessionLostException>(() => link.Send(Op.Telemetry, [], default));
        var error = await Assert.ThrowsAsync<IOException>(() => link.Send(Op.Telemetry, [], default));
        Assert.Contains("unauthorized", error.Message);
        Assert.Equal(2, opens);
        Assert.Empty(http.Calls);
    }

    [Fact]
    public void OnlyLostSessionsCloseThePort()
    {
        Assert.IsType<DeviceSessionLostException>(Transport.Rejection(Op.Telemetry, "unauthorized"));
        Assert.IsType<InvalidDataException>(Transport.Rejection(Op.Artwork, "invalid artwork"));
        Assert.Contains("unauthorized", Transport.Rejection(Op.Hello, "unauthorized").Message);
    }
}
