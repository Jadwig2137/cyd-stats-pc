using System.Security.Cryptography;

namespace CydStats.Plugins;

public sealed class PluginPackage
{
    internal const int MaxScriptBytes = 50000;
    internal const int MaxArchiveBytes = 131072;
    internal const string ManifestFile = "manifest.json";
    internal const string ScriptFile = "main.js";
    readonly byte[] manifestBytes;
    readonly byte[] scriptBytes;
    public PluginManifest Manifest { get; }
    public string Source { get; }

    internal string Fingerprint()
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(SHA256.HashData(manifestBytes));
        hash.AppendData(scriptBytes);
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    PluginPackage(byte[] manifest, byte[] script)
    {
        Manifest = PluginManifest.Parse(manifest);
        if (script.Length is < 1 or > MaxScriptBytes)
            throw new InvalidDataException("The plugin script must be between 1 and 50000 bytes.");
        try { Source = PluginManifest.Utf8.GetString(script); }
        catch (DecoderFallbackException) { throw new InvalidDataException("The plugin script must be UTF-8."); }
        manifestBytes = manifest;
        scriptBytes = script;
    }

    public static PluginPackage FromBytes(ReadOnlySpan<byte> manifest, ReadOnlySpan<byte> script)
    {
        CheckLength(manifest.Length, PluginManifest.MaxBytes);
        CheckLength(script.Length, MaxScriptBytes);
        return new PluginPackage(manifest.ToArray(), script.ToArray());
    }

    public static PluginPackage ReadFolder(string folder)
    {
        folder = Path.GetFullPath(folder);
        using var directories = new PluginSourceDirectories(folder);
        var names = Directory.EnumerateFileSystemEntries(folder).Take(3)
            .Select(Path.GetFileName).ToHashSet(StringComparer.Ordinal);
        if (!names.SetEquals([ManifestFile, ScriptFile]))
            throw new InvalidDataException("A plugin folder must contain only manifest.json and main.js.");
        return new PluginPackage(ReadFile(Path.Combine(folder, ManifestFile), PluginManifest.MaxBytes),
            ReadFile(Path.Combine(folder, ScriptFile), MaxScriptBytes));
    }

    public static PluginPackage ReadArchive(string path)
    {
        if (!Path.GetExtension(path).Equals(".cydplugin", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Select a .cydplugin file.");
        path = Path.GetFullPath(path);
        using var directories = new PluginSourceDirectories(Path.GetDirectoryName(path)!);
        var (manifest, script) = PluginZip.Read(ReadFile(path, MaxArchiveBytes));
        return new PluginPackage(manifest, script);
    }

    static byte[] ReadFile(string path, int max)
    {
        using var stream = PluginSourceDirectories.OpenFile(path);
        return ReadBounded(stream, stream.Length, max);
    }

    internal static byte[] ReadBounded(Stream stream, long length, int max)
    {
        CheckLength(length, max);
        var bytes = new byte[(int)length];
        if (stream.ReadAtLeast(bytes, bytes.Length, throwOnEndOfStream: false) != bytes.Length ||
            stream.ReadByte() != -1)
            throw new InvalidDataException("Plugin file size does not match its declared size.");
        return bytes;
    }

    static void CheckLength(long length, int max)
    {
        if (length < 1 || length > max)
            throw new InvalidDataException("A plugin file is empty or too large.");
    }

    internal void WriteTo(string folder)
    {
        PluginStoreFiles.WriteNew(Path.Combine(folder, ManifestFile), manifestBytes);
        PluginStoreFiles.WriteNew(Path.Combine(folder, ScriptFile), scriptBytes);
    }
}
