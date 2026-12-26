namespace CydStats.Plugins;

// ZipArchive supplies the decoded bytes and CRC input, but its streams can
// return EOF without reaching BFINAL. Walk the blocks to verify the boundary.
static class PluginDeflate
{
    static readonly byte[] CodeLengthOrder = [16, 17, 18, 0, 8, 7, 9, 6, 10, 5, 11, 4, 12, 3, 13, 2, 14, 1, 15];
    static readonly int[] LengthBases =
        [3, 4, 5, 6, 7, 8, 9, 10, 11, 13, 15, 17, 19, 23, 27, 31, 35, 43, 51, 59, 67, 83, 99, 115, 131, 163, 195, 227];
    static readonly Huffman FixedLiterals = FixedTree();
    static readonly Huffman FixedDistances = new(32, Enumerable.Repeat((byte)5, 32).ToArray());

    public static void Validate(ReadOnlySpan<byte> packed, int size, bool deflate64)
    {
        var bits = new Bits(packed);
        var literals = new Huffman(288);
        var distances = new Huffman(32);
        var codeLengths = new Huffman(19);
        int expanded = 0;
        bool last;
        do
        {
            last = bits.Take(1) != 0;
            switch (bits.Take(2))
            {
                case 0:
                    expanded += bits.SkipStoredBlock(size - expanded);
                    break;
                case 1:
                    expanded = ReadBlock(ref bits, FixedLiterals, FixedDistances, expanded, size, deflate64);
                    break;
                case 2:
                    ReadTrees(ref bits, codeLengths, literals, distances);
                    expanded = ReadBlock(ref bits, literals, distances, expanded, size, deflate64);
                    break;
                default:
                    throw Invalid();
            }
        } while (!last);
        if (expanded != size || bits.BytesUsed != packed.Length) throw Invalid();
    }

    static int ReadBlock(ref Bits bits, Huffman literals, Huffman distances, int expanded, int size, bool deflate64)
    {
        while (true)
        {
            int symbol = literals.Read(ref bits);
            if (symbol == 256) return expanded;
            if (symbol < 256)
                expanded++;
            else
            {
                if (symbol > 285) throw Invalid();
                // Code 285 extends the match length only in Deflate64.
                int length = symbol == 285
                    ? (deflate64 ? 3 + bits.Take(16) : 258)
                    : LengthBases[symbol - 257] + bits.Take(Math.Max(0, (symbol - 261) / 4));
                int distanceSymbol = distances.Read(ref bits);
                if (!deflate64 && distanceSymbol >= 30) throw Invalid();
                int extraBits = Math.Max(0, distanceSymbol / 2 - 1);
                int distance = distanceSymbol < 4 ? distanceSymbol + 1
                    : (2 + (distanceSymbol & 1)) * (1 << extraBits) + 1 + bits.Take(extraBits);
                if (distance > expanded) throw Invalid();
                expanded += length;
            }
            if (expanded > size) throw Invalid();
        }
    }

    static void ReadTrees(ref Bits bits, Huffman codeLengths, Huffman literals, Huffman distances)
    {
        int literalCount = bits.Take(5) + 257;
        int distanceCount = bits.Take(5) + 1;
        int codeCount = bits.Take(4) + 4;
        if (literalCount > 286) throw Invalid();

        Span<byte> lengths = stackalloc byte[19];
        lengths.Clear();
        foreach (byte symbol in CodeLengthOrder.AsSpan(0, codeCount))
            lengths[symbol] = (byte)bits.Take(3);
        codeLengths.Build(lengths, requireComplete: true);

        Span<byte> combined = stackalloc byte[literalCount + distanceCount];
        int written = 0;
        while (written < combined.Length)
        {
            int symbol = codeLengths.Read(ref bits);
            if (symbol < 16)
            {
                combined[written++] = (byte)symbol;
                continue;
            }
            if (symbol == 16 && written == 0) throw Invalid();
            int repeat = symbol switch { 16 => 3 + bits.Take(2), 17 => 3 + bits.Take(3), _ => 11 + bits.Take(7) };
            if (repeat > combined.Length - written) throw Invalid();
            combined.Slice(written, repeat).Fill(symbol == 16 ? combined[written - 1] : (byte)0);
            written += repeat;
        }

        if (combined[256] == 0) throw Invalid();
        literals.Build(combined[..literalCount]);
        distances.Build(combined[literalCount..]);
    }

    static Huffman FixedTree()
    {
        var lengths = new byte[288];
        lengths.AsSpan(0, 144).Fill(8);
        lengths.AsSpan(144, 112).Fill(9);
        lengths.AsSpan(256, 24).Fill(7);
        lengths.AsSpan(280, 8).Fill(8);
        return new Huffman(lengths.Length, lengths);
    }

    sealed class Huffman(int capacity)
    {
        readonly int[] counts = new int[16];
        readonly int[] symbols = new int[capacity];
        int max;

        public Huffman(int capacity, ReadOnlySpan<byte> lengths) : this(capacity) => Build(lengths);

        public void Build(ReadOnlySpan<byte> lengths, bool requireComplete = false)
        {
            Array.Clear(counts);
            max = 0;
            foreach (int length in lengths)
            {
                if (length != 0) counts[length]++;
                max = Math.Max(max, length);
            }
            Span<int> offsets = stackalloc int[16];
            int available = 1, next = 0;
            for (int length = 1; length <= max; length++)
            {
                available = 2 * available - counts[length];
                if (available < 0) throw Invalid();
                offsets[length] = next;
                next += counts[length];
            }
            if (available != 0 && (requireComplete || max > 1)) throw Invalid();
            for (int symbol = 0; symbol < lengths.Length; symbol++)
                if (lengths[symbol] != 0) symbols[offsets[lengths[symbol]]++] = symbol;
        }

        public int Read(ref Bits bits)
        {
            int code = 0, first = 0, offset = 0;
            for (int length = 1; length <= max; length++)
            {
                code = (code << 1) | bits.Take(1);
                int count = counts[length];
                if (code - first < count) return symbols[offset + code - first];
                first = (first + count) << 1;
                offset += count;
            }
            throw Invalid();
        }
    }

    ref struct Bits
    {
        readonly ReadOnlySpan<byte> data;
        int pos;

        public Bits(ReadOnlySpan<byte> data) => this.data = data;
        public int BytesUsed => (pos + 7) / 8;

        public int Take(int count)
        {
            if (count > data.Length * 8 - pos) throw Invalid();
            int value = 0;
            for (int i = 0; i < count; i++, pos++)
                value |= ((data[pos / 8] >> (pos % 8)) & 1) << i;
            return value;
        }

        public int SkipStoredBlock(int remaining)
        {
            pos = BytesUsed * 8;
            int length = Take(16);
            if ((length ^ Take(16)) != 0xffff || length > remaining || length > data.Length - BytesUsed)
                throw Invalid();
            pos += length * 8;
            return length;
        }
    }

    static InvalidDataException Invalid() => new("The plugin archive contains an invalid compressed stream.");
}
