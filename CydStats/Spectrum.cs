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
    string? DefaultDevice();
    IAudioCapture Open(string device);
}

public interface IAudioCapture : IDisposable
{
    WaveFormat Format { get; }
    void Start(AudioData data, Action<Exception?> stopped);
}

// Levels of the sound Windows is playing. Audio never leaves this class, only 32 levels do.
public sealed class Spectrum(Action<string> log)
{
    public const int Bands = 32;
    const double Lowest = 40, Highest = 16000, Range = 65; // Hz, Hz, dB
    const double Tilt = 1.5;            // dB per octave around 1 kHz, music gets quieter towards the treble.
    const float FallPerMs = 255f / 600;
    const int QuietAfterMs = 100;       // Packets arrive about every 30 ms while anything plays.

    readonly Lock gate = new();
    readonly float[] shown = new float[Bands];
    WaveFormat? format;                 // Null while nothing is being captured.
    float[] ring = [], recent = [];
    byte[] target = new byte[Bands];
    int position;
    bool fresh;
    long heard, last;

    // Lowest band first, 0-255. Null while nothing is being captured.
    public byte[]? Levels(long now)
    {
        lock (gate)
        {
            if (format == null) return null;
            if (fresh)
            {
                fresh = false;
                heard = now;
                ring.AsSpan(position).CopyTo(recent);
                ring.AsSpan(0, position).CopyTo(recent.AsSpan(ring.Length - position));
                target = Analyze(recent, format.SampleRate);
            }
            // Loopback sends nothing during silence.
            else if (now - heard > QuietAfterMs)
            {
                Array.Clear(ring);
                Array.Clear(target);
            }
            float fall = Math.Max(0, now - last) * FallPerMs;
            last = now;
            var levels = new byte[Bands];
            for (int i = 0; i < Bands; i++)
                levels[i] = (byte)MathF.Round(shown[i] = Math.Max(target[i], shown[i] - fall));
            return levels;
        }
    }

    // Captures until cancelled and reopens the default output device after errors or device changes.
    public Task Run(CancellationToken ct) => Task.Run(() =>
        Follow(() => new Output(), TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(5), ct), ct);

    public async Task Follow(Func<IAudioOutput> connect, TimeSpan poll, TimeSpan retry, CancellationToken ct)
    {
        var logged = new HashSet<string>();
        while (true)
        {
            string? problem;
            try { problem = await Capture(connect, poll, logged.Clear, ct); }
            catch (Exception ex)
            {
                ct.ThrowIfCancellationRequested();
                problem = Describe(ex);
            }
            finally { lock (gate) format = null; }
            if (problem == null) continue;
            if (logged.Add(problem)) log("Spectrum: " + problem);
            await Task.Delay(retry, ct);
        }
    }

    // Returns the problem that ended the capture, null when the default device changed.
    async Task<string?> Capture(Func<IAudioOutput> connect, TimeSpan poll, Action healthy, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var output = connect();
        if (output.DefaultDevice() is not string device) return "No audio output device.";
        using var capture = output.Open(device);
        if (!Begin(capture.Format))
            return $"Unsupported audio format ({capture.Format.Encoding}, {capture.Format.BitsPerSample} bit).";
        var stopped = new TaskCompletionSource<Exception?>(TaskCreationOptions.RunContinuationsAsynchronously);
        capture.Start(Feed, error => stopped.TrySetResult(error));
        for (int polls = 1; await Task.WhenAny(stopped.Task, Task.Delay(poll, ct)) != stopped.Task; polls++)
        {
            ct.ThrowIfCancellationRequested();
            // Loopback silently stays on the old device.
            if (output.DefaultDevice() != device) return null;
            if (polls == 30) healthy(); // A later failure is news again.
        }
        return await stopped.Task is Exception ex ? Describe(ex) : "Audio capture stopped.";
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
        // Zero padding puts bins at most 6 Hz apart, so even the lowest band (8 Hz wide) has its own.
        const int Padding = 4;
        int size = Window(sampleRate), points = size * Padding;
        if (samples.Length > size) samples = samples[^size..];
        int start = size - samples.Length;
        var levels = new byte[Bands];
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
                double decibels = 10 * Math.Log10(power * 16 * Padding * Padding + 1e-12) + Tilt * Math.Log2(low / 1000);
                levels[band] = (byte)Math.Round(Math.Clamp(255 * (1 + decibels / Range), 0, 255));
            }
        }
        finally { ArrayPool<Complex>.Shared.Return(bins); }
        return levels;
    }

    sealed class Output : IAudioOutput
    {
        readonly MMDeviceEnumerator devices = new();
        public string? DefaultDevice()
        {
            if (!devices.TryGetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia, out var device)) return null;
            using (device) return device.ID;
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
            recorder.Dispose();
            device.Dispose();
        }
    }
}
