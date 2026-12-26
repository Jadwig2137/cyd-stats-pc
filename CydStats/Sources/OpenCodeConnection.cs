using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace CydStats;

public static class OpenCodeConnection
{
    const string Marker = "// Managed by CYD Stats: OpenCode V2 agent status.";
    const string TokenPlaceholder = "__CYD_STATS_AGENT_TOKEN__";
    const int MaxFile = 32_768;
    static readonly UTF8Encoding Utf8 = new(false, true);

    public static Edit PreviewConnect(string folder, string token, string templatePath)
    {
        AgentEventReceiver.ValidateToken(token);
        var templateBytes = Read(templatePath) ?? throw new FileNotFoundException("OpenCode plugin template is missing.");
        string template;
        try { template = Utf8.GetString(templateBytes); }
        catch (DecoderFallbackException) { throw new InvalidDataException("OpenCode plugin template is invalid."); }
        int tokenOffset = template.IndexOf(TokenPlaceholder, StringComparison.Ordinal);
        if (tokenOffset < 0 || !Owned(templateBytes) ||
            template.LastIndexOf(TokenPlaceholder, StringComparison.Ordinal) != tokenOffset)
            throw new InvalidDataException("OpenCode plugin template is invalid.");
        return Preview(folder, Utf8.GetBytes(template.Replace(TokenPlaceholder, token, StringComparison.Ordinal)));
    }

    public static Edit PreviewDisconnect(string folder) => Preview(folder, null);

    static Edit Preview(string folder, byte[]? replacement)
    {
        var root = Path.GetFullPath(folder);
        if (!Directory.Exists(root))
            throw new DirectoryNotFoundException("Select an existing OpenCode project folder.");
        var path = Path.Combine(root, ".opencode", "plugins", "cyd-stats", "index.ts");
        CheckPath(root, path);
        var original = Read(path);
        if (original is not null && !Owned(original))
            throw new IOException("An unrelated file already uses the CYD Stats OpenCode plugin path.");
        return new Edit(root, path, original, replacement);
    }

    static bool Owned(byte[] content)
    {
        var text = content.AsSpan();
        return text.StartsWith(Encoding.UTF8.GetBytes(Marker + "\n")) ||
            text.StartsWith(Encoding.UTF8.GetBytes(Marker + "\r\n"));
    }

    static void CheckPath(string root, string path)
    {
        for (string? item = path; item is not null; item = Path.GetDirectoryName(item))
        {
            try
            {
                if (File.GetAttributes(item).HasFlag(FileAttributes.ReparsePoint))
                    throw new IOException("The OpenCode plugin path contains a symbolic link or junction.");
            }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
            if (item == root) break;
        }
    }

    static byte[]? Read(string path)
    {
        try
        {
            using var file = File.OpenRead(path);
            if (file.Length > MaxFile)
                throw new IOException("The OpenCode plugin file is too large.");
            var bytes = new byte[file.Length];
            file.ReadExactly(bytes);
            return bytes;
        }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }

    public sealed class Edit
    {
        readonly string root;
        readonly byte[]? original;
        readonly byte[]? replacement;
        public string PluginPath { get; }
        public bool HasChanges => (original is null) != (replacement is null) ||
            !original.AsSpan().SequenceEqual(replacement);
        public string Summary => !HasChanges ? "No OpenCode plugin files need to change." :
            replacement is null ? $"Back up and remove the CYD Stats OpenCode plugin at {PluginPath}." :
            $"Write the CYD Stats OpenCode plugin and its local receiver token to {PluginPath}. Do not share or commit this file or its backups.";

        internal Edit(string root, string path, byte[]? original, byte[]? replacement)
        {
            this.root = root;
            PluginPath = path;
            this.original = original;
            this.replacement = replacement;
        }

        public string? Apply()
        {
            if (!HasChanges) return null;
            var key = OperatingSystem.IsWindows() ? PluginPath.ToUpperInvariant() : PluginPath;
            using var mutex = new Mutex(false, "CydStats.OpenCode." +
                Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key))));
            try
            {
                if (!mutex.WaitOne(TimeSpan.FromSeconds(5)))
                    throw new IOException("The OpenCode plugin is being edited. Try again.");
            }
            catch (AbandonedMutexException) { }
            try { return Save(); }
            finally { mutex.ReleaseMutex(); }
        }

        void CheckCurrent()
        {
            CheckPath(root, PluginPath);
            var current = Read(PluginPath);
            if ((current is null) != (original is null) || !current.AsSpan().SequenceEqual(original))
                throw new IOException("The OpenCode plugin changed. Preview the changes again.");
        }

        string? Save()
        {
            CheckCurrent();
            var directory = Path.GetDirectoryName(PluginPath)!;
            Directory.CreateDirectory(directory);
            const string stagingPrefix = "index.ts.cydstats-";
            foreach (var abandoned in Directory.EnumerateFiles(directory, stagingPrefix + "*.tmp"))
            {
                var name = Path.GetFileNameWithoutExtension(abandoned);
                if (Guid.TryParseExact(name.AsSpan(stagingPrefix.Length), "N", out _))
                    File.Delete(abandoned);
            }
            var prefix = Path.Combine(directory, stagingPrefix + Guid.NewGuid().ToString("N"));
            string backup = prefix + ".bak";
            if (replacement is null)
            {
                File.Move(PluginPath, backup);
                return backup;
            }

            string stage = prefix + ".tmp";
            try
            {
                using (var file = new FileStream(stage, FileMode.CreateNew, FileAccess.Write))
                {
                    file.Write(replacement);
                    file.Flush(flushToDisk: true);
                }
                CheckCurrent();
                if (original is null)
                {
                    File.Move(stage, PluginPath);
                    return null;
                }
                File.Replace(stage, PluginPath, backup);
                return backup;
            }
            finally { File.Delete(stage); }
        }
    }
}
