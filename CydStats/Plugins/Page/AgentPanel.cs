using System.Windows.Automation;

namespace CydStats;

public partial class MainWindow
{
    // Connect and Disconnect for each coding tool, on the card of the agent status plugin.
    sealed class AgentPanel
    {
        sealed record Row(AgentConnection Tool, TextBlock State, Button Connect, Button Disconnect);

        readonly MainWindow window;
        readonly AgentService agents;
        readonly TextBlock error = Note("");
        readonly Button retry;
        readonly List<Row> rows = [];
        int reading;

        public StackPanel View { get; } = new() { Margin = new Thickness(0,6,0,-4) };

        public AgentPanel(MainWindow window, AgentService agents)
        {
            this.window = window;
            this.agents = agents;
            error.Foreground = Amber;
            retry = window.ActionButton("Try again", (_, _) => window.FollowAgents());
            AutomationProperties.SetName(retry, "Try to receive agent updates again");
            View.Children.Add(error);
            View.Children.Add(Buttons(retry));
            foreach (var tool in agents.Connections)
            {
                var connect = Action("Connect", tool, Connect);
                var disconnect = Action("Disconnect", tool, Disconnect);
                var state = Note("Checking");
                state.Margin = new Thickness(0,2,0,8);
                rows.Add(new(tool, state, connect, disconnect));
                var name = Label(tool.Name, bold: true);
                name.Margin = new Thickness(0,8,0,0);
                foreach (var item in new UIElement[] { name, state, Buttons(connect, disconnect) }) View.Children.Add(item);
            }
            View.IsVisibleChanged += (_, _) => { if (View.IsVisible) Refresh(); };
            ShowError();
            Refresh();
        }

        Button Action(string text, AgentConnection tool, Action<AgentConnection> run)
        {
            var button = window.ActionButton(text, (_, _) => run(tool));
            button.Padding = new Thickness(12,7,12,7);
            AutomationProperties.SetName(button, $"{text} {tool.Name}");
            return button;
        }

        public void ShowError()
        {
            error.Text = agents.Error;
            error.Visibility = retry.Visibility = agents.Error == "" ? Visibility.Collapsed : Visibility.Visible;
        }

        // The tools can change their files at any time, so this is read again whenever the page opens.
        async void Refresh()
        {
            int request = ++reading;
            IReadOnlyList<AgentLinkStatus> list;
            try { list = await agents.StatusAsync(); }
            catch (Exception ex) { list = [.. rows.Select(_ => new AgentLinkStatus(AgentLinkState.Problem, ex.Message))]; }
            if (request != reading || window.closed) return;
            foreach (var (row, status) in rows.Zip(list))
            {
                row.State.Text = status.Message;
                row.State.Foreground = status.State switch
                {
                    AgentLinkState.Connected => Mint,
                    AgentLinkState.Outdated or AgentLinkState.Problem => Amber,
                    _ => Muted
                };
                string text = status.State == AgentLinkState.Outdated ? "Reconnect" : "Connect";
                row.Connect.Content = text;
                AutomationProperties.SetName(row.Connect, $"{text} {row.Tool.Name}");
            }
        }

        async void Connect(AgentConnection tool)
        {
            await window.ChangePlugins(async _ =>
            {
                var edit = await agents.PreviewConnectAsync(tool);
                if (!edit.HasChanges) return $"{tool.Name} is already connected. Nothing was changed.";
                bool exists = File.Exists(edit.File);
                if (!window.Ask(AgentText.Connect(tool, edit, agents.Address, exists)) || window.quitting) return "Nothing was changed.";
                return AgentText.Done(tool, edit, exists ? await Task.Run(edit.Apply) : await Created(edit), true);
            });
            Refresh();
        }

        // Without an earlier file there is nothing worth offering as a backup.
        static async Task<string?> Created(AgentEdit edit)
        {
            await Task.Run(edit.Apply);
            return null;
        }

        async void Disconnect(AgentConnection tool)
        {
            await window.ChangePlugins(async _ =>
            {
                var edit = await Task.Run(tool.PreviewDisconnect);
                if (!edit.HasChanges) return $"{tool.Name} is not connected. Nothing was changed.";
                if (!window.Ask(AgentText.Disconnect(tool, edit)) || window.quitting) return "Nothing was changed.";
                return AgentText.Done(tool, edit, await Task.Run(edit.Apply), false);
            });
            Refresh();
        }
    }
}