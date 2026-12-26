namespace CydStats.Plugins;

// With an error the package cannot be used, and only the id in the manifest is real.
public sealed record PluginInstallation(PluginManifest Manifest, string Source, bool Enabled, int Order,
    JsonObject Settings, string Error = "");

public sealed class PluginInstallPlan
{
    internal string Root { get; }
    internal string? PreviousRevision { get; }
    internal PluginPackage Package { get; }
    public PluginManifest Manifest => Package.Manifest;
    public Version? CurrentVersion { get; }
    public PluginPermissions AddedPermissions { get; }
    public bool RequiresPermissionConsent => CurrentVersion == null || !AddedPermissions.IsEmpty;

    internal PluginInstallPlan(string root, PluginPackage package, PluginRecord? previous, PluginManifest? current)
    {
        Root = root;
        Package = package;
        PreviousRevision = previous?.Revision;
        CurrentVersion = current?.Version;
        AddedPermissions = package.Manifest.Permissions.AddedTo(current?.Permissions ?? new());
    }
}

public sealed partial class PluginStore
{
    internal const int MaxPlugins = 16;
    const int MaxExternal = MaxPlugins - 2;
    readonly PluginStoreFiles files;
    readonly object gate = new();

    public PluginStore(string root)
    {
        files = new PluginStoreFiles(root);
        Access(records => { files.Recover(records); return 0; });
    }

    public IReadOnlyList<PluginInstallation> List() => Access(records =>
        records.Select((record, index) =>
        {
            try { return Installed(record, index); }
            catch (InvalidDataException ex)
            {
                return new PluginInstallation(PluginManifest.Damaged(record.Id), "", record.Enabled, index, [], ex.Message);
            }
        }).ToArray());

    public PluginInstallPlan Preview(PluginPackage package) => Access(records =>
    {
        if (package.Manifest.IsBuiltIn)
            throw new InvalidDataException("This plugin ID is reserved for a built-in plugin.");
        var old = records.Find(record => record.Id == package.Manifest.Id);
        var current = old == null ? null : ReadPackage(old).Manifest;
        CheckInstallCapacity(records, package.Manifest, current);
        return new PluginInstallPlan(files.Root, package, old, current);
    });

    public PluginInstallation Install(PluginInstallPlan plan, bool approvePermissions = false, bool confirmUpdate = false) =>
        Access(records =>
        {
            var old = records.Find(record => record.Id == plan.Manifest.Id);
            if (!string.Equals(files.Root, plan.Root, StringComparison.OrdinalIgnoreCase) ||
                old?.Revision != plan.PreviousRevision)
                throw new InvalidOperationException("The plugin changed. Review it again before installing.");
            if (plan.Manifest.IsBuiltIn)
                throw new InvalidDataException("This plugin ID is reserved for a built-in plugin.");
            if ((old != null && !confirmUpdate) || (plan.RequiresPermissionConsent && !approvePermissions))
                throw new UnauthorizedAccessException("Confirm the plugin and its permissions before installing.");
            var current = old == null ? null : ReadPackage(old).Manifest;
            CheckInstallCapacity(records, plan.Manifest, current);
            return CommitInstall(records, plan.Package, old, current);
        });

    // Called only with resources bundled in the main app, never with a user-selected file.
    public PluginInstallation InstallBundled(PluginPackage package) => Access(records =>
    {
        if (!package.Manifest.IsBuiltIn)
            throw new InvalidDataException("This is not a built-in plugin ID.");
        var old = records.Find(record => record.Id == package.Manifest.Id);
        PluginManifest? current = null;
        try { current = old == null ? null : ReadPackage(old).Manifest; }
        catch (InvalidDataException) { } // The app has a good copy, so a damaged one is replaced.
        if (old != null && current?.Version >= package.Manifest.Version)
            return Installed(old, records.IndexOf(old));
        if (old == null || current != null) CheckInstallCapacity(records, package.Manifest, current);
        return CommitInstall(records, package, old, current);
    });

    public bool Remove(string id) => Access(records =>
    {
        PluginManifest.RequireId(id);
        int index = records.FindIndex(record => record.Id == id);
        if (index < 0) return false;
        records.RemoveAt(index);
        files.Save(records);
        files.Recover(records);
        return true;
    });

    public void SetEnabled(string id, bool enabled) =>
        Change(id, record => record.Enabled = enabled);

    public void SetOrder(IReadOnlyList<string> ids) => Access(records =>
    {
        var byId = records.ToDictionary(record => record.Id, StringComparer.Ordinal);
        if (ids.Count != records.Count ||
            !ids.ToHashSet(StringComparer.Ordinal).SetEquals(byId.Keys))
            throw new InvalidDataException("The order must list every installed plugin once.");
        files.Save(ids.Select(id => byId[id]).ToList());
        return 0;
    });

    public void SetSetting(string id, string key, JsonElement value) => Change(id, record =>
    {
        Field(ReadPackage(record).Manifest, key).Validate(value);
        record.Settings[key] = value.Clone();
    });

    public void ResetSetting(string id, string key) => Change(id, record =>
    {
        if (Field(ReadPackage(record).Manifest, key).Type == PluginSettingType.Secret)
            record.Secrets.Remove(key);
        else
            record.Settings.Remove(key);
    });

    PluginInstallation CommitInstall(List<PluginRecord> records, PluginPackage package,
        PluginRecord? old, PluginManifest? current)
    {
        var next = new PluginRecord
        {
            Id = package.Manifest.Id, Revision = Guid.NewGuid().ToString("N"),
            Fingerprint = package.Fingerprint(), Enabled = old?.Enabled ?? true
        };
        int index = records.Count;
        if (old == null)
            records.Add(next);
        else
        {
            // Without the old manifest nothing tells what the saved values were approved for.
            if (current != null) CopyPrivateData(old, next, current, package.Manifest);
            index = records.IndexOf(old);
            records[index] = next;
        }

        try
        {
            files.Stage(next.Revision, package);
            files.Save(records);
        }
        catch
        {
            files.DiscardRevision(next.Revision);
            throw;
        }
        files.Recover(records);
        return Describe(next, package, index);
    }

    static void CopyPrivateData(PluginRecord old, PluginRecord next, PluginManifest current, PluginManifest manifest)
    {
        bool newHost = manifest.Permissions.Hosts.Any(host => !current.Permissions.Hosts.Contains(host));
        var priorFields = current.Settings.ToDictionary(field => field.Key, StringComparer.Ordinal);
        foreach (var field in manifest.Settings)
        {
            if (!priorFields.TryGetValue(field.Key, out var previous) || previous.Type != field.Type) continue;
            if (field.Type == PluginSettingType.Secret)
            {
                if (!newHost && old.Secrets.TryGetValue(field.Key, out var sealedValue))
                    next.Secrets.Add(field.Key, sealedValue);
            }
            else if (old.Settings.TryGetValue(field.Key, out var value))
            {
                try { field.Validate(value); }
                catch (InvalidDataException) { continue; }
                next.Settings.Add(field.Key, value);
            }
        }
        // The old hosts were approved for what was stored, the new ones were not.
        if (newHost) return;
        foreach (var (key, value) in old.Storage) next.Storage.Add(key, value);
    }

    static void CheckInstallCapacity(List<PluginRecord> records, PluginManifest manifest, PluginManifest? current)
    {
        if (current != null)
        {
            if (manifest.Version <= current.Version)
                throw new InvalidDataException("An update must have a higher plugin version.");
        }
        else if (records.Count >= MaxPlugins ||
            !manifest.IsBuiltIn && records.Count(record => record.Id is not ("agent-status" or "slow-pc")) >= MaxExternal)
            throw new InvalidDataException("The plugin limit has been reached.");
    }

    PluginInstallation Installed(PluginRecord record, int index) => Describe(record, ReadPackage(record), index);

    static PluginInstallation Describe(PluginRecord record, PluginPackage package, int index)
    {
        var visible = new JsonObject();
        foreach (var field in package.Manifest.Settings)
            visible[field.Key] = field.Type == PluginSettingType.Secret
                ? JsonValue.Create(record.Secrets.ContainsKey(field.Key))
                : JsonNode.Parse(record.Settings.GetValueOrDefault(field.Key, field.Default).GetRawText());
        return new PluginInstallation(package.Manifest, package.Source, record.Enabled, index, visible);
    }

    PluginPackage ReadPackage(PluginRecord record)
    {
        try
        {
            var package = files.ReadPackage(record);
            if (package.Manifest.Id == record.Id && package.Fingerprint() == record.Fingerprint) return package;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException) { }
        throw new InvalidDataException("The files of this plugin are damaged or missing. Remove it and install it again.");
    }

    static PluginSettingField Field(PluginManifest manifest, string key) =>
        manifest.Settings.FirstOrDefault(field => field.Key == key)
        ?? throw new InvalidDataException("The plugin setting is not declared.");

    static PluginRecord Find(List<PluginRecord> records, string id)
    {
        PluginManifest.RequireId(id);
        return records.Find(record => record.Id == id)
            ?? throw new InvalidDataException("The plugin is not installed.");
    }

    void Change(string id, Action<PluginRecord> change) => Access(records =>
    {
        change(Find(records, id));
        files.Save(records);
        return 0;
    });

    T Access<T>(Func<List<PluginRecord>, T> action)
    {
        lock (gate)
        {
            using var directories = files.HoldDirectories();
            using var storeLock = files.Lock();
            return action(files.Read());
        }
    }
}
