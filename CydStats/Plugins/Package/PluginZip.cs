using System.Buffers.Binary;
using System.IO.Compression;
using System.IO.Hashing;

namespace CydStats.Plugins;

sealed class PluginZip(byte[] bytes)
{
    const uint NonRegularAttributes = 0x458; // Volume label, directory, device or reparse point.
    record Entry(string Name, int Local, int Packed, int Size, uint Crc, int Flags, int Method);

    public static (byte[] Manifest, byte[] Script) Read(byte[] bytes)
    {
        var index = new PluginZip(bytes).CheckIndex();
        using var buffer = new MemoryStream(bytes, writable: false);
        using var zip = new ZipArchive(buffer, ZipArchiveMode.Read);
        Require(zip.Entries.Count == 2);
        var files = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (var item in zip.Entries)
        {
            Require(index.TryGetValue(item.FullName, out var entry));
            Require(item.Length == entry!.Size && item.CompressedLength == entry.Packed);
            using var stream = item.Open();
            var file = PluginPackage.ReadBounded(stream, entry.Size, Limit(entry.Name));
            Require(Crc32.HashToUInt32(file) == entry.Crc && files.TryAdd(entry.Name, file));
        }
        return (files[PluginPackage.ManifestFile], files[PluginPackage.ScriptFile]);
    }

    Dictionary<string, Entry> CheckIndex()
    {
        var (central, end) = DirectoryBounds();
        var entries = new Dictionary<string, Entry>(StringComparer.Ordinal);
        int at = central;
        for (int i = 0; i < 2; i++)
        {
            Require(U32(at) == 0x02014b50);
            int flags = U16(at + 8), method = U16(at + 10);
            Require((flags & ~0x080e) == 0 && method is 0 or 8 or 9);
            int nameLength = U16(at + 28), extraLength = U16(at + 30), commentLength = U16(at + 32);
            string name = Name(at + 46, nameLength);
            uint attributes = U32(at + 38);
            Require((attributes & NonRegularAttributes) == 0 && RegularMode((int)(attributes >> 16)));
            var zip64 = CheckExtras(at + 46 + nameLength, extraLength, name);
            int size = Extended(U32(at + 24), ref zip64);
            int packed = Extended(U32(at + 20), ref zip64);
            int local = Extended(U32(at + 42), ref zip64);
            int disk = U16(at + 34);
            Require(disk == 0 || disk == ushort.MaxValue && zip64.Length >= 4 &&
                BinaryPrimitives.ReadUInt32LittleEndian(zip64) == 0);
            Require(size >= 1 && size <= Limit(name) && packed > 0 && (method != 0 || size == packed));
            Require(entries.TryAdd(name, new Entry(name, local, packed, size, U32(at + 16), flags, method)));
            at += 46 + nameLength + extraLength + commentLength;
        }
        Require(at == end);
        var ordered = entries.Values.OrderBy(entry => entry.Local).ToArray();
        Require(ordered[0].Local == 0);
        CheckLocal(ordered[0], ordered[1].Local);
        CheckLocal(ordered[1], central);
        return entries;
    }

    (int Start, int End) DirectoryBounds()
    {
        int end = bytes.Length - 22;
        int earliest = Math.Max(0, end - ushort.MaxValue);
        while (end >= earliest && (U32(end) != 0x06054b50 || end + 22 + U16(end + 20) != bytes.Length))
            end--;
        Require(end >= earliest && U32(end + 4) == 0);
        int count = U16(end + 10);
        Require(U16(end + 8) == count);
        uint size = U32(end + 12), start = U32(end + 16);
        if (end >= 20 && U32(end - 20) == 0x07064b50 && (ulong)start + size != (ulong)end)
        {
            Require(U32(end - 16) == 0 && U32(end - 4) == 1);
            int record = Bounded(U64(end - 12));
            Require(U32(record) == 0x06064b50 && record + 12L + Bounded(U64(record + 4)) == end - 20 &&
                U64(record + 16) == 0 && U64(record + 24) == 2 && U64(record + 32) == 2);
            int actualSize = Bounded(U64(record + 40));
            int actualStart = Bounded(U64(record + 48));
            Require((count is 2 or ushort.MaxValue) && (size == uint.MaxValue || size == actualSize) &&
                (start == uint.MaxValue || start == actualStart) && actualStart + actualSize == record);
            return (actualStart, record);
        }
        Require(count == 2 && (ulong)start + size == (ulong)end);
        return ((int)start, end);
    }

    void CheckLocal(Entry entry, int end)
    {
        int at = entry.Local;
        Require(U32(at) == 0x04034b50 && U16(at + 6) == entry.Flags && U16(at + 8) == entry.Method);
        int nameLength = U16(at + 26), extraLength = U16(at + 28);
        Require(Name(at + 30, nameLength) == entry.Name);
        var zip64 = CheckExtras(at + 30 + nameLength, extraLength, entry.Name);
        int localSize = Extended(U32(at + 22), ref zip64);
        int localPacked = Extended(U32(at + 18), ref zip64);
        uint localCrc = U32(at + 14);
        int dataStart = at + 30 + nameLength + extraLength;
        int dataEnd = dataStart + entry.Packed;
        if ((entry.Flags & 8) == 0)
            Require(localSize == entry.Size && localPacked == entry.Packed && localCrc == entry.Crc && dataEnd == end);
        else
            CheckDescriptor(entry, dataEnd, end, localSize, localPacked, localCrc);

        if (entry.Method != 0) PluginDeflate.Validate(Part(dataStart, entry.Packed), entry.Size, entry.Method == 9);
    }

    void CheckDescriptor(Entry entry, int dataEnd, int end, int localSize, int localPacked, uint localCrc)
    {
        Require((localSize == 0 || localSize == entry.Size) && (localPacked == 0 || localPacked == entry.Packed) &&
            (localCrc == 0 || localCrc == entry.Crc));
        int descriptor = end - dataEnd;
        if (descriptor is 16 or 24)
        {
            Require(U32(dataEnd) == 0x08074b50);
            dataEnd += 4;
            descriptor -= 4;
        }
        Require(U32(dataEnd) == entry.Crc && (descriptor switch
        {
            12 => U32(dataEnd + 4) == entry.Packed && U32(dataEnd + 8) == entry.Size,
            20 => U64(dataEnd + 4) == (ulong)entry.Packed && U64(dataEnd + 12) == (ulong)entry.Size,
            _ => false
        }));
    }

    // The local and central records must agree. ZipArchive then decodes only their bounded data.
    ReadOnlySpan<byte> CheckExtras(int pos, int length, string name)
    {
        ReadOnlySpan<byte> zip64 = default;
        int end = pos + length;
        Part(pos, length);
        while (pos < end)
        {
            Require(end - pos >= 4);
            int kind = U16(pos), size = U16(pos + 2);
            pos += 4;
            Require(size <= end - pos);
            if (kind == 1)
            {
                Require(zip64.IsEmpty && size is 4 or 8 or 12 or 16 or 20 or 24 or 28);
                zip64 = Part(pos, size);
            }
            if (kind == 0x000d) Require(size == 12);
            if (kind == 0x756e) Require(size == 14 && RegularMode(U16(pos + 4)));
            if (kind == 0x7075)
            {
                var nameBytes = name == PluginPackage.ManifestFile ? "manifest.json"u8 : "main.js"u8;
                Require(size >= 5 && Part(pos, 1)[0] == 1 && U32(pos + 1) == Crc32.HashToUInt32(nameBytes) &&
                    Part(pos + 5, size - 5).SequenceEqual(nameBytes));
            }
            pos += size;
        }
        return zip64;
    }

    int Extended(uint value, ref ReadOnlySpan<byte> zip64)
    {
        if (value != uint.MaxValue) return Bounded(value);
        Require(zip64.Length >= 8);
        int result = Bounded(BinaryPrimitives.ReadUInt64LittleEndian(zip64));
        zip64 = zip64[8..];
        return result;
    }

    string Name(int pos, int length)
    {
        var name = Part(pos, length);
        if (name.SequenceEqual("manifest.json"u8)) return PluginPackage.ManifestFile;
        if (name.SequenceEqual("main.js"u8)) return PluginPackage.ScriptFile;
        throw new InvalidDataException("A plugin archive must contain only manifest.json and main.js.");
    }

    static int Limit(string name) => name == PluginPackage.ManifestFile ? PluginManifest.MaxBytes : PluginPackage.MaxScriptBytes;
    static bool RegularMode(int mode) => (mode & 0xf000) is 0 or 0x8000;
    static int Bounded(ulong value)
    {
        Require(value <= PluginPackage.MaxArchiveBytes);
        return (int)value;
    }
    int U16(int at) => BinaryPrimitives.ReadUInt16LittleEndian(Part(at, 2));
    uint U32(int at) => BinaryPrimitives.ReadUInt32LittleEndian(Part(at, 4));
    ulong U64(int at) => BinaryPrimitives.ReadUInt64LittleEndian(Part(at, 8));
    ReadOnlySpan<byte> Part(int at, int length)
    {
        Require(at >= 0 && at <= bytes.Length && length <= bytes.Length - at);
        return bytes.AsSpan(at, length);
    }

    static void Require(bool valid)
    {
        if (!valid) throw new InvalidDataException("The plugin archive is invalid or contains unsupported entries.");
    }
}
