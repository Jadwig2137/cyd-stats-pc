using System.Buffers;
using System.Buffers.Binary;
using System.Numerics;
using NAudio.CoreAudioApi;
using NAudio.Dsp;
using NAudio.Wave;
using Complex = NAudio.Dsp.Complex;

namespace CydStats;

public delegate void AudioData(ReadOnlySpan<byte> data);

// The sound output being measured. Tests supply their own, CI has no audio device.
public interface IAudioOutput : IDisposable
{
    string? Device(); // The one to listen to now, null when there is none.
    IAudioCapture Open(string device);
}

// Peaks are 0-1. Player is null when the media player has no active sound on this output.
public record struct AudioLevel(string Device, bool Default, float Peak, float? Player);

// Playing: some sound was going through it when the list was made.
public sealed record SoundOutput(string Id, string Name, bool Playing = false)
{
    public static readonly SoundOutput Automatic = new("", "Automatic");
    public override string ToString() => Playing ? Name + "  ·  playing now" : Name;
}

public interface IAudioCapture : IDisposable
{
    WaveFormat Format { get; }
    void Start(AudioData data, Action<Exception?> stopped);
}

// Levels of the sound Windows is playing. Audio never leaves this class, only 32 levels do.
// Captures on demand: an open audio stream can keep the PC awake, so there is none unless Levels is being called.
public sealed class Spectrum(Action<string> log, Func<long>? time = null, Func<string?>? player = null, string? chosen = null)
{
    public const int Bands = 32;
    const double Lowest = 40, Highest = 16000, Range = 65; // Hz, Hz, dB
    const double Tilt = 1.5;            // dB per octave around 1 kHz, music gets quieter towards the treble.
    // Virtual outputs such as those of SteelSeries Sonar apply their volume before the sound can be heard here,
    // so music can arrive 50 dB too quiet. The loudest band of the last seconds is lifted to Full.
    const double Full = -10, Faintest = -100, MostBoost = 80, BoostPerMs = 0.02; // dB
    const int LoudForMs = 4000;
    const float FallPerMs = 255f / 600;
    const int QuietAfterMs = 100;       // Packets arrive about every 30 ms while anything plays.
    const int ForgetAfterMs = 2000;     // Sound from before a longer gap between calls is not shown.
    const int SilentAfterMs = 15000;    // Music without any sound for this long means a wrong output.
    const int IdleAfterMs = 5000;       // The capture closes this long after the last call.

    readonly Lock gate = new();
    readonly Func<long> clock = time ?? (() => Environment.TickCount64);
    readonly float[] shown = new float[Bands];
    WaveFormat? format;                 // Null while nothing is being captured.
    float[] ring = [], recent = [];
    byte[] target = new byte[Bands];
    int position;
    bool fresh;
    long heard, last, sounded, loudAt;
    double loudest;                     // dB
    readonly double[] bands = new double[Bands];
    bool listening, silent; // Listening is false until the first call after a capture has started.
    long wantedUntil = long.MinValue;
    TaskCompletionSource wanted = new(TaskCreationOptions.RunContinuationsAsynchronously);
    Task closing = Task.CompletedTask;

    // Lowest band first, 0-255. Null while nothing is being captured. Each call keeps the capture
    // open or asks for it, without waiting for it.
    public byte[]? Levels(long now)
    {
        var levels = Measure(now, out bool silence);
        if (silence) log("Spectrum: No sound on the output the app listens to. Check that it is not muted or choose another one under Sources → Spectrum sound.");
        return levels;
    }

    byte[]? Measure(long now, out bool silence)
    {
        silence = false;
        lock (gate)
        {
            wantedUntil = clock() + IdleAfterMs;
            wanted.TrySetResult();
            long passed = Math.Max(0, now - last);
            last = now;
            if (format == null) return null;
            if (passed > ForgetAfterMs)
            {
                fresh = false;
                sounded = now;
                Array.Clear(ring);
                Array.Clear(target);
                Array.Clear(shown);
            }
            if (fresh)
            {
                fresh = false;
                heard = now;
                ring.AsSpan(position).CopyTo(recent);
                ring.AsSpan(0, position).CopyTo(recent.AsSpan(ring.Length - position));
                Measure(recent, format.SampleRate, bands);
                double top = bands.Max();
                if (top >= loudest) (loudest, loudAt) = (top, now);
                else if (top > Faintest && now - loudAt > LoudForMs) loudest = Math.Max(top, loudest - passed * BoostPerMs);
                target = Scale(bands, loudest > Faintest ? Math.Clamp(Full - loudest, 0, MostBoost) : 0);
            }
            // Loopback sends nothing during silence.
            else if (now - heard > QuietAfterMs)
            {
                Array.Clear(ring);
                Array.Clear(target);
            }
            if (!listening || Array.Exists(target, x => x > 0)) (sounded, listening, silent) = (now, true, false);
            else if (!silent && now - sounded > SilentAfterMs) silence = silent = true;
            float fall = passed * FallPerMs;
            var levels = new byte[Bands];
            for (int i = 0; i < Bands; i++)
                levels[i] = (byte)MathF.Round(shown[i] = Math.Max(target[i], shown[i] - fall));
            return levels;
        }
    }

    // Runs until cancelled. Reopens the output after errors or when the player moves to another one.
    public Task Run(CancellationToken ct) => Task.Run(() =>
        Follow(() => new Output(player, chosen), TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(5), ct), ct);

    public async Task Follow(Func<IAudioOutput> connect, TimeSpan poll, TimeSpan retry, CancellationToken ct, TimeSpan? close = null)
    {
        var logged = new HashSet<string>();
        while (true)
        {
            // One capture at a time, so a stuck driver cannot collect threads or feed old sound into a new capture.
            if (!closing.IsCompleted)
            {
                ct.ThrowIfCancellationRequested();
                log("Spectrum: Audio capture is not stopping.");
                await closing.WaitAsync(ct);
            }
            await Wanted().WaitAsync(ct);
            string? problem;
            try { problem = await Capture(connect, poll, close ?? TimeSpan.FromSeconds(2), logged.Clear, ct); }
            catch (Exception ex)
            {
                ct.ThrowIfCancellationRequested();
                problem = Describe(ex);
            }
            if (problem == null) continue;
            if (logged.Add(problem)) log("Spectrum: " + problem);
            await Task.Delay(retry, ct);
        }
    }

    // Completes at the next call of Levels, or at once when the last one is recent.
    Task Wanted()
    {
        lock (gate)
        {
            if (wantedUntil <= clock() && wanted.Task.IsCompleted)
                wanted = new(TaskCreationOptions.RunContinuationsAsynchronously);
            return wanted.Task;
        }
    }

    // Returns the problem that ended the capture, null when it is not wanted or another output is in use.
    async Task<string?> Capture(Func<IAudioOutput> connect, TimeSpan poll, TimeSpan close, Action healthy, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var output = connect();
        if (output.Device() is not string device) return "No audio output device.";
        var capture = output.Open(device);
        try
        {
            if (!Begin(capture.Format))
                return $"Unsupported audio format ({capture.Format.Encoding}, {capture.Format.BitsPerSample} bit).";
            var stopped = new TaskCompletionSource<Exception?>(TaskCreationOptions.RunContinuationsAsynchronously);
            capture.Start(Feed, error => stopped.TrySetResult(error));
            for (int polls = 1; ; polls++)
            {
                long left;
                lock (gate) left = wantedUntil - clock();
                if (left <= 0) return null;
                var wait = TimeSpan.FromMilliseconds(Math.Min(left, poll.TotalMilliseconds));
                if (await Task.WhenAny(stopped.Task, Task.Delay(wait, ct)) == stopped.Task) break;
                ct.ThrowIfCancellationRequested();
                // Loopback silently stays on the old device.
                if (output.Device() != device) return null;
                if (polls == 30) healthy(); // A later failure is news again.
            }
            return await stopped.Task is Exception ex ? Describe(ex) : "Audio capture stopped.";
        }
        finally
        {
            lock (gate) format = null;
            // Waits for the capture thread, which a stuck driver can hold forever. Stopping the sender must not hang then.
            closing = Task.Run(() => { try { capture.Dispose(); } catch (Exception) { } });
            await closing.WaitAsync(close).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }

    // No message text, it could name a device.
    static string Describe(Exception ex) => $"Audio capture failed ({ex.GetType().Name} 0x{ex.HResult:X8}).";

    bool Begin(WaveFormat mix)
    {
        if (mix is WaveFormatExtensible extensible) mix = extensible.ToStandardWaveFormat();
        if (mix.Channels < 1 || mix.SampleRate < 1 || !(mix.Encoding == WaveFormatEncoding.Pcm && mix.BitsPerSample is 16 or 24 or 32
            || mix.Encoding == WaveFormatEncoding.IeeeFloat && mix.BitsPerSample == 32)) return false;
        lock (gate)
        {
            ring = new float[Window(mix.SampleRate)];
            recent = new float[ring.Length];
            position = 0;
            fresh = false;
            Array.Clear(target);
            Array.Clear(shown);
            listening = false;
            loudest = double.NegativeInfinity;
            format = mix;
        }
        return true;
    }

    void Feed(ReadOnlySpan<byte> data)
    {
        lock (gate)
        {
            if (format == null) return;
            int size = format.Channels * format.BitsPerSample / 8;
            while (data.Length >= size)
            {
                int frames = Math.Min(data.Length / size, ring.Length - position);
                Downmix(data, format, ring.AsSpan(position, frames));
                data = data[(frames * size)..];
                position = (position + frames) % ring.Length;
                fresh = true;
            }
        }
    }

    // Stereo music on a 5.1 or 7.1 device uses the front pair only, so dividing by every channel would
    // make it up to 12 dB quieter. The sum of all channels may pass 1, a float does not clip there.
    public static void Downmix(ReadOnlySpan<byte> data, WaveFormat format, Span<float> mono)
    {
        const float Full = 2147483648f;
        bool real = format.Encoding == WaveFormatEncoding.IeeeFloat;
        int width = format.BitsPerSample / 8;
        float scale = 1f / Math.Min(format.Channels, 2);
        for (int frame = 0; frame < mono.Length; frame++)
        {
            float sum = 0;
            for (int channel = 0; channel < format.Channels; channel++, data = data[width..])
                sum += width switch
                {
                    2 => BinaryPrimitives.ReadInt16LittleEndian(data) / 32768f,
                    3 => (data[0] << 8 | data[1] << 16 | data[2] << 24) / Full,
                    _ => real ? BinaryPrimitives.ReadSingleLittleEndian(data) : BinaryPrimitives.ReadInt32LittleEndian(data) / Full
                };
            mono[frame] = sum * scale;
        }
    }

    // About 43 ms: 2048 samples at 44.1 and 48 kHz, 8192 at 192 kHz.
    static int Window(int sampleRate) => (int)BitOperations.RoundUpToPowerOf2((uint)Math.Clamp(sampleRate / 24, 512, 16384));

    static double Edge(int band) => Lowest * Math.Pow(Highest / Lowest, (double)band / Bands);

    // Levels of the last window of mono samples.
    public static byte[] Analyze(ReadOnlySpan<float> samples, int sampleRate)
    {
        var decibels = new double[Bands];
        Measure(samples, sampleRate, decibels);
        return Scale(decibels, 0);
    }

    static byte[] Scale(double[] decibels, double boost) =>
        Array.ConvertAll(decibels, x => (byte)Math.Round(Math.Clamp(255 * (1 + (x + boost) / Range), 0, 255)));

    // A full scale sine is 0 dB.
    static void Measure(ReadOnlySpan<float> samples, int sampleRate, double[] result)
    {
        // Zero padding puts bins at most 6 Hz apart, so even the lowest band (8 Hz wide) has its own.
        const int Padding = 4;
        int size = Window(sampleRate), points = size * Padding;
        if (samples.Length > size) samples = samples[^size..];
        int start = size - samples.Length;
        var bins = ArrayPool<Complex>.Shared.Rent(points);
        try
        {
            Array.Clear(bins, 0, points);
            for (int i = 0; i < samples.Length; i++)
                if (float.IsFinite(samples[i]))
                    bins[i].X = Math.Clamp(samples[i], -16, 16) * (0.5f - 0.5f * MathF.Cos(MathF.Tau * (start + i) / size));
            FastFourierTransform.FFT(true, BitOperations.Log2((uint)points), bins);
            double step = (double)sampleRate / points;
            for (int band = 0; band < Bands; band++)
            {
                double low = Edge(band), end = Math.Min(Edge(band + 1) / step, points / 2);
                float power = 0;
                for (int bin = (int)Math.Ceiling(low / step); bin < end; bin++)
                    power = Math.Max(power, bins[bin].X * bins[bin].X + bins[bin].Y * bins[bin].Y);
                // A full scale sine is 0 dB: half its amplitude per bin, half of that after the Hann window.
                result[band] = 10 * Math.Log10(power * 16 * Padding * Padding + 1e-15) + Tilt * Math.Log2(low / 1000);
            }
        }
        finally { ArrayPool<Complex>.Shared.Return(bins); }
    }

    // Mixers such as SteelSeries Sonar play music on another output than the default one, where all is quiet.
    // An unknown player is assumed on the default output, or on the loudest one when the default is silent.
    // The output chosen by the user always wins, except while it is unplugged.
    public static string? Choose(IReadOnlyList<AudioLevel> outputs, string? current, string? chosen = null)
    {
        if (!string.IsNullOrEmpty(chosen) && outputs.Any(x => x.Device == chosen)) return chosen;
        var players = outputs.Where(x => x.Player != null).ToList();
        var from = players.Count > 0 ? players : outputs;
        float Level(AudioLevel x) => x.Player ?? x.Peak;
        AudioLevel? Find(Func<AudioLevel, bool> wanted) => from.Where(wanted).Select(x => (AudioLevel?)x).FirstOrDefault();
        return (Find(x => x.Device == current && Level(x) > 0)
            ?? Find(x => x.Default && Level(x) > 0)
            ?? from.Where(x => Level(x) > 0).OrderByDescending(Level).Select(x => (AudioLevel?)x).FirstOrDefault()
            // Silence everywhere, for example between two songs, is no reason to move.
            ?? Find(x => x.Device == current) ?? Find(x => x.Default) ?? Find(_ => true))?.Device;
    }

    // Compares the app name Windows reports for the media session with the program behind an audio session.
    public static bool Plays(string? player, string session)
    {
        // "{device}|\Device\HarddiskVolume3\folder\Player.exe%b{...}"
        var path = session[(session.IndexOf('|') + 1)..];
        if (path.IndexOf('%') is >= 0 and var end) path = path[..end];
        var parts = path.Split('\\', '/');
        if (string.IsNullOrEmpty(player) || parts.Length < 2) return false;
        if (player.IndexOf('!') is > 0 and var bang)
        {
            // Store app "Name_publisher!App" in the folder "Name_1.0.0.0_x64__publisher".
            var family = player[..bang].Split('_');
            return family.Length == 2 && parts.Any(x => x.StartsWith(family[0] + "_", StringComparison.OrdinalIgnoreCase)
                && x.EndsWith("_" + family[1], StringComparison.OrdinalIgnoreCase));
        }
        static string Program(string x) => x.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? x[..^4] : x;
        var name = Program(player.Split('\\', '/')[^1]);
        // "Spotify.exe" and "Chrome", but also "com.squirrel.Player.Player" and "Chrome.UserData.Profile1".
        return name.Split('.').Append(name).Contains(Program(parts[^1]), StringComparer.OrdinalIgnoreCase);
    }

    // Takes about a quarter of a second, because one look at the level can hit a pause in the music.
    public static List<SoundOutput> Outputs()
    {
        using var devices = new MMDeviceEnumerator();
        var active = devices.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active).ToList();
        try
        {
            var peaks = new float[active.Count];
            for (int look = 0; look < 6; look++)
            {
                if (look > 0) Thread.Sleep(40);
                for (int i = 0; i < peaks.Length; i++)
                    try { peaks[i] = Math.Max(peaks[i], active[i].AudioMeterInformation.MasterPeakValue); }
                    catch (Exception) { }
            }
            var found = new List<SoundOutput>();
            for (int i = 0; i < peaks.Length; i++)
                try { found.Add(new(active[i].ID, active[i].FriendlyName, peaks[i] > 0.0001f)); }
                catch (Exception) { }
            return [.. found.OrderBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase)];
        }
        finally { foreach (var device in active) device.Dispose(); }
    }

    sealed class Output(Func<string?>? player, string? chosen) : IAudioOutput
    {
        readonly MMDeviceEnumerator devices = new();
        string? current;

        public string? Device()
        {
            string? preferred = null;
            if (devices.TryGetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia, out var device))
                using (device) preferred = device.ID;
            var levels = new List<AudioLevel>();
            foreach (var output in devices.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
                using (output)
                {
                    // An output that disappears or refuses must not hide the others.
                    try { levels.Add(new(output.ID, output.ID == preferred, output.AudioMeterInformation.MasterPeakValue, Player(output))); }
                    catch (Exception) { }
                }
            return current = Choose(levels, current, chosen) ?? preferred;
        }

        float? Player(MMDevice output)
        {
            if (player?.Invoke() is not { Length: > 0 } name) return null;
            float? peak = null;
            using var manager = output.AudioSessionManager;
            using var sessions = manager.Sessions;
            for (int i = 0; i < sessions.Count; i++)
            {
                using var session = sessions[i];
                if (session.State == NAudio.CoreAudioApi.Interfaces.AudioSessionState.AudioSessionStateActive && Plays(name, session.GetSessionIdentifier))
                    peak = Math.Max(peak ?? 0, session.AudioMeterInformation.MasterPeakValue);
            }
            return peak;
        }

        public IAudioCapture Open(string device) => new Loopback(devices.GetDevice(device));
        public void Dispose() => devices.Dispose();
    }

    sealed class Loopback : IAudioCapture
    {
        readonly MMDevice device;
        readonly WasapiRecorder recorder;

        public Loopback(MMDevice device)
        {
            this.device = device;
            try
            {
                // Polls every half buffer, also during silence, so stopping takes 30 ms at most.
                recorder = new WasapiRecorderBuilder().WithDevice(device).WithLoopbackCapture()
                    .WithPollingSync().WithBufferLength(60).Build();
            }
            catch { device.Dispose(); throw; }
        }

        public WaveFormat Format => recorder.WaveFormat;
        public void Start(AudioData data, Action<Exception?> stopped)
        {
            recorder.DataAvailable += (buffer, _, _, _) => data(buffer);
            recorder.RecordingStopped += (_, e) => stopped(e.Exception);
            recorder.StartRecording();
        }
        public void Dispose()
        {
            // NAudio loses a stop request that arrives while its thread is starting and then waits forever.
            while (recorder.CaptureState == CaptureState.Starting) Thread.Sleep(5);
            recorder.Dispose();
            device.Dispose();
        }
    }
}
