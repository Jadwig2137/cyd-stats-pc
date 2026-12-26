using System.IO;
using Xunit;

namespace CydStats.Tests;

public sealed class OpenCodeConnectionTests : IDisposable
{
    readonly string folder = Path.Combine(Path.GetTempPath(), "cyd-opencode-" + Guid.NewGuid().ToString("N"));
    readonly string template;
    const string Content = "// Managed by CYD Stats: OpenCode V2 agent status.\n" +
        "const token = \"__CYD_STATS_AGENT_TOKEN__\"\n";

    public OpenCodeConnectionTests()
    {
        Directory.CreateDirectory(folder);
        template = Path.Combine(folder, "template.ts");
        File.WriteAllText(template, Content);
    }

    [Fact]
    public void ConnectAndDisconnectUsePreviewAndPreserveUnrelatedFiles()
    {
        var token = new string('a', 64);
        File.WriteAllText(Path.Combine(folder, "opencode.jsonc"), "// untouched");
        var connect = OpenCodeConnection.PreviewConnect(folder, token, template);
        Assert.True(connect.HasChanges);
        Assert.DoesNotContain(token, connect.Summary);
        Assert.False(File.Exists(connect.PluginPath));
        Assert.Null(connect.Apply());
        var original = File.ReadAllBytes(connect.PluginPath);
        Assert.Contains(token, File.ReadAllText(connect.PluginPath));
        Assert.False(OpenCodeConnection.PreviewConnect(folder, token, template).HasChanges);

        var update = OpenCodeConnection.PreviewConnect(folder, new string('b', 64), template);
        Assert.True(update.HasChanges);
        Assert.Equal(original, File.ReadAllBytes(update.Apply()!));
        var changed = File.ReadAllBytes(connect.PluginPath);
        Assert.NotEqual(original, changed);

        var disconnect = OpenCodeConnection.PreviewDisconnect(folder);
        Assert.True(disconnect.HasChanges);
        Assert.Equal(changed, File.ReadAllBytes(disconnect.Apply()!));
        Assert.False(File.Exists(connect.PluginPath));
        Assert.False(OpenCodeConnection.PreviewDisconnect(folder).HasChanges);
        Assert.Equal("// untouched", File.ReadAllText(Path.Combine(folder, "opencode.jsonc")));
    }

    [Fact]
    public void RefusesStalePreviewAndUnrelatedTarget()
    {
        var token = new string('a', 64);
        var plan = OpenCodeConnection.PreviewConnect(folder, token, template);
        Directory.CreateDirectory(Path.GetDirectoryName(plan.PluginPath)!);
        File.WriteAllText(plan.PluginPath, "// unrelated");
        Assert.Throws<IOException>(() => plan.Apply());
        Assert.Throws<IOException>(() => OpenCodeConnection.PreviewConnect(folder, token, template));
        Assert.Throws<IOException>(() => OpenCodeConnection.PreviewDisconnect(folder));
        Assert.Equal("// unrelated", File.ReadAllText(plan.PluginPath));
    }

    public void Dispose() => Directory.Delete(folder, recursive: true);
}
