using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace CydStats;

internal sealed class PluginProcess : IDisposable
{
    readonly SafeFileHandle job = CreateJobObject(0, 0);
    readonly Process process;
    public PluginPipe Pipe { get; }
    public Process Child => process;

    public PluginProcess()
    {
        var limits = new ExtendedLimits
        {
            // Kill on close, process memory and number of processes
            Basic = new() { Flags = 0x2000 | 0x100 | 0x8, ActiveProcesses = 1 },
            ProcessMemoryLimit = 256 * 1024 * 1024
        };
        try
        {
            if (job.IsInvalid || !SetInformationJobObject(job, 9, ref limits, Marshal.SizeOf<ExtendedLimits>()))
                throw new Win32Exception();
            var start = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "CydStats.exe"), "--plugin-host")
            {
                UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardInput = true, RedirectStandardOutput = true,
                RedirectStandardError = true, WorkingDirectory = Environment.SystemDirectory
            };
            start.Environment.Clear();
            foreach (string key in new[] { "SystemRoot", "TEMP", "TMP", "DOTNET_ROOT", "DOTNET_ROOT_X64" })
                if (Environment.GetEnvironmentVariable(key) is string value) start.Environment[key] = value;
            process = Process.Start(start) ?? throw new IOException();
            // No script bytes leave the app until the job owns the child.
            if (!AssignProcessToJobObject(job, process.SafeHandle)) throw new Win32Exception();
            Pipe = new(process.StandardOutput.BaseStream, process.StandardInput.BaseStream);
        }
        catch
        {
            try { process?.Kill(); }
            finally { Dispose(); }
            throw;
        }
    }

    public void Dispose()
    {
        job.Dispose();
        process?.Dispose();
    }

    [StructLayout(LayoutKind.Sequential)]
    struct BasicLimits
    {
        public long ProcessTime, JobTime;
        public uint Flags;
        public nuint Minimum, Maximum;
        public uint ActiveProcesses;
        public nuint Affinity;
        public uint Priority, Scheduling;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct ExtendedLimits
    {
        public BasicLimits Basic;
        public ulong Reads, Writes, Other, ReadBytes, WrittenBytes, OtherBytes;
        public nuint ProcessMemoryLimit, JobMemoryLimit, PeakProcessMemory, PeakJobMemory;
    }

    [DllImport("kernel32.dll", SetLastError = true, EntryPoint = "CreateJobObjectW")]
    static extern SafeFileHandle CreateJobObject(nint attributes, nint name);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool SetInformationJobObject(SafeFileHandle job, int type, ref ExtendedLimits limits, int length);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool AssignProcessToJobObject(SafeFileHandle job, SafeProcessHandle process);
}
