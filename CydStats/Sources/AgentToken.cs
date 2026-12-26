using System.Security.Cryptography;

namespace CydStats;

// The key agent tools use to report. It has its own file, so exports and device sync never contain it.
internal static class AgentToken
{
    static readonly byte[] Entropy = Encoding.ASCII.GetBytes("CydStats agent token v1");

    public static string LoadOrCreate(string path)
    {
        if (File.Exists(path) && Read(path) is { } saved) return saved;
        return Create(path);
    }

    // Replaces an earlier key.
    public static string Create(string path)
    {
        string token = AgentEventReceiver.CreateToken();
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(temp, ProtectedData.Protect(Encoding.ASCII.GetBytes(token), Entropy, DataProtectionScope.CurrentUser));
            File.Move(temp, path, true);
        }
        finally { File.Delete(temp); }
        return token;
    }

    // Null for a file that this Windows user cannot decrypt. The tools then need to connect again.
    // A file that is only locked throws, so a good key is not replaced.
    static string? Read(string path)
    {
        try
        {
            string token = Encoding.ASCII.GetString(
                ProtectedData.Unprotect(File.ReadAllBytes(path), Entropy, DataProtectionScope.CurrentUser));
            AgentEventReceiver.ValidateToken(token);
            return token;
        }
        catch (Exception ex) when (ex is CryptographicException or ArgumentException) { return null; }
    }
}