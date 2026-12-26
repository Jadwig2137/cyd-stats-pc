using System.ComponentModel;
using static CydStats.PluginPipe;

namespace CydStats;

// One serialized runner owns this instance. Reload surviving scripts on their
// next tick so a crashed helper cannot replay stale settings or removed grants.
public sealed class PluginEngine(IPluginScripts scripts, IPluginData data, IPluginStorage storage, IPluginWeb web)
    : IDisposable
{
    readonly Dictionary<string, PluginFailure> failures = [];
    readonly Dictionary<string, int> kills = [];
    readonly HashSet<string> loaded = [];
    PluginProcess? helper;
    internal int? ProcessId => helper?.Child.Id;
    internal Func<PluginProcess> Launch { get; init; } = () => new();
    // Called for every plugin whose script was lost with the helper.
    internal Action<string>? Lost { get; init; }

    // The runner validates and commits both outputs in accept, or throws.
    // On failure it clears output and persists Disabled until manual re-enable.
    public async Task<PluginFailure?> TickAsync(string id, long now, Action<PluginOutput> accept)
    {
        failures.TryGetValue(id, out var previous);
        if (previous != null && (previous.Disabled || now < previous.RetryAt)) return previous;
        string code = "invalid";
        try
        {
            if (helper?.Child.HasExited == true) Stop();
            bool fresh = !loaded.Contains(id);
            if (fresh)
            {
                var (source, settings) = scripts.GetScript(id);
                CheckScript(source, settings);
                helper ??= Launch();
                await Command(id, new { op = "load", id, source, settings });
                loaded.Add(id);
            }
            var result = await Command(id, new { op = "tick", id, now }, true);
            // A new script does not know what an earlier one left on the display, so it would never clear it.
            if (fresh) result = new(OrNull(result.Page), OrNull(result.Alert));
            accept(result);
            failures.Remove(id);
            return null;
        }
        catch (ScriptFailure ex) { code = ex.Message; }
        catch (TimeoutException) { code = "limit"; }
        catch (Exception ex) when (ex is IOException or Win32Exception) { code = "host"; }
        catch (Exception) { }
        await Unload(id);
        return failures[id] = new(code, (previous?.Count ?? 0) + 1, now + 30000, kills.GetValueOrDefault(id));
    }

    static JsonElement OrNull(JsonElement output) =>
        output.ValueKind == JsonValueKind.Undefined ? JsonSerializer.SerializeToElement<object?>(null) : output;

    public async Task ResetAsync(string id)
    {
        failures.Remove(id);
        await Unload(id);
        ForgetKills(id);
    }

    public void ForgetKills(string id) => kills.Remove(id);

    // A configuration change keeps the count and pause of earlier failures.
    public Task ReloadAsync(string id) => Unload(id);

    async Task Unload(string id)
    {
        if (helper?.Child.HasExited == true) Stop(); // Between calls, so nobody's fault.
        if (!loaded.Remove(id)) return;
        try { await Command(id, new { op = "unload", id }); }
        catch { Stop(); }
    }

    sealed class ScriptFailure(string code) : Exception(code);

    async Task<PluginOutput> Command(string id, object message, bool tick = false)
    {
        var pipe = helper!.Pipe;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var token = timeout.Token;
        try
        {
            // Redirected anonymous pipes are synchronous on Windows. Closing
            // the job unblocks a stuck read or write, even during startup.
            return await Task.Run(() =>
            {
                pipe.Send(message);
                int calls = 0;
                while (true)
                {
                    var reply = pipe.Read();
                    token.ThrowIfCancellationRequested();
                    switch (Text(reply.GetProperty("op"), 6))
                    {
                        case "call" when tick && ++calls <= 32:
                            string method = CheckCall(reply);
                            pipe.Send(Respond(id, method, reply.GetProperty("args")));
                            break;
                        case "done":
                            foreach (var field in reply.EnumerateObject())
                                Require(field.Name == "op" || tick && field.Name is "page" or "alert");
                            reply.TryGetProperty("page", out var page);
                            reply.TryGetProperty("alert", out var alert);
                            return new PluginOutput(page, alert);
                        case "failed":
                            Fields(reply, "op", "code");
                            string code = Text(reply.GetProperty("code"), 7);
                            Require(code is "script" or "limit" or "invalid");
                            throw new ScriptFailure(code);
                        default: throw new InvalidDataException();
                    }
                }
            }, token).WaitAsync(token);
        }
        catch (ScriptFailure)
        {
            loaded.Remove(id);
            throw;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            Kill(id);
            throw new TimeoutException();
        }
        catch
        {
            Kill(id);
            throw new IOException();
        }
    }

    object Respond(string id, string method, JsonElement args)
    {
        try
        {
            object? value;
            switch (method)
            {
                case "storage.get":
                    value = storage.Get(id, args[0].GetString()!);
                    break;
                case "storage.set":
                    storage.Set(id, args[0].GetString()!, args[1].GetString());
                    value = null;
                    break;
                case "fetch":
                    value = web.Fetch(id, args[0].GetString()!, args.GetArrayLength() == 2 ? args[1].GetString() : null);
                    break;
                default:
                    value = data.Read(id, method);
                    break;
            }
            return new { op = "result", value };
        }
        catch (Exception ex)
        {
            string code = ex switch
            {
                UnauthorizedAccessException => "denied",
                ArgumentException or InvalidDataException => "invalid",
                _ => "unavailable"
            };
            return new { op = "error", code };
        }
    }

    void Kill(string id)
    {
        kills[id] = kills.GetValueOrDefault(id) + 1;
        Stop();
    }

    void Stop()
    {
        helper?.Dispose();
        helper = null;
        var lost = loaded.ToArray();
        loaded.Clear();
        foreach (string id in lost) Lost?.Invoke(id);
    }

    public void Dispose() => Stop();
}
