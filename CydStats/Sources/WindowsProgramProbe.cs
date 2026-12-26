using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace CydStats;

internal sealed class WindowsProgramProbe : IProgramProbe
{
    const uint QueryLimitedInformation = 0x1000;

    [DllImport("kernel32.dll")]
    static extern SafeProcessHandle OpenProcess(uint access, bool inheritHandle, int processId);

    [DllImport("kernel32.dll")]
    static extern bool GetProcessTimes(SafeProcessHandle process, out long creation, out long exit,
        out long kernel, out long user);

    [DllImport("kernel32.dll")]
    static extern int GetActiveProcessorCount(ushort group);

    public static int ProcessorCount => Math.Max(1, GetActiveProcessorCount(ushort.MaxValue));

    readonly GpuEngineCounters? gpu;

    public WindowsProgramProbe() : this(true) { }

    internal WindowsProgramProbe(bool includeGpu) => gpu = includeGpu ? GpuEngineCounters.Open() : null;

    public ProgramSample Read(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var engines = gpu?.Read();
        ct.ThrowIfCancellationRequested();
        long enumeratingAt = DateTime.UtcNow.ToFileTimeUtc();
        Process[] processes;
        try { processes = Process.GetProcesses(); }
        catch (Win32Exception) { return new([], engines); }

        var result = new List<ProgramProcess>(processes.Length);
        try
        {
            foreach (var process in processes)
            {
                ct.ThrowIfCancellationRequested();
                if (ReadProcess(process, enumeratingAt, OpenForQuery) is { } entry) result.Add(entry);
            }
        }
        finally
        {
            foreach (var process in processes) process.Dispose();
        }
        return new(result, engines);
    }

    static SafeProcessHandle OpenForQuery(Process process) => OpenProcess(QueryLimitedInformation, false, process.Id);

    internal static ProgramProcess? ReadProcess(Process process, long enumeratingAt, Func<Process, SafeProcessHandle> open)
    {
        try
        {
            // Only limited query rights are needed, and both times must come from the same process handle.
            using var handle = open(process);
            if (handle.IsInvalid || !GetProcessTimes(handle, out long started, out long exited, out long kernel, out long user)
                || exited != 0 || started > enumeratingAt) return null;
            return new(process.Id, started, process.ProcessName, kernel + user, process.WorkingSet64);
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public void Dispose() => gpu?.Dispose();
}
