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

    // Every file the sketch needs, following #include "..." through the project headers.
    static SortedSet<string> SketchFiles(string repo)
    {
        var files = new SortedSet<string>(StringComparer.Ordinal);
        var pending = new Queue<string>(["main.ino"]);
        while (pending.TryDequeue(out var name))
        {
            if (!files.Add(name) || name == "config.local.h") continue;
            var text = File.ReadAllText(Path.Combine(repo, "src", name));
            foreach (System.Text.RegularExpressions.Match include in System.Text.RegularExpressions.Regex.Matches(
                text, "^\\s*#include\\s+\"([^\"]+)\"", System.Text.RegularExpressions.RegexOptions.Multiline))
                pending.Enqueue(include.Groups[1].Value);
        }
        return files;
    }

    [Fact]
    public void StagingCopiesEveryIncludedHeader()
    {
        var repo = Store.Repo()!;
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            Firmware.Stage(new Settings(), repo, folder.FullName);
            var staged = Directory.GetFiles(Path.Combine(folder.FullName, "src")).Select(x => Path.GetFileName(x)!);
            var expected = SketchFiles(repo);
            Assert.Contains("touch_gate.h", expected);
            Assert.Contains("alert_banner.h", expected);
            Assert.Contains("plugin_page.h", expected);
            Assert.Contains("plugin_http.h", expected);
            Assert.Contains("look_levels.h", expected);
            Assert.Equal(expected, staged.Order(StringComparer.Ordinal));
            // Every script that platformio.ini names has to be there, or the build stops.
            var scripts = File.ReadLines(Path.Combine(folder.FullName, "platformio.ini"))
                .Where(x => x.StartsWith("extra_scripts")).Select(x => x.Split("pre:")[1].Trim()).ToArray();
            Assert.Single(scripts);
            Assert.All(scripts, x => Assert.True(File.Exists(Path.Combine(folder.FullName, x))));
        }
        finally { folder.Delete(true); }
    }

    [Fact]
    public void StagingNeverOverwritesPythonHeader()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var src = folder.CreateSubdirectory("src");
            var old = Path.Combine(src.FullName, "config.local.h");
            File.WriteAllText(old, "old");
            foreach (var name in SketchFiles(Store.Repo()!).Where(x => x != "config.local.h"))
                File.WriteAllText(Path.Combine(src.FullName, name), name);
            File.WriteAllText(Path.Combine(folder.FullName, "platformio.ini"), "test");
            File.WriteAllText(Path.Combine(folder.CreateSubdirectory("tools").FullName, "trim_ir_library.py"), "test");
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
