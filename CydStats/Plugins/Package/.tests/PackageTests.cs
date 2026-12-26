using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;
using CydStats.Plugins;
using Xunit;

namespace CydStats.Tests;

public class PackageTests : IDisposable
{
    readonly string folder = Path.Combine(Path.GetTempPath(), "cyd-package-" + Guid.NewGuid().ToString("N"));
    string Archive => Path.Combine(folder, "demo.cydplugin");
    static readonly byte[] Manifest = Encoding.UTF8.GetBytes(ManifestTests.Minimal);
    static readonly byte[] Script = "onUpdate(() => {});"u8.ToArray();

    public PackageTests() => Directory.CreateDirectory(folder);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ReadsBothFiles(bool zip)
    {
        string script = "// " + new string('x', 49996) + "\n";
        var manifest = Encoding.UTF8.GetBytes(ManifestTests.Minimal.PadRight(16384));
        if (zip)
            WriteZip(("manifest.json", manifest), ("main.js", Encoding.UTF8.GetBytes(script)));
        else
            WriteFolder(manifest, Encoding.UTF8.GetBytes(script));
        var package = zip ? PluginPackage.ReadArchive(Archive) : PluginPackage.ReadFolder(folder);
        Assert.Equal("sample", package.Manifest.Id);
        Assert.Equal(script, package.Source);
    }

    [Theory]
    [InlineData("../main.js")]
    [InlineData("dir/../main.js")]
    [InlineData("dir\\main.js")]
    [InlineData("/main.js")]
    [InlineData("\\main.js")]
    [InlineData("C:/main.js")]
    [InlineData("main.js:stream")]
    [InlineData("MAIN.JS")]
    [InlineData("manifest.json")]
    [InlineData("MANIFEST.JSON")]
    [InlineData("main.js/")]
    public void RejectsUnsafeWrongCaseAndDuplicateZipNames(string name)
    {
        WriteZip(("manifest.json", Manifest), (name, Script));
        BadZip();
    }

    [Theory]
    [InlineData("main.js")]
    [InlineData("MAIN.JS")]
    [InlineData("extra.txt")]
    public void RejectsThirdZipEntry(string name)
    {
        WriteZip(("manifest.json", Manifest), ("main.js", Script), (name, Script));
        BadZip();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RejectsMissingFile(bool zip)
    {
        if (zip)
        {
            WriteZip(("main.js", Script));
            BadZip();
        }
        else
        {
            File.WriteAllBytes(Path.Combine(folder, "main.js"), Script);
            Assert.Throws<InvalidDataException>(() => PluginPackage.ReadFolder(folder));
        }
    }

    [Theory]
    [InlineData(false, 0)]
    [InlineData(false, 50001)]
    [InlineData(true, 0)]
    [InlineData(true, 50001)]
    [InlineData(true, 1048576)]
    public void RejectsScriptSizeLimits(bool zip, int size)
    {
        if (zip)
        {
            WriteZip(("manifest.json", Manifest), ("main.js", new byte[size]));
            BadZip();
        }
        else
        {
            WriteFolder(Manifest, new byte[size]);
            Assert.Throws<InvalidDataException>(() => PluginPackage.ReadFolder(folder));
        }
    }

    [Fact]
    public void RejectsBadUtf8AndLargeManifest()
    {
        WriteZip(("manifest.json", new byte[16385]), ("main.js", Script));
        BadZip();
        WriteZip(("manifest.json", Manifest), ("main.js", [0xff]));
        BadZip();
        WriteFolder(Manifest, [0xed, 0xa0, 0x80]);
        File.Delete(Archive);
        Assert.Throws<InvalidDataException>(() => PluginPackage.ReadFolder(folder));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void RejectsZipBombEvenWhenBothHeadersLie(bool shortManifest)
    {
        var bomb = new byte[1048576];
        WriteZip(("manifest.json", shortManifest ? bomb : Manifest), ("main.js", shortManifest ? Script : bomb));
        EditZip(bytes =>
        {
            int central = Central(bytes);
            if (!shortManifest) central += 46 + "manifest.json".Length;
            int local = Read32(bytes, central + 42);
            Write32(bytes, central + 24, 16);
            Write32(bytes, local + 22, 16);
        });
        BadZip();
    }

    [Theory]
    [InlineData(0xa0000000)] // Unix symlink
    [InlineData(0x00000400)] // Windows reparse point
    [InlineData(0x60000000)] // Unix block device
    [InlineData(0x00000010)] // DOS directory
    public void RejectsNonRegularZipEntries(uint attributes)
    {
        WriteZip(("manifest.json", Manifest), ("main.js", Script));
        EditZip(bytes => BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(Central(bytes) + 38), attributes));
        BadZip();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RejectsEncryptionFlagsInEitherHeader(bool local)
    {
        WriteZip(("manifest.json", Manifest), ("main.js", Script));
        EditZip(bytes => bytes[local ? 6 : Central(bytes) + 8] |= 1);
        BadZip();
    }

    [Fact]
    public void RejectsLocalNameMismatchWrongCrcTruncationAndOversizedZip()
    {
        WriteZip(("manifest.json", Manifest), ("main.js", Script));
        var original = File.ReadAllBytes(Archive);
        EditZip(bytes => bytes[30] = (byte)'M');
        BadZip();
        File.WriteAllBytes(Archive, original);
        EditZip(bytes =>
        {
            bytes[14] ^= 1;
            bytes[Central(bytes) + 16] ^= 1;
        });
        BadZip();
        File.WriteAllBytes(Archive, original[..^1]);
        BadZip();
        File.WriteAllBytes(Archive, new byte[131073]);
        BadZip();
    }

    [Fact]
    public void ReadsStreamingZipWithDataDescriptor()
    {
        WriteZip(("manifest.json", Manifest), ("main.js", Script));
        var original = File.ReadAllBytes(Archive);
        int central = Central(original);
        int second = central + 46 + "manifest.json".Length;
        int local = Read32(original, second + 42);
        var descriptor = new byte[16];
        Write32(descriptor, 0, 0x08074b50);
        original.AsSpan(second + 16, 12).CopyTo(descriptor.AsSpan(4));
        original[local + 6] |= 8;
        original[second + 8] |= 8;
        original.AsSpan(local + 14, 12).Clear();
        byte[] streamed = [.. original[..central], .. descriptor, .. original[central..]];
        Write32(streamed, streamed.Length - 6, central + descriptor.Length);
        File.WriteAllBytes(Archive, streamed);
        Assert.Equal(Encoding.UTF8.GetString(Script), PluginPackage.ReadArchive(Archive).Source);
    }

    [Fact]
    public void ReadsArchiveUpToItsExactSizeLimit()
    {
        var manifest = Encoding.UTF8.GetBytes(ManifestTests.Minimal.PadRight(16384));
        var script = Encoding.UTF8.GetBytes("//" + new string('x', 49998));
        WriteZip(CompressionLevel.NoCompression, ("manifest.json", manifest), ("main.js", script));
        var original = File.ReadAllBytes(Archive);
        var withComment = new byte[131072];
        original.CopyTo(withComment, 0);
        BinaryPrimitives.WriteUInt16LittleEndian(withComment.AsSpan(original.Length - 2),
            checked((ushort)(withComment.Length - original.Length)));
        File.WriteAllBytes(Archive, withComment);
        Assert.Equal(Encoding.UTF8.GetString(script), PluginPackage.ReadArchive(Archive).Source);
        File.WriteAllBytes(Archive, [.. withComment, 0]);
        BadZip();
    }

    [Fact]
    public void RejectsExtraFolderEntriesWrongCaseAndHardLinks()
    {
        WriteFolder(Manifest, Script);
        string script = Path.Combine(folder, "main.js");
        string extra = Path.Combine(folder, "extra");
        File.WriteAllText(extra, "");
        Assert.Throws<InvalidDataException>(() => PluginPackage.ReadFolder(folder));
        File.Delete(extra);
        File.Move(script, extra);
        File.Move(extra, Path.Combine(folder, "MAIN.JS"));
        Assert.Throws<InvalidDataException>(() => PluginPackage.ReadFolder(folder));
        File.Move(Path.Combine(folder, "MAIN.JS"), extra);
        var other = Path.Combine(folder, "other");
        Directory.CreateDirectory(other);
        string source = Path.Combine(other, "source");
        File.Move(extra, source);
        string package = Path.Combine(other, "package");
        Directory.CreateDirectory(package);
        File.WriteAllBytes(Path.Combine(package, "manifest.json"), Manifest);
        Assert.True(CreateHardLinkW(Path.Combine(package, "main.js"), source, IntPtr.Zero));
        Assert.Throws<InvalidDataException>(() => PluginPackage.ReadFolder(package));
    }

    [Fact]
    public void RejectsFolderReparsePoints()
    {
        string actual = Path.Combine(folder, "actual");
        Directory.CreateDirectory(actual);
        File.WriteAllBytes(Path.Combine(actual, "manifest.json"), Manifest);
        File.WriteAllBytes(Path.Combine(actual, "main.js"), Script);
        string junction = Path.Combine(folder, "link");
        using var cmd = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe")
        {
            UseShellExecute = false, CreateNoWindow = true,
            Arguments = $"/d /c mklink /J \"{junction}\" \"{actual}\"",
            RedirectStandardOutput = true, RedirectStandardError = true
        })!;
        cmd.WaitForExit();
        Assert.True(cmd.ExitCode == 0, cmd.StandardError.ReadToEnd());
        Assert.Throws<InvalidDataException>(() => PluginPackage.ReadFolder(junction));
        Directory.Delete(junction);
    }

    void WriteFolder(byte[] manifest, byte[] script)
    {
        File.WriteAllBytes(Path.Combine(folder, "manifest.json"), manifest);
        File.WriteAllBytes(Path.Combine(folder, "main.js"), script);
    }

    void WriteZip(params (string Name, byte[] Data)[] files) => WriteZip(CompressionLevel.Optimal, files);

    void WriteZip(CompressionLevel compression, params (string Name, byte[] Data)[] files)
    {
        using var stream = File.Create(Archive);
        using var zip = new ZipArchive(stream, ZipArchiveMode.Create);
        foreach (var (name, data) in files)
        {
            using var entry = zip.CreateEntry(name, compression).Open();
            entry.Write(data);
        }
    }

    void EditZip(Action<byte[]> edit)
    {
        var bytes = File.ReadAllBytes(Archive);
        edit(bytes);
        File.WriteAllBytes(Archive, bytes);
    }

    static int Central(byte[] bytes) => Read32(bytes, bytes.Length - 6);
    static int Read32(byte[] bytes, int at) => BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(at));
    static void Write32(byte[] bytes, int at, int value) => BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(at), value);
    void BadZip() => Assert.Throws<InvalidDataException>(() => PluginPackage.ReadArchive(Archive));
    public void Dispose() => Directory.Delete(folder, recursive: true);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool CreateHardLinkW(string file, string existing, IntPtr reserved);
}
