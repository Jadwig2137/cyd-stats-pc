global using System.IO;
global using System.Net.Http;
global using System.Text.Json;
global using System.Text.Json.Nodes;
global using System.Text;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json.Serialization;

namespace CydStats;

public static class Wire
{
    public static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        AllowTrailingCommas = true
    };
    public static byte[] Encode(object data) => JsonSerializer.SerializeToUtf8Bytes(data, Json);
    public static T Parse<T>(string text) => JsonSerializer.Deserialize<T>(text, Json)
        ?? throw new InvalidDataException("Expected a JSON object.");
}

public sealed class Settings
{
    public Wifi Wifi { get; set; } = new();
    public Clock Time { get; set; } = new();
    public Device Esp32 { get; set; } = new();
    public Link Connection { get; set; } = new();
    public Forecast Weather { get; set; } = new();
    public Sensors Sensors { get; set; } = new();
    public Display Display { get; set; } = new();
    public Music Music { get; set; } = new();
    public Tokens Security { get; set; } = new();
    public Protocol Protocol { get; set; } = new();
    public PluginOptions Plugins { get; set; } = new();
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public CommandEndpoint? Media { get; set; }
    [JsonExtensionData] public Dictionary<string, JsonElement>? Extra { get; set; }

    public Settings Copy() => Wire.Parse<Settings>(JsonSerializer.Serialize(this, Wire.Json));
    public void Validate()
    {
        if (Wifi is null || Time is null || Esp32 is null || Connection is null || Weather is null ||
            Sensors is null || Display is null || Music is null || Security is null || Protocol is null || Plugins is null)
            throw new InvalidDataException("A settings section is missing.");
        Connection.Validate(Esp32.Ip);
        Display.Validate();
        if (Music.LyricsOffsetMs is < -5000 or > 5000)
            throw new InvalidDataException("The lyrics offset must be between -5000 and 5000 ms.");
        if (Music.JapaneseLyrics is not ("both" or "original" or "romaji"))
            throw new InvalidDataException("Japanese lyrics must be both, original or romaji.");
        if (Music.CoverTone is null || !CoverArt.Tones.ContainsKey(Music.CoverTone))
            throw new InvalidDataException("The cover tone must be natural, deep or deepest.");
        if (Plugins.RotationSeconds is < 5 or > 300)
            throw new InvalidDataException("The plugin rotation time must be between 5 and 300 seconds.");
        if (Protocol.Version != 2 || Protocol.StaleAfterMs <= 0)
            throw new InvalidDataException("Use protocol 2 with a positive timeout.");
        if (Media != null && (Media.CommandPort is < 1 or > 65535 ||
            !System.Net.IPAddress.TryParse(Media.CommandBind, out _)))
            throw new InvalidDataException("Check the media command bind address and port.");
        if (string.IsNullOrWhiteSpace(Time.NtpServer) || Time.NtpServer.Any(char.IsWhiteSpace) ||
            Time.GmtOffsetSec is < -43200 or > 50400 || Time.DaylightOffsetSec is < -7200 or > 7200)
            throw new InvalidDataException("Check the NTP server and clock offsets.");
        if (Weather.Units is not ("celsius" or "fahrenheit") || Weather.RefreshMinutes is < 1 or > 1440 ||
            Weather.Enabled && string.IsNullOrWhiteSpace(Weather.Location))
            throw new InvalidDataException("Check the weather location, units and refresh interval.");
        if (Sensors.LhmEnabled && (!Uri.TryCreate(Sensors.LhmUrl, UriKind.Absolute, out var url)
            || url.Scheme is not ("http" or "https")))
            throw new InvalidDataException("Enter a valid sensor HTTP URL.");
        foreach (var token in new[] { Security.TelemetryToken, Security.MediaControlToken })
            if (token is null || token.Any(c => c <= 32 || c > 126))
                throw new InvalidDataException("Tokens must use printable ASCII without spaces.");
    }
}

public sealed class CommandEndpoint
{
    public string CommandBind { get; set; } = "0.0.0.0";
    public int CommandPort { get; set; } = 8765;
}

public sealed class Wifi
{
    public string Ssid { get; set; } = "";
    public string Password { get; set; } = "";
}
public sealed class Clock
{
    public string NtpServer { get; set; } = "pool.ntp.org";
    public string Timezone { get; set; } = "CET-1CEST,M3.5.0,M10.5.0/3";
    public int GmtOffsetSec { get; set; } = 3600;
    public int DaylightOffsetSec { get; set; }
    // Whether the display shows a clock while the PC is locked. Not in Display, because Sync from CYD replaces that part.
    public bool WhileLocked { get; set; } = true;
}
public sealed class Device { public string Ip { get; set; } = "192.168.1.22"; }
public sealed class Link
{
    public string Mode { get; set; } = "wifi_only";
    public string SerialPort { get; set; } = "auto";
    public void Validate(string host)
    {
        if (Mode is not ("wifi_only" or "usb_only" or "usb_preferred") ||
            !(Mode == "usb_only" && string.IsNullOrEmpty(host)) &&
                Uri.CheckHostName(host) is not (UriHostNameType.Dns or UriHostNameType.IPv4) ||
            string.IsNullOrWhiteSpace(SerialPort) ||
            !System.Text.RegularExpressions.Regex.IsMatch(SerialPort, @"^(auto|COM[0-9]+)$", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
            throw new InvalidDataException("Check the device address, connection mode and COM port.");
    }
}
public sealed class Forecast
{
    public bool Enabled { get; set; }
    public string Location { get; set; } = "Warsaw, Poland";
    public string Units { get; set; } = "celsius";
    public int RefreshMinutes { get; set; } = 10;
}
public sealed class Sensors
{
    public bool LhmEnabled { get; set; } = true;
    public string LhmUrl { get; set; } = "http://localhost:8085/data.json";
}
public sealed class Music
{
    // Off by default because titles are sent to lrclib.net.
    public bool Lyrics { get; set; }
    public bool Spectrum { get; set; } = true;
    public string SpectrumDevice { get; set => field = value ?? ""; } = ""; // Windows id of a sound output, empty = automatic.
    public int LyricsOffsetMs { get; set; }
    public string JapaneseLyrics { get; set; } = "both"; // Or "original" or "romaji".
    public string CoverTone { get; set; } = "deep"; // One of CoverArt.Tones.
}
public sealed class Tokens
{
    public string TelemetryToken { get; set; } = "";
    public string MediaControlToken { get; set; } = "";
}
public sealed class Protocol
{
    public int Version { get; set; } = 2;
    public int StaleAfterMs { get; set; } = 5000;
}
public sealed class PluginOptions { public int RotationSeconds { get; set; } = 15; }
public sealed class Display
{
    public string Theme { get; set; } = "cyberpunk";
    public string Layout { get; set; } = "balanced";
    public bool Animations { get; set; } = true;
    public bool ReducedMotion { get; set; }
    public bool FollowMusic { get; set; } = true;
    public string BrightnessMode { get; set; } = "auto";
    public int ManualBrightness { get; set; } = 70;
    public int? TrendSeconds { get; set; }
    public Alerts AlertThresholds { get; set; } = new();
    public Sleep Sleep { get; set; } = new();
    public byte[] Payload()
    {
        Validate();
        var body = JsonSerializer.SerializeToNode(this, Wire.Json)!.AsObject();
        body["version"] = 2;
        return Wire.Encode(body);
    }
    public void Validate()
    {
        if (Theme is not ("cyberpunk" or "dark_neon" or "monochrome") ||
            Layout is not ("balanced" or "performance" or "media") ||
            BrightnessMode is not ("auto" or "manual") || ManualBrightness is < 20 or > 100 ||
            TrendSeconds is not (null or 60 or 300))
            throw new InvalidDataException("Invalid display settings. Brightness must be 20–100%.");
        if (AlertThresholds is not { CpuPercent: >= 1 and <= 100, GpuPercent: >= 1 and <= 100,
            MemoryPercent: >= 1 and <= 100, GpuTemperatureC: >= 1 and <= 120 })
            throw new InvalidDataException("Alerts require 1–100% and 1–120 °C.");
        if (Sleep is null || !ValidTime(Sleep.Start) || !ValidTime(Sleep.End))
            throw new InvalidDataException("Use HH:mm for sleep and wake times.");
    }
    static bool ValidTime(string s) => TimeOnly.TryParseExact(s, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out _);
}
public sealed class Alerts
{
    public int CpuPercent { get; set; } = 90;
    public int GpuPercent { get; set; } = 90;
    public int GpuTemperatureC { get; set; } = 75;
    public int MemoryPercent { get; set; } = 90;
}
public sealed class Sleep
{
    public bool Enabled { get; set; }
    public string Start { get; set; } = "23:00";
    public string End { get; set; } = "07:00";
}

public static class Store
{
    public static readonly string Folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CydStats", "v3");
    public static readonly string FileName = Path.Combine(Folder, "settings.json");
    public static string? Repo()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "platformio.ini")) &&
                File.Exists(Path.Combine(dir.FullName, "src", "main.ino"))) return dir.FullName;
        return null;
    }
    public static Settings Load(string path)
    {
        var settings = Wire.Parse<Settings>(File.ReadAllText(path));
        settings.Validate();
        return settings;
    }
    public static string? PreserveInvalid(string path)
    {
        try
        {
            var content = File.ReadAllBytes(path);
            var copy = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!,
                $"{Path.GetFileNameWithoutExtension(path)}.invalid-{Convert.ToHexStringLower(SHA256.HashData(content))[..8]}.json");
            if (File.Exists(copy)) return copy;
            var temp = copy + "." + Guid.NewGuid() + ".tmp";
            try
            {
                File.WriteAllBytes(temp, content);
                File.Move(temp, copy, true);
            }
            finally { File.Delete(temp); }
            return copy;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }
    // For a file that could not be loaded or copied at startup: never replace it without a backup.
    public static void SaveAfterFailedLoad(Settings settings, string path)
    {
        settings.Validate();
        if (File.Exists(path) && PreserveInvalid(path) == null)
            throw new IOException("The existing settings.json could not be read or backed up, so it was not overwritten. " +
                "Close programs using it and save again.");
        Save(settings, path);
    }
    public static void Save(Settings settings, string path)
    {
        settings.Validate();
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var temp = path + "." + Guid.NewGuid() + ".tmp";
        try
        {
            File.WriteAllText(temp, JsonSerializer.Serialize(settings, new JsonSerializerOptions(Wire.Json) { WriteIndented = true }));
            File.Move(temp, path, true);
        }
        finally { File.Delete(temp); }
    }
}
