using System.Diagnostics;
using System.IO.Pipes;
using System.Security.Principal;

namespace CydStats;

// One sampler shared by local preview and sender. Only a temperature crosses the pipe.
public sealed class CpuSource(Action<string> log)
{
    const string Prefix = "CydStats.Cpu.";
    sealed record Sample(double Temperature, long At);
    volatile Sample? direct, elevated, service;
    int requesting;

    static double? Fresh(Sample? sample) => sample != null && Environment.TickCount64 - sample.At < 5000
        ? sample.Temperature : null;
    public double? Temperature => Fresh(service) ?? Fresh(elevated) ?? Fresh(direct);
    public bool ReadingService => Fresh(service) != null;
    public bool ReadingElevated => Fresh(elevated) != null;

    public async Task Monitor(CancellationToken ct)
    {
        if (!File.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            "CYD Stats CPU", "CydStats.CpuService.exe")))
            await MonitorDirect(ct);
        await FollowService(TemperaturePipe.Receive, ct);
    }

    public async Task FollowService(Func<Action<double?>, CancellationToken, Task> receive, CancellationToken ct)
    {
        bool warned = false;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await receive(value =>
                {
                    if (value is > 0 and <= 150)
                    {
                        if (service == null) log($"Sensors: CPU service connected · {value:0.0} °C");
                        service = new(value.Value, Environment.TickCount64);
                        warned = false;
                    }
                    else service = null;
                }, ct);
            }
            catch (Exception ex) when (ex is IOException or TimeoutException or UnauthorizedAccessException or OperationCanceledException)
            {
                if (!ct.IsCancellationRequested && !warned && !ReadingElevated)
                {
                    log("Sensors: Automatic CPU service unavailable. See Sources for setup or manual access.");
                    warned = true;
                }
            }
            finally { service = null; }
            try { await Task.Delay(TimeSpan.FromSeconds(5), ct); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
        }
    }

    async Task MonitorDirect(CancellationToken ct)
    {
        try
        {
            using var cpu = new CpuThermometer();
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
            int misses = 0;
            do
            {
                if (cpu.Read() is double value)
                {
                    direct = new(value, Environment.TickCount64);
                    misses = 0;
                }
                else if (++misses >= 3)
                {
                    return;
                }
            } while (await timer.WaitForNextTickAsync(ct));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception ex) { log("Sensors: " + ex.Message); }
        finally { direct = null; }
    }

    public async Task Enable(CancellationToken ct)
    {
        if (Temperature.HasValue || Interlocked.Exchange(ref requesting, 1) != 0) return;
        try
        {
            var id = Guid.NewGuid().ToString("N");
            using var pipe = new NamedPipeServerStream(Prefix + id, PipeDirection.In, 1,
                PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            using var reader = Process.Start(new ProcessStartInfo(Environment.ProcessPath!)
            {
                UseShellExecute = true, Verb = "runas", Arguments = "--cpu-reader " + id,
                WorkingDirectory = Environment.SystemDirectory, WindowStyle = ProcessWindowStyle.Hidden
            }) ?? throw new IOException("Unable to start the CPU reader.");
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(20));
            await pipe.WaitForConnectionAsync(timeout.Token);
            var bytes = new byte[sizeof(double)];
            int misses = 0;
            while (!ct.IsCancellationRequested)
            {
                timeout.CancelAfter(TimeSpan.FromSeconds(10));
                await pipe.ReadExactlyAsync(bytes, timeout.Token);
                double value = BitConverter.ToDouble(bytes);
                if (value is > 0 and <= 150)
                {
                    if (elevated == null) log($"CPU temperature enabled · {value:0.0} °C");
                    elevated = new(value, Environment.TickCount64);
                    misses = 0;
                }
                else if (++misses >= 5)
                    throw new IOException("No temperature reported. Check the PawnIO installation and CPU support.");
            }
        }
        catch (Exception ex) { if (!ct.IsCancellationRequested) log("CPU reader: " + ex.Message); }
        finally
        {
            elevated = null;
            Interlocked.Exchange(ref requesting, 0);
        }
    }

    // Elevated mode never loads settings, opens ports or accepts commands.
    public static int RunReader(string id)
    {
        if (!Guid.TryParseExact(id, "N", out _)) return 2;
        try
        {
            using var pipe = new NamedPipeClientStream(".", Prefix + id, PipeDirection.Out,
                PipeOptions.None, TokenImpersonationLevel.Identification);
            pipe.Connect(5000);
            using var cpu = new CpuThermometer();
            while (true)
            {
                pipe.Write(BitConverter.GetBytes(cpu.Read() ?? double.NaN));
                Thread.Sleep(1000);
            }
        }
        catch (IOException) { return 0; } // The main process closed its end.
        catch (Exception) { return 1; }
    }
}
