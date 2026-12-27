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
                Assert.Equal(data.Length == CoverArt.PixelBytes ? "image/x-rgb565" : "image/jpeg", req.Content.Headers.ContentType!.MediaType);
                Assert.Equal("cover", Assert.Single(req.Headers.GetValues("X-Artwork-ID")));
                if (data.Length != CoverArt.PixelBytes) Assert.Equal(new byte[] { 255, 216, 0, 255, 217 }, data);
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
        await link.Send(Op.Artwork, new byte[CoverArt.PixelBytes], default, "cover");
        Assert.Equal(["GET /status", "PUT /api/v2/display/config", "POST /api/v2/telemetry",
            "POST /api/v2/media/artwork", "POST /api/v2/media/artwork"], stub.Calls);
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

    sealed class MusicBoard : IUsb
    {
        public string Port => "COM3";
        public string Capabilities = "\"display_config\",\"audio_spectrum\"";
        public bool TelemetryFails, StatusFails, PostFails, Restarted, Closed;
        public readonly List<Op> Calls = [];
        public readonly List<byte[]> Posted = [];
        public byte[] Request(Op type, byte[] data, CancellationToken ct)
        {
            Calls.Add(type);
            if (Restarted) throw Transport.Rejection(type, "unauthorized");
            if (type == Op.Telemetry && TelemetryFails || type == Op.StatusRequest && StatusFails) throw new TimeoutException();
            return type == Op.StatusRequest
                ? System.Text.Encoding.UTF8.GetBytes($$"""{"device":"CYD","protocol":2,"capabilities":[{{Capabilities}}]}""") : [];
        }
        public void Post(Op type, byte[] data)
        {
            Assert.Equal(Op.Spectrum, type);
            if (PostFails) throw new IOException("The port is closed.");
            Posted.Add(data);
        }
        public void Dispose() => Closed = true;
    }
    static Settings Mode(string mode)
    {
        var s = new Settings();
        s.Connection.Mode = mode;
        s.Security.TelemetryToken = "test";
        return s;
    }
    static readonly byte[] levels = new byte[32];

    [Fact]
    public async Task SpectrumIsPostedOnlyInAnOpenSessionThatListsIt()
    {
        var board = new MusicBoard();
        using var link = new Transport(Mode("usb_only"), _ => { }, factory: _ => board);
        link.SendSpectrum(levels, default);
        Assert.Empty(board.Calls);
        await link.Send(Op.Telemetry, [], default);
        for (int i = 0; i < 3; i++) link.SendSpectrum(levels, default);
        Assert.Equal([Op.Telemetry, Op.StatusRequest], board.Calls);
        Assert.Equal(3, board.Posted.Count);
        Assert.Equal(12, new Frame(Op.Spectrum, 0, levels).Encode()[5]);
    }

    [Theory]
    [InlineData("\"display_config\",\"serial_transport\"")]
    [InlineData("")]
    [InlineData("12")]
    public async Task OldFirmwareNeverGetsTheSpectrumFrame(string capabilities)
    {
        var board = new MusicBoard { Capabilities = capabilities };
        using var link = new Transport(Mode("usb_only"), _ => { }, factory: _ => board);
        for (int i = 0; i < 3; i++)
        {
            await link.Send(Op.Telemetry, [], default);
            Assert.False(link.SupportsSpectrum(default));
            link.SendSpectrum(levels, default);
        }
        Assert.Empty(board.Posted);
        Assert.Single(board.Calls, Op.StatusRequest);
    }

    [Theory]
    [InlineData("wifi_only")]
    [InlineData("usb_preferred")]
    public async Task SpectrumNeverUsesWifi(string mode)
    {
        var http = new Http();
        using var link = new Transport(Mode(mode), _ => { }, http, _ => throw new IOException("CYD not found."));
        await link.Send(Op.Telemetry, [], default);
        Assert.StartsWith("Wi-Fi", link.Route);
        Assert.False(link.SupportsSpectrum(default));
        link.SendSpectrum(levels, default);
        Assert.Equal("POST /api/v2/telemetry Bearer test", Assert.Single(http.Calls));
    }

    [Fact]
    public async Task ReopenedSessionReadsTheCapabilityAgain()
    {
        var boards = new List<MusicBoard>();
        using var link = new Transport(Mode("usb_only"), _ => { }, factory: _ =>
        {
            // The second session finds firmware without the spectrum, the third one has it again.
            boards.Add(new() { Capabilities = boards.Count == 1 ? "" : "\"audio_spectrum\"" });
            return boards[^1];
        });
        for (int i = 0; i < 3; i++)
        {
            await link.Send(Op.Telemetry, [], default);
            link.SendSpectrum(levels, default);
            boards[^1].Restarted = true;
            await Assert.ThrowsAsync<DeviceSessionLostException>(() => link.Send(Op.Telemetry, [], default));
            link.SendSpectrum(levels, default);
        }
        Assert.Equal([1, 0, 1], boards.Select(x => x.Posted.Count));
        Assert.All(boards, x => Assert.Single(x.Calls, Op.StatusRequest));
    }

    [Fact]
    public async Task FailedCapabilityReadLeavesTelemetryAndItsRetriesAlone()
    {
        var http = new Http();
        var board = new MusicBoard { StatusFails = true };
        using var link = new Transport(Mode("usb_preferred"), _ => { }, http, _ => board);
        await link.Send(Op.Telemetry, [], default);
        board.TelemetryFails = true;
        for (int i = 0; i < 2; i++)
        {
            await Assert.ThrowsAsync<TimeoutException>(() => link.Send(Op.Telemetry, [], default));
            Assert.False(link.SupportsSpectrum(default));
        }
        Assert.Single(board.Calls, Op.StatusRequest);
        Assert.False(board.Closed);
        Assert.Empty(http.Calls);
        await link.Send(Op.Telemetry, [], default);
        Assert.True(board.Closed);
        Assert.Single(http.Calls);
    }

    [Fact]
    public async Task LaterStatusReplyRecoversTheSpectrum()
    {
        var board = new MusicBoard { StatusFails = true };
        using var link = new Transport(Mode("usb_only"), _ => { }, factory: _ => board);
        await link.Send(Op.Telemetry, [], default);
        Assert.False(link.SupportsSpectrum(default));
        board.StatusFails = false;
        await link.Status(default);
        Assert.True(link.SupportsSpectrum(default));
        Assert.Equal(2, board.Calls.Count(x => x == Op.StatusRequest));
    }

    [Theory]
    [InlineData("usb_only")]
    [InlineData("usb_preferred")]
    public async Task FailedSpectrumWriteClosesTheSessionQuietly(string mode)
    {
        var http = new Http();
        var boards = new List<MusicBoard>();
        using var link = new Transport(Mode(mode), _ => { }, http, _ => { boards.Add(new()); return boards[^1]; });
        await link.Send(Op.Telemetry, [], default);
        boards[0].PostFails = true;
        link.SendSpectrum(levels, default);
        Assert.True(boards[0].Closed);
        link.SendSpectrum(levels, default);
        Assert.Single(boards);
        Assert.Empty(http.Calls);
        await link.Send(Op.Telemetry, [], default);
        // As after any USB error, usb_preferred uses Wi-Fi for 5 s before it opens the port again.
        Assert.Equal(mode == "usb_only" ? 2 : 1, boards.Count);
        Assert.Equal(mode == "usb_only" ? 0 : 1, http.Calls.Count);
    }

    [Fact]
    public void OnlyLostSessionsCloseThePort()
    {
        Assert.IsType<DeviceSessionLostException>(Transport.Rejection(Op.Telemetry, "unauthorized"));
        Assert.IsType<InvalidDataException>(Transport.Rejection(Op.Artwork, "invalid artwork"));
        Assert.Contains("unauthorized", Transport.Rejection(Op.Hello, "unauthorized").Message);
    }

    [Fact]
    public async Task FailedCapabilityReadIsRepeatedAfterThirtySeconds()
    {
        long now = 1000;
        var board = new MusicBoard { StatusFails = true };
        using var link = new Transport(Mode("usb_only"), _ => { }, factory: _ => board, time: () => now);
        int Reads() => board.Calls.Count(x => x == Op.StatusRequest);
        await link.Send(Op.Telemetry, [], default);
        link.SendSpectrum(levels, default);
        board.StatusFails = false;
        now += 29999;
        link.SendSpectrum(levels, default);
        Assert.Equal(1, Reads());
        Assert.Empty(board.Posted);
        now++;
        link.SendSpectrum(levels, default);
        link.SendSpectrum(levels, default);
        Assert.Equal(2, Reads());
        Assert.Equal(2, board.Posted.Count);
        // An answer without the capability is final for the session.
        board.Restarted = true;
        await Assert.ThrowsAsync<DeviceSessionLostException>(() => link.Send(Op.Telemetry, [], default));
        (board.Restarted, board.Capabilities) = (false, "");
        for (int i = 0; i < 3; i++, now += 60000)
        {
            await link.Send(Op.Telemetry, [], default);
            link.SendSpectrum(levels, default);
        }
        Assert.Equal(3, Reads());
        Assert.Equal(2, board.Posted.Count);
    }

    [Fact]
    public async Task ReopenedSessionDoesNotWaitWithTheCapabilityRead()
    {
        var board = new MusicBoard { StatusFails = true };
        using var link = new Transport(Mode("usb_only"), _ => { }, factory: _ => board, time: () => 1000);
        await link.Send(Op.Telemetry, [], default);
        Assert.False(link.SupportsSpectrum(default));
        board.Restarted = true;
        await Assert.ThrowsAsync<DeviceSessionLostException>(() => link.Send(Op.Telemetry, [], default));
        board.Restarted = board.StatusFails = false;
        await link.Send(Op.Telemetry, [], default);
        Assert.True(link.SupportsSpectrum(default));
    }

    // Takes seconds to answer, tries twice like the real port and then gives up.
    sealed class SlowBoard(Action<int> wait, List<byte[]> sent) : IUsb
    {
        public string Port => "COM3";
        public byte[] Request(Op type, byte[] data, CancellationToken ct) => Request(type, () => data, ct);
        public byte[] Request(Op type, Func<byte[]> data, CancellationToken ct)
        {
            for (int i = 0; i < 2; i++) { sent.Add(data()); wait(1500); }
            throw new IOException("The device does not exist.");
        }
        public void Dispose() { }
    }

    sealed class Bodies(List<byte[]> sent) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
        {
            sent.Add(await req.Content!.ReadAsByteArrayAsync(ct));
            return new(HttpStatusCode.OK);
        }
    }

    [Theory]
    [InlineData(true, new long[] { 3500, 5000, 6500 })]
    [InlineData(false, new long[] { 3500 })]
    public async Task DataIsBuiltRightBeforeEachWrite(bool opens, long[] expected)
    {
        long now = 0;
        List<byte[]> sent = [];
        using var link = new Transport(Mode("usb_preferred"), _ => { }, new Bodies(sent), _ =>
        {
            now += 3500;
            return opens ? new SlowBoard(ms => now += ms, sent) : throw new IOException("USB Hello timed out.");
        }, () => now);
        await link.Send(Op.Telemetry, () => BitConverter.GetBytes(now), default);
        Assert.Equal(expected, sent.Select(x => BitConverter.ToInt64(x)));
    }

    [Theory]
    [InlineData("usb_only")]
    [InlineData("usb_preferred")]
    public async Task AbortedRequestClosesThePortButCancellationDoesNot(string mode)
    {
        var board = new AbortedBoard();
        using var link = new Transport(Mode(mode), _ => { }, new Http(), _ => board);
        using var stop = new CancellationTokenSource();
        board.Before = stop.Cancel;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => link.Send(Op.Telemetry, [], stop.Token));
        Assert.False(board.Closed);
        board.Before = () => { };
        if (mode == "usb_only") await Assert.ThrowsAnyAsync<OperationCanceledException>(() => link.Send(Op.Telemetry, [], default));
        else await link.Send(Op.Telemetry, [], default);
        Assert.True(board.Closed);
    }

    sealed class AbortedBoard : IUsb
    {
        public string Port => "COM3";
        public Action Before = () => { };
        public bool Closed;
        public byte[] Request(Op type, byte[] data, CancellationToken ct) { Before(); throw new OperationCanceledException(); }
        public void Dispose() => Closed = true;
    }
}
