using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace CydStats;

// One album cover in the size of the display.
// Jpeg is for the dashboard and for firmware before 5.1. Pixels are finished RGB565 values, little endian:
// the display shows them as they are, so nothing is lost on the way.
public sealed record CoverArt(byte[] Jpeg, byte[] Pixels)
{
    public const int Side = 112, PixelBytes = Side * Side * 2, MaxJpegBytes = 24576;

    // Some displays show medium tones too bright. A higher exponent darkens them and leaves black and white alone.
    public static readonly IReadOnlyDictionary<string, double> Tones =
        new Dictionary<string, double> { ["natural"] = 1, ["deep"] = 1.3, ["deepest"] = 1.6 };

    public static CoverArt Create(Stream stream, string tone = "natural")
    {
        var linear = Shrink(Load(stream));
        var color = Array.ConvertAll(linear, x => 255 * Gamma(Math.Clamp(x, 0, 1)));
        return new(Encode(color), Dither(color, Tones[tone]));
    }

    static BitmapSource Load(Stream stream)
    {
        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        copy.Position = 0;
        var header = BitmapDecoder.Create(copy, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None).Frames[0];
        int shorter = Math.Min(header.PixelWidth, header.PixelHeight), width = header.PixelWidth;
        copy.Position = 0;
        var image = new BitmapImage();
        image.BeginInit();
        image.StreamSource = copy;
        image.CacheOption = BitmapCacheOption.OnLoad;
        // More detail than this makes no difference in the end, but takes a lot of memory.
        if (shorter > 1000) image.DecodePixelWidth = (int)((long)width * 1000 / shorter);
        image.EndInit();
        int side = Math.Min(image.PixelWidth, image.PixelHeight);
        return new FormatConvertedBitmap(new CroppedBitmap(image, new Int32Rect(
            (image.PixelWidth - side) / 2, (image.PixelHeight - side) / 2, side, side)), PixelFormats.Pbgra32, null, 0);
    }

    // Resizes in linear light, as red, green and blue from 0 to 1. The result can pass both ends slightly.
    static float[] Shrink(BitmapSource image)
    {
        int side = image.PixelWidth;
        var bytes = new byte[side * side * 4];
        image.CopyPixels(bytes, side * 4, 0);
        var light = new float[256];
        for (int i = 0; i < 256; i++) light[i] = i <= 10 ? i / 255f / 12.92f : MathF.Pow((i / 255f + 0.055f) / 1.055f, 2.4f);
        var weights = Weights(side);
        var rows = new float[side * Side * 3];
        for (int y = 0; y < side; y++)
            for (int x = 0; x < Side; x++)
                for (int c = 0; c < 3; c++)
                {
                    float sum = 0;
                    var (first, values) = weights[x];
                    for (int i = 0; i < values.Length; i++) sum += values[i] * light[bytes[(y * side + first + i) * 4 + 2 - c]];
                    rows[(y * Side + x) * 3 + c] = sum;
                }
        var result = new float[Side * Side * 3];
        for (int y = 0; y < Side; y++)
        {
            var (first, values) = weights[y];
            for (int i = 0; i < values.Length; i++)
                for (int x = 0; x < Side * 3; x++) result[y * Side * 3 + x] += values[i] * rows[(first + i) * Side * 3 + x];
        }
        return result;
    }

    // For every new pixel the old ones it is made of (Catmull-Rom, widened to cover all of them).
    static (int First, float[] Values)[] Weights(int side)
    {
        double scale = (double)side / Side, reach = Math.Max(1, scale);
        var all = new (int, float[])[Side];
        for (int i = 0; i < Side; i++)
        {
            double center = (i + 0.5) * scale - 0.5;
            int first = Math.Max(0, (int)Math.Ceiling(center - 2 * reach)), last = Math.Min(side - 1, (int)Math.Floor(center + 2 * reach));
            var values = new double[last - first + 1];
            for (int j = 0; j < values.Length; j++)
            {
                double x = Math.Abs(first + j - center) / reach;
                values[j] = x < 1 ? (1.5 * x - 2.5) * x * x + 1 : x < 2 ? ((-0.5 * x + 2.5) * x - 4) * x + 2 : 0;
            }
            double sum = values.Sum();
            all[i] = (first, Array.ConvertAll(values, x => (float)(x / sum)));
        }
        return all;
    }

    static float Gamma(float x) => x <= 0.0031308f ? 12.92f * x : 1.055f * MathF.Pow(x, 1 / 2.4f) - 0.055f;

    static byte[] Encode(float[] color)
    {
        var bytes = new byte[color.Length];
        for (int i = 0; i < bytes.Length; i++) bytes[i] = (byte)MathF.Round(color[i]);
        var image = BitmapFrame.Create(BitmapSource.Create(Side, Side, 96, 96, PixelFormats.Rgb24, null, bytes, Side * 3));
        foreach (int quality in (int[])[95, 88, 75, 50])
        {
            var encoder = new JpegBitmapEncoder { QualityLevel = quality };
            encoder.Frames.Add(image);
            using var buffer = new MemoryStream();
            encoder.Save(buffer);
            if (buffer.Length <= MaxJpegBytes) return buffer.ToArray();
        }
        throw new InvalidDataException("Cover exceeds the CYD limit.");
    }

    // The display knows 32 shades of red and blue and 64 of green. What a pixel cannot show is passed on to
    // its neighbours (Floyd-Steinberg), so the shades in between come back as a fine mixture.
    static byte[] Dither(float[] color, double exponent)
    {
        var rest = Array.ConvertAll(color, x => exponent == 1 ? x : (float)(255 * Math.Pow(x / 255, exponent)));
        var pixels = new ushort[Side * Side];
        for (int y = 0; y < Side; y++)
        {
            int step = y % 2 == 0 ? 1 : -1; // Back and forth, otherwise the mixture forms diagonal lines.
            for (int n = 0, x = step > 0 ? 0 : Side - 1; n < Side; n++, x += step)
                for (int c = 0; c < 3; c++)
                {
                    int top = c == 1 ? 63 : 31, at = (y * Side + x) * 3 + c;
                    int level = Math.Clamp((int)MathF.Round(rest[at] * top / 255), 0, top);
                    pixels[y * Side + x] |= (ushort)(level << (c == 0 ? 11 : c == 1 ? 5 : 0));
                    float error = rest[at] - level * 255f / top;
                    void Pass(int dx, int dy, float share)
                    {
                        if (x + dx is >= 0 and < Side && y + dy < Side) rest[at + (dy * Side + dx) * 3] += error * share;
                    }
                    Pass(step, 0, 7 / 16f);
                    Pass(-step, 1, 3 / 16f);
                    Pass(0, 1, 5 / 16f);
                    Pass(step, 1, 1 / 16f);
                }
        }
        return MemoryMarshal.AsBytes(pixels.AsSpan()).ToArray();
    }
}
