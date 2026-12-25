namespace CydStats.Tests;

public class FirmwareTests
{
#if VERIFY_PLATFORMIO
    [Fact]
    public async Task CompileStagedFirmwareWithoutFlashing()
    {
        var repo = Store.Repo()!;
        var output = new System.Collections.Concurrent.ConcurrentQueue<string>();
        try { await Firmware.Run(new Settings(), repo, "build", output.Enqueue, CancellationToken.None); }
        catch (Exception ex) { throw new IOException(string.Join(Environment.NewLine, output.TakeLast(25)), ex); }
        Assert.Contains(output, line => line.Contains("SUCCESS"));
    }
#endif

    [Fact]
    public void StagingNeverOverwritesPythonHeader()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var src = folder.CreateSubdirectory("src");
            var old = Path.Combine(src.FullName, "config.local.h");
            File.WriteAllText(old, "old");
            foreach (var name in new[] { "main.ino", "ui_fonts.h", "render_scheduler.h", "touch_gate.h", "lyrics_window.h", "spectrum_bars.h" })
                File.WriteAllText(Path.Combine(src.FullName, name), name);
            File.WriteAllText(Path.Combine(folder.FullName, "platformio.ini"), "test");
            var settings = new Settings();
            settings.Wifi.Ssid = "x\"\\\n";
            settings.Connection.Mode = "usb_preferred";
            var file = Firmware.Stage(settings, folder.FullName, Path.Combine(folder.FullName, "out"));
            Assert.Equal("old", File.ReadAllText(old));
            foreach (var name in new[] { "touch_gate.h", "lyrics_window.h", "spectrum_bars.h" })
                Assert.True(File.Exists(Path.Combine(folder.FullName, "out", "src", name)), name);
            Assert.Contains("x\\042\\134\\012", File.ReadAllText(file));
            Assert.Contains("#define CYD_DEFAULT_TRANSPORT_MODE \"usb_preferred\"", File.ReadAllText(file));
        }
        finally { folder.Delete(true); }
    }
}
