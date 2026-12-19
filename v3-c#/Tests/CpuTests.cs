namespace CydStats.Tests;

public class CpuTests
{
    [Fact]
    public void EmbeddedReadingWinsWithoutDroppingExternalGpu()
    {
        var fallback = new Readings(46, new Gpu(15));
        Assert.Equal(46, fallback.WithCpu(null).CpuTemperature);
        Assert.Equal(46, fallback.WithCpu(0).CpuTemperature);
        var result = fallback.WithCpu(52.5);
        Assert.Equal(52.5, result.CpuTemperature);
        Assert.Equal(15, result.Graphics!.UtilizationPercent);
    }

    [Fact]
    public void PackageAndDieTemperaturesTakePriority()
    {
        Assert.Equal(48, CpuThermometer.Select([("CPU CCD1 (Tdie)", 63), ("Core (Tctl/Tdie)", 48)]));
        Assert.Equal(54, CpuThermometer.Select([("CPU Core #1", 60), ("CPU Package", 54)]));
        Assert.Equal(61, CpuThermometer.Select([("CPU Core #1", 60), ("CPU Core #2", 61)]));
    }

    [Fact]
    public void RejectsUnreadableAndUnrelatedValues()
    {
        Assert.Null(CpuThermometer.Select([("Core (Tctl/Tdie)", 0), ("CPU Package", null),
            ("Core", float.NaN), ("CPU Core #1 Distance to TjMax", 40), ("GPU", 50), ("Core", 255)]));
    }

#if VERIFY_CPU
    [Fact]
    public void LiveCpuSensors()
    {
        using var cpu = new CpuThermometer();
        Assert.InRange(cpu.Read() ?? 0, 1, 150);
    }
#endif
}
