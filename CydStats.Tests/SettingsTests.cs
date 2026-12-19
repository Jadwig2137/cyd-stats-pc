global using Xunit;
using System.Text.Json.Nodes;

namespace CydStats.Tests;

public class SettingsTests
{
    [Fact]
    public void DesktopDiscoversSharedFirmwareAndExampleFromRootSolution()
    {
        var root = Assert.IsType<string>(Store.Repo());
        Assert.True(File.Exists(Path.Combine(root, "CydStats.slnx")));
        var example = Path.Combine(root, "config", "settings.example.json");
        Assert.Equal(2, Store.Load(example).Protocol.Version);
    }

    [Fact]
    public void PythonExampleRoundTripsWithoutDroppingFields()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "example.json");
        var settings = Store.Load(path);
        var original = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        var copy = JsonNode.Parse(Wire.Encode(settings))!.AsObject();
        copy["display"]!.AsObject().Remove("trend_seconds");
        Assert.True(JsonNode.DeepEquals(original, copy));
    }

    [Fact]
    public void SyncOnlyUpdatesDisplayAndRejectsBadWrites()
    {
        var path = Path.GetTempFileName();
        try
        {
            var saved = new Settings();
            saved.Wifi.Ssid = "saved";
            var draft = saved.Copy();
            draft.Wifi.Ssid = "draft";
            saved.Display = draft.Display = new Display { Layout = "media" };
            Store.Save(saved, path);
            draft.Display.ManualBrightness = 101;
            Assert.Throws<InvalidDataException>(() => Store.Save(draft, path));
            var actual = Store.Load(path);
            Assert.Equal("saved", actual.Wifi.Ssid);
            Assert.Equal("media", actual.Display.Layout);
        }
        finally { File.Delete(path); }
    }

    [Theory]
    [InlineData(60)]
    [InlineData(300)]
    public void DisplayUsesVersionTwo(int seconds)
    {
        var body = JsonNode.Parse(new Display { TrendSeconds = seconds }.Payload())!;
        Assert.Equal(2, (int)body["version"]!);
        Assert.Equal(seconds, (int)body["trend_seconds"]!);
        Assert.Equal(75, (int)body["alert_thresholds"]!["gpu_temperature_c"]!);
    }
}
