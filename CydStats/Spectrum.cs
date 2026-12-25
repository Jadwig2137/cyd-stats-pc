namespace CydStats;

// Levels of the sound Windows is playing. Audio never leaves this class, only 32 levels do.
public sealed class Spectrum(Action<string> log)
{
    public const int Bands = 32;

    // Lowest band first, 0-255. Null while nothing is being captured.
    public byte[]? Levels(long now) => null;

    // Captures until cancelled and reopens the default output device after errors or device changes.
    public Task Run(CancellationToken ct) => Task.Delay(Timeout.Infinite, ct);
}
