using System.Windows.Automation;
using CydStats.Plugins;

namespace CydStats;

public partial class MainWindow
{
    // One plugin in the list.
    sealed class PluginCard
    {
        readonly MainWindow window;
        readonly bool broken;
        readonly TextBlock state = Label("", 13, bold: true), error = Note("");
        readonly CheckBox enabled = new() { Content = "On", Margin = new Thickness(0,0,18,9) };
        readonly Button up, down, details;
        readonly StackPanel more = new() { Visibility = Visibility.Collapsed };
        readonly PluginForm form;
        readonly AgentPanel? agents;
        PluginStatus plugin;

        public Border View { get; }

        public PluginCard(MainWindow window, PluginStatus plugin)
        {
            this.window = window;
            this.plugin = plugin;
            broken = plugin.State == PluginState.Broken;
            var manifest = plugin.Manifest;
            string name = PluginText.Name(manifest);
            Button Action(string text, string spoken, RoutedEventHandler handler)
            {
                var button = window.ActionButton(text, handler);
                button.Padding = new Thickness(12,7,12,7);
                AutomationProperties.SetName(button, spoken);
                return button;
            }
            up = Action("Move up", $"Move {name} up", (_, _) => Move(-1));
            down = Action("Move down", $"Move {name} down", (_, _) => Move(1));
            details = Action("Details", $"Details and settings of {name}", (_, _) => Toggle());
            AutomationProperties.SetName(enabled, $"{name} on");
            enabled.Click += (_, _) => Switch(enabled.IsChecked == true);
            form = new(window, () => this.plugin);

            var row = new WrapPanel { Margin = new Thickness(0,14,0,-9) };
            // Nothing but the id of a damaged plugin is known.
            if (!broken)
                foreach (var item in new UIElement[] { enabled, up, down, details }) row.Children.Add(item);
            if (!manifest.IsBuiltIn) row.Children.Add(Action("Remove", $"Remove {name}", (_, _) => Remove()));
            var title = Label(name, 16, bold: true);
            DockPanel.SetDock(state, Dock.Right);
            state.Margin = new Thickness(14,0,0,0);
            var content = new StackPanel { Children = { new DockPanel { Children = { state, title } } } };
            if (!broken)
            {
                content.Children.Add(Label(PluginText.Origin(manifest), 13, Muted));
                AddSections(more, PluginText.Access(manifest));
                more.Children.Add(form.View);
            }
            error.Foreground = Amber;
            content.Children.Add(error);
            content.Children.Add(row);
            if (!broken && manifest.Id == AgentStatusId && window.agents is { } service)
                content.Children.Add((agents = new(window, service)).View);
            content.Children.Add(more);
            View = PanelFor(content);
        }

        // Another version may have other settings and permissions.
        public bool Fits(PluginStatus other) => other.Manifest.Id == plugin.Manifest.Id &&
            other.Manifest.Version == plugin.Manifest.Version && broken == (other.State == PluginState.Broken);

        public void Show(PluginStatus next, int index, int count)
        {
            plugin = next;
            state.Text = PluginText.State(next.State);
            state.Foreground = next.State switch { PluginState.Running => Mint, PluginState.Off => Muted, _ => Amber };
            error.Text = PluginText.Error(next);
            error.Visibility = error.Text == "" ? Visibility.Collapsed : Visibility.Visible;
            enabled.IsChecked = next.Enabled;
            up.IsEnabled = index > 0;
            down.IsEnabled = index < count - 1;
            form.Show(next.Settings);
        }

        // The last one moved cannot move further, so its button cannot take the focus back.
        public bool FocusFirst() => up.IsEnabled && up.Focus() || down.Focus() || enabled.Focus();

        public void ShowAgentError() => agents?.ShowError();

        void Toggle()
        {
            bool open = more.Visibility != Visibility.Visible;
            more.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
            details.Content = open ? "Hide details" : "Details";
        }

        string Id => plugin.Manifest.Id;
        string Name => PluginText.Name(plugin.Manifest);

        async void Switch(bool on) => await window.ChangePlugins(async runner =>
        {
            await runner.SetEnabledAsync(Id, on);
            return $"{Name} is {(on ? "on" : "off")}.";
        });

        async void Move(int step) => await window.ChangePlugins(async runner =>
        {
            var ids = runner.Plugins.Select(plugin => plugin.Manifest.Id).ToList();
            int from = ids.IndexOf(Id), to = from + step;
            if (from < 0 || to < 0 || to >= ids.Count) return "";
            (ids[from], ids[to]) = (ids[to], ids[from]);
            await runner.ReorderAsync(ids);
            return $"{Name} is now number {to + 1} of {ids.Count}.";
        });

        async void Remove() => await window.ChangePlugins(async runner =>
        {
            if (!window.Ask(PluginText.Remove(plugin.Manifest)) || window.quitting) return "Nothing was removed.";
            string name = Name;
            await runner.RemoveAsync(Id);
            return $"Removed {name}.";
        });
    }
}
