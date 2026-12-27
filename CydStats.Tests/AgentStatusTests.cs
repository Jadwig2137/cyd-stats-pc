using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using CydStats.Plugins;

namespace CydStats.Tests;

// The bundled plugin in the real helper, fed by HTTP events like those of the two tools.
public sealed class AgentStatusTests : IPluginSources, IAsyncLifetime
{
    sealed class Clock : TimeProvider
    {
        public long Ms = 1_790_000_000_000;
        public override long TimestampFrequency => 1000;
        public override long GetTimestamp() => Ms;
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.FromUnixTimeMilliseconds(Ms);
    }

    readonly string root = Path.Combine(Path.GetTempPath(), "cyd-agents-" + Guid.NewGuid().ToString("N"));
    readonly Clock clock = new();
    readonly HttpClient client = new(new HttpClientHandler { UseProxy = false });
    readonly List<string> log = [];
    AgentService agents = null!;
    PluginRunner runner = null!;
    PluginFeed feed = null!;

    string TokenFile => Path.Combine(root, "token.bin");

    public async Task InitializeAsync()
    {
        Directory.CreateDirectory(root);
        agents = Service(FreePort(), clock);
        await agents.SetEnabledAsync(true);
        Assert.Equal("", agents.Error);
        runner = new PluginRunner(new PluginStore(Path.Combine(root, "store")), this, clock);
        await BuiltInPlugins.InstallAsync(runner, log.Add, id => id == "agent-status" ? BuiltInPlugins.Read(id) : null);
        Assert.Empty(log);
        feed = new PluginFeed(15, () => { }, agents.Tracker.Active);
    }

    public async Task DisposeAsync()
    {
        await runner.DisposeAsync();
        await agents.DisposeAsync();
        client.Dispose();
        Directory.Delete(root, true);
    }

    internal static int FreePort()
    {
        using var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        return ((IPEndPoint)probe.LocalEndpoint).Port;
    }

    AgentService Service(int port, TimeProvider? time = null) => new(TokenFile, Path.Combine(root, "claude"),
        Path.Combine(root, "opencode"), port) { Tracker = new AgentStateTracker(time) };

    public IReadOnlyList<AgentState> Agents() => agents.Tracker.Snapshot();
    public PluginReadings Readings() => throw new InvalidOperationException();
    public IReadOnlyList<ProgramUsage> Programs() => throw new InvalidOperationException();
    public PluginTrack? Track() => throw new InvalidOperationException();

    async Task Post(object body)
    {
        clock.Ms += 10;
        using var request = new HttpRequestMessage(HttpMethod.Post, agents.Address)
        {
            Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json")
        };
        request.Headers.Authorization = new("Bearer", AgentToken.LoadOrCreate(TokenFile));
        using var reply = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.NoContent, reply.StatusCode);
    }

    Task OpenCode(string session, string status, string project, bool child = false) =>
        Post(new { session, project, status, subagent = child, revision = clock.Ms + 10 });
    Task Claude(string session, string hook, string project, string? child = null) => Post(new
    {
        session_id = session, hook_event_name = hook, cwd = @"C:\private-parent\" + project, agent_id = child,
        prompt = "private-prompt", tool_input = new { command = "private-command" }
    });

    // Rows as "project=status", and the alert as "level title detail wake".
    async Task<(string Page, string Alert)> Shown()
    {
        clock.Ms += 1000;
        await runner.TickAsync();
        Assert.Equal(PluginState.Running, Assert.Single(runner.Plugins).State);
        feed.Show(runner.Snapshot, ["agent-status"]);
        string text = Encoding.UTF8.GetString(feed.Current(clock.Ms));
        Assert.DoesNotContain("private", text);
        var message = JsonNode.Parse(text)!;
        string page = string.Join(' ', message["page"]!["rows"]!.AsArray().Select(row =>
            (string?)row!["type"] == "pair" ? $"{row["label"]}={row["value"]}" : (string?)row["text"]));
        var alert = message["alert"];
        if (alert != null) Assert.InRange((int)alert["slot"]!, 16, 79);
        return (page, alert == null ? "" : $"{alert["level"]} {alert["title"]} {alert["detail"]} {(bool)alert["wake"]!}");
    }

    async Task Expect(string page, string alert) => Assert.Equal((page, alert), await Shown());

    [Fact]
    public async Task OpenCodeStates()
    {
        await Expect("No active agents", "");
        await OpenCode("a", "working", "demo");
        await Expect("demo=Working", "");
        await OpenCode("a", "needs_you", "demo");
        await Expect("demo=Needs you", "needs_you Needs you demo True");
        clock.Ms += 3_600_000; // It stays until answered.
        await Expect("demo=Needs you", "needs_you Needs you demo True");
        await OpenCode("a", "working", "demo");
        await Expect("demo=Working", "");
        await OpenCode("a", "finished", "demo");
        await Expect("demo=Finished", "finished Finished demo False");
        clock.Ms += 290_000;
        await Expect("demo=Finished", ""); // The page keeps it longer than the banner.
        clock.Ms += 10_000;
        await Expect("No active agents", "");
        await OpenCode("a", "failed", "demo");
        await Expect("demo=Failed", "finished Failed demo False");
        await OpenCode("a", "working", "demo");
        await OpenCode("a", "clear", "demo"); // Interrupted.
        await Expect("No active agents", "");
        await OpenCode("a", "needs_you", "demo");
        clock.Ms += 86_400_000; // Abandoned.
        await Expect("No active agents", "");
    }

    [Fact]
    public async Task ClaudeCodeStates()
    {
        await Claude("a", "UserPromptSubmit", "demo");
        await Expect("demo=Working", "");
        foreach (string hook in new[] { "PermissionRequest", "Notification" })
        {
            await Claude("a", hook, "demo");
            await Expect("demo=Needs you", "needs_you Needs you demo True");
            await Claude("a", hook == "Notification" ? "PostToolUseFailure" : "PostToolUse", "demo"); // Answered.
            await Expect("demo=Working", "");
        }
        await Claude("a", "Stop", "demo");
        await Expect("demo=Finished", "finished Finished demo False");
        clock.Ms += 300_000;
        await Expect("No active agents", "");
        await Claude("a", "StopFailure", "demo");
        await Expect("demo=Failed", "finished Failed demo False");
        await Claude("a", "UserPromptSubmit", "demo");
        await Claude("a", "Interrupt", "demo");
        await Expect("No active agents", "");
        await Claude("a", "UserPromptSubmit", "demo");
        clock.Ms += 86_400_000;
        await Expect("No active agents", "");
    }

    [Fact]
    public async Task SeveralSessionsAndSubagents()
    {
        await OpenCode("a", "working", "one");
        await Claude("b", "UserPromptSubmit", "two");
        await OpenCode("c", "finished", "three");
        await Expect("three=Finished two=Working one=Working", "finished Finished three False");
        await OpenCode("child", "finished", "one", child: true);
        await Expect("three=Finished two=Working one=Working", "finished Finished three False");
        await OpenCode("child", "needs_you", "one", child: true);
        await Expect("one=Needs you three=Finished two=Working", "needs_you Needs you one True");
        await Claude("b", "PermissionRequest", "two", child: "helper");
        await Expect("two=Needs you one=Needs you three=Finished", "needs_you Needs you two True");
        await Claude("b", "PostToolUse", "two", child: "helper");
        await Expect("one=Needs you three=Finished two=Working", "needs_you Needs you one True");
        await OpenCode("child", "working", "one", child: true);
        await Expect("three=Finished one=Working two=Working", "finished Finished three False");
    }

    [Fact]
    public async Task ToolCallsKeepClaudeCodeWorkingWithoutFlicker()
    {
        await Claude("a", "UserPromptSubmit", "demo");
        await OpenCode("b", "working", "other");
        await Expect("other=Working demo=Working", "");
        var message = feed.Current(clock.Ms);
        var states = agents.Tracker.Active();
        int changes = 0;
        runner.SnapshotChanged += () => changes++;
        for (int i = 0; i < 5; i++)
        {
            // The agent moves between folders with cd.
            await Claude("a", i == 2 ? "PostToolUseFailure" : "PostToolUse", i % 2 == 0 ? "demo" : @"demo\src");
            await Claude("a", "PostToolUse", "demo", child: "helper");
            await Expect("other=Working demo=Working", "");
            Assert.Same(message, feed.Current(clock.Ms));
        }
        Assert.Equal(0, changes);
        Assert.Equal(states, agents.Tracker.Active());

        await Claude("a", "Stop", "demo");
        await Expect("demo=Finished other=Working", "finished Finished demo False");
        message = feed.Current(clock.Ms);
        await Claude("a", "PostToolUse", "demo", child: "helper");
        await Expect("demo=Finished other=Working", "finished Finished demo False");
        Assert.Same(message, feed.Current(clock.Ms));
        Assert.Equal(1, changes);
    }

    [Fact]
    public async Task FinishedBannerIsShortButThePageKeepsIt()
    {
        // Turns that follow each other within five minutes must not keep the banner on all the time.
        for (int turn = 0; turn < 3; turn++)
        {
            await Claude("a", "UserPromptSubmit", "demo");
            await Expect("demo=Working", "");
            await Claude("a", "Stop", "demo");
            await Expect("demo=Finished", "finished Finished demo False");
            clock.Ms += 25_000;
            await Expect("demo=Finished", "finished Finished demo False");
            clock.Ms += 5_000;
            await Expect("demo=Finished", "");
            clock.Ms += 150_000;
            await Expect("demo=Finished", "");
        }
    }

    [Fact]
    public async Task EndedBannerDoesNotComeBack()
    {
        await Claude("a", "Stop", "one");
        await Expect("one=Finished", "finished Finished one False");
        clock.Ms += 40_000;
        await Claude("b", "Stop", "two");
        await Expect("two=Finished one=Finished", "finished Finished two False");
        await Claude("b", "UserPromptSubmit", "two");
        await Expect("one=Finished two=Working", "");
    }

    [Fact]
    public async Task FailedBannerStaysFiveMinutes()
    {
        await Claude("a", "StopFailure", "one");
        await Claude("b", "Stop", "two");
        await Expect("two=Finished one=Failed", "finished Finished two False");
        clock.Ms += 40_000;
        await Expect("two=Finished one=Failed", "finished Failed one False");
        clock.Ms += 250_000;
        await Expect("two=Finished one=Failed", "finished Failed one False");
        clock.Ms += 10_000;
        await Expect("No active agents", "");
    }

    [Fact]
    public async Task InterruptDuringToolCallsClears()
    {
        await Claude("a", "UserPromptSubmit", "demo");
        await Claude("a", "PostToolUse", "demo");
        await Claude("a", "PermissionRequest", "demo", child: "helper");
        await Claude("a", "Interrupt", "demo");
        await Expect("No active agents", "");
        await Claude("a", "PostToolUse", "demo", child: "helper");
        await Expect("No active agents", "");
    }

    [Fact]
    public async Task SubagentRequestsArePendingOnTheirOwn()
    {
        const string alert = "needs_you Needs you demo True";
        await Claude("a", "UserPromptSubmit", "demo");
        await Claude("a", "PermissionRequest", "demo", child: "one");
        await Expect("demo=Needs you", alert);
        var message = feed.Current(clock.Ms);
        await Claude("a", "PermissionRequest", "demo", child: "two");
        await Claude("a", "Notification", "demo"); // Repeats an open request.
        await Claude("a", "PostToolUse", "demo"); // Another tool of the main session.
        await Claude("a", "PostToolUse", "demo", child: "one");
        await Expect("demo=Needs you", alert);
        Assert.Same(message, feed.Current(clock.Ms));
        await Claude("a", "PostToolUseFailure", "demo", child: "two");
        await Expect("demo=Working", "");

        await Claude("a", "Stop", "demo");
        clock.Ms += 200_000;
        await Claude("a", "PermissionRequest", "demo", child: "late");
        await Expect("demo=Needs you", alert);
        await Claude("a", "PostToolUse", "demo", child: "late");
        await Expect("demo=Finished", ""); // The banner time also counts from the stop.
        clock.Ms += 100_000; // Five minutes after the stop, not after the answer.
        await Expect("No active agents", "");

        await Claude("a", "PermissionRequest", "demo", child: "denied");
        await Claude("a", "Stop", "demo");
        await Expect("demo=Finished", "finished Finished demo False");
    }

    [Fact]
    public async Task ClaudeCodeInsideOpenCodeIsOneProject()
    {
        await OpenCode("outer", "working", "demo");
        await Claude("inner", "UserPromptSubmit", "Demo");
        Assert.Equal("Demo=Working", (await Shown()).Page);
        await OpenCode("outer", "needs_you", "demo");
        await Claude("inner", "PermissionRequest", "Demo");
        await Expect("Demo=Needs you", "needs_you Needs you Demo True");
        await OpenCode("outer", "working", "demo");
        await Claude("inner", "PostToolUse", "Demo");
        await Expect("Demo=Working", "");
        await Claude("inner", "Stop", "Demo");
        await OpenCode("outer", "finished", "demo");
        await Expect("demo=Finished", "finished Finished demo False");
    }

    [Fact]
    public async Task UnusualNamesAndManyProjectsKeepThePageValid()
    {
        await OpenCode("long", "needs_you", new string('w', 96));
        await OpenCode("wide", "working", string.Concat(Enumerable.Repeat("\u0105", 48)));
        await OpenCode("odd", "working", "\U0001F680");
        var (page, alert) = await Shown();
        Assert.StartsWith(new string('w', 40) + "=Needs you", page);
        Assert.Contains(string.Concat(Enumerable.Repeat("\u0105", 20)) + "=Working", page);
        Assert.Contains(new string('w', 96), alert);
        for (int i = 0; i < 20; i++) await OpenCode("s" + i, "working", "p" + i);
        Assert.Equal(7, (await Shown()).Page.Split("=").Length - 1);
    }

    [Fact]
    public async Task ReceiverFollowsTheSwitchAndExplainsATakenPort()
    {
        await agents.SetEnabledAsync(false);
        await Assert.ThrowsAsync<HttpRequestException>(() => Claude("a", "Stop", "demo"));
        int port = new Uri(agents.Address).Port;
        using (var other = new TcpListener(IPAddress.Loopback, port))
        {
            other.Start();
            await agents.SetEnabledAsync(true);
            Assert.Contains($"Another program is using port {port}", agents.Error);
            Assert.Equal("No active agents", (await Shown()).Page);
        }
        await agents.SetEnabledAsync(true);
        Assert.Equal("", agents.Error);
        await Claude("a", "Stop", "demo");
        Assert.Equal("demo=Finished", (await Shown()).Page);
    }

    [Fact]
    public async Task TurningOffForgetsRequestsAndRuns()
    {
        await OpenCode("a", "needs_you", "one");
        await OpenCode("b", "working", "two");
        await Claude("c", "PermissionRequest", "three");
        await Claude("d", "UserPromptSubmit", "four");
        await OpenCode("e", "finished", "five");
        await agents.SetEnabledAsync(false);
        await agents.SetEnabledAsync(true);
        await Expect("five=Finished", "finished Finished five False");
        await OpenCode("a", "needs_you", "one");
        await Expect("one=Needs you five=Finished", "needs_you Needs you one True");
    }

    [Fact]
    public async Task OldKeyStopsWorkingAfterTheLastDisconnect()
    {
        var claude = agents.Connections[0];
        string folder = Path.Combine(root, "claude"), old = AgentToken.LoadOrCreate(TokenFile);
        Directory.CreateDirectory(folder);
        await Task.Run((await agents.PreviewConnectAsync(claude)).Apply);
        var disconnect = claude.PreviewDisconnect();
        using (File.Open(TokenFile, FileMode.Open, FileAccess.Read, FileShare.Read))
            Assert.Contains("the key in the backup still works",
                (await Assert.ThrowsAsync<IOException>(() => agents.DisconnectAsync(disconnect))).Message);
        await OpenCode("a", "working", "demo");

        await Task.Run((await agents.PreviewConnectAsync(claude)).Apply);
        string backup = (await agents.DisconnectAsync(claude.PreviewDisconnect()))!;
        Assert.Contains(old, File.ReadAllText(backup));
        Assert.Equal("", agents.Error);
        using var request = new HttpRequestMessage(HttpMethod.Post, agents.Address) { Content = new StringContent("{}") };
        request.Headers.Authorization = new("Bearer", old);
        using var reply = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.Unauthorized, reply.StatusCode);
        await OpenCode("a", "working", "demo"); // Sends the new key.
        await Expect("demo=Working", "");
    }

    [Fact]
    public async Task LinkedClaudeSettingsAreRefused()
    {
        string real = Path.Combine(root, "real"), linked = Path.Combine(root, "claude"), file = Path.Combine(real, "settings.json");
        Directory.CreateDirectory(real);
        File.WriteAllText(file, "{}");
        // Changed to a link after the preview.
        Directory.CreateDirectory(linked);
        var claude = agents.Connections[0];
        var early = await agents.PreviewConnectAsync(claude);
        Directory.Delete(linked);
        using (var link = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe",
            $"/d /c mklink /J \"{linked}\" \"{real}\"") { UseShellExecute = false, CreateNoWindow = true })!)
            await link.WaitForExitAsync();
        Assert.True(File.Exists(Path.Combine(linked, "settings.json")));
        try
        {
            const string message = "symbolic link or junction";
            Assert.Contains(message, Assert.Throws<IOException>(early.Apply).Message);
            Assert.Contains(message, (await Assert.ThrowsAsync<IOException>(() => agents.PreviewConnectAsync(claude))).Message);
            Assert.Contains(message, Assert.Throws<IOException>(claude.PreviewDisconnect).Message);
            var status = claude.Status(agents.Address, AgentToken.LoadOrCreate(TokenFile));
            Assert.Equal(AgentLinkState.Problem, status.State);
            Assert.Contains(message, status.Message);
            Assert.Equal("{}", File.ReadAllText(file));
            Assert.Equal([file], Directory.GetFileSystemEntries(real));
        }
        finally { Directory.Delete(linked); }
    }

    [Fact]
    public async Task TokenIsCreatedOnceAndProtected()
    {
        string token = AgentToken.LoadOrCreate(TokenFile);
        var stored = File.ReadAllBytes(TokenFile);
        Assert.Equal(token, AgentToken.LoadOrCreate(TokenFile));
        Assert.Equal(stored, File.ReadAllBytes(TokenFile));
        Assert.DoesNotContain(token, Encoding.Latin1.GetString(stored));
        using (File.Open(TokenFile, FileMode.Open, FileAccess.Read, FileShare.None))
            Assert.Throws<IOException>(() => AgentToken.LoadOrCreate(TokenFile));
        Assert.Equal(stored, File.ReadAllBytes(TokenFile));
        File.WriteAllText(TokenFile, "damaged");
        Assert.NotEqual(token, AgentToken.LoadOrCreate(TokenFile));
        Assert.Equal([TokenFile], Directory.GetFiles(root));
        await Task.CompletedTask;
    }

    [Fact]
    public async Task OneBadBuiltInDoesNotStopTheOthers()
    {
        await using var other = new PluginRunner(new PluginStore(Path.Combine(root, "other")), this, clock);
        await BuiltInPlugins.InstallAsync(other, log.Add, id => id == "agent-status"
            ? throw new InvalidDataException("Bad file.")
            : PluginPackage.FromBytes(Encoding.UTF8.GetBytes(
                $$"""{"format":1,"id":"{{id}}","name":"Demo","author":"CYD","version":"1.0.0"}"""), "onUpdate(()=>{})"u8));
        Assert.Equal("slow-pc", Assert.Single(other.Plugins).Manifest.Id);
        Assert.Contains("Bad file.", Assert.Single(log));
        // The real resources, whether or not this build has every plugin.
        Assert.NotNull(BuiltInPlugins.Read("agent-status"));
        Assert.Null(BuiltInPlugins.Read("missing"));
        Assert.Contains("CYD Stats", Encoding.UTF8.GetString(BuiltInPlugins.OpenCodeAdapter()));
    }
}