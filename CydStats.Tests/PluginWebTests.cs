using System.Net;
using System.Text.Json;

namespace CydStats.Tests;

public class PluginWebTests
{
    const string Url = "https://api.example/data";
    static readonly string[] Hosts = ["api.example", "other.example"];
    static readonly IPAddress Public = IPAddress.Parse("8.8.8.8");
    static string? Secret(string name) => name == "token" ? "fake-value" : null;

    sealed class Clock : TimeProvider
    {
        public long Seconds;
        public override long TimestampFrequency => 1;
        public override long GetTimestamp() => Seconds;
    }

    sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
            => Task.FromResult(send(request));
    }

    static PluginHttp Fake(Func<HttpRequestMessage, HttpResponseMessage> send,
        Func<string, IPAddress[]>? resolve = null) => new()
    {
        Resolve = (host, _) => Task.FromResult(resolve?.Invoke(host) ?? [Public]),
        TestHandler = () => new Handler(send)
    };

    static HttpResponseMessage Redirect(string target) => new(HttpStatusCode.Redirect)
    {
        Headers = { Location = new Uri(target, UriKind.RelativeOrAbsolute) }
    };

    static Task<PluginWebResult?> Get(PluginHttp http, string? secret = null) =>
        http.Get(new Uri(Url), [.. Hosts], secret, () => { }, CancellationToken.None);

    [Theory]
    [InlineData("https://api.example.other/", "denied")]
    [InlineData("https://other.invalid/", "denied")]
    [InlineData("http://api.example/", "invalid")]
    [InlineData("https://api.example:444/", "invalid")]
    [InlineData("https://api.example/#", "invalid")]
    [InlineData("https://@api.example/", "invalid")]
    [InlineData("https://name@api.example/", "invalid")]
    [InlineData(@"https://api.example\path", "invalid")]
    [InlineData("https://127.0.0.1/", "invalid")]
    [InlineData("https://[::1]/", "invalid")]
    [InlineData("https://api.example./", "invalid")]
    public void ChecksBeforeDns(string url, string error)
    {
        var broker = new PluginWebBroker(Fake(_ => throw new Exception()), new Clock());
        Assert.Equal(error, broker.Fetch(url, null, Hosts, Secret).Error);
        Assert.Equal("invalid", broker.Fetch(Url + new string('é', 1024), null, Hosts, Secret).Error);
        Assert.Same(Task.CompletedTask, broker.Pending);
    }

    [Theory]
    [InlineData("0.0.0.0")]
    [InlineData("10.0.0.1")]
    [InlineData("100.64.10.12")]
    [InlineData("127.100.0.1")]
    [InlineData("169.254.169.254")]
    [InlineData("172.31.0.1")]
    [InlineData("192.168.1.1")]
    [InlineData("198.18.0.1")]
    [InlineData("203.0.113.1")]
    [InlineData("224.0.0.1")]
    [InlineData("255.255.255.255")]
    [InlineData("::1")]
    [InlineData("::")]
    [InlineData("::8.8.8.8")]
    [InlineData("::ffff:32.0.0.1")]
    [InlineData("::ffff:127.0.0.1")]
    [InlineData("::ffff:8.8.8.8")]
    [InlineData("64:ff9b::a00:1")]
    [InlineData("2001:db8::1")]
    [InlineData("2002:7f00:1::")]
    [InlineData("fc00::1")]
    [InlineData("fe80::1")]
    [InlineData("ff02::1")]
    public async Task OneNonPublicAnswerRejectsAll(string address)
    {
        var http = Fake(_ => throw new Exception(), _ => [Public, IPAddress.Parse(address)]);
        Assert.Null(await Get(http));
    }

    [Fact]
    public async Task SocketReceivesOnlyCheckedAddressesEvenIfDnsChanges()
    {
        int calls = 0;
        IPAddress[]? connected = null;
        var v6 = IPAddress.Parse("2606:4700:4700::1111");
        var http = new PluginHttp
        {
            Resolve = (_, _) => Task.FromResult<IPAddress[]>(++calls == 1 ? [Public, v6] : [IPAddress.Loopback]),
            Connect = (addresses, _) =>
            {
                connected = addresses;
                throw new IOException();
            }
        };
        await Assert.ThrowsAsync<HttpRequestException>(() => Get(http));
        Assert.Equal(1, calls);
        Assert.Equal([Public, v6], connected);
    }

    [Theory]
    [InlineData("https://other.example/", 2)]
    [InlineData("/again", 2)]
    [InlineData("https://127.0.0.1/", 1)]
    [InlineData("https://unapproved.example/", 1)]
    [InlineData("http://api.example/", 1)]
    [InlineData("https://api.example/#fragment", 1)]
    public async Task RedirectsRecheckDestination(string location, int lookups)
    {
        int dns = 0, requests = 0;
        var http = Fake(_ => { requests++; return Redirect(location); },
            _ => ++dns == 1 ? [Public] : [IPAddress.Loopback]);
        Assert.Null(await Get(http));
        Assert.Equal(lookups, dns);
        Assert.Equal(1, requests);
    }

    [Fact]
    public async Task MultipleChoicesWithoutLocationCachesBody()
    {
        var broker = new PluginWebBroker(Fake(_ => new(HttpStatusCode.MultipleChoices)
            { Content = new StringContent("Choose an option") }), new Clock());
        Assert.Null(broker.Fetch(Url, null, Hosts, Secret).Value);
        await broker.Pending;
        Assert.Equal(new PluginWebResult(300, "Choose an option"), broker.Fetch(Url, null, Hosts, Secret).Value);
    }

    [Fact]
    public async Task LateResponseIsDiscardedEvenBeforeTimerFires()
    {
        var clock = new Clock();
        var broker = new PluginWebBroker(Fake(_ =>
        {
            clock.Seconds = 6;
            return new(HttpStatusCode.OK);
        }), clock);
        Assert.Null(broker.Fetch(Url, null, Hosts, Secret).Value);
        await broker.Pending;
        Assert.Null(broker.Fetch(Url, null, Hosts, Secret).Value);
    }

    [Fact]
    public async Task ExpiredRedirectDoesNotResolveOrSendAgain()
    {
        var clock = new Clock();
        int requests = 0, lookups = 0;
        var broker = new PluginWebBroker(Fake(_ =>
        {
            requests++;
            clock.Seconds = 6;
            return Redirect("/next");
        }, _ => { lookups++; return [Public]; }), clock);
        broker.Fetch(Url, null, Hosts, Secret);
        await broker.Pending;
        Assert.Equal(1, requests);
        Assert.Equal(1, lookups);
    }

    [Fact]
    public async Task ExpiryDuringRedirectLookupPreventsSend()
    {
        var clock = new Clock();
        int requests = 0, lookups = 0;
        var broker = new PluginWebBroker(Fake(_ =>
        {
            requests++;
            return Redirect("/next");
        }, _ =>
        {
            if (++lookups == 2) clock.Seconds = 5;
            return [Public];
        }), clock);
        broker.Fetch(Url, null, Hosts, Secret);
        await broker.Pending;
        Assert.Equal(2, lookups);
        Assert.Equal(1, requests);
    }

    [Fact]
    public async Task ThreeRedirectsMaximum()
    {
        int requests = 0;
        var http = Fake(_ => ++requests < 4 ? Redirect("/next") : new(HttpStatusCode.OK));
        Assert.Equal(new PluginWebResult(200, ""), await Get(http));
        requests = 0;
        Assert.Null(await Get(Fake(_ => { requests++; return Redirect("/next"); })));
        Assert.Equal(4, requests);
    }

    [Fact]
    public async Task CredentialOnlyGoesToOriginalHostAndEchoIsDiscarded()
    {
        var auth = new List<string?>();
        var http = Fake(r =>
        {
            auth.Add(r.Headers.GetValues("Authorization").Single());
            return Redirect("https://other.example/");
        });
        Assert.Null(await Get(http, "fake-value"));
        Assert.Equal(["Bearer fake-value"], auth);
        Assert.Null(await Get(Fake(_ => new(HttpStatusCode.OK)
            { Content = new StringContent("your key: fake-value") }), "fake-value"));
    }

    [Fact]
    public async Task ChecksCurrentSecretAndGrantsBeforeCacheAndRateLimit()
    {
        int requests = 0;
        var clock = new Clock();
        var broker = new PluginWebBroker(Fake(_ =>
        {
            requests++;
            clock.Seconds += 3;
            return new(HttpStatusCode.NotFound) { Content = new StringContent("no\nmatch") };
        }), clock);
        Assert.Equal("denied", broker.Fetch(Url, "other", Hosts, Secret).Error);
        Assert.Null(broker.Fetch(Url, "token", Hosts, Secret).Value);
        await broker.Pending;
        Assert.Equal(1, requests);
        Assert.Equal("denied", broker.Fetch(Url, "token", Hosts, _ => null).Error);
        Assert.Equal("denied", broker.Fetch(Url, "token", [], Secret).Error);
        Assert.Null(broker.Fetch(Url, null, Hosts, Secret).Value);
        Assert.Null(broker.Fetch(Url + "?", "token", Hosts, Secret).Value);
        clock.Seconds = 62;
        var hit = broker.Fetch(Url, "token", Hosts, Secret);
        Assert.Equal("""{"status":404,"body":"no\nmatch"}""", JsonSerializer.Serialize(hit.Value));
        clock.Seconds = 63;
        Assert.Null(broker.Fetch(Url, "token", Hosts, Secret).Value);
        await broker.Pending;
        Assert.Equal(2, requests);
        broker.Cancel();
        Assert.Null(broker.Fetch(Url, "token", Hosts, Secret).Value);
        await broker.Pending;
        Assert.Equal(2, requests);
    }

    sealed class Endless(bool stall) : MemoryStream
    {
        public int Bytes;
        public TaskCompletionSource Reading = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public override bool CanSeek => false;
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default)
        {
            Reading.TrySetResult();
            if (stall) await Task.Delay(Timeout.Infinite, token);
            Bytes += buffer.Length;
            return buffer.Length;
        }
    }

    [Fact]
    public void SettingsChangeDuringSecretReadPreventsDispatch()
    {
        var broker = new PluginWebBroker(Fake(_ => throw new Exception()), new Clock());
        var reply = broker.Fetch(Url, "token", Hosts, key =>
        {
            broker.Cancel();
            return Secret(key);
        });
        Assert.Equal("denied", reply.Error);
        Assert.Same(Task.CompletedTask, broker.Pending);
    }

    [Fact]
    public async Task InvalidUtf8IsAMissAndFailureIsThrottled()
    {
        int calls = 0;
        var broker = new PluginWebBroker(Fake(_ =>
        {
            calls++;
            return new(HttpStatusCode.OK) { Content = new ByteArrayContent([0xff]) };
        }), new Clock());
        broker.Fetch(Url, null, Hosts, Secret);
        await broker.Pending;
        var reply = broker.Fetch(Url, null, Hosts, Secret);
        Assert.Null(reply.Value);
        Assert.Null(reply.Error);
        await broker.Pending;
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task CancellationDiscardsLateResultAndPreservesThrottle()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        int calls = 0;
        var broker = new PluginWebBroker(Fake(_ =>
        {
            calls++;
            entered.SetResult();
            release.Wait(TimeSpan.FromSeconds(2));
            return new(HttpStatusCode.OK);
        }), new Clock());
        broker.Fetch(Url, null, Hosts, Secret);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(2));
        broker.Cancel();
        release.Set();
        await broker.Pending;
        Assert.Null(broker.Fetch(Url, null, Hosts, Secret).Value);
        await broker.Pending;
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task EnforcesLimitEvenWithoutLength()
    {
        using var stream = new Endless(false);
        Assert.Null(await Get(Fake(_ => new(HttpStatusCode.OK) { Content = new StreamContent(stream) })));
        Assert.Equal(32769, stream.Bytes);
        foreach (int count in new[] { 32768, 32769 })
        {
            var result = await Get(Fake(_ => new(HttpStatusCode.OK)
                { Content = new ByteArrayContent(new byte[count]) }));
            Assert.Equal(count == 32768, result != null);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StalledBodyEndsOnDeadlineOrCancellation(bool cancel)
    {
        using var stream = new Endless(true);
        var clock = new Clock();
        var broker = new PluginWebBroker(Fake(_ => new(HttpStatusCode.OK)
            { Content = new StreamContent(stream) }), clock);
        Assert.Null(broker.Fetch(Url, null, Hosts, Secret).Value);
        var pending = broker.Pending;
        await stream.Reading.Task.WaitAsync(TimeSpan.FromSeconds(2));
        clock.Seconds = 60;
        Assert.Null(broker.Fetch(Url, null, Hosts, Secret).Value);
        Assert.Same(pending, broker.Pending);
        if (cancel) broker.Cancel();
        await pending.WaitAsync(TimeSpan.FromSeconds(cancel ? 1 : 7));
        Assert.False(stream.CanRead);
    }
}
