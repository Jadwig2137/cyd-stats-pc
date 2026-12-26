using System.Security.Cryptography;

namespace CydStats.Plugins;

public sealed partial class PluginStore
{
    public string? GetStorage(string id, string key)
    {
        CheckStorageKey(key);
        return Access(records => Find(records, id).Storage.GetValueOrDefault(key));
    }

    public void SetStorage(string id, string key, string? value)
    {
        CheckStorageKey(key);
        if (value != null) PluginManifest.CheckText(value, 1024, allowEmpty: true);
        Change(id, record =>
        {
            if (value == null)
                record.Storage.Remove(key);
            else
                record.Storage[key] = value;
            if (record.Storage.Count > 32 ||
                JsonSerializer.SerializeToUtf8Bytes(record.Storage, PluginStoreFiles.Json).Length > 8192)
                throw new InvalidDataException("Plugin storage is full.");
        });
    }

    public void SetSecret(string id, string key, string value)
    {
        if (value.Length > 512 || value.Any(c => c is < '!' or > '~'))
            throw new InvalidDataException("A plugin key must be at most 512 printable ASCII characters without spaces.");
        Change(id, record =>
        {
            CheckSecretField(record, key);
            if (value.Length == 0)
                record.Secrets.Remove(key);
            else
            {
                var plain = Encoding.ASCII.GetBytes(value);
                try { record.Secrets[key] = ProtectedData.Protect(plain, Entropy(id, key), DataProtectionScope.CurrentUser); }
                finally { CryptographicOperations.ZeroMemory(plain); }
            }
        });
    }

    public string? ReadSecret(string id, string key) => Access(records =>
    {
        var record = Find(records, id);
        CheckSecretField(record, key);
        if (!record.Secrets.TryGetValue(key, out var encrypted)) return null;
        var plain = ProtectedData.Unprotect(encrypted, Entropy(id, key), DataProtectionScope.CurrentUser);
        try { return Encoding.ASCII.GetString(plain); }
        finally { CryptographicOperations.ZeroMemory(plain); }
    });

    static byte[] Entropy(string id, string key) => Encoding.ASCII.GetBytes($"CydStats plugin secret v1:{id}:{key}");

    void CheckSecretField(PluginRecord record, string key)
    {
        var manifest = ReadPackage(record).Manifest;
        if (manifest.Permissions.Hosts.Count == 0 ||
            !manifest.Settings.Any(field => field.Key == key && field.Type == PluginSettingType.Secret))
            throw new UnauthorizedAccessException("The plugin secret is not approved.");
    }

    static void CheckStorageKey(string key)
    {
        if (!PluginManifest.IsValidKey(key))
            throw new InvalidDataException("Invalid plugin storage key.");
    }
}
