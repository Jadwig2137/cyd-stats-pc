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
        Assert.True(copy.Remove("plugins"));
        Assert.True(JsonNode.DeepEquals(original, copy));
    }

    [Fact]
    public void PluginRotationHasADefaultAndLimits()
    {
        var settings = Wire.Parse<Settings>("{}");
        settings.Validate();
        Assert.Equal(15, settings.Plugins.RotationSeconds);
        foreach (int seconds in new[] { 5, 300 })
        {
            settings.Plugins.RotationSeconds = seconds;
            settings.Copy().Validate();
            Assert.Equal(seconds, settings.Copy().Plugins.RotationSeconds);
        }
        foreach (int seconds in new[] { 4, 301 })
        {
            settings.Plugins.RotationSeconds = seconds;
            Assert.Throws<InvalidDataException>(settings.Validate);
        }
    }

    [Fact]
    public void MusicHasSafeDefaultsAndLimits()
    {
        var old = Wire.Parse<Settings>("{}");
        old.Validate();
        Assert.False(old.Music.Lyrics);
        Assert.True(old.Music.Spectrum);
        Assert.Equal(0, old.Music.LyricsOffsetMs);
        Assert.Equal("both", old.Music.JapaneseLyrics);

        var file = JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "example.json")))!.AsObject();
        Assert.Equal(["lyrics", "spectrum", "spectrum_device", "lyrics_offset_ms", "japanese_lyrics", "cover_tone"], file["music"]!.AsObject().Select(x => x.Key));
        file.Remove("music");
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, file.ToJsonString());
            Assert.True(Store.Load(path).Music.Spectrum);
            File.WriteAllText(path, "{\"music\":null}");
            Assert.Throws<InvalidDataException>(() => Store.Load(path));
        }
        finally { File.Delete(path); }

        foreach (var shown in new[] { "both", "original", "romaji" }) new Settings { Music = { JapaneseLyrics = shown } }.Validate();
        foreach (var shown in new[] { "", "Both", null })
            Assert.Throws<InvalidDataException>(() => new Settings { Music = { JapaneseLyrics = shown! } }.Validate());
        foreach (var offset in new[] { -5000, 5000 }) new Settings { Music = { LyricsOffsetMs = offset } }.Validate();
        foreach (var offset in new[] { -5001, 5001 })
            Assert.Throws<InvalidDataException>(() => new Settings { Music = { LyricsOffsetMs = offset } }.Validate());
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

    [Fact]
    public void UnreadableSettingsArePreservedOnce()
    {
        var folder = Directory.CreateTempSubdirectory().FullName;
        try
        {
            var path = Path.Combine(folder, "settings.json");
            File.WriteAllText(path, "{broken");
            var copy = Assert.IsType<string>(Store.PreserveInvalid(path));
            Assert.Equal(folder, Path.GetDirectoryName(copy));
            Assert.Matches(@"^settings\.invalid-[0-9a-f]{8}\.json$", Path.GetFileName(copy));
            Assert.Equal("{broken", File.ReadAllText(copy));
            Assert.Equal("{broken", File.ReadAllText(path));

            Assert.Equal(copy, Store.PreserveInvalid(path));
            Assert.Equal(2, Directory.GetFiles(folder).Length);

            File.WriteAllText(path, "{broken again");
            Assert.NotEqual(copy, Store.PreserveInvalid(path));
            Assert.Equal(3, Directory.GetFiles(folder).Length);

            Assert.Null(Store.PreserveInvalid(Path.Combine(folder, "missing.json")));
            using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None))
                Assert.Null(Store.PreserveInvalid(path));
        }
        finally { Directory.Delete(folder, true); }
    }

    [Fact]
    public void LockedSettingsAreNotOverwrittenBeforeTheyAreBackedUp()
    {
        var folder = Directory.CreateTempSubdirectory().FullName;
        try
        {
            var path = Path.Combine(folder, "settings.json");
            File.WriteAllText(path, "original");
            var next = new Settings();
            next.Wifi.Ssid = "next";
            using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                var error = Assert.Throws<IOException>(() => Store.SaveAfterFailedLoad(next, path));
                Assert.Equal("The existing settings.json could not be read or backed up, so it was not overwritten. " +
                    "Close programs using it and save again.", error.Message);
            }
            Assert.Equal("original", File.ReadAllText(path));
            Assert.Single(Directory.GetFiles(folder));

            var invalid = next.Copy();
            invalid.Display.ManualBrightness = 101;
            Assert.Throws<InvalidDataException>(() => Store.SaveAfterFailedLoad(invalid, path));
            Assert.Equal("original", File.ReadAllText(path));
            Assert.Single(Directory.GetFiles(folder));

            Store.SaveAfterFailedLoad(next, path);
            Assert.Equal("next", Store.Load(path).Wifi.Ssid);
            Assert.Equal("original", File.ReadAllText(Assert.Single(Directory.GetFiles(folder, "settings.invalid-*.json"))));
        }
        finally { Directory.Delete(folder, true); }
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

    [Fact]
    public void ClockWhileLockedIsOnAndSurvivesASync()
    {
        var saved = Wire.Parse<Settings>("{\"time\":{\"gmt_offset_sec\":3600}}"); // A file from 5.3.
        Assert.True(saved.Time.WhileLocked);
        saved.Time.WhileLocked = false;
        saved.Display = Wire.Parse<Display>("{}"); // What Sync from CYD does.
        Assert.False((bool)JsonNode.Parse(Wire.Encode(saved.Copy()))!["time"]!["while_locked"]!);
        Assert.DoesNotContain("locked", System.Text.Encoding.UTF8.GetString(saved.Display.Payload()));
    }

    [Fact]
    public void FollowMusicIsOnUnlessTurnedOff()
    {
        Assert.True((bool)JsonNode.Parse(new Display().Payload())!["follow_music"]!);
        Assert.False((bool)JsonNode.Parse(new Display { FollowMusic = false }.Payload())!["follow_music"]!);
        Assert.True(Wire.Parse<Display>("{}").FollowMusic); // Files and displays from 5.1.
    }
}
