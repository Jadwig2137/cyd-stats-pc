using System.Text.Encodings.Web;

namespace CydStats.Plugins;

sealed class PluginStoreFiles
{
    const int MaxStateBytes = 524288;
    internal static readonly JsonSerializerOptions Json = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    readonly string statePath;
    readonly string packages;
    internal string Root { get; }

    public PluginStoreFiles(string root)
    {
        Root = Directory.CreateDirectory(root).FullName;
        packages = Path.Combine(Root, "packages");
        statePath = Path.Combine(Root, "private.json");
        using var directories = new PluginSourceDirectories(Root);
        CreateDirectory(packages);
    }

    public IDisposable HoldDirectories() => new PluginSourceDirectories(packages);

    public FileStream Lock() => new(Path.Combine(Root, "store.lock"), FileMode.OpenOrCreate,
        FileAccess.ReadWrite, FileShare.None);

    public List<PluginRecord> Read()
    {
        if (!File.Exists(statePath)) return [];
        using var stream = PluginSourceDirectories.OpenFile(statePath);
        var bytes = PluginPackage.ReadBounded(stream, stream.Length, MaxStateBytes);
        var records = JsonSerializer.Deserialize<List<PluginRecord>>(bytes, Json);
        if (records == null || records.Count > PluginStore.MaxPlugins ||
            records.Any(record => record == null || !PluginManifest.IsValidId(record.Id) ||
                !Guid.TryParseExact(record.Revision, "N", out _)) ||
            records.Select(record => record.Id).Distinct(StringComparer.Ordinal).Count() != records.Count ||
            records.Select(record => record.Revision).Distinct(StringComparer.OrdinalIgnoreCase).Count() != records.Count)
            throw new InvalidDataException("Invalid plugin store.");
        return records;
    }

    public void Save(List<PluginRecord> records)
    {
        string staged = Path.Combine(Root, $"private-{Guid.NewGuid():N}.tmp");
        try
        {
            WriteNew(staged, JsonSerializer.SerializeToUtf8Bytes(records, Json));
            File.Move(staged, statePath, overwrite: true);
        }
        finally { DiscardFile(staged); }
    }

    public void Stage(string revision, PluginPackage package)
    {
        string folder = Path.Combine(packages, revision);
        CreateDirectory(folder);
        package.WriteTo(folder);
    }

    public PluginPackage ReadPackage(PluginRecord record) =>
        PluginPackage.ReadFolder(Path.Combine(packages, record.Revision));

    public void DiscardRevision(string revision) => DiscardPackage(Path.Combine(packages, revision));

    // The state file is the only commit point; unreferenced revisions are never loaded.
    public void Recover(List<PluginRecord> records)
    {
        var active = records.Select(record => record.Revision).ToHashSet(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (string folder in Directory.EnumerateDirectories(packages))
                if (Guid.TryParseExact(Path.GetFileName(folder), "N", out _) && !active.Contains(Path.GetFileName(folder)))
                    DiscardPackage(folder);
            foreach (string file in Directory.EnumerateFiles(Root, "private-*.tmp"))
            {
                string name = Path.GetFileNameWithoutExtension(file);
                if (name.StartsWith("private-", StringComparison.Ordinal) && Guid.TryParseExact(name[8..], "N", out _))
                    DiscardFile(file);
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    static void DiscardPackage(string folder)
    {
        try
        {
            if ((File.GetAttributes(folder) & FileAttributes.ReparsePoint) == 0)
            {
                File.Delete(Path.Combine(folder, PluginPackage.ManifestFile));
                File.Delete(Path.Combine(folder, PluginPackage.ScriptFile));
            }
            Directory.Delete(folder);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    static void DiscardFile(string file)
    {
        try { File.Delete(file); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    static void CreateDirectory(string path)
    {
        if ((Directory.CreateDirectory(path).Attributes & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException("The plugin store cannot use linked directories.");
    }

    internal static void WriteNew(string path, byte[] bytes)
    {
        using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        stream.Write(bytes);
        stream.Flush(flushToDisk: true);
    }
}

sealed class PluginRecord
{
    public required string Id { get; init; }
    public required string Revision { get; init; }
    public required string Fingerprint { get; init; }
    public bool Enabled { get; set; } = true;
    public Dictionary<string, JsonElement> Settings { get; init; } = new(StringComparer.Ordinal);
    public Dictionary<string, byte[]> Secrets { get; init; } = new(StringComparer.Ordinal);
    public Dictionary<string, string> Storage { get; init; } = new(StringComparer.Ordinal);
}
