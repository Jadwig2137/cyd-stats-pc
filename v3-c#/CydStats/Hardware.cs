using System.Globalization;
using System.Management;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace CydStats;

public record SystemStats(double? CpuPercent, double? CpuTemperatureC, double? MemoryPercent,
    long? MemoryUsedBytes, long? MemoryTotalBytes, double? NetworkRxBytesPerSec,
    double? NetworkTxBytesPerSec, double? DiskReadBytesPerSec, double? DiskWriteBytesPerSec);
public record Gpu(double? UtilizationPercent = null, double? TemperatureC = null, long? MemoryUsedBytes = null,
    long? MemoryTotalBytes = null, double? FanPercent = null, double? PowerWatts = null);
public record Readings(double? CpuTemperature = null, Gpu? Graphics = null)
{
    public Readings WithCpu(double? local) => local is > 0 and <= 150
        ? this with { CpuTemperature = local } : this;
}
public record Sample(SystemStats System, Gpu Gpu);

public sealed class Hardware : IDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    struct Memory { public uint Size, Load; public long Total, Free, Page, Available, Virtual, AvailableVirtual, Extended; }
    [DllImport("kernel32.dll")] static extern bool GlobalMemoryStatusEx(ref Memory memory);
    [DllImport("kernel32.dll")] static extern bool GetSystemTimes(out long idle, out long kernel, out long user);
    long prevIdle, prevTotal, lastTime, lastRx, lastTx;
    readonly Nvidia nv = new();
    readonly System.Diagnostics.PerformanceCounter? read = Disk("Read"), write = Disk("Write");

    static System.Diagnostics.PerformanceCounter? Disk(string name)
    {
        try { return new("PhysicalDisk", "Disk " + name + " Bytes/sec", "_Total"); }
        catch (Exception) { return null; }
    }
    static double? Rate(System.Diagnostics.PerformanceCounter? counter)
    {
        try { return counter?.NextValue() is >= 0 and <= 1e12f and var value ? value : null; }
        catch (InvalidOperationException) { return null; }
    }
    public Sample Poll(Readings sensors)
    {
        double? cpu = null;
        if (GetSystemTimes(out var idle, out var kernel, out var user))
        {
            long total = kernel + user;
            if (prevTotal > 0 && total > prevTotal)
                cpu = Math.Clamp(100d * (1 - (idle - prevIdle) / (double)(total - prevTotal)), 0, 100);
            prevTotal = total;
            prevIdle = idle;
        }
        var ram = new Memory { Size = (uint)Marshal.SizeOf<Memory>() };
        bool ok = GlobalMemoryStatusEx(ref ram);
        long rx = 0, tx = 0;
        foreach (var adapter in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (adapter.NetworkInterfaceType == NetworkInterfaceType.Loopback || adapter.OperationalStatus != OperationalStatus.Up) continue;
            try
            {
                var stats = adapter.GetIPStatistics();
                rx += stats.BytesReceived;
                tx += stats.BytesSent;
            }
            catch (NetworkInformationException) { }
        }
        long now = Environment.TickCount64;
        double? Delta(long n) => lastTime != 0 && now > lastTime && n >= 0 ? Math.Min(1e12, 1000d * n / (now - lastTime)) : null;
        var system = new SystemStats(cpu, sensors.CpuTemperature, ok ? ram.Load : null,
            ok ? ram.Total - ram.Free : null, ok ? ram.Total : null, Delta(rx - lastRx), Delta(tx - lastTx), Rate(read), Rate(write));
        (lastRx, lastTx, lastTime) = (rx, tx, now);
        return new(system, nv.Poll(sensors.Graphics ?? new()));
    }
    public void Dispose() { nv.Dispose(); read?.Dispose(); write?.Dispose(); }
}

sealed class Nvidia : IDisposable
{
    const string Lib = "nvml.dll";
    [StructLayout(LayoutKind.Sequential)] struct Util { public uint Core, Memory; }
    [StructLayout(LayoutKind.Sequential)] struct Vram { public long Total, Free, Used; }
    [DllImport(Lib)] static extern int nvmlInit_v2();
    [DllImport(Lib)] static extern int nvmlShutdown();
    [DllImport(Lib)] static extern int nvmlDeviceGetHandleByIndex_v2(uint index, out IntPtr device);
    [DllImport(Lib)] static extern int nvmlDeviceGetUtilizationRates(IntPtr device, out Util util);
    [DllImport(Lib)] static extern int nvmlDeviceGetTemperature(IntPtr device, uint sensor, out uint value);
    [DllImport(Lib)] static extern int nvmlDeviceGetMemoryInfo(IntPtr device, out Vram memory);
    [DllImport(Lib)] static extern int nvmlDeviceGetFanSpeed(IntPtr device, out uint value);
    [DllImport(Lib)] static extern int nvmlDeviceGetPowerUsage(IntPtr device, out uint value);
    readonly bool initialized;
    IntPtr gpu;

    public Nvidia()
    {
        try
        {
            initialized = nvmlInit_v2() == 0;
            if (initialized && nvmlDeviceGetHandleByIndex_v2(0, out gpu) != 0) gpu = IntPtr.Zero;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException) { }
    }
    public Gpu Poll(Gpu fallback)
    {
        if (gpu == IntPtr.Zero) return fallback;
        try
        {
            bool hasMemory = nvmlDeviceGetMemoryInfo(gpu, out var mem) == 0;
            return new(nvmlDeviceGetUtilizationRates(gpu, out var u) == 0 ? u.Core : fallback.UtilizationPercent,
                nvmlDeviceGetTemperature(gpu, 0, out var t) == 0 ? t : fallback.TemperatureC,
                hasMemory ? mem.Used : fallback.MemoryUsedBytes, hasMemory ? mem.Total : fallback.MemoryTotalBytes,
                nvmlDeviceGetFanSpeed(gpu, out var fan) == 0 ? Math.Min(100, fan) : fallback.FanPercent,
                nvmlDeviceGetPowerUsage(gpu, out var power) == 0 ? power / 1000d : fallback.PowerWatts);
        }
        catch (EntryPointNotFoundException) { gpu = IntPtr.Zero; return fallback; }
    }
    public void Dispose() { if (initialized) nvmlShutdown(); }
}

public static class MonitorSensors
{
    public static async Task<Readings> Read(HttpClient http, Sensors options, CancellationToken ct,
        Func<CancellationToken, Readings>? fallback = null)
    {
        try
        {
            // Reserve part of the refresh deadline for WMI even if HTTP hangs.
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(1200);
            var tree = JsonNode.Parse(await http.GetStringAsync(options.LhmUrl, timeout.Token));
            if (tree != null && Parse(tree) is var values && values != new Readings()) return values;
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or OperationCanceledException) { }
        ct.ThrowIfCancellationRequested();
        return (fallback ?? ReadWmi)(ct);
    }

    static Readings ReadWmi(CancellationToken ct)
    {
        foreach (var provider in new[] { "LibreHardwareMonitor", "OpenHardwareMonitor" })
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                using var search = new ManagementObjectSearcher(@"root\" + provider,
                    "SELECT Name, Identifier, SensorType, Value FROM Sensor");
                using var results = search.Get();
                var children = new JsonArray();
                foreach (ManagementObject item in results)
                    children.Add(new JsonObject { ["Text"] = (string)item["Name"], ["SensorId"] = (string)item["Identifier"],
                        ["Value"] = Convert.ToString(item["Value"], CultureInfo.InvariantCulture), ["Type"] = (string)item["SensorType"] });
                return Parse(new JsonObject { ["Children"] = children });
            }
            catch (Exception ex) when (ex is ManagementException or UnauthorizedAccessException or COMException) { }
        }
        return new();
    }

    public static Readings Parse(JsonNode tree)
    {
        double? cpu = null, load = null, temp = null, fan = null, power = null;
        long? total = null, used = null;
        void Walk(JsonNode node, string parent)
        {
            var label = node["Text"]?.ToString().ToLowerInvariant() ?? "";
            var path = parent + " " + label + " " + (node["SensorId"] + " " + node["ImageURL"] + " " + node["Type"]).ToLowerInvariant();
            if (node["Children"] is JsonArray children)
                foreach (var child in children) if (child != null) Walk(child, path);
            string raw = node["Value"]?.ToString().Replace(',', '.') ?? "";
            var match = Regex.Match(raw, @"^\s*(-?\d+(?:\.\d+)?)");
            if (!double.TryParse(match.Value, CultureInfo.InvariantCulture, out var value)) return;
            bool thermal = path.Contains("temperature") || raw.Contains("°C");
            if (path.Contains("cpu") && thermal && value is >= -50 and <= 150 &&
                (cpu == null || label.Contains("package") || label.Contains("tctl"))) cpu = value;
            if (!path.Contains("gpu") || value < 0) return;
            if (thermal && value <= 150 && (temp == null || label == "gpu core")) temp = value;
            else if (path.Contains("load") && label.Contains("core") && value <= 100) load = value;
            else if (label.Contains("fan") && (path.Contains("control") || raw.Contains('%')) && value <= 100) fan = value;
            else if (path.Contains("power") && value <= 5000 && (power == null || label.Contains("package"))) power = value;
            else if (label.Contains("memory") && !path.Contains("load"))
            {
                long bytes = (long)(value * (raw.Contains("GB") || raw.Contains("GiB") ? 1073741824d : 1048576d));
                if (label.EndsWith("used")) used = bytes;
                if (label.EndsWith("total")) total = bytes;
            }
        }
        Walk(tree, "");
        var gpu = new Gpu(load, temp, used, total, fan, power);
        return new(cpu, gpu == new Gpu() ? null : gpu);
    }
}
