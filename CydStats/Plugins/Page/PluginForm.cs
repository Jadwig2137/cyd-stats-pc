using System.Globalization;
using System.Windows.Automation;
using CydStats.Plugins;

namespace CydStats;

public partial class MainWindow
{
    // The settings a plugin declares in its manifest. Secrets are saved one by one, because each needs a yes.
    sealed class PluginForm
    {
        readonly MainWindow window;
        readonly Func<PluginStatus> plugin;
        readonly List<(PluginSettingField Field, Control Input)> inputs = [];
        readonly List<(string Key, TextBlock Status, Button Clear)> secrets = [];
        readonly Dictionary<string, string> shown = [];

        public StackPanel View { get; } = new();

        public PluginForm(MainWindow window, Func<PluginStatus> plugin)
        {
            this.window = window;
            this.plugin = plugin;
            var cells = new List<UIElement>();
            var keys = new List<UIElement>();
            foreach (var field in plugin().Manifest.Settings)
            {
                if (field.Type == PluginSettingType.Secret)
                {
                    keys.Add(Secret(field));
                    continue;
                }
                Control input = field.Type == PluginSettingType.Boolean ? new CheckBox { Content = "Enabled" } : new TextBox();
                string label = PluginText.Label(field);
                if (field.Type == PluginSettingType.Integer) label += $" ({field.Min} to {field.Max})";
                inputs.Add((field, input));
                cells.Add(Labeled(label, input));
            }
            if (inputs.Count > 0)
            {
                View.Children.Add(FieldGrid([.. cells]));
                var row = Buttons(window.ActionButton("Apply plugin settings", (_, _) => Apply()),
                    window.ActionButton("Use defaults", (_, _) => Reset()));
                row.Margin = new Thickness(0,14,0,0);
                View.Children.Add(row);
            }
            if (keys.Count > 0) View.Children.Add(FieldGrid([.. keys]));
        }

        StackPanel Secret(PluginSettingField field)
        {
            string label = PluginText.Label(field);
            var input = new PasswordBox { MaxLength = 512 };
            var status = Label("", 13, Muted);
            var save = window.ActionButton("Save key", (_, _) => SaveSecret(field, input));
            var clear = window.ActionButton("Clear key", (_, _) => ClearSecret(field));
            AutomationProperties.SetName(save, "Save " + label);
            AutomationProperties.SetName(clear, "Clear " + label);
            secrets.Add((field.Key, status, clear));
            var cell = Labeled(label, input);
            status.Margin = new Thickness(0,6,0,8);
            cell.Children.Add(status);
            cell.Children.Add(Buttons(save, clear));
            return cell;
        }

        static string Current(Control input) => input is CheckBox box ? box.IsChecked == true ? "true" : "false"
            : ((TextBox)input).Text;

        static string Text(JsonElement value) => value.ValueKind == JsonValueKind.String ? value.GetString()! : value.GetRawText();

        // Input that has not been applied yet stays.
        public void Show(JsonElement settings)
        {
            foreach (var (field, input) in inputs)
            {
                string value = Text(settings.GetProperty(field.Key));
                if (!shown.TryGetValue(field.Key, out var before) || Current(input) == before)
                {
                    if (input is CheckBox box) box.IsChecked = value == "true";
                    else ((TextBox)input).Text = value;
                }
                shown[field.Key] = value;
            }
            foreach (var (key, status, clear) in secrets)
            {
                bool set = settings.GetProperty(key).GetBoolean();
                status.Text = set ? "A key is saved. It cannot be shown." : "No key saved.";
                clear.IsEnabled = set;
            }
        }

        static JsonElement Read(PluginSettingField field, Control input)
        {
            string text = Current(input), label = PluginText.Label(field);
            if (field.Type == PluginSettingType.Boolean) return JsonSerializer.SerializeToElement(text == "true");
            if (field.Type == PluginSettingType.Integer)
                return int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) &&
                    n >= field.Min && n <= field.Max ? JsonSerializer.SerializeToElement(n)
                    : throw new InvalidDataException($"Enter a whole number from {field.Min} to {field.Max} for {label}.");
            var value = JsonSerializer.SerializeToElement(text);
            try { field.Validate(value); }
            catch (InvalidDataException) { throw new InvalidDataException($"The text for {label} is too long or has characters that are not allowed."); }
            return value;
        }

        async void Apply() => await window.ChangePlugins(async runner =>
        {
            // Everything is checked first, so a mistake in one field saves none of them.
            var changes = inputs.Select(item => (item.Field.Key, Value: Read(item.Field, item.Input)))
                .Where(item => Text(item.Value) != shown[item.Key]).ToArray();
            foreach (var (key, value) in changes) await runner.SetSettingAsync(plugin().Manifest.Id, key, value);
            shown.Clear();
            return $"Saved the settings of {PluginText.Name(plugin().Manifest)}.";
        });

        async void Reset() => await window.ChangePlugins(async runner =>
        {
            foreach (var (field, _) in inputs)
                if (shown[field.Key] != Text(field.Default)) await runner.ResetSettingAsync(plugin().Manifest.Id, field.Key);
            shown.Clear();
            return $"{PluginText.Name(plugin().Manifest)} uses its default settings.";
        });

        async void SaveSecret(PluginSettingField field, PasswordBox input) => await window.ChangePlugins(async runner =>
        {
            if (input.Password == "") throw new InvalidDataException($"Enter a value for {PluginText.Label(field)} first.");
            var manifest = plugin().Manifest;
            if (!window.Ask(PluginText.Secret(manifest, field)) || window.quitting) return "The key was not saved.";
            await runner.SetSecretAsync(manifest.Id, field.Key, input.Password);
            input.Clear();
            return $"Saved {PluginText.Label(field)}.";
        });

        async void ClearSecret(PluginSettingField field) => await window.ChangePlugins(async runner =>
        {
            await runner.SetSecretAsync(plugin().Manifest.Id, field.Key, "");
            return $"Cleared {PluginText.Label(field)}.";
        });
    }
}
