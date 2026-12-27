namespace CydStats;

// Tells players from web browsers, where a video is not necessarily music.
public static class MusicSource
{
    static readonly string[] browsers =
        ["Chrome", "MSEdge", "Microsoft.MicrosoftEdge", "Firefox", "Mozilla.Firefox", "Opera", "Brave", "Vivaldi"];

    // Firefox may report only the hash of its installation, 16 hexadecimal digits.
    public static bool IsBrowser(string source) =>
        browsers.Any(name => source.StartsWith(name, StringComparison.OrdinalIgnoreCase))
        || source.Length == 16 && source.All(char.IsAsciiHexDigit);
}
