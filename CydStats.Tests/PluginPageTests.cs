using System.IO;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using CydStats.Plugins;

namespace CydStats.Tests;

// The real page on a real store in a temporary folder. The window is never shown.
[Collection("Window")]
public sealed partial class PluginPageTests : IDisposable
{
    const string Show = "onUpdate(()=>show({title:'Demo',rows:[{type:'divider'}]}))";
    const string Fields = """
        [{"key":"city","label":"City","type":"text","default":"Warsaw"},
         {"key":"loud","label":"Loud","type":"boolean"},
         {"key":"count","label":"Count","type":"integer","default":3,"min":1,"max":9},
         {"key":"token","label":"API key","type":"secret"}]
        """;
    readonly string root = Path.Combine(Path.GetTempPath(), "cyd-page-" + Guid.NewGuid().ToString("N"));
    readonly List<PluginPrompt> prompts = [];
    bool answer = true;
    AgentService? agents;
    PluginService service = null!;
    MainWindow window = null!;

    public PluginPageTests() => Directory.CreateDirectory(root);
    public void Dispose() => Directory.Delete(root, true);

    string StoreFolder => Path.Combine(root, "store");
    string SettingsFile => Path.Combine(root, "settings.json");
    PluginRunner Runner => service.Runner!;
    string[] Ids => [.. Runner.Plugins.Select(plugin => plugin.Manifest.Id)];
    PluginStatus Status(string id) => Runner.Plugins.Single(plugin => plugin.Manifest.Id == id);

    void OnPage(Func<Task> test)
    {
        Exception? error = null;
        var thread = new Thread(() =>
        {
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
            var frame = new DispatcherFrame();
            async void Run()
            {
                try
                {
                    service = new PluginService(StoreFolder) { Agents = agents?.Tracker };
                    window = new MainWindow(true, service, SettingsFile, agents) { Ask = prompt => { prompts.Add(prompt); return answer; } };
                    await service.Open();
                    await Idle();
                    await test();
                }
                catch (Exception ex) { error = ex; }
                finally
                {
                    if (service != null) await service.DisposeAsync();
                    if (agents != null) await agents.DisposeAsync();
                    ((IDisposable?)window?.FindName("Tray"))?.Dispose();
                    frame.Continue = false;
                }
            }
            Run();
            Dispatcher.PushFrame(frame);
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(60)));
        if (error != null) throw new Xunit.Sdk.XunitException(error.ToString());
    }

    static async Task Idle() => await Dispatcher.CurrentDispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);

    T Private<T>(string name) => (T)typeof(MainWindow).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!;
    Settings Read(params string[] sections) => (Settings)typeof(MainWindow)
        .GetMethod("Read", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, [sections])!;
    void Fill(Settings settings) => typeof(MainWindow)
        .GetMethod("Fill", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, [settings, ""]);
    StackPanel Page => Private<StackPanel>("pluginPage");
    string Result => Private<TextBlock>("pluginResult").Text;

    static IEnumerable<DependencyObject> All(DependencyObject parent) =>
        LogicalTreeHelper.GetChildren(parent).OfType<DependencyObject>().SelectMany(child => All(child).Prepend(child));
    static string Words(DependencyObject parent) => string.Join('\n', All(parent).OfType<TextBlock>()
        .Where(text => text.Visibility == Visibility.Visible).Select(text => text.Text));
    T? Find<T>(string name) where T : FrameworkElement => All(Page).OfType<T>()
        .FirstOrDefault(item => AutomationProperties.GetName(item) == name || (item as Button)?.Content as string == name);

    async Task Press(string name)
    {
        var button = Find<ButtonBase>(name) ?? throw new InvalidOperationException("Missing: " + name);
        Assert.True(button.IsEnabled, name + " is disabled");
        if (button is CheckBox box) box.IsChecked = box.IsChecked != true;
        button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        await Settled();
    }
    async Task Settled()
    {
        while (Private<bool>("pluginBusy") || Private<bool>("busy")) await Task.Delay(10);
        await Idle();
    }

    string Package(string id, string version = "1.0.0", string permissions = "{}", string settings = "[]", string name = "Demo")
    {
        string folder = Path.Combine(root, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "manifest.json"), $$"""
            {"format":1,"id":"{{id}}","name":"{{name}}","author":"Example","version":"{{version}}",
             "permissions":{{permissions}},"settings":{{settings}}}
            """);
        File.WriteAllText(Path.Combine(folder, "main.js"), Show);
        return folder;
    }
    async Task Install(string id, string version = "1.0.0", string permissions = "{}", string settings = "[]", string? name = null)
    {
        await window.InstallPlugin(Package(id, version, permissions, settings, name ?? id));
        await Idle();
    }
    static string Text(PluginPrompt prompt) => prompt.Title + "\n" +
        string.Join('\n', prompt.Sections.Select(x => x.Heading + ": " + string.Join(" | ", x.Lines))) + "\n" + string.Join('\n', prompt.Warnings);

    [Fact]
    public void InstallShowsEveryPermissionAndNeedsAYes() => OnPage(async () =>
    {
        const string all = """{"readings":true,"programs":true,"agents":true,"track":true,"wake":true,"hosts":["b.example.com","a.example.com"]}""";
        answer = false;
        await Install("demo", permissions: all, name: "Demo\u202E tool");
        Assert.Empty(Ids);
        Assert.Equal("Nothing was installed.", Result);
        string text = Text(Assert.Single(prompts));
        Assert.StartsWith("Install Demo tool?", text);
        foreach (string part in new[] { "Made by Example", "Version 1.0.0", "PC readings", "Running programs", "Coding agents",
            "Music", "a.example.com | b.example.com", "It may wake the display", "can both read data and use the web" })
            Assert.Contains(part, text);
        answer = true;
        await Install("demo", permissions: all);
        Assert.Equal(["demo"], Ids);
        await Install("quiet");
        text = Text(prompts[^1]);
        Assert.Contains("No data from this PC", text);
        Assert.Contains("It cannot wake", text);
        Assert.Empty(prompts[^1].Warnings);

        const string web = """{"hosts":["a.example.com"]}""";
        await Install("web", permissions: web);
        Assert.Empty(prompts[^1].Warnings);
        await Install("form", permissions: web, settings: """[{"key":"city","label":"City","type":"text"}]""");
        Assert.Contains("including what you enter in its settings", Assert.Single(prompts[^1].Warnings));
        await Install("offline", settings: """[{"key":"city","label":"City","type":"text"}]""");
        Assert.Empty(prompts[^1].Warnings);
    });

    [Fact]
    public void UpdateNamesWhatIsNewAndAsksAgain() => OnPage(async () =>
    {
        const string key = """[{"key":"token","label":"API key","type":"secret"}]""";
        await Install("demo", permissions: """{"hosts":["a.example.com"]}""", settings: key);
        await Runner.SetSecretAsync("demo", "token", "abc");
        answer = false;
        const string more = """{"readings":true,"hosts":["a.example.com","new.example.com"]}""";
        await Install("demo", "1.1.0", more, key);
        Assert.Equal(new Version(1, 0, 0), Status("demo").Manifest.Version);
        string text = Text(prompts[^1]);
        Assert.Contains("Version 1.1.0, replaces version 1.0.0", text);
        Assert.Contains("This update asks for more: PC readings", text);
        Assert.Contains("Website: new.example.com", text);
        Assert.DoesNotContain("Website: a.example.com", text);
        Assert.Contains("Saved keys are deleted", text);
        Assert.Contains("The data this plugin has stored is deleted", text);
        answer = true;
        await Install("demo", "1.1.0", more, key);
        Assert.Equal(new Version(1, 1, 0), Status("demo").Manifest.Version);
        Assert.False(Status("demo").Settings.GetProperty("token").GetBoolean());
        await Install("demo", "1.2.0", more, key);
        Assert.Contains("asks for nothing new", Text(prompts[^1]));
        Assert.DoesNotContain("is deleted", Text(prompts[^1]));
        await Install("demo", "1.2.0", more, key);
        Assert.Equal("An update must have a higher plugin version.", Result);
        Assert.Contains(result(), Words(Page));
        string result() => "version 1.2.0";
    });

    [Fact]
    public void SwitchReorderAndRemove() => OnPage(async () =>
    {
        foreach (string id in new[] { "a", "b", "c" }) await Install(id);
        Assert.False(Find<Button>("Move a up")!.IsEnabled);
        Assert.False(Find<Button>("Move c down")!.IsEnabled);
        await Press("Move c up");
        Assert.Equal(["a", "c", "b"], Ids);
        var names = All(Page).OfType<CheckBox>().Select(AutomationProperties.GetName).ToArray();
        Assert.Equal(["a on", "c on", "b on"], names);
        await Press("a on");
        Assert.Equal((false, PluginState.Off), (Status("a").Enabled, Status("a").State));
        Assert.False(Find<CheckBox>("a on")!.IsChecked);
        await Press("a on");
        Assert.True(Status("a").Enabled);
        answer = false;
        await Press("Remove a");
        Assert.Equal(3, Ids.Length);
        Assert.Equal("Remove a?", prompts[^1].Title);
        answer = true;
        await Press("Remove a");
        Assert.Equal(["c", "b"], Ids);
        Assert.Null(Find<Button>("Remove a"));
    });

    [Fact]
    public void SettingsFormSavesValidValuesAndKeepsDrafts() => OnPage(async () =>
    {
        await Install("demo", permissions: """{"hosts":["a.example.com","b.example.com"]}""", settings: Fields);
        var city = Find<TextBox>("City")!;
        var count = Find<TextBox>("Count (1 to 9)")!;
        Assert.Equal(("Warsaw", "3"), (city.Text, count.Text));
        (city.Text, count.Text) = ("Oslo", "10");
        await Press("Apply plugin settings");
        Assert.Equal("Enter a whole number from 1 to 9 for Count.", Result);
        Assert.Equal("Warsaw", Status("demo").Settings.GetProperty("city").GetString());
        await Press("demo on");
        Assert.Equal(("Oslo", "10"), (city.Text, count.Text));
        count.Text = "07";
        Find<CheckBox>("Loud")!.IsChecked = true;
        await Press("Apply plugin settings");
        var saved = Status("demo").Settings;
        Assert.Equal(("Oslo", true, 7), (saved.GetProperty("city").GetString(), saved.GetProperty("loud").GetBoolean(),
            saved.GetProperty("count").GetInt32()));
        Assert.Equal("7", count.Text);

        var secret = Find<PasswordBox>("API key")!;
        Assert.False(Find<Button>("Clear API key")!.IsEnabled);
        secret.Password = "s3cret";
        answer = false;
        await Press("Save API key");
        Assert.False(Status("demo").Settings.GetProperty("token").GetBoolean());
        Assert.Contains("a.example.com | b.example.com", Text(prompts[^1]));
        answer = true;
        await Press("Save API key");
        Assert.True(Status("demo").Settings.GetProperty("token").GetBoolean());
        Assert.Equal("", secret.Password);
        Assert.DoesNotContain("s3cret", Words(Page) + Private<TextBox>("logBox").Text + Text(prompts[^1]));
        await Press("Clear API key");
        Assert.False(Status("demo").Settings.GetProperty("token").GetBoolean());
        await Press("Use defaults");
        Assert.Equal(("Warsaw", "3"), (city.Text, count.Text));
    });

    [Fact]
    public void BuiltInAndDamagedPlugins() => OnPage(async () =>
    {
        await Runner.InstallBundledAsync(PluginPackage.FromBytes(
            """{"format":1,"id":"slow-pc","name":"Slow PC","author":"CYD","version":"1.0.0"}"""u8, Encoding.UTF8.GetBytes(Show)));
        await Idle();
        Assert.NotNull(Find<CheckBox>("Slow PC on"));
        Assert.Null(Find<Button>("Remove Slow PC"));
        Assert.Contains("Included with CYD Stats", Words(Page));
        await Install("demo");
        foreach (string folder in Directory.GetDirectories(Path.Combine(StoreFolder, "packages")))
            File.WriteAllText(Path.Combine(folder, "main.js"), "x");
        await Runner.ReorderAsync(["demo", "slow-pc"]);
        await Idle();
        Assert.All(Runner.Plugins, plugin => Assert.Equal(PluginState.Broken, plugin.State));
        Assert.Empty(All(Page).OfType<CheckBox>());
        Assert.Null(Find<Button>("Move demo down"));
        Assert.Null(Find<Button>("Remove slow-pc"));
        Assert.Contains("Restart CYD Stats to repair it", Words(Page));
        await Press("Remove demo");
        Assert.Equal(["slow-pc"], Ids);
    });

    [Fact]
    public void SavingSettingsLeavesPluginsAlone() => OnPage(async () =>
    {
        await Install("demo", settings: """[{"key":"city","label":"City","type":"text"}]""");
        await Runner.SetSettingAsync("demo", "city", JsonSerializer.SerializeToElement("Oslo"));
        var runner = Runner;
        for (int i = 0; i < 100 && runner.Snapshot.Pages.Count == 0; i++) await Task.Delay(100);
        var shown = Assert.Single(runner.Snapshot.Pages);
        var rotation = Find<TextBox>("Seconds per plugin page (5 to 300)")!;
        Assert.Equal("15", rotation.Text);
        rotation.Text = "40";
        await Press("Apply rotation time");
        Assert.Equal(40, CydStats.Store.Load(SettingsFile).Plugins.RotationSeconds);

        var imported = new Settings { Display = { TrendSeconds = 300 }, Plugins = { RotationSeconds = 60 } };
        Fill(imported);
        Assert.Null(Read("plugins").Display.TrendSeconds);
        var all = Read();
        Assert.Equal((300, 60), (all.Display.TrendSeconds, all.Plugins.RotationSeconds));
        window.Persist(all);
        Assert.Equal(300, CydStats.Store.Load(SettingsFile).Display.TrendSeconds);
        await Task.Delay(1500);
        Assert.Same(runner, Runner);
        Assert.Same(shown, Assert.Single(Runner.Snapshot.Pages));
        Assert.Equal("Oslo", Status("demo").Settings.GetProperty("city").GetString());
    });

    [Fact]
    public void FailedStartShowsAnErrorAndTheRestWorks()
    {
        Directory.CreateDirectory(StoreFolder);
        File.WriteAllText(Path.Combine(StoreFolder, "private.json"), "{");
        OnPage(async () =>
        {
            Assert.Contains("Plugins could not start.", Words(Page));
            Assert.False(Find<Button>("Install from file")!.IsEnabled);
            Assert.Equal("wifi_only", Read().Connection.Mode);
            File.Delete(Path.Combine(StoreFolder, "private.json"));
            await Press("Try again");
            for (int i = 0; i < 100 && service.Runner == null; i++) await Task.Delay(50);
            await Idle();
            Assert.True(Find<Button>("Install from file")!.IsEnabled);
            Assert.DoesNotContain("could not start", Words(Page));
        });
    }

    [Fact]
    public void PageAndQuestionFitTheWindow() => OnPage(async () =>
    {
        string hosts = "{\"readings\":true,\"hosts\":[" + string.Join(',', Enumerable.Range(0, 8)
            .Select(i => $"\"{string.Join('.', Enumerable.Repeat(new string('a', 60), 4))}{i}.com\"")) + "]}";
        await Install("demo", permissions: hosts, settings: Fields, name: new string('W', 64));
        Assert.Contains("Installed", Result);
        await Press("Details");
        typeof(MainWindow).GetMethod("Open", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, ["Plugins"]);
        Assert.Equal("Plugins", ((TextBlock)window.FindName("TitleText")).Text);
        var content = (FrameworkElement)window.Content;
        Render(content, 1080, 1600, "plugins");
        Assert.True(Page.ActualWidth <= ((FrameworkElement)window.FindName("Scroll")).ActualWidth);
        var dialog = window.CreatePrompt(prompts[^1]);
        var view = (FrameworkElement)dialog.Content;
        Render(view, 560, 640, "prompt");
        var buttons = All(view).OfType<Button>().ToArray();
        var yes = buttons[0];
        Assert.Equal("Allow and install", yes.Content);
        Assert.Same(window.FindResource("Mint"), yes.Background);
        Assert.False(yes.IsDefault);
        Assert.True(buttons[1].IsCancel);
        // The buttons stay in view next to the longest list.
        var corner = yes.TranslatePoint(new Point(yes.ActualWidth, yes.ActualHeight), view);
        Assert.InRange(corner.X, 1, 560);
        Assert.InRange(corner.Y, 1, 640);
    });

    static void Render(FrameworkElement view, int width, int height, string name)
    {
        view.Measure(new Size(width, height));
        view.Arrange(new Rect(0, 0, width, height));
        view.UpdateLayout();
        if (Environment.GetEnvironmentVariable("CYD_PREVIEW_DIR") is not { } folder) return;
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(view);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var file = File.Create(Path.Combine(folder, name + ".png"));
        encoder.Save(file);
    }
}
