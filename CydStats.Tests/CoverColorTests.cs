using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace CydStats.Tests;

public class CoverColorTests
{
    const int Side = 112;
    static readonly ushort[] Surfaces = [0x0862, 0x10C4, 0x1926, 0x0841, 0x10A3, 0x1904];

    static byte[] Jpeg(Func<int, int, (int R, int G, int B)> pixel)
    {
        var data = new byte[Side * Side * 4];
        for (int y = 0; y < Side; y++)
            for (int x = 0; x < Side; x++)
            {
                var (r, g, b) = pixel(x, y);
                int i = (y * Side + x) * 4;
                (data[i], data[i + 1], data[i + 2]) = ((byte)b, (byte)g, (byte)r);
            }
        var encoder = new JpegBitmapEncoder { QualityLevel = 72 };
        encoder.Frames.Add(BitmapFrame.Create(BitmapSource.Create(Side, Side, 96, 96, PixelFormats.Bgr32, null, data, Side * 4)));
        using var buffer = new MemoryStream();
        encoder.Save(buffer);
        return buffer.ToArray();
    }

    static byte[] Solid(int r, int g, int b) => Jpeg((_, _) => (r, g, b));

    static (int R, int G, int B) Hsv(double hue, double s, double v)
    {
        int Channel(double n)
        {
            double k = (n + hue / 60) % 6;
            return (int)Math.Round(255 * v * (1 - s * Math.Clamp(Math.Min(k, 4 - k), 0, 1)));
        }
        return (Channel(5), Channel(3), Channel(1));
    }

    // Written independently of CoverColor so the two cannot share a mistake.
    static (int R, int G, int B) Expand(ushort c)
    {
        int r = c >> 11, g = c >> 5 & 63, b = c & 31;
        return (r << 3 | r >> 2, g << 2 | g >> 4, b << 3 | b >> 2);
    }

    static double Contrast(ushort a, ushort b)
    {
        static double Linear(int c) => c / 255d <= 0.04045 ? c / 255d / 12.92 : Math.Pow((c / 255d + 0.055) / 1.055, 2.4);
        static double Luminance(ushort c)
        {
            var (r, g, b) = Expand(c);
            return 0.2126 * Linear(r) + 0.7152 * Linear(g) + 0.0722 * Linear(b);
        }
        double x = Luminance(a), y = Luminance(b);
        return (Math.Max(x, y) + 0.05) / (Math.Min(x, y) + 0.05);
    }

    static double Hue(ushort c)
    {
        var (r, g, b) = Expand(c);
        double max = Math.Max(r, Math.Max(g, b)), span = max - Math.Min(r, Math.Min(g, b));
        Assert.True(span >= 48, $"0x{c:X4} is too grey");
        return 60 * (max == r ? ((g - b) / span + 6) % 6 : max == g ? (b - r) / span + 2 : (r - g) / span + 4);
    }

    static double HueDistance(double a, double b) => Math.Abs((a - b + 540) % 360 - 180);

    static ushort Readable(byte[] jpeg)
    {
        var color = Assert.NotNull(CoverColor.Pick(jpeg));
        Assert.All(Surfaces, s => Assert.True(Contrast(color, s) >= 4.5, $"0x{color:X4} on 0x{s:X4}: {Contrast(color, s):F2}"));
        return color;
    }

    static void AssertHue(double expected, ushort color, double tolerance = 10) =>
        Assert.True(HueDistance(Hue(color), expected) <= tolerance, $"0x{color:X4} has hue {Hue(color):F0}, expected {expected:F0}");

    [Fact]
    public void ContrastFormulaMatchesDesignDocument()
    {
        Assert.Equal(13.08, Contrast(0x373F, 0x0862), 2);
        Assert.Equal(5.54, Contrast(0xFB2F, 0x1926), 2);
        Assert.Equal(11.76, Contrast(0x3FB2, 0x1904), 2);
    }

    [Theory]
    [InlineData(255, 0, 0, 0)]
    [InlineData(0, 255, 0, 120)]
    [InlineData(0, 0, 255, 240)]
    [InlineData(10, 14, 60, 235)]
    [InlineData(255, 255, 0, 60)]
    [InlineData(150, 110, 70, 30)]
    public void SolidCoverKeepsItsHue(int r, int g, int b, double hue) => AssertHue(hue, Readable(Solid(r, g, b)));

    [Fact]
    public void ReadableColorIsNotLifted() => Assert.Equal(0xFFE0, Readable(Solid(255, 255, 0)));

    [Fact]
    public void HalfAndHalfPicksOneSideInsteadOfAMix()
    {
        var hue = Hue(Readable(Jpeg((x, _) => x < Side / 2 ? (220, 20, 20) : (20, 20, 220))));
        Assert.True(HueDistance(hue, 0) <= 10 || HueDistance(hue, 240) <= 10, $"hue {hue:F0}");
    }

    [Fact]
    public void VividHalfBeatsDullHalf()
    {
        AssertHue(50, Readable(Jpeg((x, _) => x < Side / 2 ? (30, 40, 80) : (240, 200, 0))));
        AssertHue(0, Readable(Jpeg((_, y) => y < Side / 2 ? (128, 128, 128) : (200, 20, 20))));
    }

    [Fact]
    public void RedHuesOnBothSidesOfTheWrapCountTogether()
    {
        // Split at 0 degrees, each red would lose to the green; alone, either is 8 degrees off.
        var jpeg = Jpeg((x, _) => x < 34 ? Hsv(352, 0.9, 0.8) : x < 68 ? Hsv(8, 0.9, 0.8) : Hsv(120, 0.9, 0.8));
        AssertHue(0, Readable(jpeg), 4);
        AssertHue(355, Readable(Solid(230, 10, 28)));
        AssertHue(5, Readable(Solid(230, 28, 10)));
    }

    [Theory]
    [InlineData(128, 128, 128)]
    [InlineData(0, 0, 0)]
    [InlineData(255, 255, 255)]
    [InlineData(12, 8, 16)]
    [InlineData(250, 244, 238)]
    [InlineData(120, 126, 134)]
    public void ColorlessCoverHasNoAccent(int r, int g, int b) => Assert.Null(CoverColor.Pick(Solid(r, g, b)));

    [Fact]
    public void SmallLogoOnGreyCoverIsIgnored() =>
        Assert.Null(CoverColor.Pick(Jpeg((x, y) => x is >= 48 and < 64 && y is >= 48 and < 64 ? (255, 0, 0) : (110, 110, 110))));

    [Fact]
    public void NoiseIsDeterministicAndReadable()
    {
        var random = new Random(4);
        var colored = Jpeg((_, _) => (random.Next(256), random.Next(256), random.Next(256)));
        var first = CoverColor.Pick(colored);
        Assert.Equal(first, CoverColor.Pick(colored));
        if (first != null) Readable(colored);
        Assert.Null(CoverColor.Pick(Jpeg((_, _) => { int v = random.Next(256); return (v, v, v); })));
    }

    [Fact]
    public void InvalidBytesHaveNoAccent()
    {
        var jpeg = Solid(255, 0, 0);
        Assert.Null(CoverColor.Pick(null!));
        Assert.Null(CoverColor.Pick([]));
        Assert.Null(CoverColor.Pick([0xFF]));
        Assert.Null(CoverColor.Pick([0xFF, 0xD8, 0xFF, 0xD9]));
        Assert.Null(CoverColor.Pick(jpeg[..40]));
        Assert.Null(CoverColor.Pick("<html>not a picture</html>"u8.ToArray()));
        for (int length = 0; length < jpeg.Length; length += 7) CoverColor.Pick(jpeg[..length]);
    }

    [Theory]
    [InlineData(1, 0.2)]
    [InlineData(1, 0.4)]
    [InlineData(1, 0.7)]
    [InlineData(1, 1)]
    [InlineData(0.6, 0.3)]
    [InlineData(0.4, 0.6)]
    [InlineData(0.4, 1)]
    public void EveryHueIsReadableOnDarkThemes(double saturation, double value)
    {
        for (int hue = 0; hue < 360; hue += 5)
        {
            var (r, g, b) = Hsv(hue, saturation, value);
            AssertHue(hue, Readable(Solid(r, g, b)), 12);
        }
    }

    [Fact]
    public async Task WorksOnBackgroundThreads()
    {
        var jpeg = Solid(0, 0, 255);
        var expected = CoverColor.Pick(jpeg);
        Assert.NotNull(expected);
        Assert.All(await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(() => CoverColor.Pick(jpeg)))), c => Assert.Equal(expected, c));
    }
}
