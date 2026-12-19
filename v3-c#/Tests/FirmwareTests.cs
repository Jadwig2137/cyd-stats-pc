namespace CydStats.Tests;

public class FirmwareTests
{
    [Fact]
    public void StagingNeverOverwritesPythonHeader()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var src = folder.CreateSubdirectory("src");
            var old = Path.Combine(src.FullName, "config.local.h");
            File.WriteAllText(old, "old");
            foreach (var name in new[] { "main.ino", "ui_fonts.h", "render_scheduler.h" })
                File.WriteAllText(Path.Combine(src.FullName, name), name);
            File.WriteAllText(Path.Combine(folder.FullName, "platformio.ini"), "test");
            var settings = new Settings();
            settings.Wifi.Ssid = "x\"\\\n";
            settings.Connection.Mode = "usb_preferred";
            var file = Firmware.Stage(settings, folder.FullName, Path.Combine(folder.FullName, "out"));
            Assert.Equal("old", File.ReadAllText(old));
            Assert.Contains("x\\042\\134\\012", File.ReadAllText(file));
            Assert.Contains("#define CYD_DEFAULT_TRANSPORT_MODE \"usb_preferred\"", File.ReadAllText(file));
        }
        finally { folder.Delete(true); }
    }
}
