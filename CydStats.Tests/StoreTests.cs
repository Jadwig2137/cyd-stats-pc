using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using CydStats.Plugins;
using Xunit;

namespace CydStats.Tests;

public class StoreTests : IDisposable
{
    const string Key = "FAKE-plugin-key-7d12";
    const string SecretFields = """
        [{"key":"token","label":"Token","type":"secret"},{"key":"other","label":"Other","type":"secret"}]
        """;
    const string Host = """{"hosts":["one.example"]}""";
    readonly string root = Path.Combine(Path.GetTempPath(), "cyd-plugin-store-" + Guid.NewGuid().ToString("N"));
    string PrivateFile => Path.Combine(root, "private.json");
    string Revisions => Path.Combine(root, "packages");

    [Fact]
    public void InstallsExactlyTheBytesReviewedFromFolder()
    {
        var source = Path.Combine(root, "source");
        Directory.CreateDirectory(source);
        string manifest = ManifestTests.Minimal + "\n ", code = "onUpdate(() => {});\r\n";
        File.WriteAllText(Path.Combine(source, "manifest.json"), manifest);
        File.WriteAllText(Path.Combine(source, "main.js"), code);
        var store = new PluginStore(root);
        var plan = store.Preview(PluginPackage.ReadFolder(source));
        File.WriteAllText(Path.Combine(source, "main.js"), "different");
        Assert.True(plan.RequiresPermissionConsent);
        Assert.Throws<UnauthorizedAccessException>(() => store.Install(plan));
        var item = store.Install(plan, approvePermissions: true);
        Assert.True(item.Enabled);
        Assert.Equal(0, item.Order);
        Assert.Equal(code, item.Source);
        var revision = Assert.Single(Directory.GetDirectories(Revisions));
        Assert.Equal(Encoding.UTF8.GetBytes(manifest), File.ReadAllBytes(Path.Combine(revision, "manifest.json")));
        Assert.Equal(Encoding.UTF8.GetBytes(code), File.ReadAllBytes(Path.Combine(revision, "main.js")));
        Assert.Throws<InvalidOperationException>(() => store.Install(plan, approvePermissions: true));
    }

    [Fact]
    public void UpdatesAreNumericExplicitAndUseOnlyApprovedGrants()
    {
        var store = new PluginStore(root);
        Install(store, Package(version: "1.9.9", permissions: """{"readings":true,"hosts":["one.example"]}"""));
        Assert.Throws<InvalidDataException>(() => store.Preview(Package(version: "1.9.9")));
        Assert.Throws<InvalidDataException>(() => store.Preview(Package(version: "1.9.8")));
        store.SetEnabled("sample", false);
        var plan = store.Preview(Package(version: "1.10.0",
            permissions: """{"programs":true,"agents":true,"track":true,"wake":true,"hosts":["two.example"]}"""));
        Assert.Equal(new Version(1, 9, 9), plan.CurrentVersion);
        Assert.True(plan.RequiresPermissionConsent);
        Assert.False(plan.AddedPermissions.Readings);
        Assert.True(plan.AddedPermissions.Programs);
        Assert.True(plan.AddedPermissions.Agents);
        Assert.True(plan.AddedPermissions.Track);
        Assert.True(plan.AddedPermissions.Wake);
        Assert.Equal(["two.example"], plan.AddedPermissions.Hosts);
        Assert.Throws<UnauthorizedAccessException>(() => store.Install(plan, confirmUpdate: true));
        Assert.Throws<UnauthorizedAccessException>(() => store.Install(plan, approvePermissions: true));
        Assert.True(Assert.Single(new PluginStore(root).List()).Manifest.Permissions.Readings);
        var updated = store.Install(plan, approvePermissions: true, confirmUpdate: true);
        Assert.False(updated.Enabled);
        Assert.False(updated.Manifest.Permissions.Readings);
        Assert.Equal(["two.example"], updated.Manifest.Permissions.Hosts);
        var fewer = store.Preview(Package(version: "1.10.1", permissions: """{"track":true}"""));
        Assert.False(fewer.RequiresPermissionConsent);
        Assert.True(fewer.AddedPermissions.IsEmpty);
        Assert.Empty(store.Install(fewer, confirmUpdate: true).Manifest.Permissions.Hosts);
    }

    [Fact]
    public void ReservesBuiltInIdsAndSlotsAndKeepsOrder()
    {
        var store = new PluginStore(root);
        Assert.Throws<InvalidDataException>(() => store.Preview(Package("agent-status")));
        Assert.Throws<InvalidDataException>(() => store.Preview(Package("slow-pc")));
        Assert.Throws<InvalidDataException>(() => store.InstallBundled(Package("external")));
        for (int i = 0; i < 14; i++)
            Assert.Equal(i, Install(store, Package($"test{i}")).Order);
        Assert.Throws<InvalidDataException>(() => store.Preview(Package("extra")));
        Assert.Equal(14, store.InstallBundled(Package("agent-status")).Order);
        Assert.Equal(15, store.InstallBundled(Package("slow-pc")).Order);
        Assert.Equal(16, store.List().Count);
        var ids = store.List().Select(plugin => plugin.Manifest.Id).Reverse().ToArray();
        Assert.Throws<InvalidDataException>(() => store.SetOrder(ids[..^1]));
        store.SetOrder(ids);
        Assert.Equal(ids, new PluginStore(root).List().Select(plugin => plugin.Manifest.Id));
        Assert.True(store.Remove("test2"));
        Assert.False(store.Remove("test2"));
        Assert.Equal(15, Install(store, Package("extra")).Order);
    }

    [Fact]
    public void InterruptedPackageAndStateAreNeverLoaded()
    {
        var store = new PluginStore(root);
        string orphan = Path.Combine(Revisions, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(orphan);
        File.WriteAllText(Path.Combine(orphan, "manifest.json"), ManifestTests.Minimal);
        var temp = Path.Combine(root, $"private-{Guid.NewGuid():N}.tmp");
        File.WriteAllText(temp, "partial state");
        Assert.Empty(new PluginStore(root).List());
        Assert.False(Directory.Exists(orphan));
        Assert.False(File.Exists(temp));

        Install(store, Package());
        var update = store.Preview(Package(version: "2.0.0"));
        using (File.Open(PrivateFile, FileMode.Open, FileAccess.Read, FileShare.Read))
            Assert.Throws<UnauthorizedAccessException>(() => store.Install(update, confirmUpdate: true));
        Assert.Equal(new Version(1, 0, 0), Assert.Single(new PluginStore(root).List()).Manifest.Version);
        Assert.Single(Directory.GetDirectories(Revisions));
        Assert.Equal(new Version(2, 0, 0), store.Install(update, confirmUpdate: true).Manifest.Version);
        Assert.Single(Directory.GetDirectories(Revisions));
    }

    [Fact]
    public void ModifiedInstalledCodeCannotAcquirePreviouslyUnapprovedGrants()
    {
        var store = new PluginStore(root);
        Install(store, Package());
        var folder = Assert.Single(Directory.GetDirectories(Revisions));
        File.WriteAllText(Path.Combine(folder, "manifest.json"), ManifestTests.Minimal[..^1] + ",\"permissions\":{\"wake\":true}}");
        var item = Assert.Single(store.List());
        Assert.Contains("damaged", item.Error);
        Assert.Equal("sample", item.Manifest.Id);
        Assert.True(item.Manifest.Permissions.IsEmpty);
        Assert.Empty(item.Source);
        Assert.Throws<InvalidDataException>(() => store.Preview(Package(version: "2.0.0")));
    }

    [Fact]
    public void PrivateStoragePersistsIsolatesAndEnforcesByteAndKeyCounts()
    {
        var store = new PluginStore(root);
        Install(store, Package());
        Install(store, Package("second"));
        for (int i = 0; i < 32; i++) store.SetStorage("sample", $"x{i}", "");
        Assert.Throws<InvalidDataException>(() => store.SetStorage("sample", "extra", ""));
        Assert.Throws<InvalidDataException>(() => store.SetStorage("sample", "constructor", "bad"));
        Assert.Throws<InvalidDataException>(() => store.SetStorage("sample", "x1", "line\nbreak"));
        Assert.Throws<InvalidDataException>(() => store.SetStorage("sample", "x1", new string('é', 513)));
        Assert.Null(store.GetStorage("second", "x1"));
        Assert.Equal("", new PluginStore(root).GetStorage("sample", "x1"));
        for (int i = 0; i < 32; i++) store.SetStorage("sample", $"x{i}", null);
        for (int i = 0; i < 7; i++) store.SetStorage("sample", $"x{i}", new string('é', 512));
        store.SetStorage("sample", "last", new string('a', 957));
        Assert.Throws<InvalidDataException>(() => store.SetStorage("sample", "last", new string('a', 958)));
        Assert.Equal(new string('a', 957), store.GetStorage("sample", "last"));
        store.SetStorage("sample", "last", null);
        Assert.Null(store.GetStorage("sample", "last"));
        Assert.Equal(new string('é', 512), new PluginStore(root).GetStorage("sample", "x0"));
    }

    [Fact]
    public void UsesDpapiAndExposesOnlyPresenceToSettings()
    {
        var store = new PluginStore(root);
        var installation = Install(store, Package(permissions: Host, settings: SecretFields));
        Install(store, Package("second", permissions: Host, settings: SecretFields));
        Assert.False(installation.Settings["token"]!.GetValue<bool>());
        Assert.Null(store.ReadSecret("sample", "token"));
        Assert.Throws<UnauthorizedAccessException>(() => store.ReadSecret("sample", "unknown"));
        Assert.Throws<InvalidDataException>(() => store.SetSecret("sample", "token", new string('x', 513)));
        Assert.Throws<InvalidDataException>(() => store.SetSecret("sample", "token", "bad key"));
        Assert.Throws<InvalidDataException>(() => store.SetSecret("sample", "token", "é"));
        string max = new('X', 512);
        store.SetSecret("sample", "token", max);
        Assert.Equal(max, store.ReadSecret("sample", "token"));
        store.SetSecret("sample", "token", Key);
        var reopened = new PluginStore(root);
        var settings = reopened.List().First().Settings;
        Assert.True(settings["token"]!.GetValue<bool>());
        Assert.False(settings["other"]!.GetValue<bool>());
        Assert.DoesNotContain(Key, settings.ToJsonString());
        Assert.Equal(Key, reopened.ReadSecret("sample", "token"));
        foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
        {
            string content = File.ReadAllText(file);
            Assert.DoesNotContain(Key, content);
            Assert.DoesNotContain(Convert.ToBase64String(Encoding.ASCII.GetBytes(Key)), content);
        }

        var original = File.ReadAllText(PrivateFile);
        var records = JsonNode.Parse(original)!.AsArray();
        var protectedValue = records[0]!["Secrets"]!["token"];
        records[0]!["Secrets"]!["other"] = protectedValue!.DeepClone();
        records[1]!["Secrets"]!["token"] = protectedValue.DeepClone();
        File.WriteAllText(PrivateFile, records.ToJsonString());
        Assert.Throws<CryptographicException>(() => reopened.ReadSecret("sample", "other"));
        Assert.Throws<CryptographicException>(() => reopened.ReadSecret("second", "token"));
        File.WriteAllText(PrivateFile, original);
        reopened.SetSecret("sample", "token", "");
        Assert.Null(reopened.ReadSecret("sample", "token"));
        Assert.False(reopened.List().First().Settings["token"]!.GetValue<bool>());
    }

    [Fact]
    public void UpdatesAndRemovalRevokeSecretsAndRetirePrivateData()
    {
        const string fields = """
            [{"key":"token","label":"Token","type":"secret"},{"key":"normal","label":"Normal","type":"integer"}]
            """;
        const string expanded = """{"hosts":["one.example","two.example"]}""";
        var store = new PluginStore(root);
        Install(store, Package(permissions: Host, settings: fields));
        store.SetSecret("sample", "token", Key);
        store.SetSetting("sample", "normal", JsonSerializer.SerializeToElement(5));
        store.SetStorage("sample", "kept", "data");
        var same = store.Preview(Package(version: "2.0.0", permissions: Host, settings: fields));
        store.Install(same, confirmUpdate: true);
        Assert.Equal(Key, store.ReadSecret("sample", "token"));
        Assert.Equal("data", store.GetStorage("sample", "kept"));
        var expand = store.Preview(Package(version: "3.0.0", permissions: expanded, settings: fields));
        Assert.True(expand.RequiresPermissionConsent);
        store.Install(expand, approvePermissions: true, confirmUpdate: true);
        Assert.Null(store.ReadSecret("sample", "token"));
        Assert.Null(store.GetStorage("sample", "kept"));
        store.SetSecret("sample", "token", Key);
        store.SetStorage("sample", "kept", "data");
        var shrink = store.Preview(Package(version: "4.0.0", permissions: Host, settings: fields));
        Assert.False(shrink.RequiresPermissionConsent);
        store.Install(shrink, confirmUpdate: true);
        Assert.Equal(Key, store.ReadSecret("sample", "token"));
        var textFields = fields.Replace("\"secret\"", "\"text\"", StringComparison.Ordinal);
        var changeType = store.Preview(Package(version: "5.0.0", permissions: Host, settings: textFields));
        var updated = store.Install(changeType, confirmUpdate: true);
        Assert.Equal("", updated.Settings["token"]!.GetValue<string>());
        Assert.Equal(5, updated.Settings["normal"]!.GetValue<int>());
        Assert.Equal("data", store.GetStorage("sample", "kept"));
        Assert.Throws<UnauthorizedAccessException>(() => store.ReadSecret("sample", "token"));
        Assert.True(store.Remove("sample"));
        Assert.Empty(new PluginStore(root).List());
        Assert.Empty(Directory.GetDirectories(Revisions));
        var clean = Install(store, Package(permissions: Host, settings: fields));
        Assert.Null(store.ReadSecret("sample", "token"));
        Assert.Null(store.GetStorage("sample", "kept"));
        Assert.Equal(0, clean.Settings["normal"]!.GetValue<int>());
    }

    static PluginPackage Package(string id = "sample", string version = "1.0.0", string permissions = "{}", string settings = "[]") =>
        PluginPackage.FromBytes(Encoding.UTF8.GetBytes($$"""
            {"format":1,"id":"{{id}}","name":"Demo","author":"Test","version":"{{version}}","permissions":{{permissions}},"settings":{{settings}}}
            """), "onUpdate(() => {});"u8);

    static PluginInstallation Install(PluginStore store, PluginPackage package) =>
        store.Install(store.Preview(package), approvePermissions: true);

    public void Dispose()
    {
        if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
    }
}
