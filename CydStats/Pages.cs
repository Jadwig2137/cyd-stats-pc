using System.IO.Ports;
using System.Windows.Controls.Primitives;
using Microsoft.Win32;

namespace CydStats;

public partial class MainWindow
{
    readonly Dictionary<string, Control> fields = [];
    readonly List<(Button Tab, string Name, string Caption)> tabs = [];
    readonly TextBox logBox = new() { IsReadOnly = true, FontFamily = new FontFamily("Consolas"),
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto, TextWrapping = TextWrapping.Wrap, Height = 410 };
    readonly CheckBox startup = new() { Content = "Start minimized with Windows" };
    readonly CheckBox minimize = new() { Content = "Hide in the notification area when minimized", IsChecked = true };

    Button ActionButton(string name, RoutedEventHandler handler, bool primary = false)
    {
        var b = new Button { Content = name, Margin = new Thickness(0,0,9,9) };
        if (primary) b.Style = (Style)FindResource("Primary");
        b.Click += handler;
        return b;
    }
    static WrapPanel Buttons(params Button[] items)
    {
        var row = new WrapPanel();
        foreach (var b in items) row.Children.Add(b);
        return row;
    }
    void Page(string glyph, string title, string caption, UIElement body)
    {
        int i = tabs.Count;
        var tab = new Button { HorizontalContentAlignment = HorizontalAlignment.Stretch, Margin = new Thickness(0,0,0,6),
            Padding = new Thickness(14,12,8,12), Content = new StackPanel { Orientation = Orientation.Horizontal,
            Children = { new TextBlock { Text = glyph, FontFamily = new FontFamily("Segoe MDL2 Assets"), FontSize = 16, Width = 30 },
                new TextBlock { Text = title } } } };
        tab.Click += (_, _) => Select(i);
        System.Windows.Automation.AutomationProperties.SetName(tab, title);
        tabs.Add((tab, title, caption));
        Nav.Children.Add(tab);
        Pages.Children.Add(body);
    }
    void Open(string page) => Select(tabs.FindIndex(tab => tab.Name == page));
    void Select(int selected)
    {
        for (int i = 0; i < tabs.Count; i++)
        {
            tabs[i].Tab.Background = selected == i ? ColorOf("#203C40") : Brushes.Transparent;
            tabs[i].Tab.Foreground = selected == i ? Mint : Muted;
            Pages.Children[i].Visibility = selected == i ? Visibility.Visible : Visibility.Collapsed;
        }
        TitleText.Text = tabs[selected].Name;
        Subtitle.Text = tabs[selected].Caption;
        Scroll.ScrollToTop();
        Preview();
    }

    Border Group(string title, params UIElement[] elements) =>
        PanelFor(new StackPanel { Children = { Label(title, 16, bold:true), FieldGrid(elements) } });
    static UniformGrid FieldGrid(params UIElement[] elements)
    {
        var grid = new UniformGrid { Columns = 2, Margin = new Thickness(0,6,-14,0) };
        foreach (var element in elements) grid.Children.Add(element);
        return grid;
    }
    FrameworkElement Field(string path, string name, params string[] choices)
    {
        Control input;
        if (choices.Length > 0)
        {
            var combo = new ComboBox { ItemsSource = choices, IsEditable = path == "connection.serial_port" };
            input = combo;
        }
        else if (path == "music.spectrum_device")
        {
            var combo = new ComboBox { ItemsSource = new[] { SoundOutput.Automatic } };
            combo.DropDownOpened += async (_, _) => await FindOutputs();
            input = combo;
        }
        else if (path.Contains("token") || path == "wifi.password") input = new PasswordBox();
        else if (Node(defaults, path) is JsonValue v && v.TryGetValue<bool>(out _)) input = new CheckBox { Content = "Enabled" };
        else input = new TextBox();
        fields.Add(path, input);
        return Labeled(name, input);
    }
    static StackPanel Labeled(string name, Control input)
    {
        input.Height = 36;
        input.Margin = new Thickness(0,5,0,0);
        System.Windows.Automation.AutomationProperties.SetName(input, name);
        return new StackPanel { Margin = new Thickness(0,10,14,0), Children = { Label(name,13,Muted), input } };
    }

    // Older firmware still has this setting. The form does not show it but keeps it with the other display settings.
    int? trendSeconds;

    static readonly JsonNode defaults = JsonSerializer.SerializeToNode(new Settings(), Wire.Json)!;
    static JsonNode? Node(JsonNode data, string path)
    {
        var node = data;
        foreach (var key in path.Split('.')) node = node?[key];
        return node;
    }
    // The looks of the display keep the ids that the themes of older firmware had.
    static readonly Dictionary<string, string> looks = new() { ["cyberpunk"] = "Big type", ["dark_neon"] = "Gauges", ["monochrome"] = "Levels" };
    static readonly Dictionary<string, string> scripts = new() { ["both"] = "Original with romaji", ["original"] = "Original only", ["romaji"] = "Romaji only" };
    static string Shown(string id) => looks.GetValueOrDefault(id) ?? scripts.GetValueOrDefault(id, id);
    static string IdOf(string name) => looks.Concat(scripts).FirstOrDefault(x => x.Value == name).Key ?? name;

    IReadOnlyList<SoundOutput> outputs = [];
    // Lists what was found and keeps the selection, even when that output is unplugged.
    void ShowOutputs(ComboBox combo, string selected)
    {
        List<SoundOutput> items = [SoundOutput.Automatic, .. outputs];
        if (!items.Any(x => x.Id == selected)) items.Add(new(selected, "Chosen output (not connected)"));
        combo.ItemsSource = items;
        combo.SelectedItem = items.First(x => x.Id == selected);
    }
    async Task FindOutputs()
    {
        try { outputs = await Task.Run(Spectrum.Outputs); }
        catch (Exception ex) { Log($"Could not list the sound outputs ({ex.GetType().Name})."); return; }
        ShowOutputs((ComboBox)fields["music.spectrum_device"], Value("music.spectrum_device"));
    }

    string Value(string key) => fields[key] switch
    {
        PasswordBox p => p.Password,
        ComboBox { SelectedItem: SoundOutput output } => output.Id,
        ComboBox c => c.IsEditable ? c.Text.Trim() : IdOf(c.SelectedItem?.ToString() ?? ""),
        CheckBox b => b.IsChecked == true ? "true" : "false",
        TextBox t => t.Text.Trim(),
        _ => ""
    };
    void Fill(Settings settings, string prefix = "")
    {
        var obj = JsonSerializer.SerializeToNode(settings, Wire.Json)!;
        foreach (var (key, control) in fields.Where(x => x.Key.StartsWith(prefix)))
        {
            var value = Node(obj, key)?.ToString() ?? "";
            switch (control)
            {
                case CheckBox b: b.IsChecked = bool.Parse(value); break;
                case TextBox t: t.Text = value; break;
                case PasswordBox p: p.Password = value; break;
                case ComboBox c when c.IsEditable: c.Text = value; break;
                case ComboBox c when key == "music.spectrum_device": ShowOutputs(c, value); break;
                case ComboBox c: c.SelectedItem = Shown(value); break;
            }
        }
        if (prefix is "" or "display.") trendSeconds = settings.Display.TrendSeconds;
        Preview();
    }
    Settings Read(params string[] sections)
    {
        var obj = JsonSerializer.SerializeToNode(saved, Wire.Json)!;
        foreach (var key in fields.Keys)
        {
            var parts = key.Split('.');
            if (sections.Length > 0 && !sections.Contains(parts[0])) continue;
            var parent = Node(obj, key[..key.LastIndexOf('.')])!;
            var raw = Value(key);
            if (Node(defaults, key)!.GetValueKind() == JsonValueKind.Number)
            {
                if (!int.TryParse(raw, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var n)) throw new InvalidDataException("Enter a whole number for " + key);
                parent[parts[^1]] = n;
            }
            else if (fields[key] is CheckBox) parent[parts[^1]] = bool.Parse(raw);
            else parent[parts[^1]] = raw;
        }
        var result = obj.Deserialize<Settings>(Wire.Json)!;
        if (sections.Length == 0 || sections.Contains("display")) result.Display.TrendSeconds = trendSeconds;
        result.Validate();
        return result;
    }

    void CreatePages()
    {
        Page("\uE80F","Overview","Live PC telemetry   /   Last 60 samples",Overview());
        Page("\uE839","Connection","Choose the device and transport for telemetry.",new StackPanel { Children = {
            Group("Device",Field("connection.mode","Transport","wifi_only","usb_preferred","usb_only"),
                Field("esp32.ip","Device IP or hostname"),Field("connection.serial_port","USB port",["auto",..SerialPort.GetPortNames()]),
                Field("protocol.stale_after_ms","Stale timeout (ms)")),
            Group("Authentication",Field("security.telemetry_token","Telemetry and OTA token"),
                Field("security.media_control_token","Media control token")),
            Buttons(ActionButton("Generate tokens",Generate), ActionButton("Discover via mDNS", Discover), ActionButton("Enable Wi-Fi over USB", EnableWifi)),
            Note("Tokens must match the firmware. New tokens take effect on the device after a USB flash. Auto detects CH340, CH9102 and CP210x bridges.")
        } });
        Page("\uE7F4","Display","Read the screen settings or apply your changes.",new StackPanel { Children = {
            Buttons(ActionButton("Apply to CYD",Apply,true),ActionButton("Sync from CYD",Sync),ActionButton("Load profile",ImportProfile),ActionButton("Export profile",ExportProfile)),
            PanelFor(new StackPanel { Children = {
                Label("Appearance", 16, bold:true),
                FieldGrid(Field("display.theme","Look",[..looks.Values]),
                    Field("display.layout","Layout","balanced","performance","media"),
                    Field("display.brightness_mode","Brightness","auto","manual"),Field("display.manual_brightness","Manual level (20–100%)"),
                    Field("display.animations","Animations"),Field("display.reduced_motion","Reduced motion"),
                    Field("display.follow_music","Follow music"),Field("time.while_locked","Clock while locked")),
                Note("Clock while locked takes effect after Save settings, without Apply to CYD. Needs firmware 5.4.")
            }}),
            Group("Alert thresholds",Field("display.alert_thresholds.cpu_percent","CPU (%)"),
                Field("display.alert_thresholds.gpu_percent","GPU (%)"),Field("display.alert_thresholds.memory_percent","Memory (%)"),
                Field("display.alert_thresholds.gpu_temperature_c","GPU temperature (°C)")),
            Group("Sleep schedule",Field("display.sleep.enabled","Scheduled sleep"),Field("display.sleep.start","Sleep (HH:mm)"),
                Field("display.sleep.end","Wake (HH:mm)"))
        } });
        Page("\uE9D9","Sources","Configure the optional data sources.",new StackPanel { Children = {
            PanelFor(new StackPanel { Children = {
                Label("Built-in CPU temperature", 16, bold:true),
                Note("The optional CPU service connects automatically. For one-time setup run CydStats.CpuService.exe --install as your normal user. Requires PawnIO."),
                cpuSourceStatus,
                Buttons(ActionButton("Enable for this session", EnableTemperature, true))
            }}),
            Group("Optional external sensors",Field("sensors.lhm_enabled","LibreHardwareMonitor HTTP / WMI"),Field("sensors.lhm_url","Sensor server URL")),
            Group("Open-Meteo",Field("weather.enabled","Weather"),Field("weather.location","City, country"),
                Field("weather.units","Temperature","celsius","fahrenheit"),Field("weather.refresh_minutes","Refresh interval (minutes)")),
            PanelFor(new StackPanel { Children = {
                Label("Music", 16, bold:true),
                Note("Synced lyrics sends the title, artist, album and duration of whatever Windows reports as playing, including browser videos, to lrclib.net. Answers are also saved on this PC for up to 30 days, so that known songs need no request; turning Synced lyrics off and saving deletes them. The spectrum works over USB only."),
                FieldGrid(Field("music.lyrics","Synced lyrics"),Field("music.lyrics_offset_ms","Lyrics offset (±5000 ms, positive = later)"),
                    Field("music.japanese_lyrics","Japanese lyrics",[..scripts.Values]),
                    Field("music.spectrum","Audio spectrum"),Field("music.spectrum_device","Spectrum sound"),
                    Field("music.cover_tone","Cover tone on the display",[..CoverArt.Tones.Keys])),
                Note("Japanese lyrics in the original script need firmware 5.3. Older firmware shows romaji."),
                Note("Spectrum sound is the output the spectrum listens to. If the bars stay empty, play some music, open the list and choose the output marked \"playing now\". Then save the settings."),
                Note("Cover tone darkens the medium tones of album covers, which some displays show too bright. Firmware 5.6 corrects most of it, so natural may look best then.")
            }}),
            Note("The built-in CPU reader works independently of the external sensor setting. NVIDIA readings use NVML.")
        } });
        Page("\uEA86","Plugins","Small programs that add pages and alerts to the display.",PluginsPage());
        Page("\uE950","Firmware","Build the current ESP32 firmware in a separate folder.", new StackPanel { Children = {
            Buttons(ActionButton("Build",(_,_)=>Build("build"),true),ActionButton("Flash USB",(_,_)=>Build("usb")),ActionButton("Flash OTA",(_,_)=>Build("ota"))),
            Group("Device Wi-Fi",Field("wifi.ssid","Network name"),Field("wifi.password","Password")),
            Group("Clock",Field("time.ntp_server","NTP server"), Field("time.timezone","POSIX timezone"),
                Field("time.gmt_offset_sec","UTC offset (seconds)"),Field("time.daylight_offset_sec","Daylight offset (seconds)")),
            Note("Builds use the current form. Select a COM port for USB or an IP for OTA under Connection. Flashing replaces the device firmware. PlatformIO is required.")
        } });
        Page("\uE9F9","Activity","Device diagnostics and build output",new StackPanel { Children = {
            logBox, Buttons(ActionButton("Clear",(_,_)=>logBox.Clear()), ActionButton("Copy log",(_,_)=>Clipboard.SetText(logBox.Text)))
        } });
        Page("\uE713","Preferences","CYD Stats v5   /   Windows",new StackPanel { Children = {
            PanelFor(new StackPanel { Children = { startup, new Border{ Height=18 }, minimize } }),
            Buttons(ActionButton("Import settings",Import),ActionButton("Open data folder",OpenFolder)),
            Note("Save settings to apply preferences. Startup also starts the sender. Double-click the tray icon to restore the window. Closing the window exits the app."),
            Note("Your local settings contain Wi-Fi credentials and tokens. Display profiles contain only screen preferences.")
        } });
        Select(0);
    }
    readonly TextBlock cpuSourceStatus = new() { Margin = new Thickness(0,12,0,12), Foreground = Mint };
    void EnableTemperature(object sender, RoutedEventArgs e)
    {
        if (temperatures.Temperature != null) { Log("Built-in CPU temperature already active."); return; }
        Log("Waiting for Windows approval for the CPU reader…");
        _ = Task.Run(() => temperatures.Enable(lifetime.Token));
    }

    static TextBlock Note(string message)
    {
        var note = Label(message,13,Muted);
        note.TextWrapping = TextWrapping.Wrap;
        note.Margin = new Thickness(0,12,0,0);
        return note;
    }
}
