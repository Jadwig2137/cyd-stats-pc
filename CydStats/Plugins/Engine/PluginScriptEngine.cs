using Jint;
using Jint.Constraints;
using Jint.Native;
using static CydStats.PluginPipe;

namespace CydStats;

internal sealed class PluginScriptEngine(PluginPipe pipe) : IDisposable
{
    readonly OperationDeadlineConstraint deadline = new();
    readonly CancellationTokenSource cancellation = new();
    Engine engine = null!;
    JsValue tick = JsValue.Undefined;
    int calls;
    public bool BrokenPipe { get; private set; }

    public void Load(string source, JsonElement settings)
    {
        engine = new Engine(options =>
        {
            options.Strict();
            options.DisableStringCompilation();
            options.AgentCanSuspend = false;
            options.AllowClrWrite(false);
            options.Interop.ArrayConversion = ArrayConversionMode.Copy;
            options.TimeoutInterval(TimeSpan.FromSeconds(2));
            options.MaxStatements(50000);
            options.LimitMemory(16000000);
            options.LimitRecursion(64);
            options.MaxArraySize(100000);
            options.RegexTimeoutInterval(TimeSpan.FromMilliseconds(250));
            options.Constraints.StackOverflowGuard = true;
            options.Constraints.PromiseTimeout = TimeSpan.FromSeconds(2);
            options.CancellationToken(cancellation.Token);
            options.Constraint(deadline);
        });
        Begin();
        try
        {
            engine.SetValue("__call", (Func<string, string>)Call);
            engine.SetValue("__settings", settings.GetRawText());
            var finish = engine.Evaluate(Bootstrap);
            engine.Execute(source);
            tick = engine.Invoke(finish);
        }
        finally { End(); }
    }

    public JsonElement Tick(long now)
    {
        calls = 0;
        Begin();
        try
        {
            var result = engine.Invoke(tick, (double)now);
            Require(result.IsString() && result.AsString().Length <= 32768);
            return Parse(Encoding.UTF8.GetBytes(result.AsString()));
        }
        finally { End(); }
    }

    void Begin()
    {
        cancellation.CancelAfter(TimeSpan.FromSeconds(3));
        deadline.Begin(TimeSpan.FromSeconds(3), cancellation.Token);
    }

    void End()
    {
        cancellation.CancelAfter(Timeout.Infinite);
        deadline.End();
    }

    string Call(string json)
    {
        Require(++calls <= 32 && json.Length <= 16384);
        var call = Parse(Encoding.UTF8.GetBytes(json));
        CheckCall(call);
        BrokenPipe = true;
        pipe.Send(call);
        var reply = pipe.Read();
        if (reply.GetProperty("op").ValueEquals("result")) Fields(reply, "op", "value");
        else
        {
            Fields(reply, "op", "code");
            Require(reply.GetProperty("op").ValueEquals("error") &&
                reply.GetProperty("code").GetString() is "denied" or "invalid" or "unavailable");
        }
        BrokenPipe = false;
        return reply.GetRawText();
    }

    public void Dispose()
    {
        engine?.Dispose();
        cancellation.Dispose();
    }

    // Keep the bridge and callback private, even if a script replaces global built-ins.
    const string Bootstrap = """
        ((call, config) => {
            delete globalThis.__call;
            delete globalThis.__settings;
            const {parse, stringify} = JSON;
            const {create, freeze, defineProperty, hasOwn} = Object;
            const expose = (name, value) => defineProperty(globalThis, name, {value});
            let update, loading = true, active = false, invalid = false, output;
            function check(ok) {
                if (!ok) { invalid = true; throw "invalid"; }
            }
            expose("settings", freeze(parse(config)));
            expose("onUpdate", (...args) => {
                check(loading && !update && args.length === 1 && typeof args[0] === "function");
                update = args[0];
            });
            function stage(key, args) {
                check(active && !(key in output) && args.length === 1 &&
                    typeof args[0] === "object");
                output[key] = args[0];
            }
            expose("show", (...args) => stage("page", args));
            expose("alert", (...args) => { check(args[0] !== null); stage("alert", args); });
            expose("clearAlert", (...args) => { check(!args.length); stage("alert", [null]); });
            const broker = (method, count = 0) => (...args) => {
                check(active);
                check(args.length === count || (method === "fetch" && args.length === 2));
                if (count) check(typeof args[0] === "string");
                if (args.length === 2)
                    check(typeof args[1] === "string" || (method === "storage.set" && args[1] === null));
                const request = create(null);
                request.op = "call";
                request.method = method;
                request.args = args;
                const reply = parse(call(stringify(request)));
                if (reply.op === "error") throw reply.code;
                if (method !== "storage.set") return reply.value;
            };
            for (const name of ["readings", "programs", "agents", "track"])
                expose(name, broker(name));
            expose("fetch", broker("fetch", 1));
            expose("storage", freeze({get:broker("storage.get", 1), set:broker("storage.set", 2)}));
            return () => {
                check(update && !invalid);
                loading = false;
                return now => {
                    output = create(null);
                    output.op = "done";
                    active = true;
                    try {
                        const result = update(now);
                        check(!invalid && !(result && typeof result.then === "function"));
                    } finally { active = false; }
                    const json = stringify(output);
                    const saved = parse(json);
                    check(!invalid && (!("page" in output) || hasOwn(saved, "page")) &&
                        (!("alert" in output) || hasOwn(saved, "alert")));
                    return json;
                };
            };
        })(__call, __settings)
        """;
}
