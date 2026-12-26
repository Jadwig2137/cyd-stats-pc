using System.IO;
using System.Text;
using System.Text.Json;
using CydStats.Plugins;
using Xunit;

namespace CydStats.Tests;

public class ManifestTests
{
    internal const string Minimal = """{"format":1,"id":"sample","name":"Demo","author":"Test","version":"1.0.0"}""";

    [Fact]
    public void SharedFixturesAndDefaults()
    {
        Assert.NotNull(PluginManifest.Parse(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "valid-manifest.json"))));
        Assert.Throws<InvalidDataException>(() =>
            PluginManifest.Parse(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "invalid-manifest.json"))));
        var manifest = Parse(Minimal);
        Assert.Equal(1, manifest.Format);
        Assert.Equal(new Version(1, 0, 0), manifest.Version);
        Assert.Empty(manifest.Settings);
        Assert.True(manifest.Permissions.IsEmpty);
    }

    [Theory]
    [InlineData("")]
    [InlineData("[]")]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData(Minimal + "{}")]
    [InlineData("\ufeff" + Minimal)]
    [InlineData("/*comment*/" + Minimal)]
    [InlineData(Minimal + "//comment")]
    [InlineData(Minimal + "\0")]
    [InlineData("""{"format":1.0,"id":"sample","name":"Demo","author":"Test","version":"1.0.0"}""")]
    [InlineData("""{"format":1e0,"id":"sample","name":"Demo","author":"Test","version":"1.0.0"}""")]
    [InlineData("""{"format":"1","id":"sample","name":"Demo","author":"Test","version":"1.0.0"}""")]
    [InlineData("""{"format":2,"id":"sample","name":"Demo","author":"Test","version":"1.0.0"}""")]
    [InlineData("""{"format":1,"id":"sample","name":"Demo","author":"Test","version":"1.0.0",}""")]
    public void RequiresOneStrictObject(string text) => Invalid(text);

    [Theory]
    [InlineData("format", "null")]
    [InlineData("id", "\"\"")]
    [InlineData("id", "\"A\"")]
    [InlineData("id", "\"9start\"")]
    [InlineData("id", "\"a_b\"")]
    [InlineData("id", "\"a/b\"")]
    [InlineData("id", "\"con\"")]
    [InlineData("id", "\"prn\"")]
    [InlineData("id", "\"aux\"")]
    [InlineData("id", "\"nul\"")]
    [InlineData("id", "\"com1\"")]
    [InlineData("id", "\"com9\"")]
    [InlineData("id", "\"lpt1\"")]
    [InlineData("id", "\"lpt9\"")]
    [InlineData("name", "\"\"")]
    [InlineData("name", "\"name\\u0000\"")]
    [InlineData("name", "\"name\\u001f\"")]
    [InlineData("name", "\"name\\u007f\"")]
    [InlineData("name", "\"name\\u2028\"")]
    [InlineData("name", "\"\\ud800\"")]
    [InlineData("name", "true")]
    [InlineData("author", "null")]
    [InlineData("author", "\"\"")]
    [InlineData("version", "\"65536.0.0\"")]
    [InlineData("version", "\"0.65536.0\"")]
    [InlineData("version", "\"0.0.65536\"")]
    [InlineData("version", "\"1.0\"")]
    [InlineData("version", "\"01.0.0\"")]
    [InlineData("version", "\"0.01.0\"")]
    [InlineData("version", "\"0.0.01\"")]
    [InlineData("version", "\"-1.0.0\"")]
    [InlineData("version", "\"1.0.0-beta\"")]
    public void RejectsInvalidRequiredFields(string key, string json) => Invalid(With(key, json));

    [Fact]
    public void RequiredFieldsAndByteBoundaries()
    {
        foreach (var key in new[] { "format", "id", "name", "author", "version" })
        {
            var fields = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(Minimal)!;
            fields.Remove(key);
            Invalid(JsonSerializer.Serialize(fields));
        }
        Parse(Minimal.PadRight(16384));
        Invalid(Minimal.PadRight(16385));
        byte[] badUtf8 = [.. Encoding.UTF8.GetBytes(Minimal), 0xff];
        Assert.Throws<InvalidDataException>(() => PluginManifest.Parse(badUtf8));
        Parse(With("id", Quote(new string('x', 32))));
        Invalid(With("id", Quote(new string('x', 33))));
        Parse(With("version", "\"65535.65535.65535\""));
        foreach (var key in new[] { "name", "author" })
        {
            Parse(With(key, Quote(new string('é', 32))));
            Invalid(With(key, Quote(new string('é', 33))));
        }
        Invalid(Extra("\"name\":\"Duplicate\""));
        Invalid(Extra("\"n\\u0061me\":\"Duplicate\""));
        Invalid(Extra("\"Name\":\"Wrong case\""));
        Invalid(Extra("\"other\":0"));
    }

    [Theory]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("""{"other":true}""")]
    [InlineData("""{"wake":true,"wake":false}""")]
    [InlineData("""{"readings":1}""")]
    [InlineData("""{"programs":"true"}""")]
    [InlineData("""{"agents":null}""")]
    [InlineData("""{"track":[]}""")]
    [InlineData("""{"wake":{}}""")]
    [InlineData("""{"hosts":null}""")]
    [InlineData("""{"hosts":[null]}""")]
    [InlineData("""{"hosts":["example.com","example.com"]}""")]
    [InlineData("""{"hosts":[[[[["deep.example"]]]]]}""")]
    public void RejectsInvalidPermissions(string json) => Invalid(Extra("\"permissions\":" + json));

    [Theory]
    [InlineData("example")]
    [InlineData("example.com.")]
    [InlineData("Example.com")]
    [InlineData("*.example.com")]
    [InlineData("https://example.com")]
    [InlineData("example.com:443")]
    [InlineData("example.com/path")]
    [InlineData("é.example")]
    [InlineData("a_b.example")]
    [InlineData("-a.example")]
    [InlineData("a-.example")]
    [InlineData("a..example")]
    [InlineData(".example")]
    [InlineData("127.0.0.1")]
    [InlineData("127.1")]
    [InlineData("0x7f.1")]
    [InlineData("::1")]
    public void RejectsNonDnsHosts(string host) => Invalid(HostManifest([host]));

    [Fact]
    public void HostCountAndLengthLimits()
    {
        var label = new string('a', 63);
        var host = $"{label}.{label}.{label}.{label[..61]}";
        Assert.Equal(253, host.Length);
        Parse(HostManifest([host]));
        Invalid(HostManifest([host + "a"]));
        Invalid(HostManifest([label + "a.example"]));
        var hosts = Enumerable.Range(1, 9).Select(i => $"server-{i}.example").ToArray();
        Assert.Equal(8, Parse(HostManifest(hosts[..8])).Permissions.Hosts.Count);
        Invalid(HostManifest(hosts));
    }

    [Theory]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("[null]")]
    [InlineData("[{}]")]
    [InlineData("""[{"key":"x","type":"text"}]""")]
    [InlineData("""[{"label":"X","type":"text"}]""")]
    [InlineData("""[{"key":"x","label":"X"}]""")]
    [InlineData("""[{"key":"constructor","label":"X","type":"text"}]""")]
    [InlineData("""[{"key":"prototype","label":"X","type":"text"}]""")]
    [InlineData("""[{"key":"x-y","label":"X","type":"text"}]""")]
    [InlineData("""[{"key":"X","label":"X","type":"text"}]""")]
    [InlineData("""[{"key":"1x","label":"X","type":"text"}]""")]
    [InlineData("""[{"key":"x","label":"","type":"text"}]""")]
    [InlineData("""[{"key":"x","label":"X","type":"Text"}]""")]
    [InlineData("""[{"key":"x","label":"X","type":"text","min":0}]""")]
    [InlineData("""[{"key":"x","label":"X","type":"boolean","max":0}]""")]
    [InlineData("""[{"key":"x","label":"X","type":"text","default":true}]""")]
    [InlineData("""[{"key":"x","label":"X","type":"text","default":"bad\nline"}]""")]
    [InlineData("""[{"key":"x","label":"X","type":"boolean","default":"false"}]""")]
    [InlineData("""[{"key":"x","label":"X","type":"integer","default":1.0}]""")]
    [InlineData("""[{"key":"x","label":"X","type":"integer","default":1e0}]""")]
    [InlineData("""[{"key":"x","label":"X","type":"integer","min":1}]""")]
    [InlineData("""[{"key":"x","label":"X","type":"integer","max":-1}]""")]
    [InlineData("""[{"key":"x","label":"X","type":"integer","min":2,"max":1,"default":1}]""")]
    [InlineData("""[{"key":"x","label":"X","type":"integer","min":-1000001}]""")]
    [InlineData("""[{"key":"x","label":"X","type":"integer","max":1000001}]""")]
    [InlineData("""[{"key":"x","label":"X","type":"integer","min":null}]""")]
    [InlineData("""[{"key":"x","label":"X","type":"integer","default":null}]""")]
    [InlineData("""[{"key":"x","label":"X","type":"integer","default":1000001}]""")]
    [InlineData("""[{"key":"x","label":"X","type":"integer","default":-1000001}]""")]
    [InlineData("""[{"key":"x","label":"X","type":"secret","default":null}]""")]
    [InlineData("""[{"key":"x","label":"X","type":"secret","default":""}]""")]
    [InlineData("""[{"key":"x","label":"X","type":"secret","min":0}]""")]
    [InlineData("""[{"key":"x","key":"y","label":"X","type":"text"}]""")]
    [InlineData("""[{"key":"x","label":"X","type":"text"},{"key":"x","label":"Y","type":"boolean"}]""")]
    [InlineData("""[{"key":"x","label":"X","type":"text","extra":0}]""")]
    public void RejectsBadSettingFields(string json) => Invalid(Extra("\"settings\":" + json + ",\"permissions\":{\"hosts\":[\"test.example\"]}"));

    [Fact]
    public void SettingLimitsAndDefaults()
    {
        var fields = Enumerable.Range(0, 17).Select(i => $"{{\"key\":\"x{i}\",\"label\":\"X\",\"type\":\"boolean\"}}").ToArray();
        Assert.Equal(16, Parse(Extra($"\"settings\":[{string.Join(',', fields[..16])}]")).Settings.Count);
        Invalid(Extra($"\"settings\":[{string.Join(',', fields)}]"));
        string TextField(int key, int label, int size) =>
            $"\"settings\":[{{\"key\":{Quote(new string('x', key))},\"label\":{Quote(new string('é', label))}," +
            $"\"type\":\"text\",\"default\":{Quote(new string('é', size))}}}]";
        Parse(Extra(TextField(32, 32, 128)));
        Invalid(Extra(TextField(33, 32, 128)));
        Invalid(Extra(TextField(32, 33, 128)));
        Invalid(Extra(TextField(32, 32, 129)));
        var defined = Parse(Extra("""
            "settings":[{"key":"a","label":"A","type":"text"},{"key":"b","label":"B","type":"boolean"},
            {"key":"c","label":"C","type":"integer"},{"key":"d","label":"D","type":"integer","min":1000000,"default":1000000},
            {"key":"e","label":"E","type":"integer","max":-1000000,"default":-1000000}]
            """)).Settings;
        Assert.Equal("", defined[0].Default.GetString());
        Assert.False(defined[1].Default.GetBoolean());
        Assert.Equal(0, defined[2].Default.GetInt32());
        Assert.Equal(-1000000, defined[2].Min);
        Assert.Equal(1000000, defined[2].Max);
        Invalid(Extra(""" "settings":[{"key":"x","label":"X","type":"secret"}] """));
    }

    static string HostManifest(string[] hosts) => Extra("\"permissions\":{\"hosts\":" + JsonSerializer.Serialize(hosts) + "}");
    static string With(string key, string value)
    {
        using var manifest = JsonDocument.Parse(Minimal);
        return "{" + string.Join(',', manifest.RootElement.EnumerateObject().Select(field =>
            Quote(field.Name) + ":" + (field.NameEquals(key) ? value : field.Value.GetRawText()))) + "}";
    }
    static string Extra(string fields) => Minimal[..^1] + "," + fields + "}";
    static string Quote(string text) => JsonSerializer.Serialize(text);
    static PluginManifest Parse(string text) => PluginManifest.Parse(Encoding.UTF8.GetBytes(text));
    static void Invalid(string text) => Assert.Throws<InvalidDataException>(() => Parse(text));
}
