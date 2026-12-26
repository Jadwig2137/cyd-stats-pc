namespace CydStats;

public partial class MainWindow
{
    // Replaced by tests, which cannot answer a dialog.
    internal Func<PluginPrompt, bool> Ask { get; set; }

    bool ShowPrompt(PluginPrompt prompt)
    {
        var dialog = CreatePrompt(prompt);
        dialog.Owner = this;
        return dialog.ShowDialog() == true;
    }

    internal Window CreatePrompt(PluginPrompt prompt)
    {
        var yes = ActionButton(prompt.Yes, (_, _) => { }, true);
        var cancel = ActionButton("Cancel", (_, _) => { });
        cancel.IsCancel = true;
        var dialog = new Window
        {
            Title = prompt.Title, Width = 580, SizeToContent = SizeToContent.Height, MaxHeight = 680,
            ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false, UseLayoutRounding = true,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = Background, Foreground = Foreground, FontFamily = FontFamily, FontSize = FontSize,
            Content = PromptView(prompt, yes, cancel)
        };
        dialog.Resources.MergedDictionaries.Add(Resources);
        yes.Click += (_, _) => dialog.DialogResult = true;
        // Pressing Enter without reading must not agree.
        dialog.Loaded += (_, _) => cancel.Focus();
        return dialog;
    }

    static FrameworkElement PromptView(PluginPrompt prompt, params Button[] buttons)
    {
        var title = Label(prompt.Title, 20, bold: true);
        title.TextWrapping = TextWrapping.Wrap;
        title.Margin = new Thickness(0,0,0,6);
        var details = new StackPanel { Margin = new Thickness(0,0,12,0) };
        AddSections(details, prompt.Sections);
        var footer = new StackPanel();
        foreach (var warning in prompt.Warnings)
        {
            var text = Note("Warning: " + warning);
            text.Foreground = Amber;
            footer.Children.Add(text);
        }
        var row = Buttons(buttons);
        row.HorizontalAlignment = HorizontalAlignment.Right;
        row.Margin = new Thickness(0,20,-9,-9);
        footer.Children.Add(row);
        DockPanel.SetDock(title, Dock.Top);
        DockPanel.SetDock(footer, Dock.Bottom);
        return new DockPanel { Margin = new Thickness(24), Children = { title, footer,
            // Focusable, so that a long list can be scrolled with the arrow keys.
            new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = true, IsTabStop = true,
                Content = details } } };
    }

    static void AddSections(StackPanel target, IReadOnlyList<PluginPromptSection> sections)
    {
        foreach (var section in sections)
        {
            var heading = Label(section.Heading, 13, Muted);
            heading.Margin = new Thickness(0,12,0,2);
            target.Children.Add(heading);
            foreach (var line in section.Lines)
            {
                var text = Label(line);
                text.TextWrapping = TextWrapping.Wrap;
                text.Margin = new Thickness(0,2,0,0);
                target.Children.Add(text);
            }
        }
    }
}
