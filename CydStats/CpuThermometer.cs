using LibreHardwareMonitor.Hardware;

namespace CydStats;

public sealed class CpuThermometer : IDisposable
{
    readonly Computer computer = new() { IsCpuEnabled = true };

    public CpuThermometer()
    {
        try { computer.Open(); }
        catch { computer.Close(); throw; }
    }

    public static double? Select(IEnumerable<(string Name, float? Value)> sensors)
    {
        static int Priority(string name)
        {
            if (name.Contains("Tctl/Tdie", StringComparison.OrdinalIgnoreCase) ||
                name.Contains("Package", StringComparison.OrdinalIgnoreCase)) return 0;
            if (name.Contains("Tdie", StringComparison.OrdinalIgnoreCase) ||
                name.Contains("Tctl", StringComparison.OrdinalIgnoreCase)) return 1;
            if (name.Contains("Core", StringComparison.OrdinalIgnoreCase) ||
                name.Contains("CCD", StringComparison.OrdinalIgnoreCase)) return 2;
            return 3;
        }
        // Blocked driver access can yield a plausible-looking zero instead of null.
        return sensors.Where(s => s.Value is > 0 and <= 150 && Priority(s.Name) < 3 &&
                                   !s.Name.Contains("Distance", StringComparison.OrdinalIgnoreCase))
            .OrderBy(s => Priority(s.Name)).ThenByDescending(s => s.Value)
            .Select(s => (double?)s.Value).FirstOrDefault();
    }

    public double? Read()
    {
        var temperatures = new List<(string, float?)>();
        foreach (var device in computer.Hardware.Where(d => d.HardwareType == HardwareType.Cpu))
        {
            device.Update();
            foreach (var sensor in device.Sensors)
                if (sensor.SensorType == SensorType.Temperature) temperatures.Add((sensor.Name, sensor.Value));
        }
        return Select(temperatures);
    }

    public void Dispose() => computer.Close();
}
