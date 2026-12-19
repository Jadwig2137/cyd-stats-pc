namespace CydStats.Tests;

public class CpuTests
{
    [Fact]
    public async Task ServiceDiscardsInvalidOrPartialReadings()
    {
        using var buffer = new MemoryStream();
        foreach (var n in new[] { 45.25, 0, double.NaN, 151, 42.5 }) buffer.Write(BitConverter.GetBytes(n));
        buffer.WriteByte(0);
        buffer.Position = 0;
        var readings = new List<double?>();
        await Assert.ThrowsAsync<EndOfStreamException>(() => TemperaturePipe.ReadSamples(buffer, readings.Add, default));
        Assert.Equal(new double?[] { 45.25, null, null, null, 42.5 }, readings);
    }

    [Fact]
    public async Task ServiceReconnectsAndClearsOldMeasurements()
    {
        using var quit = new CancellationTokenSource(10000);
        var cpu = new CpuSource(_ => { });
        int connections = 0;
        await cpu.FollowService((accept, _) =>
        {
            Assert.Null(cpu.Temperature);
            accept(42);
            Assert.True(cpu.ReadingService);
            Assert.Equal(42, cpu.Temperature);
            if (++connections == 1) throw new IOException("Service restarted");
            quit.Cancel();
            return Task.CompletedTask;
        }, quit.Token);
        Assert.Equal(2, connections);
        Assert.Null(cpu.Temperature);
    }

#if VERIFY_SERVICE
    [Fact]
    public async Task LiveServiceReturnsValidCpuReadings()
    {
        using var stop = new CancellationTokenSource(15000);
        var readings = new List<double>();
        try
        {
            await TemperaturePipe.Receive(value =>
            {
                if (value.HasValue) readings.Add(value.Value);
                if (readings.Count == 3) stop.Cancel();
            }, stop.Token);
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        Console.WriteLine("Live CPU Celsius: " + string.Join(", ", readings));
        Assert.Equal(3, readings.Count);
    }
#endif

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
