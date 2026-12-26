using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Xunit;

namespace CydStats.Tests;

public sealed class AgentReceiverTests
{
    sealed class Clock : TimeProvider
    {
        public DateTimeOffset Value { get; set; } = DateTimeOffset.FromUnixTimeMilliseconds(1_790_000_000_000);
        public override DateTimeOffset GetUtcNow() => Value;
    }

    sealed class Fixture : IAsyncDisposable
    {
        public Clock Clock { get; } = new();
        public AgentStateTracker Tracker { get; }
        public AgentEventReceiver Receiver { get; }
        public HttpClient Client { get; } = new(new HttpClientHandler { UseProxy = false });
        public string Token { get; } = AgentEventReceiver.CreateToken();
        public Uri Address { get; private set; } = null!;
        public long Now => Clock.Value.ToUnixTimeMilliseconds();

        Fixture()
        {
            Tracker = new AgentStateTracker(Clock);
            Receiver = new AgentEventReceiver(Tracker, Token, 0);
        }

        public static async Task<Fixture> Start()
        {
            var fixture = new Fixture();
            fixture.Address = await fixture.Receiver.StartAsync();
            return fixture;
        }

        public async Task<int> Post(string body, string? auth = null, string path = "/agent",
            string method = "POST", bool chunked = false)
        {
            using var request = new HttpRequestMessage(new HttpMethod(method), new Uri(Address, path));
            request.Content = new StringContent(body, Encoding.UTF8, "application/json");
            if (auth != "") request.Headers.Authorization = new("Bearer", auth ?? Token);
            if (chunked) request.Headers.TransferEncodingChunked = true;
            using var reply = await Client.SendAsync(request);
            Assert.Empty(await reply.Content.ReadAsByteArrayAsync());
            return (int)reply.StatusCode;
        }

        public Task<int> OpenCode(string session, string status, long revision, string project = "Demo", bool child = false) =>
            Post(JsonSerializer.Serialize(new { session, project, status, subagent = child, revision }));

        public Task<int> Native(string session, string hook, string project = "demo", string? child = null) =>
            Post(JsonSerializer.Serialize(new { session_id = session, hook_event_name = hook,
                cwd = @"C:\fake\" + project + @"\", agent_id = child, prompt = "Private prompt",
                tool_input = new { file_path = "private content" } }));

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await Receiver.DisposeAsync();
        }
    }

    [Fact]
    public async Task ListenerEnforcesRouteAuthAndInputLimits()
    {
        await using var f = await Fixture.Start();
        Assert.Equal(IPAddress.Loopback.ToString(), f.Address.Host);
        Assert.Matches("^[0-9a-f]{64}$", f.Token);
        Assert.NotEqual(f.Token, AgentEventReceiver.CreateToken());
        Assert.Equal(404, await f.Post("{}", path: "/elsewhere"));
        Assert.Equal(404, await f.Post("{}", path: "/agent?token=fake"));
        Assert.Equal(405, await f.Post("{}", method: "GET"));
        Assert.Equal(401, await f.Post("{}", auth: ""));
        Assert.Equal(401, await f.Post("{}", auth: new string('a', 64)));
        Assert.Equal(413, await f.Post(new string(' ', 65_537)));
        Assert.Equal(413, await f.Post(new string(' ', 65_537), chunked: true));
        Assert.Equal(400, await f.Post("{"));
        Assert.Equal(400, await f.Post("""{"session":"s","project":"p","status":"working"}"""));
        Assert.Equal(400, await f.Post("""{"session":"s","project":"dir/p","status":"working","revision":0}"""));
        string native = """{"hook_event_name":"Unknown"}""";
        Assert.Equal(204, await f.Post(native.PadRight(65_536), chunked: true));
        Assert.Equal(400, await f.Post("""{"hook_event_name":"Unknown","data":""" +
            new string('[', 32) + "0" + new string(']', 32) + "}"));
        Assert.Empty(f.Tracker.Active());
    }

    [Fact]
    public async Task SlowBodyDoesNotBlockAnotherEvent()
    {
        await using var f = await Fixture.Start();
        using var slow = new TcpClient(AddressFamily.InterNetwork);
        await slow.ConnectAsync(IPAddress.Loopback, f.Address.Port);
        await using var stream = slow.GetStream();
        await stream.WriteAsync(Encoding.ASCII.GetBytes("POST /agent HTTP/1.1\r\nHost: 127.0.0.1\r\n" +
            $"Authorization: Bearer {f.Token}\r\nContent-Type: application/json\r\nContent-Length: 100\r\n\r\n{{"));
        Assert.Equal(204, await f.OpenCode("fast", "working", f.Now).WaitAsync(TimeSpan.FromSeconds(1)));
        using var reader = new StreamReader(stream);
        var line = await reader.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.StartsWith("HTTP/1.1 408", line);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ClearDuringShutdownGetsRetryableResponse(bool bodyKeepsArriving)
    {
        await using var f = await Fixture.Start();
        Assert.Equal(204, await f.OpenCode("session", "needs_you", f.Now));
        using var socket = new TcpClient(AddressFamily.InterNetwork);
        await socket.ConnectAsync(IPAddress.Loopback, f.Address.Port);
        await using var stream = socket.GetStream();
        using var reader = new StreamReader(stream);
        var body = JsonSerializer.Serialize(new { session = "session", project = "Demo", status = "clear",
            revision = f.Now + 1 });
        await stream.WriteAsync(Encoding.ASCII.GetBytes("POST /agent HTTP/1.1\r\nHost: 127.0.0.1\r\n" +
            $"Authorization: Bearer {f.Token}\r\nContent-Type: application/json\r\n" +
            $"Content-Length: {body.Length}\r\nExpect: 100-continue\r\n\r\n"));
        Assert.Equal("HTTP/1.1 100 Continue", await reader.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal("", await reader.ReadLineAsync());
        if (bodyKeepsArriving)
            await stream.WriteAsync(Encoding.ASCII.GetBytes(body[..1]));
        var stopping = f.Receiver.StopAsync();
        try
        {
            if (bodyKeepsArriving)
                await stream.WriteAsync(Encoding.ASCII.GetBytes(body[1..]));
            Assert.StartsWith("HTTP/1.1 503", await reader.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(5)));
        }
        // The 503 closes the connection. Body bytes the server has not read by then make Windows reset it, which
        // can discard the 503. The OpenCode adapter retries a failed connection like a 5xx.
        catch (IOException error) when (bodyKeepsArriving && error.InnerException is SocketException
            { SocketErrorCode: SocketError.ConnectionReset or SocketError.ConnectionAborted }) { }
        await stopping;
        Assert.Equal("needs_you", Assert.Single(f.Tracker.Active()).Status);

        var address = await f.Receiver.StartAsync();
        Assert.Equal(204, await f.Post(body, path: address.AbsoluteUri));
        Assert.Empty(f.Tracker.Active());
    }

    [Fact]
    public async Task DelayedUpdatesAndRetriesCannotUndoClear()
    {
        await using var f = await Fixture.Start();
        var time = f.Now;
        Assert.Equal(204, await f.OpenCode("active", "needs_you", time));
        var occurrence = Assert.Single(f.Tracker.Active());
        f.Clock.Value = f.Clock.Value.AddSeconds(1);
        Assert.Equal(204, await f.OpenCode("active", "needs_you", time));
        Assert.Equal(occurrence, Assert.Single(f.Tracker.Active()));
        Assert.Equal(204, await f.OpenCode("active", "clear", time + 2));
        Assert.Equal(204, await f.OpenCode("active", "needs_you", time + 1));
        Assert.Equal(204, await f.OpenCode("unseen", "clear", time + 5));
        Assert.Equal(204, await f.OpenCode("unseen", "needs_you", time + 4));
        Assert.Equal(400, await f.OpenCode("future", "needs_you", f.Now + 60_001));
        Assert.Empty(f.Tracker.Active());
    }

    [Fact]
    public async Task InactiveRevisionHistoryIsBounded()
    {
        await using var f = await Fixture.Start();
        for (int i = 0; i < 65; i++)
            Assert.Equal(204, await f.OpenCode($"session-{i}", "clear", f.Now));
        Assert.Equal(204, await f.OpenCode("session-64", "needs_you", f.Now - 1));
        Assert.Empty(f.Tracker.Active());
        Assert.Equal(204, await f.OpenCode("session-0", "needs_you", f.Now - 1));
        Assert.Single(f.Tracker.Active());
    }

    [Fact]
    public async Task MergesSourcesAndRetainsOnlyNormalizedState()
    {
        await using var f = await Fixture.Start();
        Assert.Equal(204, await f.OpenCode("same", "finished", f.Now));
        Assert.Equal(204, await f.Native("same", "PermissionRequest", child: "child"));
        var request = Assert.Single(f.Tracker.Snapshot());
        Assert.Equal("demo", request.Project);
        Assert.Equal("needs_you", request.Status);
        Assert.Equal(2, f.Tracker.Active().Count);
        Assert.Equal(204, await f.Native("same", "StopFailure", child: "child"));
        Assert.Equal("finished", Assert.Single(f.Tracker.Snapshot()).Status);
        Assert.Equal(204, await f.OpenCode("child", "failed", f.Now + 1, child: true));
        Assert.Single(f.Tracker.Active());
        f.Clock.Value = f.Clock.Value.AddMinutes(5);
        Assert.Empty(f.Tracker.Active());
    }

    [Fact]
    public async Task ListenerRestartDropsOnlyNativeNeedsYou()
    {
        await using var f = await Fixture.Start();
        await f.OpenCode("same", "needs_you", f.Now);
        await f.Native("same", "Notification", "other");
        await f.Native("worker", "UserPromptSubmit", "worker");
        var before = f.Tracker.Active();
        Assert.Equal(3, before.Count);
        await f.Receiver.StopAsync();
        using var socket = new TcpClient(AddressFamily.InterNetwork);
        await Assert.ThrowsAsync<SocketException>(() => socket.ConnectAsync(IPAddress.Loopback, f.Address.Port));
        await f.Receiver.StartAsync();
        var after = f.Tracker.Active();
        Assert.Equal(2, after.Count);
        Assert.DoesNotContain(after, x => x.Project == "other");
        Assert.Contains(after, x => x.Project == "Demo" && x.Status == "needs_you");
        Assert.Contains(after, x => x.Project == "worker" && x.Status == "working");
        f.Clock.Value = f.Clock.Value.AddHours(24);
        Assert.Empty(f.Tracker.Active());
    }

    [Fact]
    public async Task ActiveStateAndDisplaySnapshotHaveSeparateLimits()
    {
        await using var f = await Fixture.Start();
        for (int i = 0; i < 65; i++)
            await f.OpenCode($"session-{i}", "working", f.Now + i, $"project-{i}");
        Assert.Equal(64, f.Tracker.Active().Select(x => x.Slot).Distinct().Count());
        Assert.DoesNotContain(f.Tracker.Active(), x => x.Project == "project-0");
        Assert.Equal(16, f.Tracker.Snapshot().Count);
        Assert.Equal("project-64", f.Tracker.Snapshot()[0].Project);
    }
}
