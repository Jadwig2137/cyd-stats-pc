using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text.Json.Nodes;
using System.Windows.Controls;

namespace CydStats.Tests;

// Connecting the two tools on the page, with their settings folders in the test's own folder.
public sealed partial class PluginPageTests
{
    const string UserSettings = """
        {"model":"example","hooks":{"Stop":[{"hooks":[{"type":"command","command":"mine"}]}]}}
        """;
    string ClaudeFolder => Path.Combine(root, "claude");
    string ClaudeFile => Path.Combine(ClaudeFolder, "settings.json");
    string OpenCodeFolder => Path.Combine(root, "opencode");
    string OpenCodeFile => Path.Combine(OpenCodeFolder, "plugins", "cyd-stats", "index.ts");
    string TokenFile => Path.Combine(root, "token.bin");

    void OnAgentPage(int port, Func<Task> test)
    {
        agents = new AgentService(TokenFile, ClaudeFolder, OpenCodeFolder, port);
        OnPage(async () =>
        {
            await BuiltInPlugins.InstallAsync(Runner, _ => { }, id => id == "agent-status" ? BuiltInPlugins.Read(id) : null);
            await Idle();
            await test();
        });
    }

    async Task Until(Func<bool> done, string what)
    {
        for (int i = 0; i < 200 && !done(); i++) await Task.Delay(25);
        Assert.True(done(), what + "\n" + Words(Page));
    }
    Task See(string text) => Until(() => Words(Page).Contains(text), "Missing: " + text);
    static string[] Backups(string folder) => Directory.GetFiles(folder, "*.bak", SearchOption.AllDirectories);

    [Fact]
    public void ConnectAsksBacksUpAndDisconnectRestores() => OnAgentPage(AgentStatusTests.FreePort(), async () =>
    {
        Directory.CreateDirectory(ClaudeFolder);
        Directory.CreateDirectory(OpenCodeFolder);
        File.WriteAllText(ClaudeFile, UserSettings);
        await agents!.StatusAsync(); // The service creates the key. Two creators at once would leave two keys.
        string token = AgentToken.LoadOrCreate(TokenFile);

        answer = false;
        await Press("Connect Claude Code");
        Assert.Equal("Nothing was changed.", Result);
        Assert.Equal(UserSettings, File.ReadAllText(ClaudeFile));
        string question = Text(prompts[^1]);
        foreach (string part in new[] { "Connect Claude Code?", ClaudeFile, "PermissionRequest", agents!.Address, "backup", "Disconnect" })
            Assert.Contains(part, question);
        string warning = prompts[^1].Warnings[^1];
        foreach (string part in new[] { "is closed or Agent status is off", "another program", "act on its answer", "Disconnect", "share" })
            Assert.Contains(part, warning);
        Assert.Contains("prompts and tool contents", question);
        Assert.DoesNotContain("never blocks", question);
        Assert.DoesNotContain("only to CYD Stats", question);

        answer = true;
        await Press("Connect Claude Code");
        await See("Connected");
        string backup = Assert.Single(Backups(ClaudeFolder));
        Assert.Contains(backup, Result);
        Assert.Equal(UserSettings, File.ReadAllText(backup));
        Assert.Contains(token, File.ReadAllText(ClaudeFile));
        Assert.Contains("mine", File.ReadAllText(ClaudeFile));
        int asked = prompts.Count;
        await Press("Connect Claude Code");
        Assert.Contains("already connected", Result);
        await Press("Connect OpenCode");
        await Press("Disconnect Claude Code");
        Assert.Contains("The backup contains the old key.", Text(prompts[^1]));
        Assert.Equal(token, AgentToken.LoadOrCreate(TokenFile)); // OpenCode still uses it.
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(UserSettings), JsonNode.Parse(File.ReadAllText(ClaudeFile))));
        await Press("Disconnect Claude Code");
        Assert.Contains("is not connected", Result);
        Assert.Equal(asked + 2, prompts.Count);

        Assert.Contains(OpenCodeFile, Text(prompts[asked]));
        Assert.Contains("nothing to back up", Text(prompts[asked]));
        Assert.Single(prompts[asked].Warnings); // Its plugin ignores what the receiver answers.
        Assert.Contains(token, File.ReadAllText(OpenCodeFile));
        await Press("Disconnect OpenCode");
        question = Text(prompts[^1]);
        Assert.Contains("This file is removed", question);
        Assert.Contains("moved to a backup in the same folder, named index.ts.cydstats-", question);
        Assert.DoesNotContain("changed", question);
        Assert.False(File.Exists(OpenCodeFile));
        backup = Assert.Single(Backups(OpenCodeFolder));
        Assert.Contains(token, File.ReadAllText(backup));
        Assert.Contains($"Removed {OpenCodeFile}. The backup is {backup}.", Result);
        string fresh = AgentToken.LoadOrCreate(TokenFile);
        Assert.NotEqual(token, fresh);
        await Press("Connect OpenCode");
        Assert.Contains(fresh, File.ReadAllText(OpenCodeFile));

        string said = Words(Page) + Private<TextBox>("logBox").Text + string.Concat(prompts.Select(Text)) + File.ReadAllText(TokenFile);
        Assert.DoesNotContain(token, said);
        Assert.DoesNotContain(fresh, said);
        await Press("Details");
        typeof(MainWindow).GetMethod("Open", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .Invoke(window, ["Plugins"]);
        Render((System.Windows.FrameworkElement)window.Content, 1080, 1100, "agents");
        Render((System.Windows.FrameworkElement)window.CreatePrompt(prompts[0]).Content, 560, 640, "agents-prompt");
    });

    [Fact]
    public void ConnectWithoutClaudeSettingsNamesTheEmptyBackup() => OnAgentPage(AgentStatusTests.FreePort(), async () =>
    {
        Directory.CreateDirectory(ClaudeFolder);
        answer = true;
        await Press("Connect Claude Code");
        Assert.DoesNotContain("nothing to back up", Text(prompts[^1]));
        Assert.Contains("only contains empty settings: {}", Text(prompts[^1]));
        string backup = Assert.Single(Backups(ClaudeFolder));
        Assert.Equal("{}", File.ReadAllText(backup).Trim());
        Assert.Contains(backup, Result);
        await Press("Disconnect Claude Code");
        Assert.Equal("{}", File.ReadAllText(ClaudeFile).Trim());
    });

    [Fact]
    public void ConnectExplainsProblemsAndOffersToReconnect() => OnAgentPage(AgentStatusTests.FreePort(), async () =>
    {
        await See("Claude Code was not found.");
        await See("OpenCode was not found.");
        await Press("Connect Claude Code");
        Assert.Contains("Start it once", Result);
        Assert.False(Directory.Exists(ClaudeFolder));

        Directory.CreateDirectory(ClaudeFolder);
        Directory.CreateDirectory(OpenCodeFolder);
        File.WriteAllText(ClaudeFile, "{ broken");
        await Press("Connect Claude Code");
        Assert.Equal("Claude Code settings contain invalid JSON.", Result);
        Assert.Equal("{ broken", File.ReadAllText(ClaudeFile));
        Assert.Empty(prompts);

        // Connected earlier with another key and another port.
        string old = new('b', 64);
        File.WriteAllText(ClaudeFile, UserSettings);
        new ClaudeConnection(ClaudeFolder).PreviewConnect("http://127.0.0.1:9999/agent", old).Apply();
        new OpenCodeLink(OpenCodeFolder).PreviewConnect(agents!.Address, old).Apply();
        answer = false;
        await Press("Connect Claude Code");
        answer = true;
        await Until(() => Find<Button>("Reconnect Claude Code") != null && Find<Button>("Reconnect OpenCode") != null, "No reconnect");
        await See("out of date");
        await Press("Reconnect Claude Code");
        await Press("Reconnect OpenCode");
        await Until(() => Find<Button>("Connect Claude Code") != null && Find<Button>("Connect OpenCode") != null, "Still old");
        Assert.DoesNotContain(old, File.ReadAllText(ClaudeFile) + File.ReadAllText(OpenCodeFile));
        Assert.DoesNotContain("9999", File.ReadAllText(ClaudeFile));
    });

    [Fact]
    public void TakenPortIsShownAndCanBeRetried()
    {
        using var other = new TcpListener(IPAddress.Loopback, 0);
        other.Start();
        int port = ((IPEndPoint)other.LocalEndpoint).Port;
        OnAgentPage(port, async () =>
        {
            await See($"Another program is using port {port}");
            await Install("demo");
            Assert.Equal(["agent-status", "demo"], Ids);
            other.Stop();
            await Press("Try to receive agent updates again");
            await Until(() => agents!.Error == "" && !Words(Page).Contains("Another program"), "Still failing");
        });
    }
}