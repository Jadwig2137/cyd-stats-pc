namespace CydStats;

public partial class App : Application
{
    DesktopInstance? desktop;

    protected override void OnExit(ExitEventArgs e)
    {
        desktop?.Dispose();
        base.OnExit(e);
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (e.Args is ["--plugin-host"])
        {
            Shutdown(PluginHost.Run());
            return;
        }
        if (e.Args is ["--cpu-reader", var id])
        {
            Shutdown(CpuSource.RunReader(id));
            return;
        }
        if (!e.Args.Contains("--self-test"))
        {
            bool tray = e.Args.Contains("--tray");
            desktop = new DesktopInstance(tray);
            if (!desktop.IsPrimary)
            {
                Shutdown(0);
                return;
            }
            var window = new MainWindow();
            window.Loaded += Ready;
            window.Show();

            void Ready(object sender, RoutedEventArgs args)
            {
                window.Loaded -= Ready;
                if (tray) window.StartInTray();
                desktop.Listen(() => Dispatcher.InvokeAsync(window.RestoreDashboard));
            }
            return;
        }
        try
        {
            var window = new MainWindow(true);
            using var hardware = new Hardware();
            var sample = hardware.Poll(new());
            var packet = Sender.Payload(sample, new(), new(), 0, null);
            var frame = new Frame(Op.Telemetry, 1, packet).Encode();
            if (Frame.Take([..frame])?.Type != Op.Telemetry || sample.System.MemoryTotalBytes is not > 0
                || !Media.Text("夜に駆ける").Contains("yoru"))
                throw new InvalidDataException("Local telemetry check failed.");
            window.Tray.Dispose();
            Shutdown(0);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex);
            Shutdown(1);
        }
    }
}
