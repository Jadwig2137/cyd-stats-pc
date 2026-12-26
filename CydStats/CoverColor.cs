using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace CydStats;

public static class CoverColor
{
    const int HueBins = 36, MinChroma = 28;
    const double MinSaturation = 0.25, MinShare = 0.06, AccentSaturation = 0.55, MinContrast = 4.5;

    // background, panel and panelAlt of cyberpunk and dark_neon (DESIGN.md 3.2).
    static readonly double[] Surfaces = new ushort[] { 0x0862, 0x10C4, 0x1926, 0x0841, 0x10A3, 0x1904 }.Select(Luminance).ToArray();

    // RGB565 accent readable on the dark display themes, or null for a colourless cover.
    public static ushort? Pick(byte[] jpeg)
    {
        try { return Dominant(Pixels(jpeg)) is var (r, g, b) ? Readable(r, g, b) : null; }
        catch (Exception) { return null; } // WIC reports damaged images with many exception types.
    }

    static byte[] Pixels(byte[] jpeg)
    {
        using var stream = new MemoryStream(jpeg);
        // The display ignores colour profiles too.
        var frame = BitmapFrame.Create(stream, BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.OnLoad);
        var image = new FormatConvertedBitmap(frame, PixelFormats.Bgr32, null, 0);
        var pixels = new byte[image.PixelWidth * image.PixelHeight * 4];
        image.CopyPixels(pixels, image.PixelWidth * 4, 0);
        return pixels;
    }

    static (double R, double G, double B)? Dominant(byte[] pixels)
    {
        var bins = new (double Weight, double R, double G, double B)[HueBins];
        int colored = 0;
        for (int i = 0; i < pixels.Length; i += 4)
        {
            int b = pixels[i], g = pixels[i + 1], r = pixels[i + 2];
            int max = Math.Max(r, Math.Max(g, b)), chroma = max - Math.Min(r, Math.Min(g, b));
            // Low chroma covers near-black, low saturation covers grey and near-white.
            if (chroma < MinChroma || chroma < MinSaturation * max) continue;
            colored++;
            double hue = max == r ? (double)(g - b) / chroma + 6 : max == g ? (double)(b - r) / chroma + 2 : (double)(r - g) / chroma + 4;
            ref var bin = ref bins[(int)(hue * HueBins / 6) % HueBins];
            // Chroma is HSV saturation times brightness.
            bin = (bin.Weight + chroma, bin.R + chroma * r, bin.G + chroma * g, bin.B + chroma * b);
        }
        if (colored == 0 || colored < MinShare * (pixels.Length / 4)) return null;

        // Neighbouring bins count together, so a hue on a bin edge or around red is not split.
        (double Weight, double R, double G, double B) best = default;
        for (int i = 0; i < HueBins; i++)
        {
            var (a, b, c) = (bins[(i + HueBins - 1) % HueBins], bins[i], bins[(i + 1) % HueBins]);
            double weight = a.Weight + b.Weight + c.Weight;
            if (weight > best.Weight) best = (weight, a.R + b.R + c.R, a.G + b.G + c.G, a.B + b.B + c.B);
        }
        double scale = best.Weight * 255;
        return (best.R / scale, best.G / scale, best.B / scale);
    }

    // Raises HSL lightness at a constant hue; white always passes, so the loop ends.
    static ushort Readable(double r, double g, double b)
    {
        double min = Math.Min(r, Math.Min(g, b)), max = Math.Max(r, Math.Max(g, b)), light = (min + max) / 2;
        double saturation = Math.Max(AccentSaturation, (max - min) / (1 - Math.Abs(2 * light - 1)));
        for (; ; light = Math.Min(1, light + 1 / 128d))
        {
            double span = saturation * (1 - Math.Abs(2 * light - 1));
            int Level(double c, int top) => (int)Math.Round(Math.Clamp(light + ((c - min) / (max - min) - 0.5) * span, 0, 1) * top);
            var color = (ushort)(Level(r, 31) << 11 | Level(g, 63) << 5 | Level(b, 31));
            double luminance = Luminance(color);
            if (Surfaces.All(s => (luminance + 0.05) / (s + 0.05) >= MinContrast)) return color;
        }
    }

    // WCAG relative luminance of the bit-replicated colour the display shows.
    static double Luminance(ushort color)
    {
        int r = color >> 11, g = color >> 5 & 63, b = color & 31;
        static double Linear(int c) => c / 255d <= 0.04045 ? c / 255d / 12.92 : Math.Pow((c / 255d + 0.055) / 1.055, 2.4);
        return 0.2126 * Linear(r << 3 | r >> 2) + 0.7152 * Linear(g << 2 | g >> 4) + 0.0722 * Linear(b << 3 | b >> 2);
    }
}
