using System.Buffers.Binary;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;

namespace CydStats.Tests;

public class PictureDeliveryTests
{
    static readonly LyricLine[] lines = [new(1, "a", "夜"), new(2, "b", "雨"), new(3, "c"), new(4, "d", "駅")];
    static uint Id(int line) => lines[line].Id!.Value;

    static string Order(int set, params (uint Id, int Kind)[] need) =>
        "{\"ok\":true,\"lyric_pictures\":{\"set\":" + set + ",\"width\":296,\"size\":28,\"height\":52,\"small\":16,\"center\":false,\"need\":["
            + string.Join(",", need.Select(x => $"[{x.Id},{x.Kind}]")) + "]}}";

    // Answers pictures like the firmware, over either transport.
    sealed class Device : HttpMessageHandler, IUsb
    {
        public string Port => "COM3";
        public string Reply = "{}";
        public bool Silent, Refuses;
        public readonly List<byte[]> Pictures = [];
        public readonly List<string> Requests = [];
        public (uint Id, int Kind, int Set)[] Sent => [.. Pictures.Select(x => (BinaryPrimitives.ReadUInt32LittleEndian(x), (int)x[5], (int)x[4]))];

        public byte[] Request(Op type, byte[] data, CancellationToken ct) => Encoding.UTF8.GetBytes(Reply);
        public Task<byte[]> Begin(Op type, byte[] data)
        {
            Assert.Equal(Op.Lyric, type);
            Pictures.Add(data);
            return Silent ? new TaskCompletionSource<byte[]>().Task
                : Refuses ? Task.FromException<byte[]>(Transport.Rejection(type, "invalid lyric")) : Task.FromResult("{}"u8.ToArray());
        }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Encoding.UTF8.GetBytes(Reply)) });
        public Task<byte[]> Exchange(string host, byte[] request, CancellationToken ct)
        {
            int body = request.AsSpan().IndexOf("\r\n\r\n"u8) + 4;
            Requests.Add(Encoding.ASCII.GetString(request, 0, body));
            return Begin(Op.Lyric, Convert.FromBase64String(Encoding.ASCII.GetString(request, body, request.Length - body)));
        }
    }

    sealed class Rig : IDisposable
    {
        public long Now = 1000;
        public int Drawn, Size = 2400;
        public bool DrawingFails;
        public readonly Device Device = new();
        public readonly List<string> Log = [];
        public readonly List<Action> Waiting = [];
        public readonly Transport Link;
        public readonly PictureDelivery Delivery;

        public Rig(string mode = "usb_only", bool slow = false)
        {
            var settings = new Settings { Connection = { Mode = mode }, Security = { TelemetryToken = "secret" } };
            Link = new(settings, _ => { }, Device, _ => Device, () => Now, Device.Exchange);
            Delivery = new(Link, () => Now, Log.Add, slow ? Waiting.Add : job => job(), (id, text, order, kind) =>
            {
                Drawn++;
                if (DrawingFails) throw new InvalidOperationException("secret text");
                var data = new byte[Size];
                BinaryPrimitives.WriteUInt32LittleEndian(data, id);
                (data[4], data[5]) = ((byte)order.Set, (byte)kind);
                return data;
            });
        }
        public async Task Telemetry(IReadOnlyList<LyricLine>? shown = null) =>
            Delivery.Accepted(await Link.Send(Op.Telemetry, [], default), shown ?? lines);
        public async Task<int> Pump(int free = 48)
        {
            int wait = Delivery.Pump(free);
            // Wi-Fi replies come from another thread. A device that stays silent never answers.
            if (Delivery.Pending is { } reply && !Device.Silent) await Task.WhenAny(reply, Task.Delay(5000));
            Now += 50;
            return wait;
        }
        public void Dispose() { Delivery.Dispose(); Link.Dispose(); }
    }

    [Theory]
    [InlineData("usb_only")]
    [InlineData("wifi_only")]
    public async Task SendsOnePictureAtATimeInTheOrderOfTheDisplay(string mode)
    {
        using var rig = new Rig(mode);
        rig.Device.Reply = Order(1, (Id(1), 0), (99, 0), (Id(3), 0), (Id(1), 1));
        await rig.Telemetry();
        Assert.True(rig.Delivery.Ready);
        Assert.Equal(50, await rig.Pump(10)); // Not enough time left.
        Assert.Empty(rig.Device.Pictures);
        for (int i = 1; i <= 3; i++)
        {
            Assert.Equal(50, await rig.Pump());
            Assert.Equal(i, rig.Device.Pictures.Count);
            Assert.True(rig.Delivery.Busy);
        }
        Assert.Equal(1000, await rig.Pump());
        Assert.False(rig.Delivery.Busy || rig.Delivery.Ready || rig.Delivery.Waiting);
        Assert.Equal([(Id(1), 0, 1), (Id(3), 0, 1), (Id(1), 1, 1)], rig.Device.Sent);
        Assert.Empty(rig.Log);
        if (mode == "wifi_only")
        {
            Assert.StartsWith("POST /api/v2/media/lyric HTTP/1.1\r\n", rig.Device.Requests[0]);
            Assert.Contains("\r\nAuthorization: Bearer secret\r\n", rig.Device.Requests[0]);
            Assert.Contains("\r\nContent-Type: text/plain\r\nContent-Length: 3200\r\n", rig.Device.Requests[0]);
        }
    }

    // Windows often wakes the sender late, so the whole 50 ms between two spectrum frames are rarely left.
    [Theory]
    [InlineData(24, false)]
    [InlineData(25, true)]
    [InlineData(35, true)]
    public async Task ALargePictureDoesNotWaitForAPerfectGap(int free, bool sent)
    {
        using var rig = new Rig { Size = 3857 };
        rig.Device.Reply = Order(1, (Id(0), 0));
        await rig.Telemetry();
        await rig.Pump(free);
        Assert.Equal(sent ? 1 : 0, rig.Device.Pictures.Count);
    }

    [Theory]
    [InlineData("usb_only")]
    [InlineData("wifi_only")]
    public async Task OlderFirmwareGetsNothing(string mode)
    {
        using var rig = new Rig(mode);
        foreach (var reply in new[] { "{}", "{\"ok\":true,\"plugin_sync\":true}", "" })
        {
            rig.Device.Reply = reply;
            await rig.Telemetry();
            Assert.Equal(1000, await rig.Pump());
        }
        Assert.Empty(rig.Device.Pictures);
        Assert.Equal(0, rig.Drawn);
    }

    [Fact]
    public async Task ANewOrderReplacesTheRestAndNothingIsDrawnTwice()
    {
        using var rig = new Rig();
        rig.Device.Reply = Order(1, (Id(0), 0), (Id(1), 0), (Id(3), 0));
        await rig.Telemetry();
        await rig.Pump();
        rig.Device.Reply = Order(1, (Id(3), 0), (Id(0), 0));
        await rig.Telemetry();
        for (int i = 0; i < 4; i++) await rig.Pump();
        // The first one was still on its way when it was ordered again.
        Assert.Equal([Id(0), Id(3)], rig.Device.Sent.Select(x => x.Id));
        Assert.Equal(3, rig.Drawn);
        // Another look needs other pictures.
        rig.Device.Reply = Order(2, (Id(3), 0));
        await rig.Telemetry();
        await rig.Pump();
        Assert.Equal((Id(3), 0, 2), rig.Device.Sent[^1]);
        Assert.Equal(4, rig.Drawn);
        // The next track no longer has this line.
        await rig.Pump();
        await rig.Telemetry([new(1, "x", "空")]);
        Assert.Equal(1000, await rig.Pump());
        await rig.Telemetry([]);
        Assert.Equal(1000, await rig.Pump());
        Assert.Equal(3, rig.Device.Pictures.Count);
    }

    // A transfer error or a moment without free memory is refused like a damaged picture.
    [Theory]
    [InlineData("usb_only")]
    [InlineData("wifi_only")]
    public async Task APictureRefusedOnceIsSentAgain(string mode)
    {
        using var rig = new Rig(mode);
        rig.Device.Reply = Order(1, (Id(0), 0));
        foreach (bool refuses in new[] { true, true, false })
        {
            rig.Device.Refuses = refuses;
            await rig.Telemetry();
            await rig.Pump();
            await rig.Pump();
        }
        Assert.Equal(3, rig.Device.Pictures.Count);
        Assert.Equal(1, rig.Drawn);
        // A success counts from the beginning again.
        rig.Device.Refuses = true;
        await rig.Telemetry();
        await rig.Pump();
        await rig.Pump();
        await rig.Telemetry();
        await rig.Pump();
        Assert.Equal(5, rig.Device.Pictures.Count);
    }

    [Fact]
    public async Task APictureThatIsAlwaysRefusedIsGivenUp()
    {
        using var rig = new Rig();
        rig.Device.Reply = Order(1, (Id(0), 0));
        rig.Device.Refuses = true;
        for (int i = 0; i < 5; i++)
        {
            await rig.Telemetry();
            await rig.Pump();
            await rig.Pump();
        }
        Assert.Equal(3, rig.Device.Pictures.Count);
    }

    [Fact]
    public async Task ALostPictureWaitsForTheNextOrder()
    {
        using var rig = new Rig();
        rig.Device.Reply = Order(1, (Id(0), 0), (Id(1), 0));
        rig.Device.Silent = true;
        await rig.Telemetry();
        for (int i = 0; i < 25; i++) await rig.Pump();
        Assert.Single(rig.Device.Pictures);
        rig.Now += 1500;
        rig.Device.Silent = false;
        await rig.Pump();
        await rig.Pump();
        Assert.Equal([Id(0), Id(1)], rig.Device.Sent.Select(x => x.Id));
        rig.Device.Reply = Order(1, (Id(0), 0));
        await rig.Telemetry();
        await rig.Pump();
        Assert.Equal(Id(0), rig.Device.Sent[^1].Id);
    }

    [Fact]
    public async Task NothingIsSentAfterAFailure()
    {
        using var rig = new Rig();
        rig.Device.Reply = Order(1, (Id(0), 0), (Id(1), 0));
        await rig.Telemetry();
        rig.Delivery.Failed();
        Assert.Equal(1000, await rig.Pump());
        Assert.False(rig.Delivery.Ready);
        Assert.Empty(rig.Device.Pictures);
        await rig.Telemetry();
        await rig.Pump();
        Assert.Single(rig.Device.Pictures);
    }

    [Fact]
    public async Task DrawingNeverHoldsUpTheSender()
    {
        using var rig = new Rig(slow: true);
        rig.Device.Reply = Order(1, (Id(0), 0), (Id(1), 0));
        await rig.Telemetry();
        Assert.False(rig.Delivery.Ready);
        Assert.Equal(50, await rig.Pump());
        Assert.Empty(rig.Device.Pictures);
        await rig.Telemetry(); // Ordered again while it is still being drawn.
        Assert.Equal(2, rig.Waiting.Count);
        rig.Waiting[0]();
        Assert.True(rig.Delivery.Ready);
        await rig.Pump();
        Assert.Equal(Id(0), Assert.Single(rig.Device.Sent).Id);
    }

    [Fact]
    public async Task AFailedDrawingIsLoggedOnceWithoutItsText()
    {
        using var rig = new Rig { DrawingFails = true };
        rig.Device.Reply = Order(1, (Id(0), 0), (Id(1), 0));
        for (int i = 0; i < 3; i++)
        {
            await rig.Telemetry();
            await rig.Pump();
            await rig.Pump();
        }
        Assert.Empty(rig.Device.Pictures);
        Assert.Equal(2, rig.Drawn);
        Assert.Equal("Lyrics: a line could not be drawn (InvalidOperationException).", Assert.Single(rig.Log));
    }

    [Fact]
    public async Task TheRealThreadDraws()
    {
        var device = new Device { Reply = Order(1, (Id(0), 0)) };
        using var link = new Transport(new Settings { Connection = { Mode = "usb_only" } }, _ => { }, factory: _ => device);
        using var delivery = new PictureDelivery(link, () => Environment.TickCount64, _ => { });
        delivery.Accepted(await link.Send(Op.Telemetry, [], default), lines);
        for (int i = 0; i < 500 && !delivery.Ready; i++) await Task.Delay(20);
        delivery.Pump(48);
        Assert.Equal((Id(0), 0, 1), Assert.Single(device.Sent));
        Assert.Equal(LyricArt.Draw(Id(0), "夜", LyricArtTests.BigType, 0), device.Pictures[0]);
    }
}
