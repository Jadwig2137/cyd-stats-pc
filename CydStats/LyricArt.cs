using System.Buffers.Binary;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Lucene.Net.Analysis.Ja;
using Lucene.Net.Analysis.Ja.TokenAttributes;
using Lucene.Net.Analysis.TokenAttributes;

namespace CydStats;

// The lyric pictures a display is missing, in the sizes of its current look. It is part of the answer to telemetry.
// Kind 0 is the current line, on one row or two. Kind 1 is a line above or below it.
public sealed record PictureOrder(int Set, int Width, int Size, int Height, int Small, bool Center, IReadOnlyList<(uint Id, int Kind)> Need)
{
    const int MostPictures = 16;

    // Null when nothing is ordered. Older firmware never orders.
    public static PictureOrder? Read(byte[] reply)
    {
        if (reply.Length == 0) return null;
        try
        {
            if ((JsonNode.Parse(reply) as JsonObject)?["lyric_pictures"] is not JsonObject json) return null;
            int Number(string name) => json[name]!.GetValue<int>();
            var need = json["need"]!.AsArray().Take(MostPictures).Select(x => (Id: x![0]!.GetValue<uint>(), Kind: x[1]!.GetValue<int>())).ToArray();
            var order = new PictureOrder(Number("set"), Number("width"), Number("size"), Number("height"), Number("small"),
                json["center"]!.GetValue<bool>(), need);
            return order is { Set: > 0 and < 256, Width: >= 8 and <= 320, Size: >= 12 and <= 64, Small: >= 8 and <= 40, Height: <= 160 }
                && order.Height >= order.Size + 4 && need.All(x => x.Id > 0 && x.Kind is 0 or 1) ? order : null;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException or NullReferenceException or ArgumentException) { return null; }
    }
}

// Draws one line of lyrics for the display, which has no Japanese font.
public static class LyricArt
{
    const int Smallest = 18, Head = 9;
    static readonly FontFamily family = new("Yu Gothic UI, Yu Gothic, Meiryo, MS Gothic");
    static readonly Typeface current = new(family, FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);
    static readonly Typeface neighbour = new(family, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);

    static FormattedText Shape(string text, int size, int kind) => new(text, CultureInfo.GetCultureInfo("ja-JP"),
        FlowDirection.LeftToRight, kind == 0 ? current : neighbour, size, Brushes.White, 1);
    static int Width(string text, int size, int kind) => (int)Math.Ceiling(Shape(text, size, kind).WidthIncludingTrailingWhitespace);

    // The message for the display, see docs/device.md.
    public static byte[] Draw(uint id, string text, PictureOrder order, int kind)
    {
        var (rows, size) = Fit(text, order, kind);
        var shapes = rows.Select(x => Shape(x, size, kind)).ToArray();
        // Latin letters reach lower than Japanese ones. A single large row has the space for that.
        bool roomy = kind == 0 && rows.Count == 1;
        int pitch = size + (roomy ? 4 : 2), height = pitch * rows.Count;
        double baseline = roomy ? Math.Ceiling(0.88 * size) : Math.Round(0.875 * size);
        int width = Math.Clamp((int)Math.Ceiling(shapes.Max(x => x.WidthIncludingTrailingWhitespace)), 1, order.Width);
        var drawing = new DrawingVisual();
        using (var context = drawing.RenderOpen())
            for (int i = 0; i < shapes.Length; i++)
            {
                double x = order.Center ? Math.Round((width - shapes[i].WidthIncludingTrailingWhitespace) / 2) : 0;
                // The same baseline for every font that Windows may pick for a character.
                context.DrawText(shapes[i], new Point(x, i * pitch + baseline - shapes[i].Baseline));
            }
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(drawing);
        var pixels = new byte[width * height * 4];
        bitmap.CopyPixels(pixels, width * 4, 0);

        int stride = (width + 3) / 4;
        var message = new byte[Head + stride * height];
        BinaryPrimitives.WriteUInt32LittleEndian(message, id);
        message[4] = (byte)order.Set;
        message[5] = (byte)kind;
        BinaryPrimitives.WriteUInt16LittleEndian(message.AsSpan(6), (ushort)width);
        message[8] = (byte)height;
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                int shade = (pixels[(y * width + x) * 4 + 3] * 3 + 127) / 255;
                message[Head + y * stride + x / 4] |= (byte)(shade << (6 - x % 4 * 2));
            }
        return message;
    }

    // One row as long as the letters stay larger than on two, then two rows, and in the end a cut.
    public static (IReadOnlyList<string> Rows, int Size) Fit(string text, PictureOrder order, int kind)
    {
        text = text.Trim();
        if (kind == 1) return ([Cut(text, order.Small, order.Width, kind)], order.Small);
        int two = Math.Min(order.Size, order.Height / 2 - 2);
        for (int size = order.Size; size >= two; size--)
            if (Width(text, size, kind) <= order.Width) return ([text], size);
        var borders = Borders(text);
        for (int size = two; size >= Smallest; size--)
        {
            var fitting = borders.Select(x => (At: x, Longer: Math.Max(Width(text[..x].TrimEnd(), size, kind), Width(text[x..].TrimStart(), size, kind))))
                .Where(x => x.Longer <= order.Width).ToArray();
            if (fitting.Length == 0) continue;
            int at = fitting.OrderBy(x => !char.IsWhiteSpace(text[x.At - 1])).ThenBy(x => x.Longer).First().At;
            return ([text[..at].TrimEnd(), text[at..].TrimStart()], size);
        }
        int smallest = Math.Min(two, Smallest), end = Fitting(text, smallest, order.Width, kind, "");
        int border = borders.LastOrDefault(x => x <= end);
        // A border close to the start would waste most of the first row.
        if (border * 2 > end) end = border;
        return ([text[..end].TrimEnd(), Cut(text[end..].TrimStart(), smallest, order.Width, kind)], smallest);
    }

    static string Cut(string text, int size, int width, int kind) =>
        Width(text, size, kind) <= width ? text : text[..Fitting(text, size, width, kind, "…")].TrimEnd() + "…";

    // The longest start of the text that fits together with the ending. It never tears a character apart.
    static int Fitting(string text, int size, int width, int kind, string ending)
    {
        var starts = StringInfo.ParseCombiningCharacters(text);
        int low = 1, high = starts.Length;
        while (low < high)
        {
            int middle = (low + high + 1) / 2;
            if (Width(text[..(middle < starts.Length ? starts[middle] : text.Length)] + ending, size, kind) <= width) low = middle;
            else high = middle - 1;
        }
        return low < starts.Length ? starts[low] : text.Length;
    }

    // Places where a new row may start: before a word, but not before a particle, an ending or a punctuation mark.
    static List<int> Borders(string text)
    {
        var found = new List<int>();
        using var input = new StringReader(text);
        using var tokenizer = new JapaneseTokenizer(input, null, false, JapaneseTokenizerMode.NORMAL);
        var offset = tokenizer.AddAttribute<IOffsetAttribute>();
        var speech = tokenizer.AddAttribute<IPartOfSpeechAttribute>();
        tokenizer.Reset();
        bool prefix = false;
        while (tokenizer.IncrementToken())
        {
            var part = speech.GetPartOfSpeech() ?? "";
            int at = offset.StartOffset;
            bool attached = prefix || part.StartsWith("助詞") || part.StartsWith("助動詞") || part.StartsWith("記号")
                || part.Contains("非自立") || part.Contains("接尾");
            if (at > 0 && at < text.Length && !char.IsLowSurrogate(text[at]) && (!attached || char.IsWhiteSpace(text[at - 1])) && !char.IsWhiteSpace(text[at]))
                found.Add(at);
            prefix = part.StartsWith("接頭");
        }
        tokenizer.End();
        return found;
    }
}
