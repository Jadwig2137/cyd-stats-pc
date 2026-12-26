using System.Collections.Concurrent;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using CydStats.Plugins;

namespace CydStats.Tests;

// The plugins from the author guide, installed from files and run in the real helper. The web is fake.
public sealed class SamplePluginTests : IPluginSources, IAsyncLifetime
{
    sealed class Clock : TimeProvider
    {
        public long Ms = 1_790_000_000_000;
        public override long TimestampFrequency => 1000;
        public override long GetTimestamp() => Ms;
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.FromUnixTimeMilliseconds(Ms);
    }

    sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
            => Task.FromResult(send(request));
    }

    readonly string root = Path.Combine(Path.GetTempPath(), "cyd-sample-" + Guid.NewGuid().ToString("N"));
    readonly Clock clock = new();
    readonly ConcurrentQueue<string> requests = [];
    PluginWebBroker? web;
    HttpStatusCode status = HttpStatusCode.OK;
    string reply = """
        [{"date":"2026-09-19","base":"EUR","quote":"USD","rate":1.05},
         {"date":"2026-09-20","base":"EUR","quote":"USD","rate":1.1},
         {"date":"2026-09-21","base":"EUR","quote":"USD","rate":1.0605}]
        """;
    PluginRunner runner = null!;

    public PluginReadings Readings() => throw new InvalidOperationException();
    public IReadOnlyList<ProgramUsage> Programs() => throw new InvalidOperationException();
    public IReadOnlyList<AgentState> Agents() => throw new InvalidOperationException();
    public PluginTrack? Track() => throw new InvalidOperationException();

    public Task InitializeAsync()
    {
        runner = Open();
        return Task.CompletedTask;
    }

    public async Task DisposeAsync()
    {
        await runner.DisposeAsync();
        Directory.Delete(root, true);
    }

    PluginRunner Open() => new(new PluginStore(Path.Combine(root, "store")), this, clock)
    {
        OpenWeb = () => web = new PluginWebBroker(new PluginHttp
        {
            Resolve = (_, _) => Task.FromResult<IPAddress[]>([IPAddress.Parse("8.8.8.8")]),
            TestHandler = () => new Handler(request =>
            {
                requests.Enqueue(request.RequestUri!.AbsoluteUri);
                return new(status) { Content = new StringContent(reply) };
            })
        }, clock)
    };

    static string Repo(params string[] path)
    {
        for (var folder = new DirectoryInfo(AppContext.BaseDirectory); folder != null; folder = folder.Parent)
            if (File.Exists(Path.Combine(folder.FullName, "CydStats.slnx"))) return Path.Combine([folder.FullName, .. path]);
        throw new DirectoryNotFoundException("The tests need the repository above their output folder.");
    }

    static string Sample => Repo("examples", "plugins", "exchange-rate");

    async Task Install(string path) => await runner.InstallAsync(await runner.PreviewAsync(path), approvePermissions: true);

    async Task Tick(long ms = 1000)
    {
        clock.Ms += ms;
        await runner.TickAsync();
        if (web != null) await web.Pending;
        var plugin = Assert.Single(runner.Plugins);
        Assert.True(plugin.State == PluginState.Running, plugin.Error);
    }

    JsonElement[] Rows => [.. Assert.Single(runner.Snapshot.Pages).Rows.EnumerateArray()];
    string Text => Assert.Single(Rows).GetProperty("text").GetString()!;
    Task Set(string key, string value) =>
        runner.SetSettingAsync("exchange-rate", key, JsonSerializer.SerializeToElement(value));

    [Fact]
    public async Task SampleShowsARateAndKeepsItAfterARestart()
    {
        var plan = await runner.PreviewAsync(Sample);
        Assert.Equal(["api.frankfurter.dev"], plan.Manifest.Permissions.Hosts);
        await runner.InstallAsync(plan, approvePermissions: true);
        await Tick();
        Assert.Equal("Waiting for the first rate", Text);
        await Tick();
        Assert.Equal("https://api.frankfurter.dev/v2/rates?base=EUR&quotes=USD&from=2026-08-29", Assert.Single(requests));
        Assert.Equal(["number", "chart", "pair", "pair"], Rows.Select(row => row.GetProperty("type").GetString()));
        Assert.Equal(("1 EUR in USD", "1.0605"), (Rows[0].GetProperty("label").GetString(), Rows[0].GetProperty("value").GetString()));
        Assert.Equal("[0,100,21]", Rows[1].GetProperty("values").GetRawText());
        Assert.Equal("+1.00%", Rows[2].GetProperty("value").GetString());
        Assert.Equal("2026-09-21", Rows[3].GetProperty("value").GetString());

        await runner.DisposeAsync();
        runner = Open();
        await Tick(120000);
        Assert.Equal("1.0605", Rows[0].GetProperty("value").GetString());
        Assert.Single(requests);
        await Tick(3600000);
        Assert.Equal(2, requests.Count);
    }

    [Fact]
    public async Task SampleExplainsWrongSettingsAndFailedRequests()
    {
        await Install(Sample);
        await Set("quote", "dollars");
        await Tick();
        Assert.Equal("Use two codes such as EUR and USD", Text);
        Assert.Empty(requests);

        await Set("quote", " abc ");
        status = HttpStatusCode.UnprocessableEntity;
        await Tick();
        await Tick();
        Assert.Equal("No rate for EUR/ABC", Text);
        (status, reply) = (HttpStatusCode.OK, "not JSON");
        await Tick(3600000);
        await Tick();
        Assert.Equal("No rate for EUR/ABC", Text);
        Assert.Equal(2, requests.Count);
    }

    [Fact]
    public async Task GuideExampleInstallsFromAPackageAndAlerts()
    {
        string guide = File.ReadAllText(Repo("docs", "plugins", "guide.md"));
        string Block(string language) => Regex.Match(guide, "```" + language + @"\r?\n(.*?)```", RegexOptions.Singleline).Groups[1].Value;
        string file = Path.Combine(root, "break-timer.cydplugin");
        Directory.CreateDirectory(root);
        using (var zip = ZipFile.Open(file, ZipArchiveMode.Create))
            foreach (var (name, text) in new[] { ("manifest.json", Block("json")), ("main.js", Block("js")) })
            {
                using var writer = new StreamWriter(zip.CreateEntry(name).Open());
                writer.Write(text);
            }
        await Install(file);
        await Tick();
        Assert.Equal("50 min", Rows[0].GetProperty("value").GetString());
        await Tick(25 * 60000);
        Assert.Equal(50, Rows[1].GetProperty("value").GetInt32());
        Assert.Empty(runner.Snapshot.Alerts);
        await Tick(25 * 60000);
        Assert.Equal(("finished", "Time for a break"), (runner.Snapshot.Alerts[0].Level, runner.Snapshot.Alerts[0].Title));
        await Tick(300000);
        Assert.Empty(runner.Snapshot.Alerts);
    }
}
