using System.Text.Json.Nodes;

namespace CydStats.Tests;

public class NetworkTests
{
    const long Gigabit = 1_000_000_000;
    const long MiB = 1_048_576;

    [Fact]
    public void UsbFrameCarriesBytesPerSecondOverActualInterval()
    {
        var meter = new NetworkMeter();
        Assert.Null(meter.Update("eth", 10, 20, TimeSpan.Zero, Gigabit).Rx);
        var rate = meter.Update("eth", 10 + 16 * MiB, 20 + 3 * MiB, TimeSpan.FromSeconds(2), Gigabit);
        var sample = new Sample(new(null, null, null, null, null, rate.Rx, rate.Tx, 0, 234 * MiB), new());
        var packet = new Frame(Op.Telemetry, 1, Sender.Payload(sample, new(), new(), 2, null)).Encode();
        var system = JsonNode.Parse(Frame.Take([..packet])!.Body)!["system"]!;
        Assert.Equal(8 * MiB, (double)system["network_rx_bytes_per_sec"]!);
        Assert.Equal(1.5 * MiB, (double)system["network_tx_bytes_per_sec"]!);
        Assert.Equal(234 * MiB, (double)system["disk_write_bytes_per_sec"]!);
    }

    [Fact]
    public void SwitchingAdaptersAndResettingCountersNeverAddsHistoricalTraffic()
    {
        var meter = new NetworkMeter();
        meter.Update("eth", 100, 200, TimeSpan.Zero, Gigabit);
        Assert.Null(meter.Update("vpn", 272 * MiB, 100, TimeSpan.FromSeconds(1), 0).Rx);
        Assert.Equal(123, meter.Update("vpn", 272 * MiB + 123, 200, TimeSpan.FromSeconds(2), 0).Rx);
        Assert.Null(meter.Update("vpn", 0, 0, TimeSpan.FromSeconds(3), 0).Rx);
        Assert.Equal(500, meter.Update("vpn", 625, 0, TimeSpan.FromSeconds(4.25), 0).Rx);
    }

    [Fact]
    public void ShortTicksAccumulateAndImpossibleEthernetJumpDoesNotCorruptTx()
    {
        var meter = new NetworkMeter();
        meter.Update("eth", 0, 0, TimeSpan.Zero, Gigabit);
        Assert.Null(meter.Update("eth", MiB, 0, TimeSpan.FromMilliseconds(2), Gigabit).Rx);
        Assert.Equal(2 * MiB, meter.Update("eth", 2 * MiB, 0, TimeSpan.FromSeconds(1), Gigabit).Rx);
        var jump = meter.Update("eth", 274 * MiB, 123, TimeSpan.FromSeconds(2), Gigabit);
        Assert.Null(jump.Rx);
        Assert.Equal(123, jump.Tx);
        Assert.Equal(MiB, meter.Update("eth", 275 * MiB, 456, TimeSpan.FromSeconds(3), Gigabit).Rx);
    }
}
