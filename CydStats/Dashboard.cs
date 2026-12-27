global using System.Windows;
global using System.Windows.Controls;
global using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;

namespace CydStats;

public partial class MainWindow
{
    static Brush ColorOf(string hex)
    {
        var brush = (Brush)new BrushConverter().ConvertFromString(hex)!;
        brush.Freeze(); // Otherwise the shared ones belong to the thread of the first window.
        return brush;
    }
    static readonly Brush Mint = ColorOf("#63E5CB"), Muted = ColorOf("#A3AFC3"), Card = ColorOf("#1A2230");
    static TextBlock Label(string text, double size = 14, Brush? brush = null, bool bold = false) => new()
    {
        Text = text, FontSize = size, Foreground = brush ?? Brushes.White,
        FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal
    };
    static Border PanelFor(UIElement content, int pad = 18) => new()
    {
        Background = Card, Padding = new Thickness(pad), CornerRadius = new CornerRadius(12),
        Margin = new Thickness(0, 0, 0, 14), Child = content
    };
    static Grid Columns(params UIElement[] items)
    {
        var grid = new Grid();
        foreach (var item in items)
        {
            if (grid.Children.Count > 0) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(14) });
            Grid.SetColumn(item, grid.ColumnDefinitions.Count);
            grid.ColumnDefinitions.Add(new ColumnDefinition());
            grid.Children.Add(item);
        }
        return grid;
    }

    sealed class Metric
    {
        readonly TextBlock number = Label("—", 32, bold: true);
        readonly TextBlock extra = Label("Waiting for data", 12, Muted);
        readonly Polyline graph = new() { StrokeThickness = 2, StrokeLineJoin = PenLineJoin.Round };
        readonly Queue<double> history = new();
        public Border View { get; }
        public Metric(string title, string color)
        {
            var accent = ColorOf(color);
            graph.Stroke = accent;
            var chart = new Grid { Height = 50, Margin = new Thickness(0,14,0,0), ClipToBounds = true };
            foreach (var y in new[] { 0, 24, 48 })
                chart.Children.Add(new Border { Background = ColorOf("#303B4C"), Height = 1,
                    VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0,y,0,0) });
            chart.Children.Add(graph);
            View = PanelFor(new StackPanel { Children = { Label(title, 13, accent, true), number, extra, chart } });
        }
        public void Set(double? value, string description)
        {
            number.Text = value.HasValue ? $"{value:0}%" : "—";
            extra.Text = description;
            history.Enqueue(value ?? 0);
            if (history.Count > 60) history.Dequeue();
            var width = Math.Max(0, View.ActualWidth - 36);
            graph.Points = new PointCollection(history.Select((v, i) => new Point(
                width * (60 - history.Count + i) / 59, 48 - .46 * v)));
        }
    }

    readonly Metric cpu = new("Processor", "#63E5CB"), gpu = new("Graphics", "#AA9BFF"), ram = new("Memory", "#FFB77D");
    readonly TextBlock network = Label("—", 17, bold:true), disk = Label("—", 17, bold:true),
        latency = Label("—", 17, bold:true), trackTitle = Label("No active session", 16, bold:true),
        artist = Label("Windows media", 13, Muted), forecast = Label("Weather off", 13, Muted);
    readonly Image sleeve = new() { Width = 58, Height = 58, Stretch = Stretch.UniformToFill };
    readonly TextBlock previewHeader = Label("CYD     /     HOME", 12, Mint, true),
        previewBody = Label("Waiting for sender", 18, bold:true), previewFooter = Label("320 × 240", 12, Muted);
    readonly Border preview = new() { CornerRadius = new CornerRadius(10), Background = ColorOf("#090F19"),
        Padding = new Thickness(16), BorderThickness = new Thickness(1), BorderBrush = ColorOf("#354255") };
    string? lastCover;
    Live? recent;

    UIElement Overview()
    {
        static StackPanel Stat(string name, TextBlock value) => new() { Children = { Label(name, 12, Muted), value } };
        var media = new DockPanel { Margin = new Thickness(0,14,0,18) };
        var art = new Border { Background = ColorOf("#323E53"), Child = new Grid { Children = {
            new TextBlock { Text = "♫", FontSize = 26, Foreground = Muted, HorizontalAlignment = HorizontalAlignment.Center }, sleeve } },
            Margin = new Thickness(0,0,12,0) };
        media.Children.Add(art);
        media.Children.Add(new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { trackTitle, artist } });
        preview.Child = new StackPanel { Children = { previewHeader, previewBody, previewFooter } };
        previewBody.Margin = new Thickness(0,12,0,12);
        previewBody.TextWrapping = TextWrapping.Wrap;
        previewBody.MaxHeight = 75;
        var hint = Label("Local readings update every second. Start the sender to share them with your CYD.", 13, Muted);
        hint.TextWrapping = TextWrapping.Wrap;
        return new StackPanel { Children = {
            Columns(cpu.View, gpu.View, ram.View),
            PanelFor(Columns(Stat("Network   ↓ / ↑",network), Stat("Disk   read / write",disk), Stat("Device round trip", latency))),
            Columns(PanelFor(new StackPanel { Children = { Label("Now playing", 16, bold:true), media, forecast } }),
                PanelFor(new StackPanel { Children = { new TextBlock { Text="Display preview", FontSize=16, FontWeight=FontWeights.SemiBold,
                    Margin=new Thickness(0,0,0,12) }, preview } })),
            hint
        } };
    }

    void Preview()
    {
        var theme = Value("display.theme");
        var layout = Value("display.layout");
        previewHeader.Foreground = theme switch { "dark_neon" => ColorOf("#7FE3B4"), "monochrome" => ColorOf("#FFD84A"), _ => Brushes.White };
        previewHeader.Text = "CYD     /     " + layout.ToUpperInvariant();
        previewFooter.Text = looks.GetValueOrDefault(theme, "") + "    ·    " + (Value("display.brightness_mode") == "auto" ? "auto" : Value("display.manual_brightness") + "%");
        if (recent is not { } l) return;
        var s = l.Stats;
        previewBody.Text = layout switch
        {
            "media" => string.IsNullOrEmpty(l.Track.Song.Title) ? "No active session" : l.Track.Song.Title,
            "performance" => $"CPU  {Pct(s.System.CpuPercent)}   /   {Temp(s.System.CpuTemperatureC)}\nGPU  {Pct(s.Gpu.UtilizationPercent)}   /   {Temp(s.Gpu.TemperatureC)}",
            _ => $"CPU  {Pct(s.System.CpuPercent)}      GPU  {Pct(s.Gpu.UtilizationPercent)}\nRAM  {Pct(s.System.MemoryPercent)}"
        };
    }

    static string Pct(double? n) => n.HasValue ? $"{n:0}%" : "—";
    static string Temp(double? n) => n.HasValue ? $"{n:0} °C" : "—";
    static string Rate(double? n) => n == null ? "—" : n < 1048576 ? $"{n/1024:0} KiB/s" : $"{n/1048576:0.0} MiB/s";
    static string Memory(long? used, long? total) => used == null || total == null ? "—" : $"{used / 1073741824d:0.0} / {total / 1073741824d:0.0} GiB";
    void UpdateLive(Live l)
    {
        recent = l;
        var s = l.Stats.System;
        var g = l.Stats.Gpu;
        cpu.Set(s.CpuPercent, Temp(s.CpuTemperatureC));
        cpuSourceStatus.Text = temperatures.Temperature is double value
            ? $"LibreHardwareMonitor · {value:0.0} °C" + (temperatures.ReadingService ? " · automatic service" :
                temperatures.ReadingElevated ? " · session reader" : "")
            : "No built-in reading";
        gpu.Set(g.UtilizationPercent, Temp(g.TemperatureC) + "   " + Memory(g.MemoryUsedBytes,g.MemoryTotalBytes));
        ram.Set(s.MemoryPercent, Memory(s.MemoryUsedBytes,s.MemoryTotalBytes));
        network.Text = $"{Rate(s.NetworkRxBytesPerSec)} · {Rate(s.NetworkTxBytesPerSec)}";
        disk.Text = $"{Rate(s.DiskReadBytesPerSec)} · {Rate(s.DiskWriteBytesPerSec)}";
        network.FontSize = disk.FontSize = 14;
        latency.Text = active == null ? "—" : l.Error == null ? $"{l.Latency} ms" : "Retrying";
        Connection.Text = active == null ? "Sender off" : l.Error == null ? l.Route : "Reconnecting";
        Dot.Fill = active == null ? Muted : l.Error == null ? Mint : ColorOf("#FFB77D");
        Tray.ToolTipText = $"CYD Stats   CPU {Pct(s.CpuPercent)}   GPU {Pct(g.UtilizationPercent)}   RAM {Pct(s.MemoryPercent)}";
        var song = l.Track.Song;
        trackTitle.Text = song.Title.Length > 0 ? song.Title : "No active session";
        artist.Text = song.Artist + "  ·  " + song.State;
        if (song.ArtworkId != lastCover)
        {
            sleeve.Source = l.Track.Cover == null ? null : BitmapFrame.Create(new MemoryStream(l.Track.Cover),
                BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
            lastCover = song.ArtworkId;
        }
        forecast.Text = l.Weather["temperature"] is { } t ? $"{l.Weather["location"]}   {t}°   {l.Weather["description"]}" :
            saved.Weather.Enabled ? "Waiting for weather" : "Weather off";
        Preview();
    }
}
