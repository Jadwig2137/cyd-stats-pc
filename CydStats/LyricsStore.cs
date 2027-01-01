using System.Globalization;
using System.Security.Cryptography;

namespace CydStats;

// The answers of LRCLIB, one file per song, so that known songs need no request.
// The files show what was listened to. They stay on this PC, and neither names nor contents tell title or artist.
// Nothing here throws for a file problem: without the file, LRCLIB is asked.
public sealed class LyricsStore(string folder, Func<DateTimeOffset>? now = null)
{
    const int Format = 1, MaxBytes = 1 << 20, MaxFiles = 500;
    static readonly TimeSpan Kept = TimeSpan.FromDays(30);
    readonly Func<DateTimeOffset> now = now ?? (() => DateTimeOffset.UtcNow);

    record Entry(int Format, DateTimeOffset Saved, int Misses, string? Synced, string? Lyricsfile, bool Instrumental);
    // Left is how long the entry still counts, Misses how often in a row the song had no lyrics.
    public record Saved(Lyrics Lyrics, TimeSpan Left, int Misses);

    static bool IsMiss(Lyrics lyrics) => !lyrics.Instrumental && string.IsNullOrEmpty(lyrics.Synced);

    string PathOf(TrackQuery track)
    {
        var length = track.DurationS is { } s ? Math.Round(s).ToString(CultureInfo.InvariantCulture) : "";
        var key = string.Join('\n', track.Title, track.Artist, track.Album, length);
        return Path.Combine(folder, Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(key))) + ".json");
    }

    public Lyrics? Read(TrackQuery track) => Load(track) is { } saved && saved.Left > TimeSpan.Zero ? saved.Lyrics : null;

    // Also returns an entry that is too old, for its count of misses.
    public Saved? Load(TrackQuery track)
    {
        try
        {
            var file = new FileInfo(PathOf(track));
            if (!file.Exists || file.Length > MaxBytes) return null;
            var entry = JsonSerializer.Deserialize<Entry>(File.ReadAllBytes(file.FullName), JsonSerializerOptions.Web);
            var time = now();
            if (entry is not { Format: Format } || entry.Saved > time) return null;
            var lyrics = new Lyrics(entry.Synced, entry.Lyricsfile, entry.Instrumental);
            var valid = !IsMiss(lyrics) ? Kept
                : TimeSpan.FromMilliseconds(entry.Misses <= 1 ? LyricsClient.FirstMiss : LyricsClient.LaterMiss);
            // The access time says when the file was last used, the write time when it was saved.
            Touch(() => File.SetLastAccessTimeUtc(file.FullName, time.UtcDateTime));
            return new(lyrics, valid - (time - entry.Saved), entry.Misses);
        }
        catch (Exception) { return null; }
    }

    public void Write(TrackQuery track, Lyrics lyrics)
    {
        try
        {
            if (IsLink()) return;
            var time = now();
            var path = PathOf(track);
            int misses = IsMiss(lyrics) ? (Load(track)?.Misses ?? 0) + 1 : 0;
            var entry = new Entry(Format, time, misses, lyrics.Synced,
                WordTimes.HasWords(lyrics.Lyricsfile) ? lyrics.Lyricsfile : null, lyrics.Instrumental);
            var content = JsonSerializer.SerializeToUtf8Bytes(entry, JsonSerializerOptions.Web);
            if (content.Length > MaxBytes) return;
            Directory.CreateDirectory(folder);
            // A file that is only half written must never take the place of a whole one.
            var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllBytes(temp, content);
                File.Move(temp, path, true);
            }
            finally { File.Delete(temp); }
            Touch(() => File.SetLastWriteTimeUtc(path, time.UtcDateTime));
            Touch(() => File.SetLastAccessTimeUtc(path, time.UtcDateTime));
            Prune();
        }
        catch (Exception) { }
    }

    static void Touch(Action change)
    {
        try { change(); }
        catch (Exception) { }
    }

    // A link could lead to files that are not lyrics.
    bool IsLink() => new DirectoryInfo(folder) is { Exists: true } directory && directory.Attributes.HasFlag(FileAttributes.ReparsePoint);

    // Lyrics older than they are kept leave the disk, and of the others the songs not used for longest go first.
    public void Prune()
    {
        try
        {
            var directory = new DirectoryInfo(folder);
            if (!directory.Exists || IsLink()) return;
            var time = now().UtcDateTime;
            var kept = new List<FileInfo>();
            foreach (var file in directory.GetFiles())
            {
                var age = time - file.LastWriteTimeUtc;
                if (file.Extension == ".json" && age <= Kept) kept.Add(file);
                else if (file.Extension == ".json" || file.Extension == ".tmp" && age > TimeSpan.FromDays(1)) Touch(file.Delete);
            }
            foreach (var file in kept.OrderByDescending(x => x.LastAccessTimeUtc).Skip(MaxFiles)) Touch(file.Delete);
        }
        catch (Exception) { }
    }

    public void Clear()
    {
        try
        {
            var directory = new DirectoryInfo(folder);
            if (!directory.Exists || IsLink()) return;
            foreach (var file in directory.GetFiles())
                if (file.Extension is ".json" or ".tmp") file.Delete();
            if (!directory.EnumerateFileSystemInfos().Any()) directory.Delete();
        }
        catch (Exception) { }
    }
}
