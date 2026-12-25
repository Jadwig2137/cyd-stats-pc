using System.Text.Json.Nodes;
using System.Windows.Media.Imaging;

namespace CydStats.Tests;

public class TelemetryTests
{
    sealed class SlowMonitor : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            await Task.Delay(Timeout.Infinite, ct);
            throw new InvalidOperationException();
        }
    }

    [Fact]
    public async Task SensorHttpTimeoutLeavesTimeForWmi()
    {
        using var http = new HttpClient(new SlowMonitor());
        using var deadline = new CancellationTokenSource(2500);
        var readings = await MonitorSensors.Read(http, new(), deadline.Token, t =>
        {
            t.ThrowIfCancellationRequested();
            return new Readings(46);
        });
        Assert.Equal(46, readings.CpuTemperature);
    }

    [Fact]
    public void SensorFailureYieldsEmptySampleAndLogsOnce()
    {
        var log = new List<string>();
        string? last = null;
        Sample Fail() => throw new System.ComponentModel.Win32Exception(5);
        Assert.Equal(Sample.Empty, Hardware.PollSafely(Fail, ref last, log.Add));
        Assert.Equal(Sample.Empty, Hardware.PollSafely(Fail, ref last, log.Add));
        Assert.StartsWith("Local sensors: ", Assert.Single(log));
        var good = Sample.Empty with { Gpu = new(15) };
        Assert.Equal(good, Hardware.PollSafely(() => good, ref last, log.Add));
        Hardware.PollSafely(Fail, ref last, log.Add);
        Assert.Equal(2, log.Count);
        Hardware.PollSafely(() => throw new InvalidOperationException("another failure"), ref last, log.Add);
        Assert.Equal("Local sensors: another failure", log[^1]);
        Assert.Equal(3, log.Count);
    }

    [Theory]
    [InlineData("Mötley Crüe – déjà vu", "Mötley Crüe - déjà vu")]
    [InlineData("Żółć gęślą jaźń", "Żółć gęślą jaźń")]
    [InlineData("Line 1\r\nLine\t2", "Line 1 Line 2")]
    [InlineData("Song ♫", "Song ?")]
    public void NormalizesForDisplayFonts(string title, string expected) => Assert.Equal(expected, Media.Text(title));

    [Fact]
    public void RomanizesJapanese()
    {
        Assert.Contains("yoru", Media.Text("夜に駆ける"));
        Assert.DoesNotContain("?", Media.Text("ｱｲﾄﾞﾙ"));
    }

    [Fact]
    public void LiveWindowsSampleProducesFirmwareFields()
    {
        using var hw = new Hardware();
        var sample = hw.Poll(new(50));
        var json = JsonNode.Parse(Sender.Payload(sample, new Song(PositionS: 45), new(), 1, 8765))!;
        Assert.Equal(2, (int)json["version"]!);
        Assert.True((long)json["system"]!["memory_total_bytes"]! > 0);
        Assert.Equal(50, (double)json["system"]!["cpu_temperature_c"]!);
        Assert.True(json["gpu"]!.AsObject().ContainsKey("utilization_percent"));
        Assert.Equal(45, (double)json["media"]!["position_s"]!);
        Assert.Equal(8765, (int)json["sender"]!["media_command_port"]!);
    }

    [Fact]
    public void ParsesLocalizedLhmSensors()
    {
        var values = MonitorSensors.Parse(JsonNode.Parse("""
            {"Children":[{"Text":"CPU Package","Value":"46,5 °C"},
              {"Text":"GPU","Children":[{"Text":"Load","Children":[{"Text":"GPU Core","Value":"48 %"}]},
              {"Text":"GPU Memory Used","Value":"1024 MB"}]}]}
            """)!);
        Assert.Equal(46.5, values.CpuTemperature);
        Assert.Equal(48, values.Graphics!.UtilizationPercent);
        Assert.Equal(1073741824L, values.Graphics.MemoryUsedBytes);
    }

    [Fact]
    public void CoverIsSmallSquareJpeg()
    {
        var source = BitmapSource.Create(320, 180, 96, 96, System.Windows.Media.PixelFormats.Bgr24, null, new byte[320*180*3], 960);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(source));
        using var stream = new MemoryStream();
        png.Save(stream);
        stream.Position = 0;
        var jpeg = Media.Artwork(stream);
        Assert.InRange(jpeg.Length, 2, 24576);
        var image = new JpegBitmapDecoder(new MemoryStream(jpeg), BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames[0];
        Assert.Equal(112, image.PixelWidth);
        Assert.Equal(112, image.PixelHeight);
    }
}
