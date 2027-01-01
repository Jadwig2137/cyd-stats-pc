using System.ComponentModel;
using System.Diagnostics;
using System.Security.Cryptography;
using Microsoft.Win32;

namespace CydStats;

public partial class MainWindow : Window
{
    Settings saved = new();
    CancellationTokenSource? active;
    Task? sender;
    Sender? runningSender;
    readonly CpuSource temperatures;
    readonly PluginService plugins;
    readonly ProgramSource programs = new();
    readonly SessionLock? session;
    readonly string settingsFile;
    bool busy, closed, quitting, settingsNotBackedUp;
    readonly CancellationTokenSource lifetime = new();
    const string StartupKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string StartupName = "CYD Stats v3";
    readonly string preference = Path.Combine(Store.Folder, "show-on-taskbar");
    readonly LyricsStore lyricsStore;

    public MainWindow() : this(false) { }

    public MainWindow(bool previewOnly, PluginService? plugins = null, string? settingsFile = null, AgentService? agents = null,
        SessionLock? session = null)
    {
        this.agents = agents ?? (plugins == null ? CreateAgents() : null);
        this.plugins = plugins ?? new(Path.Combine(Store.Folder, "plugins")) { Agents = this.agents!.Tracker, Programs = programs.Read };
        this.settingsFile = settingsFile ?? Store.FileName;
        lyricsStore = new(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(this.settingsFile))!, "lyrics"));
        temperatures = new CpuSource(Log);
        Ask = ShowPrompt;
        InitializeComponent();
        CreatePages();
        this.session = session ?? (previewOnly ? null : new SessionLock(log: Log));
        if (previewOnly)
        {
            Fill(saved);
            return;
        }
        using var run = Registry.CurrentUser.OpenSubKey(StartupKey);
        startup.IsChecked = run?.GetValue(StartupName) != null;
        minimize.IsChecked = !File.Exists(preference);
        var legacy = Store.Repo() is { } repo ? Path.Combine(repo, "config", "settings.json") : null;
        try
        {
            if (File.Exists(Store.FileName)) { saved = Store.Load(Store.FileName); Log("Loaded settings."); }
            else if (File.Exists(legacy))
            {
                saved = Store.Load(legacy);
                Store.Save(saved, Store.FileName);
                Log("Imported a separate copy of the Python settings.");
            }
            else Log("Open Connection to configure your CYD.");
        }
        catch (Exception ex)
        {
            var copy = Store.PreserveInvalid(Store.FileName);
            settingsNotBackedUp = copy == null && File.Exists(Store.FileName);
            Log("Settings unavailable: " + ex.Message + (copy == null ? "" : $" A copy was kept as {Path.GetFileName(copy)}."));
        }
        Fill(saved);
        this.plugins.RotationSeconds = saved.Plugins.RotationSeconds;
        _ = OpenPlugins();
        if (saved.Music.SpectrumDevice.Length > 0) _ = FindOutputs(); // Shows its name instead of its id.
        _ = Task.Run(() => temperatures.Monitor(lifetime.Token));
        _ = Task.Run(() => MonitorLocal(lifetime.Token));
    }

    internal void StartInTray()
    {
        Hide();
        Start();
    }

    async Task MonitorLocal(CancellationToken ct)
    {
        try
        {
            using var hardware = new Hardware();
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
            string? sensorError = null;
            do
            {
                if (!await Dispatcher.InvokeAsync(() => active == null && IsVisible)) continue;
                var sample = Hardware.PollSafely(() => hardware.Poll(new(temperatures.Temperature)), ref sensorError, Log);
                await Dispatcher.InvokeAsync(() =>
                {
                    if (active == null && !quitting)
                        UpdateLive(new(sample, new Track(new()), new(), "", 0, null));
                });
            } while (await timer.WaitForNextTickAsync(ct));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception ex) { Log("Local monitor: " + ex.Message); }
    }

    void Log(string text)
    {
        if (closed) return;
        if (!Dispatcher.CheckAccess()) { Dispatcher.InvokeAsync(() => Log(text)); return; }
        if (!text.StartsWith("Sensors: ", StringComparison.Ordinal)) Status.Text = text;
        if (logBox.Text.Length > 80000) logBox.Text = logBox.Text[^40000..];
        logBox.AppendText($"[{DateTime.Now:HH:mm:ss}] {text}\n");
        logBox.ScrollToEnd();
    }
    internal Sender CreateSender(Action<Live> update) =>
        new(saved.Copy(), update, Log, () => temperatures.Temperature)
        { Plugins = plugins, Session = session, LyricsStore = lyricsStore };
    void Start()
    {
        if (active != null || quitting) return;
        if (string.IsNullOrWhiteSpace(saved.Security.TelemetryToken))
        {
            Log("Set the telemetry token under Connection first.");
            return;
        }
        var owner = active = new CancellationTokenSource();
        var service = runningSender = CreateSender(live => Dispatcher.InvokeAsync(() =>
        {
            if (owner == active && !owner.IsCancellationRequested) UpdateLive(live);
        }));
        Toggle.Content = "Stop sender";
        Connection.Text = "Connecting";
        Log("Sender started.");
        sender = Task.Run(() => service.Run(owner.Token));
        _ = Observe(sender, owner);
    }
    async Task Observe(Task task, CancellationTokenSource owner)
    {
        try { await task; }
        catch (OperationCanceledException) when (owner.IsCancellationRequested) { }
        catch (Exception ex) { Log("Sender stopped: " + ex.Message); }
        if (active == owner) ResetSender();
    }
    void ResetSender()
    {
        runningSender?.Requests.Stop();
        runningSender = null;
        active?.Dispose();
        active = null;
        sender = null;
        Connection.Text = "Sender off";
        Toggle.Content = "Start sender";
        Dot.Fill = Muted;
        Tray.ToolTipText = "CYD Stats v5";
    }
    async Task Stop()
    {
        if (sender == null) return;
        var owner = active;
        active!.Cancel();
        try { await sender; }
        catch (Exception) { /* Observe reports unexpected errors. */ }
        if (active == owner) ResetSender();
    }

    async Task Operation(Func<CancellationToken, Task> work, bool resume = true, bool keepConnection = false)
    {
        if (busy || quitting) return;
        busy = true;
        bool running = active != null;
        Pages.IsEnabled = false;
        Toggle.IsEnabled = false;
        try
        {
            if (!keepConnection) await Stop();
            await work(lifetime.Token);
        }
        catch (Exception ex)
        {
            Log(ex.Message);
            if (!quitting) MessageBox.Show(this, ex.Message, "CYD Stats", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            busy = false;
            Pages.IsEnabled = Toggle.IsEnabled = true;
            if (quitting) Close();
            else if (running && resume) Start();
        }
    }

    internal void Persist(Settings next)
    {
        if (settingsNotBackedUp) Store.SaveAfterFailedLoad(next, settingsFile);
        else Store.Save(next, settingsFile);
        settingsNotBackedUp = false;
        saved = next;
        // Who turns lyrics off does not expect a record of the songs to stay.
        if (!next.Music.Lyrics) lyricsStore.Clear();
        plugins.RotationSeconds = next.Plugins.RotationSeconds;
    }
    async void ToggleSender(object? sender, RoutedEventArgs e)
    {
        if (busy) return;
        if (active != null) await Operation(_ => { Log("Sender stopped."); return Task.CompletedTask; }, false);
        else await Operation(_ =>
        {
            var next = Read();
            if (string.IsNullOrEmpty(next.Security.TelemetryToken)) throw new InvalidDataException("Set the telemetry token under Connection.");
            Persist(next);
            Start();
            return Task.CompletedTask;
        });
    }
    async void Save(object sender, RoutedEventArgs e) => await Operation(_ =>
    {
        Persist(Read());
        if (minimize.IsChecked == true) File.Delete(preference);
        else File.WriteAllText(preference, "");
        using var key = Registry.CurrentUser.CreateSubKey(StartupKey);
        if (startup.IsChecked == true) key.SetValue(StartupName, $"\"{Environment.ProcessPath}\" --tray");
        else key.DeleteValue(StartupName, false);
        Log("Saved settings locally. Use Display to apply screen changes.");
        return Task.CompletedTask;
    });

    Settings DeviceSettings() => Read("connection", "security", "esp32");
    async Task<JsonObject> Query(Settings s, CancellationToken ct, Display? display = null)
    {
        if (runningSender is { } live && live.Matches(s))
            return await live.Requests.Submit(display, ct);
        await Stop();
        return await Task.Run(async () =>
        {
            using var link = new Transport(s, _ => { });
            if (display == null) return await link.Status(ct);
            await link.Send(Op.Display, display.Payload(), ct);
            return new JsonObject();
        }, ct);
    }
    async void Check(object sender, RoutedEventArgs e) => await Operation(async ct =>
    {
        var s = DeviceSettings();
        Log("Checking device…");
        var status = await Query(s, ct);
        Open("Activity");
        Log(status.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        Log($"Connected to {status["model"]}   ·   Firmware {status["firmware"]}   ·   {status["free_heap"]} bytes free");
    }, keepConnection: true);
    async void Discover(object sender, RoutedEventArgs e) => await Operation(async ct =>
    {
        var s = saved.Copy();
        s.Connection.Mode = "wifi_only";
        s.Esp32.Ip = "cyd-pc-stats.local";
        var status = await Query(s, ct);
        var host = (string?)status["ip"];
        ((TextBox)fields["esp32.ip"]).Text = string.IsNullOrEmpty(host) ? s.Esp32.Ip : host;
        Log("CYD discovered. Save settings to keep this address.");
    });
    async void EnableWifi(object sender, RoutedEventArgs e) => await Operation(async ct =>
    {
        var s = DeviceSettings();
        s.Connection.Mode = "wifi_only";
        await Task.Run(() => { using var usb = Usb.Open(s, _ => { }, ct); }, ct);
        ((ComboBox)fields["connection.mode"]).SelectedItem = "wifi_only";
        var next = saved.Copy();
        next.Connection.Mode = "wifi_only";
        Persist(next);
        Log("Enabled Wi-Fi over USB.");
    });
    async void Sync(object sender, RoutedEventArgs e) => await Operation(async ct =>
    {
        var s = DeviceSettings();
        var status = await Query(s, ct);
        var next = saved.Copy();
        next.Display = status["display"]?.Deserialize<Display>(Wire.Json)
            ?? throw new InvalidDataException("Device did not provide display settings.");
        Persist(next);
        Fill(next, "display.");
        Log("Synced display settings from the CYD.");
    }, keepConnection: true);
    async void Apply(object sender, RoutedEventArgs e) => await Operation(async ct =>
    {
        var s = Read("connection","esp32","security","display");
        await Query(s, ct, s.Display);
        var next = saved.Copy();
        next.Display = s.Display;
        Persist(next);
        Log("Display settings applied and saved.");
    }, keepConnection: true);
    void Generate(object sender, RoutedEventArgs e)
    {
        foreach (var name in new[] { "security.telemetry_token", "security.media_control_token" })
            ((PasswordBox)fields[name]).Password = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(24));
        Log("Generated draft tokens. Flash by USB to install them.");
    }
    async void Build(string action)
    {
        if (busy) return;
        var repo = Store.Repo();
        if (repo == null)
        {
            var dialog = new OpenFolderDialog { Title = "Choose the CYD firmware repository" };
            if (dialog.ShowDialog(this) != true) return;
            repo = dialog.FolderName;
        }
        if (action != "build" && MessageBox.Show(this, "Replace firmware on " +
            Value(action == "usb" ? "connection.serial_port" : "esp32.ip") + " using the current settings?",
            "Flash CYD", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        await Operation(async ct =>
        {
            var s = Read();
            Open("Activity");
            await Task.Run(() => Firmware.Run(s, repo, action, Log, ct), ct);
            if (action != "build") Persist(s);
            Log("PlatformIO completed.");
        });
    }

    static string? Pick(string title)
    {
        var dialog = new OpenFileDialog { Filter = "JSON files|*.json", Title = title };
        return dialog.ShowDialog() == true ? dialog.FileName : null;
    }
    void Import(object sender, RoutedEventArgs e)
    {
        try
        {
            if (Pick("Import settings") is not { } path) return;
            Fill(Store.Load(path));
            Log("Imported settings into the form. Save to keep them.");
        }
        catch (Exception ex) { Log(ex.Message); }
    }
    void ImportProfile(object sender, RoutedEventArgs e)
    {
        try
        {
            if (Pick("Load display profile") is not { } path) return;
            var draft = saved.Copy();
            draft.Display = Wire.Parse<Display>(File.ReadAllText(path));
            draft.Display.Validate();
            Fill(draft, "display.");
            Log("Profile loaded. Apply to send to CYD.");
        }
        catch (Exception ex) { Log(ex.Message); }
    }
    void ExportProfile(object sender, RoutedEventArgs e)
    {
        try
        {
            var dialog = new SaveFileDialog { Filter = "Display profile|*.json", FileName = "display.json" };
            if (dialog.ShowDialog() == true) File.WriteAllBytes(dialog.FileName, Wire.Encode(Read("display").Display));
        }
        catch (Exception ex) { Log(ex.Message); }
    }
    void OpenFolder(object sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(Store.Folder);
        Process.Start(new ProcessStartInfo(Store.Folder) { UseShellExecute = true });
    }
    void WindowChanged(object? sender, EventArgs e)
    {
        if (WindowState == WindowState.Minimized && minimize?.IsChecked == true) Hide();
    }
    void Restore(object sender, RoutedEventArgs e) => RestoreDashboard();
    internal void RestoreDashboard()
    {
        if (quitting) return;
        if (!IsVisible) Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
    }
    void Exit(object sender, RoutedEventArgs e) => Close();
    async void ClosingApp(object? sender, CancelEventArgs e)
    {
        if (closed) return;
        e.Cancel = true;
        quitting = true;
        lifetime.Cancel();
        if (busy) return;
        await Stop();
        session?.Dispose();
        // Lets a change in progress finish, but a stuck script must not hold up closing. The helper ends with the app.
        var ending = Task.WhenAll(plugins.DisposeAsync().AsTask(), agents?.DisposeAsync().AsTask() ?? Task.CompletedTask);
        programs.Dispose();
        await Task.WhenAny(ending, Task.Delay(2000));
        closed = true;
        Tray.Dispose();
        _ = Dispatcher.InvokeAsync(Close);
    }
}
