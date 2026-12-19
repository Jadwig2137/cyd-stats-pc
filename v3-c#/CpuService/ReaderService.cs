using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.ServiceProcess;

namespace CydStats;

sealed class ReaderService : ServiceBase
{
    readonly CancellationTokenSource stop = new();
    readonly PipeSecurity access = new();
    Task? worker;

    public ReaderService(SecurityIdentifier user)
    {
        ServiceName = TemperaturePipe.Service;
        access.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid, null),
            PipeAccessRights.FullControl, AccessControlType.Deny));
        access.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
            PipeAccessRights.FullControl, AccessControlType.Allow));
        access.AddAccessRule(new PipeAccessRule(user, PipeAccessRights.Read | PipeAccessRights.Synchronize,
            AccessControlType.Allow));
    }

    protected override void OnStart(string[] args) => worker = Task.Run(() => Serve(stop.Token));

    protected override void OnStop()
    {
        stop.Cancel();
        try { worker?.WaitAsync(TimeSpan.FromSeconds(8)).GetAwaiter().GetResult(); }
        catch (OperationCanceledException) { }
        catch (System.TimeoutException) { }
    }

    async Task Serve(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                using var output = NamedPipeServerStreamAcl.Create(TemperaturePipe.Name, PipeDirection.Out,
                    1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 0, 256, access);
                await output.WaitForConnectionAsync(ct);
                using var cpu = new CpuThermometer();
                using var ticks = new PeriodicTimer(TimeSpan.FromSeconds(1));
                do
                {
                    await output.WriteAsync(BitConverter.GetBytes(cpu.Read() ?? double.NaN), ct);
                } while (await ticks.WaitForNextTickAsync(ct));
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
            catch (IOException) { await Task.Delay(500, ct); } // Dashboard disconnected.
            catch (Exception ex)
            {
                EventLog.WriteEntry("CPU monitor unavailable: " + ex.Message, System.Diagnostics.EventLogEntryType.Warning);
                await Task.Delay(TimeSpan.FromSeconds(15), ct);
            }
        }
    }
}
