using System.Windows.Input;
using Microsoft.Win32;

namespace CydStats;

public partial class MainWindow
{
    static readonly Brush Amber = ColorOf("#FFB77D");
    readonly StackPanel pluginPage = new(), pluginList = new();
    readonly TextBlock pluginProblem = Note(""), pluginResult = Note(""), pluginsEmpty = Note("");
    readonly Dictionary<string, PluginCard> pluginCards = [];
    Button installFile = null!, installFolder = null!, retryPlugins = null!;
    bool pluginBusy;

    UIElement PluginsPage()
    {
        installFile = ActionButton("Install from file", PickPluginFile, true);
        installFolder = ActionButton("Install from folder", PickPluginFolder);
        retryPlugins = ActionButton("Try again", (_, _) => _ = OpenPlugins());
        pluginProblem.Foreground = Amber;
        foreach (var text in new[] { pluginProblem, pluginResult, pluginsEmpty }) text.Margin = new Thickness(0,0,0,14);
        foreach (var item in new UIElement[] { Buttons(installFile, installFolder), pluginProblem, Buttons(retryPlugins),
            pluginResult, pluginsEmpty, pluginList,
            Group("Rotation", Field("plugins.rotation_seconds", "Seconds per plugin page (5 to 300)")),
            Buttons(ActionButton("Apply rotation time", ApplyRotation)),
            Note("Plugins take turns on the Plugins page of the display, in the order shown here. They keep running while the sender is off.") })
            pluginPage.Children.Add(item);
        plugins.Changed += () => Dispatcher.InvokeAsync(ShowPlugins);
        WatchAgents();
        ShowPlugins();
        return pluginPage;
    }

    async void ApplyRotation(object sender, RoutedEventArgs e) => await Operation(_ =>
    {
        Persist(Read("plugins"));
        Log("Rotation time saved.");
        return Task.CompletedTask;
    }, keepConnection: true);

    async void PickPluginFile(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = "CYD plugins|*.cydplugin", Title = "Install a plugin" };
        if (dialog.ShowDialog(this) == true) await InstallPlugin(dialog.FileName);
    }
    async void PickPluginFolder(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "Choose a folder with manifest.json and main.js" };
        if (dialog.ShowDialog(this) == true) await InstallPlugin(dialog.FolderName);
    }

    internal Task InstallPlugin(string path) => ChangePlugins(async runner =>
    {
        var plan = await runner.PreviewAsync(path);
        if (!Ask(PluginText.Install(plan)) || quitting) return "Nothing was installed.";
        await runner.InstallAsync(plan, approvePermissions: true, confirmUpdate: plan.CurrentVersion != null);
        return $"Installed {PluginText.Name(plan.Manifest)} {plan.Manifest.Version}.";
    });

    // Runs one change at a time. A stuck script can delay it for seconds, so the window stays usable meanwhile.
    // The work returns what to tell the user.
    async Task ChangePlugins(Func<PluginRunner, Task<string>> work)
    {
        if (pluginBusy || quitting || plugins.Runner is not { } runner) return;
        pluginBusy = true;
        var focused = Keyboard.FocusedElement as FrameworkElement;
        pluginPage.IsEnabled = false;
        TellPlugins("Working on it. This can take a few seconds.", Muted);
        try
        {
            string result = await work(runner);
            TellPlugins(result, Mint);
            Log("Plugins: " + result);
        }
        catch (Exception ex) when (!quitting)
        {
            TellPlugins(ex.Message, Amber);
            Log("Plugins: " + ex.Message);
        }
        catch (Exception) { } // The app is closing.
        finally
        {
            pluginBusy = false;
            pluginPage.IsEnabled = true;
            ShowPlugins();
            // Disabling the page and moving a card both drop the keyboard focus.
            if (focused != null && !closed && Keyboard.FocusedElement is null or Window) RestoreFocus(focused);
        }
    }

    void RestoreFocus(FrameworkElement focused)
    {
        if (focused.Focus()) return;
        var card = pluginCards.Values.FirstOrDefault(card => focused.IsDescendantOf(card.View));
        if (card?.FocusFirst() != true) installFile.Focus();
    }

    void TellPlugins(string text, Brush color)
    {
        pluginResult.Text = text;
        pluginResult.Foreground = color;
        pluginResult.Visibility = text == "" ? Visibility.Collapsed : Visibility.Visible;
    }

    // Cards stay in place while their plugin does, so unsaved input and the focus survive state changes.
    void ShowPlugins()
    {
        if (closed) return;
        var runner = plugins.Runner;
        var list = runner?.Plugins ?? [];
        ShowAgents(list);
        pluginProblem.Text = plugins.Error;
        pluginProblem.Visibility = retryPlugins.Visibility = plugins.Error == "" ? Visibility.Collapsed : Visibility.Visible;
        if (pluginResult.Text == "") TellPlugins("", Muted);
        installFile.IsEnabled = installFolder.IsEnabled = runner != null;
        pluginsEmpty.Text = runner == null ? "Starting plugins." : "No plugins installed yet.";
        pluginsEmpty.Visibility = plugins.Error == "" && list.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        foreach (var (id, card) in pluginCards.ToArray())
            if (!list.Any(card.Fits)) pluginCards.Remove(id);
        for (int i = 0; i < list.Count; i++)
        {
            string id = list[i].Manifest.Id;
            if (!pluginCards.TryGetValue(id, out var card)) pluginCards[id] = card = new(this, list[i]);
            card.Show(list[i], i, list.Count);
        }
        var views = list.Select(plugin => pluginCards[plugin.Manifest.Id].View).ToArray();
        if (views.SequenceEqual(pluginList.Children.Cast<UIElement>())) return;
        pluginList.Children.Clear();
        foreach (var view in views) pluginList.Children.Add(view);
    }
}
