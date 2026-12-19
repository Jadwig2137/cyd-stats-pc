using System.Net;
namespace CydStats.Tests;

public class TransportTests
{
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
}
