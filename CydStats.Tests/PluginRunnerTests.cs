using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using CydStats.Plugins;

namespace CydStats.Tests;

public sealed class PluginRunnerTests : IPluginSources, IAsyncLifetime
{
    sealed class Clock : TimeProvider
    {
        public long Ms = 1_000_000;
        public override long TimestampFrequency => 1000;
        public override long GetTimestamp() => Ms;
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.FromUnixTimeMilliseconds(Ms);
    }

    sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
            => Task.FromResult(send(request));
    }

    const string Page = "show({title:'Demo',rows:[{type:'text',text:'Hello'}]});";
    readonly string root = Path.Combine(Path.GetTempPath(), "cyd-runner-" + Guid.NewGuid().ToString("N"));
    readonly Clock clock = new();
    readonly List<string> reads = [];
    readonly ConcurrentQueue<(string Url, string? Key)> requests = [];
    readonly List<PluginWebBroker> brokers = [];
    Func<IPAddress> address = () => IPAddress.Parse("8.8.8.8");
    Action? onRead;
    int launches;
    PluginRunner runner = null!;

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
        Launch = () => { launches++; return new(); },
        OpenWeb = () =>
        {
            var broker = new PluginWebBroker(new PluginHttp
            {
                Resolve = (_, _) => Task.FromResult<IPAddress[]>([address()]),
                TestHandler = () => new Handler(request =>
                {
                    requests.Enqueue((request.RequestUri!.AbsoluteUri, request.Headers.Authorization?.ToString()));
                    return new(HttpStatusCode.OK) { Content = new StringContent("reply") };
                })
            }, clock);
            brokers.Add(broker);
            return broker;
        }
    };

    public PluginReadings Readings()
    {
        reads.Add("readings");
        onRead?.Invoke();
        return new(42.5, null, 200, 60, new(90, 90, 85, 80));
    }

    public IReadOnlyList<ProgramUsage> Programs()
    {
        reads.Add("programs");
        return [.. Enumerable.Range(0, 40).Select(i => new ProgramUsage(new string('ż', 60), i, null, 5))];
    }

    public IReadOnlyList<AgentState> Agents()
    {
        reads.Add("agents");
        return [new("demo", "working", 5, 17)];
    }

    public PluginTrack? Track()
    {
        reads.Add("track");
        return null;
    }

    async Task Install(string id, string update, string permissions = "{}", string settings = "[]", string version = "1.0.0")
    {
        string folder = Path.Combine(root, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "manifest.json"), $$"""
            {"format":1,"id":"{{id}}","name":"Demo","author":"Example","version":"{{version}}",
             "permissions":{{permissions}},"settings":{{settings}}}
            """);
        File.WriteAllText(Path.Combine(folder, "main.js"), update.Contains("onUpdate") ? update : $"onUpdate(now=>{{{update}}})");
        await runner.InstallAsync(await runner.PreviewAsync(folder), true, true);
    }

    Task Tick(long ms = 1000)
    {
        clock.Ms += ms;
        return runner.TickAsync();
    }

    PluginStatus Status(string id) => runner.Plugins.Single(plugin => plugin.Manifest.Id == id);
    string Text(int page = 0) => runner.Snapshot.Pages[page].Rows[0].GetProperty("text").GetString()!;

    [Fact]
    public async Task ArchiveRunsThroughTheHelperAndShowsAPage()
    {
        string file = Path.Combine(root, "demo.cydplugin");
        using (var zip = ZipFile.Open(file, ZipArchiveMode.Create))
        {
            Add("manifest.json", """{"format":1,"id":"demo","name":"Demo","author":"Example","version":"1.0.0"}""");
            Add("main.js", "onUpdate(()=>{" + Page + "})");
            void Add(string name, string text)
            {
                using var stream = zip.CreateEntry(name).Open();
                stream.Write(Encoding.UTF8.GetBytes(text));
            }
        }
        var plan = await runner.PreviewAsync(file);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => runner.InstallAsync(plan));
        Assert.Empty(runner.Plugins);
        await runner.InstallAsync(plan, approvePermissions: true);

        int changes = 0;
        runner.SnapshotChanged += () => { changes++; throw new Exception("listener"); };
        await Tick();
        await Tick();
        Assert.Equal(1, changes);
        Assert.Equal("""{"id":"demo","title":"Demo","position":1,"count":1,"rows":[{"type":"text","text":"Hello"}]}""",
            Assert.Single(runner.Snapshot.Pages).Wire(1, 1).GetRawText());
        Assert.Equal(PluginState.Running, Status("demo").State);
    }

    [Theory]
    [InlineData("main.js", "changed")]
    [InlineData("manifest.json", "{")]
    [InlineData("main.js", null)]
    public async Task DamagedPackageIsListedAndRemovableWhileOthersRun(string file, string? content)
    {
        await Install("bad", Page, """{"readings":true}""");
        await Install("good", Page);
        await Tick();
        Assert.Equal(2, runner.Snapshot.Pages.Count);
        await runner.DisposeAsync();
        string folder = Directory.GetDirectories(Path.Combine(root, "store", "packages"))
            .Single(x => File.ReadAllText(Path.Combine(x, "manifest.json")).Contains("\"bad\""));
        if (content == null) File.Delete(Path.Combine(folder, file));
        else File.WriteAllText(Path.Combine(folder, file), content);

        runner = Open();
        Assert.Equal(["bad", "good"], runner.Plugins.Select(x => x.Manifest.Id));
        Assert.Equal((PluginState.Broken, false), (Status("bad").State, Status("bad").Enabled));
        Assert.Equal("The files of this plugin are damaged or missing. Remove it and install it again.", Status("bad").Error);
        Assert.True(Status("bad").Manifest.Permissions.IsEmpty);
        await runner.ReorderAsync(["good", "bad"]);
        await runner.SetEnabledAsync("bad", true);
        await Tick();
        Assert.Equal("good", Assert.Single(runner.Snapshot.Pages).Id);
        await runner.RemoveAsync("bad");
        Assert.Equal(PluginState.Running, Assert.Single(runner.Plugins).State);
        await Install("bad", Page);
        await Tick();
        Assert.Equal(2, runner.Snapshot.Pages.Count);
    }

    [Fact]
    public async Task DamagedBuiltInIsReplacedByTheBundledCopy()
    {
        var package = PluginPackage.FromBytes("""{"format":1,"id":"slow-pc","name":"Slow","author":"CYD","version":"1.0.0"}"""u8,
            "onUpdate(()=>{})"u8);
        await runner.InstallBundledAsync(package);
        await runner.SetEnabledAsync("slow-pc", false);
        File.WriteAllText(Path.Combine(Directory.GetDirectories(Path.Combine(root, "store", "packages")).Single(), "main.js"), "x");
        await runner.InstallBundledAsync(package);
        Assert.Equal((PluginState.Off, ""), (Status("slow-pc").State, Status("slow-pc").Error));
    }

    [Fact]
    public async Task ServiceRunsOneRunnerAtATime()
    {
        await runner.DisposeAsync();
        var service = new PluginService(Path.Combine(root, "store"));
        await Task.WhenAll(service.Open(), service.Open());
        var current = service.Runner;
        Assert.NotNull(current);
        await service.Open();
        Assert.Same(current, service.Runner);
        await service.DisposeAsync();
        await service.Open();
        Assert.Null(service.Runner);
        runner = Open();
    }

    [Fact]
    public async Task ServiceExplainsADamagedStoreAndCanTryAgain()
    {
        string folder = Path.Combine(root, "other"), state = Path.Combine(folder, "private.json");
        Directory.CreateDirectory(folder);
        File.WriteAllText(state, "{");
        await using var service = new PluginService(folder);
        int changes = 0;
        service.Changed += () => changes++;
        await service.Open();
        Assert.Null(service.Runner);
        Assert.StartsWith("Plugins could not start. The saved plugin list is damaged", service.Error);
        File.Delete(state);
        await service.Open();
        Assert.NotNull(service.Runner);
        Assert.Equal(("", 2), (service.Error, changes));
    }

    [Fact]
    public async Task ServiceLendsReadingsOnlyWhileASenderIsAttached()
    {
        const string script = "const r = readings(); show({title:String(r.cpu_percent),rows:[{type:'divider'}]})";
        await Install("reader", script, """{"readings":true}""");
        await runner.DisposeAsync();
        await using var service = new PluginService(Path.Combine(root, "store"));
        await service.Open();
        async Task Title(string expected)
        {
            for (int i = 0; i < 100 && service.Runner!.Snapshot.Pages.FirstOrDefault()?.Title != expected; i++) await Task.Delay(100);
            Assert.Equal(expected, service.Runner!.Snapshot.Pages[0].Title);
        }
        SenderSources Source(double cpu) => new(() => new Sample(new(cpu, 2, 3, 4, 5, 6, 7, 8, 9), new(10, 11)),
            () => new Track(new()), () => null);
        await Title("null");
        var old = service.Attach(Source(42), () => { });
        await Title("42");
        var next = service.Attach(Source(43), () => { });
        old.Dispose(); // Late, after the next sender started.
        await Title("43");
        next.Dispose();
        await Title("null");
        runner = Open();
    }

    [Fact]
    public async Task ReadsNeedAPermissionAndAreSampledOnlyOnDemand()
    {
        await Install("denied", """
            let errors = [];
            for (const read of [readings, programs, agents, track])
                try { read(); } catch (e) { errors.push(String(e)); }
            show({title:'Demo',rows:[{type:'text',text:errors.join(' ')}]});
            alert({key:'a',level:'slow',title:'Slow',wake:true});
            """);
        await Tick();
        Assert.Equal("denied denied denied denied", Text());
        Assert.False(Assert.Single(runner.Snapshot.Alerts).Wake);
        Assert.Empty(reads);

        await Install("granted", """
            const r = readings(), p = programs(), a = agents();
            if (r.cpu_percent !== 42.5 || r.gpu_percent !== null || r.memory_percent !== null ||
                r.limits.gpu_temperature_c !== 80 || track() !== null) throw 1;
            if (p.length !== 32 || p[0].name.length !== 48 || p[1].cpu_percent !== 1 || p[0].memory_bytes !== 5) throw 2;
            if (JSON.stringify(a) !== '[{"project":"demo","status":"working","time":5}]') throw 3;
            alert({key:'a',level:'slow',title:'Slow',wake:true});
            """, """{"readings":true,"programs":true,"agents":true,"track":true,"wake":true}""");
        await Tick();
        Assert.Equal(4, reads.Count);
        Assert.Equal("", Status("granted").Error);
        Assert.True(runner.Snapshot.Alerts[1].Wake);
    }

    [Theory]
    [InlineData("show({title:'x'.repeat(49),rows:[{type:'divider'}]})")]
    [InlineData("show({title:'x',rows:[{type:'text',text:'x'.repeat(97)}]})")]
    [InlineData("show({title:'x',rows:Array(9).fill({type:'divider'})})")]
    [InlineData("show({title:'x',rows:Array(5).fill({type:'number',label:'a',value:'1'})})")]
    [InlineData("show({title:'x',rows:[{type:'other'}]})")]
    [InlineData("show({title:'x',rows:[{type:'divider',icon:'cpu'}]})")]
    [InlineData("show({title:'x',id:'other',rows:[{type:'divider'}]})")]
    [InlineData("alert({key:'a',level:'slow',title:'x'.repeat(49)})")]
    [InlineData("alert({key:'a',level:'slow',title:'x',slot:3})")]
    public async Task InvalidOutputFailsTheWholeTick(string call)
    {
        await Install("demo", $"if (now > {clock.Ms + 1000}) {{ {call} }} else {{ {Page} alert({{key:'a',level:'slow',title:'Slow'}}) }}");
        await Tick();
        Assert.Single(runner.Snapshot.Pages);
        Assert.Single(runner.Snapshot.Alerts);
        await Tick();
        Assert.Empty(runner.Snapshot.Pages);
        Assert.Empty(runner.Snapshot.Alerts);
        Assert.Equal(PluginState.Retrying, Status("demo").State);
        Assert.Contains("not allowed", Status("demo").Error);
    }

    [Fact]
    public async Task LimitsApplyAfterCleaningText()
    {
        await Install("demo", "show({title:'“' + 'ż'.repeat(23) + '”',rows:[{type:'text',text:' ok '}]})");
        await Tick();
        Assert.Equal("\"" + new string('ż', 23) + "\"", runner.Snapshot.Pages[0].Title);
        Assert.Equal("ok", Text());
    }

    [Fact]
    public async Task WebRequestsReachOnlyApprovedPublicHosts()
    {
        const string settings = """[{"key":"token","type":"secret","label":"Key"}]""";
        await Install("demo", """
            let result;
            if (typeof settings.token !== 'boolean') throw 1;
            try { fetch('https://other.example/', 'token'); result = 'open'; } catch (e) { result = String(e); }
            try { const r = fetch('https://api.example/', 'token'); result += ' ' + (r ? r.status + r.body : 'wait'); }
            catch (e) { result += ' ' + e; }
            show({title:'Demo',rows:[{type:'text',text:result}]});
            """, """{"hosts":["api.example"]}""", settings);
        await Tick();
        Assert.Equal("denied denied", Text());
        Assert.False(Status("demo").Settings.GetProperty("token").GetBoolean());

        address = () => IPAddress.Loopback;
        await runner.SetSecretAsync("demo", "token", "fake-value");
        await Tick();
        await brokers[0].Pending;
        await Tick();
        Assert.Equal("denied wait", Text());
        Assert.Empty(requests);

        address = () => IPAddress.Parse("8.8.8.8");
        await Tick(60000);
        await brokers[0].Pending;
        await Tick();
        Assert.Equal("denied 200reply", Text());
        Assert.Equal(("https://api.example/", "Bearer fake-value"), Assert.Single(requests));
        Assert.True(Status("demo").Settings.GetProperty("token").GetBoolean());
        Assert.DoesNotContain("fake-value", Status("demo").Settings.GetRawText());

        // Clearing the key discards the cached reply at once.
        await runner.SetSecretAsync("demo", "token", "");
        await Tick();
        Assert.Equal("denied denied", Text());

        // Installing again cannot restart the limit of one request per minute.
        await runner.RemoveAsync("demo");
        await Install("demo", "fetch('https://api.example/')", """{"hosts":["api.example"]}""");
        await Tick();
        Assert.Single(brokers);
        await brokers[0].Pending;
        Assert.Single(requests);
    }

    [Fact]
    public async Task KilledHelperRestartsWithTheOtherPlugins()
    {
        await Install("other", "let n = 0; onUpdate(()=>show({title:'Demo',rows:[{type:'text',text:String(++n)}]}))");
        await Install("victim", Page + "readings();", """{"readings":true}""");
        await Tick();
        Assert.Equal(2, runner.Snapshot.Pages.Count);
        using var helper = Process.GetProcessById(runner.HelperId!.Value);
        onRead = helper.Kill;
        await Tick();
        onRead = null;
        // Both scripts lost their variables, so neither output stays.
        Assert.Empty(runner.Snapshot.Pages);
        Assert.Contains("stopped unexpectedly", Status("victim").Error);
        await Tick();
        Assert.Equal("other", Assert.Single(runner.Snapshot.Pages).Id);
        Assert.Equal(2, launches);
        Assert.Equal("1", Text()); // Fresh engine
        Assert.Equal("", Status("other").Error);
        await Tick(30000);
        Assert.Equal(2, runner.Snapshot.Pages.Count);
        Assert.Equal(PluginState.Running, Status("victim").State);

        // Dying between calls is nobody's fault.
        using var second = Process.GetProcessById(runner.HelperId!.Value);
        second.Kill();
        second.WaitForExit();
        await Tick();
        Assert.All(runner.Plugins, plugin => Assert.Equal(PluginState.Running, plugin.State));
    }

    [Fact]
    public async Task ThreeHelperKillsTurnThePluginOffDespiteGoodUpdates()
    {
        await Install("victim", Page + "readings();", """{"readings":true}""");
        async Task Kill()
        {
            onRead = () => { using var helper = Process.GetProcessById(runner.HelperId!.Value); helper.Kill(); };
            await Tick(30000);
            onRead = null;
        }
        async Task KillAndRecover()
        {
            await Kill();
            Assert.Equal(PluginState.Retrying, Status("victim").State);
            await Tick(30000);
            Assert.Equal(PluginState.Running, Status("victim").State);
        }
        await Tick();
        await KillAndRecover();
        await KillAndRecover();
        await Install("victim", Page + "readings();", """{"readings":true}""", version: "1.1.0");
        await KillAndRecover();
        await KillAndRecover();
        await Kill();
        Assert.Equal((false, PluginState.Failed), (Status("victim").Enabled, Status("victim").State));
        Assert.Contains("This happened 3 times, so it was turned off.", Status("victim").Error);
        await Tick(60000);
        Assert.Empty(runner.Snapshot.Pages);
        await runner.SetEnabledAsync("victim", true);
        await KillAndRecover();
    }

    [Fact]
    public async Task RepeatedFailuresTurnThePluginOffUntilEnabledByHand()
    {
        await Install("ok", Page);
        await Install("bad", "if (!settings.fixed) throw 'private detail'; " + Page,
            settings: """[{"key":"fixed","type":"boolean","label":"Fixed"}]""");
        await Tick();
        Assert.Equal(PluginState.Retrying, Status("bad").State);
        Assert.DoesNotContain("private", Status("bad").Error);
        // A configuration change must not cut the pause short.
        await runner.SetSettingAsync("bad", "fixed", JsonSerializer.SerializeToElement(false));
        await Tick(29000);
        await Tick(1000);
        Assert.Equal(PluginState.Retrying, Status("bad").State);
        await Tick(30000);
        Assert.Equal(PluginState.Failed, Status("bad").State);
        Assert.False(Status("bad").Enabled);

        await runner.SetSettingAsync("bad", "fixed", JsonSerializer.SerializeToElement(true));
        await Tick(60000);
        Assert.Equal("ok", Assert.Single(runner.Snapshot.Pages).Id);
        await runner.DisposeAsync();
        runner = Open();
        Assert.False(Status("bad").Enabled);
        await runner.SetEnabledAsync("bad", true);
        await Tick();
        Assert.Equal(["ok", "bad"], runner.Snapshot.Pages.Select(page => page.Id));
        Assert.Equal("", Status("bad").Error);
    }

    [Fact]
    public async Task ActionsReloadReorderAndClearOutput()
    {
        const string settings = """[{"key":"label","type":"text","label":"Label","default":"first"}]""";
        const string script = """
            storage.set('n', String(Number(storage.get('n')) + 1));
            show({title:'Demo',rows:[{type:'text',text:settings.label + storage.get('n')}]});
            """;
        await Install("one", script, settings: settings);
        await Install("two", Page);
        await Tick();
        Assert.Equal("first1", Text());
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            runner.SetSettingAsync("one", "label", JsonSerializer.SerializeToElement(5)));
        await runner.SetSettingAsync("one", "label", JsonSerializer.SerializeToElement("next"));
        await Tick();
        Assert.Equal("next2", Text());
        await runner.ReorderAsync(["two", "one"]);
        Assert.Equal(["two", "one"], runner.Snapshot.Pages.Select(page => page.Id));
        Assert.Equal(["two", "one"], runner.Plugins.Select(plugin => plugin.Manifest.Id));

        await runner.SetEnabledAsync("two", false);
        Assert.Equal("one", Assert.Single(runner.Snapshot.Pages).Id);
        Assert.Equal(PluginState.Off, Status("two").State);
        await Install("one", "try { readings(); } catch { " + Page + " }", settings: settings, version: "1.1.0");
        Assert.Empty(runner.Snapshot.Pages);
        await Tick();
        Assert.Equal("Hello", Text());
        await runner.RemoveAsync("one");
        Assert.Empty(runner.Snapshot.Pages);
        Assert.Equal("two", Assert.Single(runner.Plugins).Manifest.Id);
    }

    [Fact]
    public async Task ReloadedScriptEndsWhatItDoesNotRepeat()
    {
        await Install("demo", "if (settings.on) { " + Page + " alert({key:'a',level:'slow',title:settings.title}); }", settings: """
            [{"key":"on","type":"boolean","label":"On","default":true},{"key":"title","type":"text","label":"Title","default":"Old"}]
            """);
        await Tick();
        var first = Assert.Single(runner.Snapshot.Alerts);
        await runner.SetSettingAsync("demo", "title", JsonSerializer.SerializeToElement("New"));
        Assert.Equal(first, Assert.Single(runner.Snapshot.Alerts));
        await Tick();
        Assert.Equal(first with { Title = "New" }, Assert.Single(runner.Snapshot.Alerts));
        await runner.SetSettingAsync("demo", "on", JsonSerializer.SerializeToElement(false));
        await Tick();
        Assert.Empty(runner.Snapshot.Alerts);
        Assert.Empty(runner.Snapshot.Pages);
    }

    [Fact]
    public async Task UpdateAsksOnlyForAddedPermissions()
    {
        await Install("demo", Page, """{"readings":true}""");
        string folder = Path.Combine(root, "update");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "main.js"), "onUpdate(()=>{agents()})");
        File.WriteAllText(Path.Combine(folder, "manifest.json"), """
            {"format":1,"id":"demo","name":"Demo","author":"Example","version":"2.0.0","permissions":{"agents":true}}
            """);
        var plan = await runner.PreviewAsync(folder);
        Assert.True(plan.AddedPermissions is { Agents: true, Readings: false });
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => runner.InstallAsync(plan, confirmUpdate: true));
        Assert.True(Status("demo").Manifest.Permissions.Readings);
        await runner.InstallAsync(plan, approvePermissions: true, confirmUpdate: true);
        await Tick();
        Assert.Equal(["agents"], reads);
        Assert.False(Status("demo").Manifest.Permissions.Readings);
    }

    [Fact]
    public async Task FinishedAlertExpiresAndRepeatsDoNotRenewIt()
    {
        await Install("demo", "alert({key:settings.key,level:'finished',title:'Done',wake:true})",
            """{"wake":true}""", """[{"key":"key","type":"text","label":"Key","default":"a"}]""");
        await Tick();
        var first = Assert.Single(runner.Snapshot.Alerts);
        Assert.False(first.Wake);
        await Tick(299000);
        Assert.Equal(first, Assert.Single(runner.Snapshot.Alerts));
        await Tick();
        await Tick();
        Assert.Empty(runner.Snapshot.Alerts);
        await runner.SetSettingAsync("demo", "key", JsonSerializer.SerializeToElement("b"));
        await Tick();
        Assert.Equal(clock.Ms, Assert.Single(runner.Snapshot.Alerts).Since);
    }

    [Fact]
    public async Task SnapshotStaysReadableDuringASlowCall()
    {
        await Install("demo", Page + "readings();", """{"readings":true}""");
        await Tick();
        using var entered = new ManualResetEventSlim();
        using var resume = new ManualResetEventSlim();
        onRead = () => { entered.Set(); resume.Wait(4000); };
        var tick = Tick();
        Assert.True(entered.Wait(4000));
        var disable = runner.SetEnabledAsync("demo", false);
        Assert.Single(runner.Snapshot.Pages);
        Assert.False(disable.IsCompleted);
        resume.Set();
        await tick;
        await disable;
        Assert.Empty(runner.Snapshot.Pages);
    }

    [Fact]
    public async Task StartTicksOnItsOwnAndDisposeEndsTheHelper()
    {
        await runner.DisposeAsync();
        await using var live = new PluginRunner(new PluginStore(Path.Combine(root, "live")), this);
        runner = live;
        await Install("demo", Page);
        var shown = new TaskCompletionSource();
        live.SnapshotChanged += () => shown.TrySetResult();
        live.Start();
        await shown.Task.WaitAsync(TimeSpan.FromSeconds(15));
        using var helper = Process.GetProcessById(live.HelperId!.Value);
        await live.DisposeAsync();
        Assert.True(helper.WaitForExit(5000));
        await Assert.ThrowsAsync<ObjectDisposedException>(() => live.RemoveAsync("demo"));
    }
}
