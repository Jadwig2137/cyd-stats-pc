using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace CydStats.Tests;

public class PluginEngineTests : IPluginScripts, IPluginStorage, IPluginWeb, IPluginData
{
    readonly Dictionary<string, string> scripts = [];
    readonly Dictionary<(string, string), string> storage = [];
    readonly List<string> callers = [];
    Action? onRead;

    public PluginScript GetScript(string id) =>
        new(scripts[id], JsonSerializer.SerializeToElement(new { key = true, label = "demo" }));
    public string? Get(string id, string key) => storage.GetValueOrDefault((id, key));
    void IPluginStorage.Set(string id, string key, string? value)
    {
        if (value == null) storage.Remove((id, key));
        else storage[(id, key)] = value;
    }

    public JsonElement Fetch(string id, string url, string? secretKey)
    {
        callers.Add(id);
        if (url != "https://example.org/" || secretKey != "key") throw new UnauthorizedAccessException();
        return JsonSerializer.SerializeToElement(new { status = 200, body = "demo" });
    }

    public JsonElement Read(string id, string method)
    {
        callers.Add(id);
        onRead?.Invoke();
        if (method != "readings") throw new UnauthorizedAccessException("private diagnostic");
        return JsonSerializer.SerializeToElement(new { cpu_percent = 50 });
    }

    PluginEngine Start() => new(this, this, this, this);

    [Fact]
    public async Task BrokerUsesCallerIdentityAndFreshCopies()
    {
        using var engine = Start();
        scripts["demo"] = """
            let updates = 0;
            onUpdate(now => {
                if (!Object.isFrozen(settings) || settings.key !== true) throw 1;
                let denied;
                try { agents(); } catch (e) { denied = e; }
                if (denied !== "denied") throw 2;
                readings().cpu_percent = 70;
                if (readings().cpu_percent !== 50) throw 3;
                storage.set("counter", String(++updates));
                if (updates === 1) {
                    show({title: fetch("https://example.org/", "key").body,
                        rows:[{type:"text", text:storage.get("counter")}]});
                    clearAlert();
                } else if (now === 3000) show(null);
            });
            """;
        scripts["other"] = "onUpdate(() => { if(storage.get('counter') !== null) throw 1; })";
        PluginOutput? result = null;
        Assert.Null(await engine.TickAsync("demo", 1000, output => result = output));
        Assert.Equal("demo", result!.Page.GetProperty("title").GetString());
        Assert.Equal("1", result.Page.GetProperty("rows")[0].GetProperty("text").GetString());
        Assert.Equal(JsonValueKind.Null, result.Alert.ValueKind);
        Assert.Equal(4, callers.Count);
        Assert.All(callers, id => Assert.Equal("demo", id));
        int? process = engine.ProcessId;
        Assert.Null(await engine.TickAsync("other", 1000, _ => { }));
        Assert.Null(await engine.TickAsync("demo", 2000, output => result = output));
        Assert.Equal(JsonValueKind.Undefined, result.Page.ValueKind);
        Assert.Equal(JsonValueKind.Undefined, result.Alert.ValueKind);
        Assert.Equal("2", Get("demo", "counter"));
        Assert.Null(await engine.TickAsync("demo", 3000, output => result = output));
        Assert.Equal(JsonValueKind.Null, result.Page.ValueKind);
        Assert.Equal(process, engine.ProcessId);
    }

    [Fact]
    public async Task LimitsAndInvalidCallsStopOnlyTheFaultingEngine()
    {
        using var engine = Start();
        scripts["ok"] = "onUpdate(()=>{})";
        Assert.Null(await engine.TickAsync("ok", 0, _ => { }));
        string[] sources =
        [
            "while(true) {}",
            "onUpdate(()=>{ while(true) {} })",
            "onUpdate(()=>new Array(1000000000).fill(1))",
            "onUpdate(()=>{ let a=[]; for(let i=0;i<2000;i++) a.push('x'.repeat(10000)); })",
            "function recur(){return recur()} onUpdate(recur)",
            "onUpdate(()=> /^(a+)+$/.test('a'.repeat(100)+'!'))",
            "onUpdate(()=>eval('1'))",
            "onUpdate(()=>new Function('return 1'))",
            "onUpdate(()=>System.IO.File)",
            "onUpdate(()=>settings.GetType())",
            "onUpdate(()=>__call('{}'))",
            "onUpdate(async ()=>1)",
            "onUpdate(()=>{show(null);show(null)})",
            "onUpdate(()=>{for(let i=0;i<33;i++) readings()})",
            "onUpdate(()=>{}); onUpdate(()=>{})",
            "try { readings(); } catch {} onUpdate(()=>{})"
        ];
        foreach (var source in sources)
        {
            scripts["bad"] = source;
            bool committed = false;
            var failure = await engine.TickAsync("bad", 0, _ => committed = true);
            Assert.True(failure != null && !committed, source);
            Assert.Null(await engine.TickAsync("ok", 1, _ => { }));
            await engine.ResetAsync("bad");
        }
        Assert.Equal(32, callers.Count);
    }

    [Fact]
    public async Task WatchdogRecoversFromKilledHelperAndJobClosesOnDispose()
    {
        using var engine = Start();
        scripts["other"] = "let n=0; onUpdate(()=>storage.set('n',String(++n)))";
        scripts["victim"] = "onUpdate(()=>readings())";
        Assert.Null(await engine.TickAsync("other", 0, _ => { }));
        using var first = Process.GetProcessById(engine.ProcessId!.Value);
        onRead = () => first.Kill();
        var failure = await engine.TickAsync("victim", 1000, _ => { });
        Assert.Equal("host", failure?.Code);
        Assert.Null(await engine.TickAsync("other", 2000, _ => { }));
        Assert.Equal("1", Get("other", "n"));
        using var next = Process.GetProcessById(engine.ProcessId!.Value);
        engine.Dispose();
        Assert.True(next.WaitForExit(5000));
    }

    [Fact]
    public async Task NativeWorkBeyondTheScriptLimitsCostsAKill()
    {
        var lost = new List<string>();
        using var engine = new PluginEngine(this, this, this, this) { Lost = lost.Add };
        scripts["other"] = "onUpdate(()=>{})";
        scripts["demo"] = "onUpdate(now=>{ if (now > 0) BigInt('0x'+'f'.repeat(4e6)).toString() })";
        Assert.Null(await engine.TickAsync("other", 0, _ => { }));
        Assert.Null(await engine.TickAsync("demo", 0, _ => { }));
        var failure = await engine.TickAsync("demo", 1000, _ => { });
        Assert.Equal(("limit", 1), (failure?.Code, failure?.Kills));
        Assert.Equal(["demo", "other"], lost.Order());
        Assert.Null(await engine.TickAsync("other", 2000, _ => { }));
    }

    [Fact]
    public async Task WatchdogKillsHelperStalledDuringExchange()
    {
        using var engine = Start();
        scripts["demo"] = "onUpdate(()=>readings())";
        using var resume = new ManualResetEventSlim();
        using var finished = new ManualResetEventSlim();
        onRead = () =>
        {
            resume.Wait(TimeSpan.FromSeconds(15));
            finished.Set();
        };
        var tick = engine.TickAsync("demo", 0, _ => { });
        using var child = Process.GetProcessById(engine.ProcessId!.Value);
        try
        {
            var failure = await tick.WaitAsync(TimeSpan.FromSeconds(12));
            Assert.Equal("limit", failure?.Code);
            Assert.True(child.WaitForExit(2000));
        }
        finally { resume.Set(); }
        Assert.True(finished.Wait(2000));
        onRead = null;
        Assert.Null(await engine.TickAsync("demo", 30000, _ => { }));
    }

    [Fact]
    public async Task FaultsBackOffAndDisableUntilReset()
    {
        using var engine = Start();
        scripts["demo"] = "onUpdate(()=>show(null))";
        var fault = await engine.TickAsync("demo", 0, _ => throw new InvalidDataException());
        Assert.Equal(1, fault?.Count);
        Assert.Equal(fault, await engine.TickAsync("demo", 29999, _ => { }));
        Assert.Null(await engine.TickAsync("demo", 30000, _ => { }));
        await engine.ResetAsync("demo");
        scripts["demo"] = "onUpdate(()=>{throw 'private'})";
        for (int i = 1; i <= 3; i++)
        {
            fault = await engine.TickAsync("demo", i * 30000, _ => { });
            Assert.Equal(i, fault?.Count);
            Assert.Equal("script", fault?.Code);
        }
        Assert.True(fault?.Disabled);
        scripts["demo"] = "onUpdate(()=>{})";
        Assert.Equal(fault, await engine.TickAsync("demo", 200000, _ => { }));
        await engine.ResetAsync("demo");
        Assert.Null(await engine.TickAsync("demo", 200001, _ => { }));
    }

    [Fact]
    public void HelperJobTakesNoSecondProcess()
    {
        using var helper = new PluginProcess();
        using var other = Process.Start(new ProcessStartInfo("cmd.exe", "/d /c pause")
            { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true })!;
        const System.Reflection.BindingFlags hidden = System.Reflection.BindingFlags.NonPublic |
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Static;
        try
        {
            object job = typeof(PluginProcess).GetField("job", hidden)!.GetValue(helper)!;
            Assert.False((bool)typeof(PluginProcess).GetMethod("AssignProcessToJobObject", hidden)!
                .Invoke(null, [job, other.SafeHandle])!);
            Assert.False(helper.Child.HasExited);
        }
        finally { if (!other.HasExited) other.Kill(); }
    }

    [Fact]
    public void UnexpectedCommandsTerminateTheHelper()
    {
        using var helper = new PluginProcess();
        helper.Pipe.Send(new { op = "tick", id = "unloaded", now = 0 });
        Assert.True(helper.Child.WaitForExit(5000));
        Assert.Equal(1, helper.Child.ExitCode);
    }

    [Fact]
    public void RejectsOversizeDuplicateAndDeepMessages()
    {
        static JsonElement Read(string line) =>
            new PluginPipe(new MemoryStream(Encoding.UTF8.GetBytes(line + "\n")), Stream.Null).Read();
        Assert.Throws<InvalidDataException>(() => Read("{}" + new string(' ', 524287)));
        Assert.Throws<InvalidDataException>(() => Read("{}\n{}"));
        Assert.ThrowsAny<JsonException>(() => Read("""{"op":"done","page":{"a":1,"a":2}}"""));
        Assert.ThrowsAny<JsonException>(() => Read("""{"op":"done","page":[[[[[[[[[[]]]]]]]]]]}"""));
        Assert.Throws<InvalidDataException>(() => PluginPipe.CheckScript(new string('ą', 25001), Read("{}")));
    }
}
