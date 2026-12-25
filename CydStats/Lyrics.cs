namespace CydStats;

// Original metadata as reported by the player, before Media.Text romanizes it for the display.
public record TrackQuery(string Title, string Artist, string Album, double? DurationS);

// T is seconds from the start of the track. An empty Text is an instrumental break.
public record LyricLine(double T, string Text);

public static class Lrc
{
    // Sorted, display-ready lines. Empty when nothing in the text can be shown.
    public static IReadOnlyList<LyricLine> Parse(string? text) => [];

    // Up to six lines starting one before the line current at the position.
    public static IReadOnlyList<LyricLine> Window(IReadOnlyList<LyricLine> lines, double position) => [];
}

public sealed class LyricsClient(HttpClient http, Func<long>? clock = null)
{
    // Empty when the track has no synced lyrics. Throws IOException or HttpRequestException when it is worth retrying.
    public Task<IReadOnlyList<LyricLine>> Find(TrackQuery track, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<LyricLine>>([]);
}
