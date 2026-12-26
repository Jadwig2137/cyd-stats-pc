namespace CydStats;

// Missing measurements are null. Limits stay null until the display reports its own.
public sealed record PluginLimits(int CpuPercent, int GpuPercent, int MemoryPercent, int GpuTemperatureC);
public sealed record PluginReadings(double? CpuPercent, double? GpuPercent, double? MemoryPercent,
    double? GpuTemperatureC, PluginLimits? Limits);
public sealed record PluginTrack(string Title, string Artist, string Album, string State);

// Called on a background thread, only while a permitted script asks. A call that
// blocks for seconds counts as a fault of that plugin, so return the latest sample.
public interface IPluginSources
{
    PluginReadings Readings();
    IReadOnlyList<ProgramUsage> Programs();
    IReadOnlyList<AgentState> Agents();
    PluginTrack? Track();
}

internal static class PluginData
{
    static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };

    public static JsonElement Read(IPluginSources sources, string method) => method switch
    {
        "readings" => Copy(Bounded(sources.Readings())),
        "programs" => Copy(sources.Programs().Take(32).Select(program => program with
        {
            Name = Cut(program.Name, 96),
            CpuPercent = Range(program.CpuPercent, 0, 100), GpuPercent = Range(program.GpuPercent, 0, 100)
        })),
        // The slot is for the sender. Scripts never see how sessions are told apart.
        "agents" => Copy(sources.Agents().Take(16).Select(agent => new { Project = Folder(agent.Project), agent.Status, agent.Time })),
        "track" => Copy(sources.Track() is { } track ? track with
        {
            Title = Cut(track.Title, 192), Artist = Cut(track.Artist, 192), Album = Cut(track.Album, 192)
        } : null),
        _ => throw new InvalidDataException()
    };

    // The display font lacks some letters. A name without any it can show would make the page invalid.
    static string Folder(string name) => Cut(Media.Text(name), 96).Trim() is { Length: > 0 } text ? text : "Unnamed project";

    static JsonElement Copy<T>(T value) => JsonSerializer.SerializeToElement(value, Json);

    static PluginReadings Bounded(PluginReadings value) => value with
    {
        CpuPercent = Range(value.CpuPercent, 0, 100), GpuPercent = Range(value.GpuPercent, 0, 100),
        MemoryPercent = Range(value.MemoryPercent, 0, 100), GpuTemperatureC = Range(value.GpuTemperatureC, -50, 200)
    };

    static double? Range(double? value, double min, double max) => value >= min && value <= max ? value : null;

    static string Cut(string text, int max)
    {
        var result = new StringBuilder();
        foreach (var rune in text.EnumerateRunes())
        {
            if ((max -= rune.Utf8SequenceLength) < 0) break;
            result.Append(Rune.IsControl(rune) ? " " : rune.ToString());
        }
        return result.ToString();
    }
}
