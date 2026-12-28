using System.Runtime.InteropServices;
using NAudio.Wave;

namespace CydStats.Tests;

// Synthetic signals and a scripted device only: these tests never open real audio hardware.
public class SpectrumTests
{
    static readonly TimeSpan Tick = TimeSpan.FromMilliseconds(5);
    static readonly WaveFormat Mono48 = WaveFormat.CreateIeeeFloatWaveFormat(48000, 1);

    static float[] Sine(double frequency, int rate, double amplitude = 0.5, int count = 0) =>
        [.. Enumerable.Range(0, count > 0 ? count : rate / 5)
            .Select(i => (float)(amplitude * Math.Sin(2 * Math.PI * frequency * i / rate)))];

    static int Band(double frequency) => (int)(Spectrum.Bands * Math.Log(frequency / 40) / Math.Log(16000 / 40d));
    static int Peak(byte[] levels) => Array.IndexOf(levels, levels.Max());

    [Theory]
    [InlineData(44100)]
    [InlineData(48000)]
    [InlineData(96000)]
    [InlineData(192000)]
    public void SinesPeakInTheirOwnBand(int rate)
    {
        var levels = Spectrum.Analyze(Sine(440, rate), rate);
        Assert.Equal(Spectrum.Bands, levels.Length);
        Assert.Equal(12, Band(440));
        Assert.Equal(12, Peak(levels));
        Assert.InRange(levels[12], 200, 240);
        Assert.Equal(0, levels[31]);
        Assert.Equal(2, Peak(Spectrum.Analyze(Sine(60, rate), rate)));
        Assert.Equal(30, Peak(Spectrum.Analyze(Sine(12000, rate), rate)));
    }

    [Theory]
    [InlineData(44100)]
    [InlineData(48000)]
    [InlineData(96000)]
    [InlineData(192000)]
    public void EveryBandRespondsToItsOwnFrequency(int rate)
    {
        for (int band = 0; band < Spectrum.Bands; band++)
        {
            var levels = Spectrum.Analyze(Sine(40 * Math.Pow(400, (band + 0.5) / Spectrum.Bands), rate), rate);
            Assert.InRange(Peak(levels), band - 1, band + 1);
            Assert.InRange(levels[band], 180, 255);
        }
    }

    [Fact]
    public void QuieterSoundGivesLowerLevels()
    {
        byte At(double amplitude) => Spectrum.Analyze(Sine(1000, 48000, amplitude), 48000)[Band(1000)];
        Assert.InRange(At(1), 245, 255);
        Assert.InRange(At(1) - At(0.1), 74, 83); // 20 of 65 dB.
        Assert.InRange(At(0.1) - At(0.01), 74, 83);
        Assert.Equal(0, At(0.0001));
    }

    [Theory]
    [InlineData(8000)]
    [InlineData(16000)]
    [InlineData(44100)]
    [InlineData(48000)]
    [InlineData(96000)]
    [InlineData(192000)]
    [InlineData(768000)]
    public void SilenceIsZeroAtEveryRate(int rate)
    {
        Assert.Equal(new byte[Spectrum.Bands], Spectrum.Analyze(new float[rate / 10], rate));
        Assert.Equal(new byte[Spectrum.Bands], Spectrum.Analyze([], rate));
    }

    [Fact]
    public void WhiteNoiseIsReasonablyFlat()
    {
        var random = new Random(1);
        var average = new double[Spectrum.Bands];
        for (int round = 0; round < 50; round++)
        {
            var levels = Spectrum.Analyze([.. Enumerable.Range(0, 4096).Select(_ => random.NextSingle() - 0.5f)], 48000);
            for (int i = 0; i < average.Length; i++) average[i] += levels[i] / 50d;
        }
        Assert.All(average, level => Assert.InRange(level, 50, 200));
        Assert.All(average.Zip(average.Skip(1)), pair => Assert.InRange(pair.Second - pair.First, -15, 15));
        // Beside the intended tilt of 1.5 dB per octave, the peak of a wide band with hundreds of bins
        // is about 10 dB above the only bin of a narrow one.
        double[] flat = [.. average.Select((level, band) => level * 65 / 255 - 1.5 * Math.Log2(40 * Math.Pow(400, band / 32d) / 1000))];
        Assert.All(flat, level => Assert.InRange(level, flat.Average() - 8, flat.Average() + 8));
    }

    [Fact]
    public void BrokenAndClippedInputIsSafe()
    {
        foreach (var value in new[] { float.NaN, float.PositiveInfinity, float.NegativeInfinity })
        {
            Assert.Equal(new byte[Spectrum.Bands], Spectrum.Analyze([.. Enumerable.Repeat(value, 4096)], 48000));
            var sine = Sine(440, 48000);
            sine[^1000] = value;
            Assert.Equal(12, Peak(Spectrum.Analyze(sine, 48000)));
        }
        float[] square = [.. Sine(440, 48000).Select(x => MathF.Sign(x))];
        Assert.Equal(12, Peak(Spectrum.Analyze(square, 48000)));
        Assert.Equal(255, Spectrum.Analyze([.. Sine(440, 48000).Select(x => x * float.MaxValue)], 48000)[12]);
    }

    public static TheoryData<WaveFormat> MixFormats()
    {
        var data = new TheoryData<WaveFormat>();
        foreach (int channels in new[] { 1, 2, 6, 8 })
        {
            data.Add(WaveFormat.CreateIeeeFloatWaveFormat(48000, channels));
            data.Add(new WaveFormatExtensible(48000, 32, channels)); // Float.
            foreach (int bits in new[] { 16, 24, 32 })
            {
                data.Add(new WaveFormat(48000, bits, channels));
                data.Add(new WaveFormatExtensible(48000, bits, channels, false, Math.Min(bits, 24), 0));
            }
        }
        return data;
    }

    // Front left and right carry the signal, further channels are silent as in stereo music on 7.1.
    static byte[] Encode(float[] mono, WaveFormat format)
    {
        bool real = format.Encoding == WaveFormatEncoding.IeeeFloat
            || format is WaveFormatExtensible x && x.ToStandardWaveFormat().Encoding == WaveFormatEncoding.IeeeFloat;
        using var stream = new MemoryStream();
        foreach (float sample in mono)
            for (int channel = 0; channel < format.Channels; channel++)
            {
                float value = channel < 2 ? sample : 0;
                stream.Write(real ? BitConverter.GetBytes(value)
                    : BitConverter.GetBytes((int)Math.Clamp(value * 2147483648d, int.MinValue, int.MaxValue))[(4 - format.BitsPerSample / 8)..]);
            }
        return stream.ToArray();
    }

    [Theory]
    [MemberData(nameof(MixFormats))]
    public async Task EveryMixFormatIsMeasuredAlike(WaveFormat format)
    {
        await using var run = new Session(new FakeOutput { Format = format });
        (await run.Capture(0)).Send(Encode(Sine(440, 48000, count: 4096), format));
        var levels = run.Spectrum.Levels(1000)!;
        Assert.Equal(12, Peak(levels));
        Assert.InRange(levels[12], 200, 240);
    }

    [Fact]
    public void DownmixKeepsFullScaleUnclipped()
    {
        var mono = new float[4];
        foreach (int channels in new[] { 1, 2, 8 })
        {
            var format = WaveFormat.CreateIeeeFloatWaveFormat(48000, channels);
            Spectrum.Downmix(Encode([1, -1, 0.5f, 0], format), format, mono);
            Assert.Equal([1, -1, 0.5f, 0], mono);
        }
        var pcm = new WaveFormat(48000, 16, 2);
        Spectrum.Downmix(MemoryMarshal.AsBytes<short>([short.MinValue, short.MinValue, 16384, 0, 0, 0, -16384, 16384]), pcm, mono);
        Assert.Equal([-1, 0.25f, 0, 0], mono);
    }

    [Fact]
    public async Task LevelsFallToZeroWithoutDataAtAnyCallRate()
    {
        async Task<List<byte>> Decay(int step)
        {
            await using var run = new Session(new FakeOutput());
            var capture = await run.Capture(0);
            Assert.Equal(new byte[Spectrum.Bands], run.Spectrum.Levels(900));
            capture.Send(Encode(Sine(440, 48000, count: 4096), Mono48));
            var levels = new List<byte>();
            byte[] first = run.Spectrum.Levels(1000)!, copy = [.. first];
            Assert.InRange(first[12], 200, 240); // The attack is immediate.
            for (int now = 1000 + step; now <= 3000; now += step)
            {
                var next = run.Spectrum.Levels(now)!;
                if (now % 100 == 0) levels.Add(next[12]);
            }
            Assert.Equal(copy, first);
            // Sound after the pause is measured without the old samples.
            capture.Send(Encode(Sine(8000, 48000, count: 4096), Mono48));
            Assert.Equal(0, run.Spectrum.Levels(3050)![12]);
            return levels;
        }
        var slow = await Decay(100);
        var fast = await Decay(10);
        Assert.Equal(20, slow.Count);
        Assert.Equal(slow.OrderDescending(), slow);
        Assert.InRange(slow[2], 50, 200); // Still falling smoothly after 300 ms.
        Assert.All(slow.Skip(9), level => Assert.Equal(0, level)); // Gone after a second.
        Assert.All(slow.Zip(fast), pair => Assert.InRange(pair.First - pair.Second, -45, 45));
        Assert.All(fast.Skip(9), level => Assert.Equal(0, level));
    }

    [Fact]
    public async Task SteadySoundDoesNotFlickerBetweenPackets()
    {
        await using var run = new Session(new FakeOutput());
        var capture = await run.Capture(0);
        var sine = Encode(Sine(440, 48000, count: 48000), Mono48);
        for (int packet = 0; packet < 20; packet++)
        {
            capture.Send(sine.AsSpan(packet * 9600, 9600)); // 50 ms of 440 Hz
            for (int i = 0; i < 5; i++)
                if (packet > 0) Assert.InRange(run.Spectrum.Levels(1000 + packet * 50 + i * 10)![12], 200, 240);
        }
    }

    [Fact]
    public async Task NothingIsReportedBeforeStartAndAfterCancellation()
    {
        var spectrum = new Spectrum(_ => { });
        Assert.Null(spectrum.Levels(0));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => spectrum.Run(new(true)));
        Assert.Null(spectrum.Levels(100));

        var output = new FakeOutput();
        var run = new Session(output);
        var capture = await run.Capture(0);
        Assert.NotNull(run.Spectrum.Levels(0));
        await run.DisposeAsync();
        Assert.Null(run.Spectrum.Levels(50));
        capture.Send(Encode(Sine(440, 48000), Mono48)); // A late callback is ignored.
        Assert.Null(run.Spectrum.Levels(100));
        Assert.Equal(1, output.Connected);
        Assert.Equal(1, output.Disposed);
        Assert.True(capture.Disposed);
        Assert.Empty(run.Log);
    }

    [Fact]
    public async Task ReopensWhenThePlayerMovesToAnotherOutput()
    {
        var output = new FakeOutput { Device = "speakers" };
        await using var run = new Session(output, retry: TimeSpan.FromMinutes(1)); // A switch does not wait for the retry.
        var first = await run.Capture(0);
        first.Send(Encode(Sine(440, 48000), Mono48));
        Assert.NotEqual(0, run.Spectrum.Levels(1000)![12]);
        output.Format = new WaveFormat(96000, 24, 2);
        output.Device = "headphones";
        var second = await run.Capture(1);
        Assert.Equal(("speakers", "headphones"), (first.Device, second.Device));
        Assert.True(first.Disposed);
        Assert.Equal(new byte[Spectrum.Bands], run.Spectrum.Levels(1010));
        second.Send(Encode(Sine(440, 96000), output.Format));
        Assert.Equal(12, Peak(run.Spectrum.Levels(1020)!));
        Assert.Empty(run.Log);
    }

    [Fact]
    public void ListensToTheOutputOfThePlayer()
    {
        AudioLevel gaming = new("gaming", true, 0, null), media = new("media", false, 0.4f, 0.4f), headset = new("headset", false, 0.5f, null);
        // The player counts even if a game is louder on the default output.
        Assert.Equal("media", Spectrum.Choose([gaming with { Peak = 0.9f }, media, headset], "gaming"));
        Assert.Equal("media", Spectrum.Choose([gaming, media with { Player = 0 }, headset], null));
        // Unknown player: the default output while it plays, otherwise the loudest, and no jumps in silence.
        media = media with { Player = null };
        Assert.Equal("gaming", Spectrum.Choose([gaming with { Peak = 0.1f }, media, headset], null));
        Assert.Equal("headset", Spectrum.Choose([gaming, media, headset], null));
        Assert.Equal("media", Spectrum.Choose([gaming, media, headset], "media"));
        Assert.Equal("media", Spectrum.Choose([gaming, media with { Peak = 0 }, headset with { Peak = 0 }], "media"));
        Assert.Equal("gaming", Spectrum.Choose([media with { Peak = 0 }, gaming], null));
        Assert.Equal("gaming", Spectrum.Choose([gaming], "unplugged"));
        Assert.Null(Spectrum.Choose([], "unplugged"));
        // A chosen output wins even in silence and against the player. While it is unplugged the app decides.
        Assert.Equal("headset", Spectrum.Choose([gaming, media with { Player = 1 }, headset with { Peak = 0 }], "media", "headset"));
        Assert.Equal("media", Spectrum.Choose([gaming, media with { Player = 1 }], null, "headset"));
        Assert.Equal("gaming", Spectrum.Choose([gaming with { Peak = 0.1f }, media], null, ""));
    }

    [Fact]
    public async Task QuietOutputsFillTheBarsToo()
    {
        async Task<byte[]> Play(float volume)
        {
            await using var run = new Session(new FakeOutput());
            var capture = await run.Capture(0);
            capture.Send(Encode(Array.ConvertAll(Sine(440, 48000, count: 4096), x => x * volume), Mono48));
            return run.Spectrum.Levels(1000)!;
        }
        var loud = await Play(1);
        // Sonar at a volume of 4% delivers the music 48 dB quieter.
        foreach (float volume in new[] { 0.1f, 0.004f, 0.0005f })
            Assert.All((await Play(volume)).Zip(loud), pair => Assert.InRange(pair.First - pair.Second, -25, 25));
        Assert.All(await Play(0), level => Assert.Equal(0, level));
    }

    [Fact]
    public async Task FollowsTheVolume()
    {
        await using var run = new Session(new FakeOutput());
        var capture = await run.Capture(0);
        var sine = Sine(440, 48000, count: 4096);
        byte Play(int now, float volume)
        {
            capture.Send(Encode(Array.ConvertAll(sine, x => x * volume), Mono48));
            return run.Spectrum.Levels(now)![12];
        }
        int now = 1000;
        for (; now < 3000; now += 50) Assert.InRange(Play(now, 0.5f), 200, 240);
        // A short quiet part stays quiet, a lower volume is made up for within seconds.
        for (; now < 6000; now += 50) if (now > 4000) Assert.InRange(Play(now, 0.02f), 60, 170); else Play(now, 0.02f);
        for (; now < 9500; now += 50) Play(now, 0.02f);
        Assert.InRange(Play(now, 0.02f), 200, 240);
        // Turned up again it is right at once.
        Assert.InRange(Play(now + 50, 0.5f), 200, 240);
    }

    [Fact]
    public async Task SaysOnceThatTheOutputIsSilent()
    {
        await using var run = new Session(new FakeOutput());
        var capture = await run.Capture(0);
        void Listen(int from, int to) { for (int now = from; now <= to; now += 50) run.Spectrum.Levels(now); }
        Listen(1000, 15000);
        Assert.Empty(run.Log);
        Listen(15050, 60000);
        Assert.Contains("No sound", Assert.Single(run.Log));
        // Sound makes a later silence news again, and a pause in the music does not count as silence.
        capture.Send(Encode(Sine(440, 48000, count: 4096), Mono48));
        Listen(60050, 70000);
        Listen(170000, 180000);
        Assert.Single(run.Log);
        Listen(180050, 200000);
        Assert.Equal(2, run.Log.Count);
    }

    [Theory]
    [InlineData("Vendor.Player_a1b2c3!App", @"\Program Files\WindowsApps\Vendor.Player_4.1.0.0_x64__a1b2c3\Player\Player.exe", true)]
    [InlineData("Vendor.Player_a1b2c3!App", @"\Program Files\WindowsApps\Vendor.PlayerTwo_4.1.0.0_x64__a1b2c3\Player.exe", false)]
    [InlineData("Spotify.exe", @"\Users\me\AppData\Roaming\Spotify\Spotify.exe", true)]
    [InlineData("Chrome", @"\Program Files\Google\Chrome\Application\chrome.exe", true)]
    [InlineData("Chrome.UserData.Profile1", @"\Program Files\Google\Chrome\Application\chrome.exe", true)]
    [InlineData("com.squirrel.Player.Player", @"\Users\me\AppData\Local\Player\app-1.0\Player.exe", true)]
    [InlineData(@"C:\Apps\foobar2000.exe", @"\Apps\foobar2000.exe", true)]
    [InlineData("Spotify.exe", @"\Games\game.exe", false)]
    [InlineData("308046B0AF4A39CB", @"\Program Files\Mozilla Firefox\firefox.exe", false)]
    [InlineData("", @"\Games\game.exe", false)]
    public void RecognizesTheSoundOfThePlayer(string player, string path, bool expected) =>
        Assert.Equal(expected, Spectrum.Plays(player, @"{0.0.0.00000000}.{guid}|\Device\HarddiskVolume3" + path + "%b{00000000-0000-0000-0000-000000000000}"));

    [Fact]
    public async Task ReopensAfterErrorsAndLogsEachProblemOnce()
    {
        var output = new FakeOutput { Device = null };
        await using var run = new Session(output);
        await Until(() => output.Connected > 3);
        Assert.Null(run.Spectrum.Levels(0));

        output.Error = new InvalidOperationException("Secret device name");
        output.Device = "speakers";
        int before = output.Connected;
        await Until(() => output.Connected > before + 3);

        output.Error = null;
        var first = await run.Capture(0);
        first.Stop(new COMException("Secret device name", unchecked((int)0x88890004)));
        var second = await run.Capture(1);
        Assert.True(first.Disposed);
        second.Stop(new COMException("Secret device name", unchecked((int)0x88890004)));
        var third = await run.Capture(2);
        Assert.NotNull(run.Spectrum.Levels(0));
        third.Stop(null);
        await run.Capture(3);

        output.Format = new WaveFormat(48000, 8, 2);
        first = output.Captures.Last();
        first.Stop(null);
        before = output.Connected;
        await Until(() => output.Connected > before + 3);
        Assert.Null(run.Spectrum.Levels(0));

        Assert.Equal(5, run.Log.Count);
        Assert.Equal(run.Log.Distinct(), run.Log);
        Assert.All(run.Log, line => Assert.StartsWith("Spectrum: ", line));
        Assert.DoesNotContain(run.Log, line => line.Contains("Secret"));
        Assert.Contains(run.Log, line => line.Contains("0x88890004"));
    }

    [Fact]
    public async Task ErrorsWhileCancellingStayCancellation()
    {
        using var quit = new CancellationTokenSource();
        var spectrum = new Spectrum(_ => Assert.Fail("Nothing to log"));
        spectrum.Levels(0);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => spectrum.Follow(() =>
        {
            quit.Cancel();
            throw new IOException("Audio service stopped");
        }, Tick, Tick, quit.Token).WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.Null(spectrum.Levels(0));
    }

    [Fact]
    public async Task LevelsAndCaptureCanRunTogether()
    {
        await using var run = new Session(new FakeOutput());
        var capture = await run.Capture(0);
        var data = Encode(Sine(440, 48000, count: 480), Mono48);
        var sending = Task.Run(() => { for (int i = 0; i < 2000; i++) capture.Send(data); });
        for (long now = 0; !sending.IsCompleted; now += 50) Assert.NotNull(run.Spectrum.Levels(now));
        await sending;
    }

    [Fact]
    public async Task CapturingCreatesNoGarbage()
    {
        await using var run = new Session(new FakeOutput());
        var capture = await run.Capture(0);
        var data = Encode(Sine(440, 48000, count: 480), Mono48);
        capture.Send(data);
        run.Spectrum.Levels(0);
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1000; i++) capture.Send(data);
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 10_000);
        before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 100; i++)
        {
            capture.Send(data);
            run.Spectrum.Levels(i * 50);
        }
        // Only the small results. A garbage collection may empty the pool, so a few new 64 KB buffers are fine, 100 are not.
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 1_000_000);
    }

    [Fact]
    public async Task CapturesOnlyWhileLevelsAreWanted()
    {
        var output = new FakeOutput();
        await using var run = new Session(output, wanted: false);
        await Task.Delay(50);
        Assert.Equal((0, 0), (output.Connected, output.Asked));

        Assert.Null(run.Spectrum.Levels(0)); // Asks for the capture without waiting for it.
        var first = await run.Capture(0);
        Assert.NotNull(run.Spectrum.Levels(50));
        for (int i = 0; i < 3; i++) // Regular calls keep it open.
        {
            run.Time += 4999;
            await run.Polls(3);
            Assert.False(first.Disposed);
            Assert.NotNull(run.Spectrum.Levels(100 + i * 50));
        }

        run.Time += 5000;
        await Until(() => output.Disposed == 1);
        Assert.True(first.Disposed);
        int asked = output.Asked;
        await Task.Delay(50);
        Assert.Equal((1, asked), (output.Connected, output.Asked)); // No stream and no device polling.

        Assert.Null(run.Spectrum.Levels(300));
        var second = await run.Capture(1);
        second.Send(Encode(Sine(440, 48000), Mono48));
        Assert.Equal(12, Peak(run.Spectrum.Levels(350)!));
        Assert.Empty(run.Log);
    }

    [Fact]
    public async Task ErrorsAreNotRetriedWhileNothingIsWanted()
    {
        var output = new FakeOutput { Device = null };
        await using var run = new Session(output);
        await Until(() => output.Connected > 2);
        run.Time += 5000;
        await Task.Delay(50); // Lets a retry that already started finish.
        int connected = output.Connected;
        await Task.Delay(50);
        Assert.Equal(connected, output.Connected);
        output.Device = "speakers";
        run.Spectrum.Levels(0);
        await run.Capture(0);
    }

    [Fact]
    public async Task SoundFromBeforeALongGapIsNotShown()
    {
        await using var run = new Session(new FakeOutput());
        var capture = await run.Capture(0);
        var sine = Encode(Sine(440, 48000), Mono48);
        run.Spectrum.Levels(1000);
        capture.Send(sine);
        Assert.InRange(run.Spectrum.Levels(2900)![12], 200, 240); // A slow telemetry reply loses nothing.
        capture.Send(sine);
        Assert.Equal(new byte[Spectrum.Bands], run.Spectrum.Levels(3_600_000));
        Assert.Equal(new byte[Spectrum.Bands], run.Spectrum.Levels(3_600_050));
        capture.Send(sine);
        Assert.Equal(12, Peak(run.Spectrum.Levels(3_600_100)!));
    }

    [Fact]
    public async Task AStuckCaptureDoesNotBlockStopping()
    {
        using var driver = new ManualResetEventSlim();
        var output = new FakeOutput { Stuck = driver };
        var run = new Session(output);
        var capture = await run.Capture(0);
        await run.DisposeAsync(); // Fails if stopping takes 10 s.
        Assert.False(capture.Disposed);
        Assert.Null(run.Spectrum.Levels(0));
        Assert.Empty(run.Log);
        driver.Set();
        await Until(() => capture.Disposed);
    }

    [Fact]
    public async Task AStuckCaptureIsNotReplacedBeforeItEnds()
    {
        using var driver = new ManualResetEventSlim();
        var output = new FakeOutput { Stuck = driver };
        await using var run = new Session(output);
        var first = await run.Capture(0);
        output.Device = "headphones";
        await Until(() => output.Disposed == 1);
        await Task.Delay(50);
        Assert.Equal(1, output.Connected);
        Assert.Null(run.Spectrum.Levels(0));
        driver.Set();
        await run.Capture(1);
        Assert.True(first.Disposed);
        Assert.Equal("Spectrum: Audio capture is not stopping.", Assert.Single(run.Log));
    }

    [Fact]
    public async Task AFailingCloseIsIgnored()
    {
        var output = new FakeOutput { CloseError = new InvalidOperationException("Secret device name") };
        await using var run = new Session(output);
        await run.Capture(0);
        output.Device = "headphones";
        await run.Capture(1);
        Assert.Empty(run.Log);
    }

    static async Task Until(Func<bool> done)
    {
        for (var end = Environment.TickCount64 + 10000; !done(); await Task.Delay(1))
            Assert.True(Environment.TickCount64 < end, "Timed out");
    }

    sealed class Session : IAsyncDisposable
    {
        readonly CancellationTokenSource quit = new();
        readonly FakeOutput output;
        readonly Task running;
        long time;
        public long Time { get => Volatile.Read(ref time); set => Volatile.Write(ref time, value); }
        public Spectrum Spectrum { get; }
        public List<string> Log { get; } = [];

        // Time stands still unless a test moves it, so one call of Levels keeps the capture open.
        public Session(FakeOutput output, TimeSpan? retry = null, bool wanted = true)
        {
            this.output = output;
            Spectrum = new(Log.Add, () => Time);
            if (wanted) Spectrum.Levels(0);
            // Only a stuck capture may reach the limit. A slow computer must not.
            var close = TimeSpan.FromMilliseconds(output.Stuck != null ? 100 : 5000);
            running = Spectrum.Follow(output.Connect, Tick, retry ?? Tick, quit.Token, close);
        }

        public Task Polls(int count)
        {
            int target = output.Asked + count;
            return Until(() => output.Asked >= target);
        }

        public async Task<FakeCapture> Capture(int index)
        {
            await Until(() => output.Captures.Count > index && output.Captures.ElementAt(index).Started);
            return output.Captures.ElementAt(index);
        }

        public async ValueTask DisposeAsync()
        {
            quit.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => running.WaitAsync(TimeSpan.FromSeconds(10)));
        }
    }

    sealed class FakeOutput : IAudioOutput
    {
        public volatile string? Device = "speakers";
        public volatile WaveFormat Format = Mono48;
        public volatile Exception? Error;
        public volatile Exception? CloseError;
        public volatile ManualResetEventSlim? Stuck;
        public volatile int Connected, Disposed, Asked;
        public System.Collections.Concurrent.ConcurrentQueue<FakeCapture> Captures { get; } = new();

        public IAudioOutput Connect() { Connected++; return this; }
        string? IAudioOutput.Device() { Asked++; return Device; }
        public IAudioCapture Open(string device)
        {
            if (Error is { } error) throw error;
            var capture = new FakeCapture(device, Format, Stuck, CloseError);
            Captures.Enqueue(capture);
            return capture;
        }
        public void Dispose() => Disposed++;
    }

    sealed class FakeCapture(string device, WaveFormat format, ManualResetEventSlim? stuck, Exception? closeError) : IAudioCapture
    {
        AudioData? data;
        Action<Exception?>? stopped;
        volatile bool started, disposed;
        public string Device => device;
        public WaveFormat Format => format;
        public bool Started => started;
        public bool Disposed => disposed;
        public void Start(AudioData data, Action<Exception?> stopped)
        {
            (this.data, this.stopped) = (data, stopped);
            started = true;
        }
        public void Send(ReadOnlySpan<byte> bytes) => data!(bytes);
        public void Stop(Exception? error) => stopped!(error);
        public void Dispose()
        {
            stuck?.Wait();
            disposed = true;
            if (closeError != null) throw closeError;
        }
    }
}
