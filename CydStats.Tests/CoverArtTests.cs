using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace CydStats.Tests;

public class CoverArtTests
{
    static CoverArt Cover(int width, int height, Func<double, double, (double R, double G, double B)> color, string tone = "natural")
    {
        var bytes = new byte[width * height * 3];
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                var (r, g, b) = color((x + 0.5) / width, (y + 0.5) / height);
                (bytes[(y * width + x) * 3], bytes[(y * width + x) * 3 + 1], bytes[(y * width + x) * 3 + 2]) = ((byte)r, (byte)g, (byte)b);
            }
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(BitmapSource.Create(width, height, 96, 96, PixelFormats.Rgb24, null, bytes, width * 3)));
        using var stream = new MemoryStream();
        png.Save(stream);
        stream.Position = 0;
        return CoverArt.Create(stream, tone);
    }

    static (double R, double G, double B) Mean(byte[] pixels, int left, int top, int width, int height)
    {
        double r = 0, g = 0, b = 0;
        for (int y = top; y < top + height; y++)
            for (int x = left; x < left + width; x++)
            {
                int p = MemoryMarshal.Cast<byte, ushort>(pixels)[y * CoverArt.Side + x];
                (r, g, b) = (r + (p >> 11) * 255 / 31d, g + (p >> 5 & 63) * 255 / 63d, b + (p & 31) * 255 / 31d);
            }
        return (r / (width * height), g / (width * height), b / (width * height));
    }

    [Theory]
    [InlineData(320, 180)]
    [InlineData(64, 64)]
    [InlineData(300, 640)]
    [InlineData(2400, 1200)]
    public void EveryShapeBecomesASquareOfTheRightSize(int width, int height)
    {
        var cover = Cover(width, height, (_, _) => (200, 100, 50));
        Assert.Equal(CoverArt.PixelBytes, cover.Pixels.Length);
        Assert.InRange(cover.Jpeg.Length, 2, CoverArt.MaxJpegBytes);
        var image = new JpegBitmapDecoder(new MemoryStream(cover.Jpeg), BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames[0];
        Assert.Equal((112, 112), (image.PixelWidth, image.PixelHeight));
        var (r, g, b) = Mean(cover.Pixels, 0, 0, 112, 112);
        Assert.InRange(r, 199, 201);
        Assert.InRange(g, 99, 101);
        Assert.InRange(b, 49, 51);
    }

    [Fact]
    public void ShadesBetweenTheDisplayColoursSurvive()
    {
        // 24 shades across the cover. The display alone has 3 or 4 of red and blue in that range.
        var pixels = Cover(448, 448, (x, _) => (100 + x * 24, 100 + x * 24, 100 + x * 24)).Pixels;
        for (int column = 0; column < 14; column++)
        {
            var (r, g, b) = Mean(pixels, column * 8, 8, 8, 96);
            double expected = 100 + (column * 8 + 4) / 112d * 24 - 0.5;
            Assert.All([r, g, b], value => Assert.InRange(value, expected - 1.2, expected + 1.2));
        }
    }

    [Fact]
    public void PlainBlackAndWhiteStayPlainInEveryTone()
    {
        foreach (var tone in CoverArt.Tones.Keys)
        {
            Assert.All(Cover(200, 200, (_, _) => (0, 0, 0), tone).Pixels, x => Assert.Equal(0, x));
            Assert.All(Cover(200, 200, (_, _) => (255, 255, 255), tone).Pixels, x => Assert.Equal(255, x));
        }
    }

    [Fact]
    public void DeeperTonesDarkenTheMiddle()
    {
        double[] middle = [.. CoverArt.Tones.Keys.Select(tone => Mean(Cover(200, 200, (_, _) => (140, 140, 140), tone).Pixels, 0, 0, 112, 112).G)];
        Assert.InRange(middle[0], 139, 141);
        Assert.InRange(middle[1], 115, 118);
        Assert.InRange(middle[2], 96, 99);
    }

    [Fact]
    public void NoisyCoversStayUnderTheJpegLimit()
    {
        var random = new Random(1);
        Assert.InRange(Cover(112, 112, (_, _) => (random.Next(256), random.Next(256), random.Next(256))).Jpeg.Length, 2, CoverArt.MaxJpegBytes);
    }
}
