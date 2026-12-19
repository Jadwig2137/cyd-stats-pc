using System.IO.Pipes;
using System.Security.Principal;

namespace CydStats;

public static class TemperaturePipe
{
    public const string Name = "CydStats.Cpu.v1";
    public const string Service = "CydStatsCpu";

    // The client can read only a stream of Celsius values. No requests or paths.
    public static async Task Receive(Action<double?> onSample, CancellationToken ct)
    {
        using var pipe = new NamedPipeClientStream(".", Name, PipeDirection.In,
            PipeOptions.Asynchronous, TokenImpersonationLevel.Anonymous);
        await pipe.ConnectAsync(2000, ct);
        await ReadSamples(pipe, onSample, ct);
    }

    public static async Task ReadSamples(Stream pipe, Action<double?> onSample, CancellationToken ct)
    {
        var bytes = new byte[sizeof(double)];
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        while (!ct.IsCancellationRequested)
        {
            timeout.CancelAfter(TimeSpan.FromSeconds(10));
            await pipe.ReadExactlyAsync(bytes, timeout.Token);
            double value = BitConverter.ToDouble(bytes);
            onSample(value is > 0 and <= 150 ? value : null);
        }
    }
}
