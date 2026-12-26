using System.Globalization;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace CydStats;

internal sealed class GpuEngineCounters : IDisposable
{
    const uint MoreData = 0x800007d2;
    const uint NewData = 1;
    const uint FormatDouble = 0x0200;
    const uint NoCap = 0x8000;
    const uint MaxBuffer = 4 * 1024 * 1024;
    readonly SafePdhQuery query;
    readonly IntPtr counter;
    IntPtr buffer;
    uint capacity;

    GpuEngineCounters(SafePdhQuery query, IntPtr counter)
    {
        this.query = query;
        this.counter = counter;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct Item
    {
        public IntPtr Name;
        public uint Status;
        public double Value;
    }

    sealed class SafePdhQuery() : SafeHandleZeroOrMinusOneIsInvalid(true)
    {
        protected override bool ReleaseHandle() => PdhCloseQuery(handle) == 0;
    }

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    static extern uint PdhOpenQuery(string? dataSource, IntPtr userData, out SafePdhQuery query);
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    static extern uint PdhAddEnglishCounter(SafePdhQuery query, string path, IntPtr userData, out IntPtr counter);
    [DllImport("pdh.dll")]
    static extern uint PdhCollectQueryData(SafePdhQuery query);
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    static extern uint PdhGetFormattedCounterArray(IntPtr counter, uint format, ref uint bytes, out uint count, IntPtr buffer);
    [DllImport("pdh.dll")]
    static extern uint PdhCloseQuery(IntPtr query);

    public static GpuEngineCounters? Open()
    {
        if (PdhOpenQuery(null, IntPtr.Zero, out var query) == 0 &&
            PdhAddEnglishCounter(query, @"\GPU Engine(*)\Utilization Percentage", IntPtr.Zero, out var counter) == 0)
            return new(query, counter);
        query?.Dispose();
        return null;
    }

    public IReadOnlyList<ProgramEngine>? Read()
    {
        if (PdhCollectQueryData(query) != 0) return null;
        uint bytes = capacity;
        uint status = PdhGetFormattedCounterArray(counter, FormatDouble | NoCap, ref bytes, out uint count, buffer);
        if (status == MoreData && bytes > capacity && bytes <= MaxBuffer)
        {
            buffer = buffer == IntPtr.Zero ? Marshal.AllocHGlobal((int)bytes) : Marshal.ReAllocHGlobal(buffer, (IntPtr)bytes);
            capacity = bytes;
            status = PdhGetFormattedCounterArray(counter, FormatDouble | NoCap, ref bytes, out count, buffer);
        }
        int stride = Marshal.SizeOf<Item>();
        if (status != 0 || count > capacity / stride) return null;

        var readings = new List<ProgramEngine>();
        for (int i = 0; i < count; i++)
        {
            var item = Marshal.PtrToStructure<Item>(buffer + i * stride);
            if (item.Status is 0 or NewData && double.IsFinite(item.Value) && item.Value >= 0 &&
                Parse(Marshal.PtrToStringUni(item.Name), item.Value) is { } engine)
                readings.Add(engine);
        }
        return readings;
    }

    internal static ProgramEngine? Parse(string? instance, double percent)
    {
        if (instance == null || !instance.StartsWith("pid_", StringComparison.Ordinal)) return null;
        int adapter = instance.IndexOf("_luid_", StringComparison.Ordinal);
        int type = instance.IndexOf("_engtype_", StringComparison.Ordinal);
        if (adapter <= 4 || type <= adapter ||
            !int.TryParse(instance.AsSpan(4, adapter - 4), NumberStyles.None, CultureInfo.InvariantCulture, out int pid))
            return null;
        return new(pid, instance[(adapter + 1)..type], percent);
    }

    public void Dispose()
    {
        query.Dispose();
        Marshal.FreeHGlobal(buffer);
        buffer = IntPtr.Zero;
    }
}
