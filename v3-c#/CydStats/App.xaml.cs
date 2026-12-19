namespace CydStats;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (e.Args is ["--cpu-reader", var id])
        {
            Shutdown(CpuSource.RunReader(id));
            return;
        }
        if (!e.Args.Contains("--self-test"))
        {
            new MainWindow().Show();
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
