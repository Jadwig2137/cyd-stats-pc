using CydStats.Plugins;

namespace CydStats;

// Pages and alerts are in the configured order. Choosing between them is the sender's job.
public sealed record PluginSnapshot(IReadOnlyList<PluginPage> Pages, IReadOnlyList<PluginAlert> Alerts);

// The files of a broken plugin are damaged. It never runs and can only be removed.
public enum PluginState { Off, Running, Retrying, Failed, Broken }

// Settings holds plain values, and only true or false for a secret.
public sealed record PluginStatus(PluginManifest Manifest, bool Enabled, PluginState State, string Error,
    JsonElement Settings);

// The gate keeps configuration changes and script calls apart, so grants never change
// during a call. Snapshot and Plugins need no gate: telemetry never waits for a plugin.
public sealed class PluginRunner : IAsyncDisposable
{
    const long RetryDelay = 30000;
    const long FinishedLifetime = 300000;
    readonly PluginStore store;
    readonly TimeProvider clock;
    readonly PluginAccess access;
    readonly PluginEngine engine;
    readonly SemaphoreSlim gate = new(1, 1);
    readonly CancellationTokenSource stop = new();
    readonly Dictionary<string, PluginDisplay> displays = [];
    readonly Dictionary<string, PluginFailure> faults = [];
    volatile IReadOnlyList<InstalledPlugin> installed = [];
    volatile PluginSnapshot snapshot = new([], []);
    volatile IReadOnlyList<PluginStatus> plugins = [];
    Task loop = Task.CompletedTask;

    public PluginSnapshot Snapshot => snapshot;
    public IReadOnlyList<PluginStatus> Plugins => plugins;

    // Raised on a background thread after the property changed.
    public event Action? SnapshotChanged;
    public event Action? PluginsChanged;

    internal Func<PluginWebBroker> OpenWeb { get; init; } = () => new();
    internal Func<PluginProcess> Launch { get; init; } = () => new();
    internal int? HelperId => engine.ProcessId;

    public PluginRunner(PluginStore store, IPluginSources sources, TimeProvider? clock = null)
    {
        this.store = store;
        this.clock = clock ?? TimeProvider.System;
        access = new(store, sources, Find, () => OpenWeb!());
        engine = new(access, access, access, access) 
        {
            Launch = () => Launch!(),
            // The scripts start again without their variables, so nobody would end what they showed.
            Lost = id => displays.Remove(id)
        };
        Refresh();
        Publish();
    }

    public void Start() => loop = Task.Run(async () =>
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1), clock);
        while (await timer.WaitForNextTickAsync(stop.Token)) await TickAsync();
    });

    internal async Task TickAsync()
    {
        foreach (var plugin in installed)
            if (plugin.Enabled && !stop.IsCancellationRequested)
                await Exclusive(() => Tick(plugin.Manifest.Id));
    }

    // Reads a folder or a .cydplugin file. Show the plan, then pass it to InstallAsync.
    public Task<PluginInstallPlan> PreviewAsync(string path) => Task.Run(() =>
        store.Preview(Directory.Exists(path) ? PluginPackage.ReadFolder(path) : PluginPackage.ReadArchive(path)));

    public Task InstallAsync(PluginInstallPlan plan, bool approvePermissions = false, bool confirmUpdate = false) =>
        Exclusive(async () =>
        {
            store.Install(plan, approvePermissions, confirmUpdate);
            await Replace(plan.Manifest.Id);
        });

    // Only for packages bundled with the app.
    public Task InstallBundledAsync(PluginPackage package) => Exclusive(async () =>
    {
        string id = package.Manifest.Id;
        var version = Find(id)?.Manifest.Version;
        if (store.InstallBundled(package).Manifest.Version != version) await Replace(id);
    });

    public Task RemoveAsync(string id) => Exclusive(async () =>
    {
        store.Remove(id);
        await Forget(id);
        Refresh();
    });

    public Task SetEnabledAsync(string id, bool enabled) => Exclusive(async () =>
    {
        if (Find(id)?.Enabled == enabled) return;
        store.SetEnabled(id, enabled);
        await Forget(id);
        Refresh();
    });

    public Task ReorderAsync(IReadOnlyList<string> ids) => Exclusive(() =>
    {
        store.SetOrder(ids);
        Refresh();
        return Task.CompletedTask;
    });

    public Task SetSettingAsync(string id, string key, JsonElement value) =>
        Configure(id, () => store.SetSetting(id, key, value));

    public Task ResetSettingAsync(string id, string key) => Configure(id, () => store.ResetSetting(id, key));

    // An empty value clears the secret.
    public Task SetSecretAsync(string id, string key, string value) =>
        Configure(id, () => store.SetSecret(id, key, value));

    Task Configure(string id, Action change) => Exclusive(async () =>
    {
        change();
        await Reload(id);
        Refresh();
    });

    async Task Replace(string id)
    {
        await Reload(id);
        engine.ForgetKills(id);
        displays.Remove(id);
        Refresh();
    }

    // Only a successful tick or turning the plugin on or off ends a row of failures, not a configuration change.
    async Task Reload(string id)
    {
        access.CancelWeb(id);
        await engine.ReloadAsync(id);
    }

    async Task Forget(string id)
    {
        access.CancelWeb(id);
        await engine.ResetAsync(id);
        displays.Remove(id);
        faults.Remove(id);
    }

    async Task Tick(string id)
    {
        long now = Now;
        if (Find(id) is not { Enabled: true } plugin ||
            faults.TryGetValue(id, out var previous) && now < previous.RetryAt) return;
        var display = displays.GetValueOrDefault(id) ?? new();
        var failure = await engine.TickAsync(id, now, output => display = display.Apply(plugin.Manifest, output, now));
        if (failure == null)
        {
            displays[id] = display;
            faults.Remove(id);
            return;
        }
        displays.Remove(id);
        access.CancelWeb(id);
        // A hang uses up seconds before it is noticed. The pause starts now.
        faults[id] = failure with { RetryAt = Now + RetryDelay };
        if (!failure.Disabled) return;
        installed = installed.Select(item => item == plugin ? item with { Enabled = false } : item).ToArray();
        try { store.SetEnabled(id, false); }
        catch (Exception) { } // It still stays off until the app restarts.
    }

    long Now => clock.GetUtcNow().ToUnixTimeMilliseconds();

    InstalledPlugin? Find(string id) => installed.FirstOrDefault(plugin => plugin.Manifest.Id == id);

    void Refresh() => installed = store.List().Select(plugin => new InstalledPlugin(plugin.Manifest, plugin.Source,
        plugin.Enabled && plugin.Error == "", JsonSerializer.SerializeToElement(plugin.Settings), plugin.Error)).ToArray();

    Task Exclusive(Func<Task> action) => Task.Run(async () =>
    {
        bool shown = false, listed = false;
        await gate.WaitAsync();
        try
        {
            ObjectDisposedException.ThrowIf(stop.IsCancellationRequested, this);
            await action();
        }
        finally
        {
            (shown, listed) = Publish();
            gate.Release();
            if (shown) Notify(SnapshotChanged);
            if (listed) Notify(PluginsChanged);
        }
    });

    (bool Shown, bool Listed) Publish()
    {
        long now = Now;
        var current = installed.Select(plugin => displays.GetValueOrDefault(plugin.Manifest.Id)).ToArray();
        var next = new PluginSnapshot(current.Select(display => display?.Page).OfType<PluginPage>().ToArray(),
            // The script's alert is kept after it expires, so repeating the same key cannot bring it back.
            current.Select(display => display?.Alert).OfType<PluginAlert>()
                .Where(alert => alert.Level != "finished" || now - alert.Since < FinishedLifetime).ToArray());
        var list = installed.Select(Describe).ToArray();
        bool shown = !next.Pages.SequenceEqual(snapshot.Pages) || !next.Alerts.SequenceEqual(snapshot.Alerts);
        bool listed = !list.SequenceEqual(plugins);
        if (shown) snapshot = next;
        if (listed) plugins = list;
        return (shown, listed);
    }

    PluginStatus Describe(InstalledPlugin plugin)
    {
        if (plugin.Error != "") return new(plugin.Manifest, false, PluginState.Broken, plugin.Error, plugin.Settings);
        var fault = faults.GetValueOrDefault(plugin.Manifest.Id);
        var state = fault == null ? plugin.Enabled ? PluginState.Running : PluginState.Off
            : plugin.Enabled ? PluginState.Retrying : PluginState.Failed;
        string error = fault?.Code switch
        {
            null => "",
            "script" => "The plugin script reported an error.",
            "limit" => "The plugin took too long or used too much memory.",
            "host" => "The plugin process stopped unexpectedly.",
            _ => "The plugin sent something that is not allowed."
        };
        if (state == PluginState.Retrying) error += " It will be tried again after 30 seconds.";
        if (state == PluginState.Failed) error += fault!.Count < 3
            ? " This happened 3 times, so it was turned off." : " It failed 3 times in a row and was turned off.";
        return new(plugin.Manifest, plugin.Enabled, state, error, plugin.Settings);
    }

    static void Notify(Action? changed)
    {
        try { changed?.Invoke(); }
        catch (Exception) { } // A listener must not stop the plugins.
    }

    // Waits for a running call, which can take seconds. When the app just exits,
    // Windows ends the helper with it and there is no need to wait.
    public async ValueTask DisposeAsync()
    {
        stop.Cancel();
        await loop.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        await gate.WaitAsync();
        try
        {
            access.CancelWeb();
            engine.Dispose();
        }
        finally { gate.Release(); }
    }
}
