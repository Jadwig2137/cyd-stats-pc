using System.Buffers.Binary;
using System.Text;

namespace CydStats.Tests;

public class LyricArtTests
{
    internal static readonly PictureOrder BigType = new(1, 296, 28, 52, 16, false, []);
    static readonly PictureOrder gauges = new(2, 284, 28, 50, 15, true, []);

    [Fact]
    public void ReadsAnOrder()
    {
        var order = PictureOrder.Read("""
            {"ok":true,"plugin_sync":true,"lyric_pictures":{"set":2,"width":284,"size":28,"height":50,"small":15,"center":true,"need":[[3735928559,0],[305419896,1]]}}
            """u8.ToArray())!;
        Assert.Equal(gauges, order with { Need = gauges.Need });
        Assert.Equal([(3735928559u, 0), (305419896u, 1)], order.Need);
    }

    [Theory]
    [InlineData("")]
    [InlineData("{}")]
    [InlineData("not json")]
    [InlineData("[1]")]
    [InlineData("""{"lyric_pictures":true}""")]
    [InlineData("""{"lyric_pictures":{"set":1,"width":0,"size":28,"height":52,"small":16,"center":false,"need":[]}}""")]
    [InlineData("""{"lyric_pictures":{"set":1,"width":400,"size":28,"height":52,"small":16,"center":false,"need":[]}}""")]
    [InlineData("""{"lyric_pictures":{"set":1,"width":296,"size":28,"height":20,"small":16,"center":false,"need":[]}}""")]
    [InlineData("""{"lyric_pictures":{"set":1,"width":296,"size":28,"height":52,"small":16,"center":false,"need":[[0,0]]}}""")]
    [InlineData("""{"lyric_pictures":{"set":1,"width":296,"size":28,"height":52,"small":16,"center":false,"need":[[5,2]]}}""")]
    [InlineData("""{"lyric_pictures":{"set":1,"width":296,"size":28,"height":52,"small":16,"center":false,"need":[7]}}""")]
    [InlineData("""{"lyric_pictures":{"set":1,"width":296,"size":28,"height":52,"small":16,"center":false}}""")]
    public void IgnoresAnswersWithoutAUsableOrder(string reply) => Assert.Null(PictureOrder.Read(Encoding.UTF8.GetBytes(reply)));

    [Fact]
    public void ShortLinesStayOnOneRow()
    {
        var (rows, size) = LyricArt.Fit("夜の窓に雨が降る", BigType, 0);
        Assert.Equal(["夜の窓に雨が降る"], rows);
        Assert.Equal(28, size);
    }

    [Fact]
    public void LongLinesBreakBetweenWords()
    {
        var (rows, size) = LyricArt.Fit("誰もいない駅のホームで始発を待っている", BigType, 0);
        Assert.Equal(["誰もいない駅のホームで", "始発を待っている"], rows);
        Assert.InRange(size, 18, 24);
    }

    [Theory]
    [InlineData(' ')]
    [InlineData('\u3000')]
    public void ASpaceIsTheBestPlaceToBreak(char space)
    {
        var (rows, _) = LyricArt.Fit($"雨の夜は{space}誰もいない駅のホームで歌う", BigType, 0);
        Assert.Equal(["雨の夜は", "誰もいない駅のホームで歌う"], rows);
    }

    [Fact]
    public void ALineThatNeverFitsIsCut()
    {
        var (rows, size) = LyricArt.Fit(new string('あ', 80), BigType, 0);
        Assert.Equal(18, size);
        Assert.Equal(2, rows.Count);
        Assert.EndsWith("…", rows[1]);
        Assert.DoesNotContain("…", rows[0]);
        // No surrogate pair is torn apart, wherever the rows end.
        for (int lead = 0; lead < 3; lead++)
            foreach (int kind in new[] { 0, 1 })
            {
                var parts = LyricArt.Fit(new string('あ', lead) + string.Concat(Enumerable.Repeat("🎵", 60)), BigType, kind).Rows;
                Assert.EndsWith("…", parts[^1]);
                Assert.All(parts, x => Assert.Equal(x, Encoding.UTF8.GetString(Encoding.UTF8.GetBytes(x))));
            }
    }

    [Fact]
    public void NeighboursStayOnOneRow()
    {
        Assert.Equal(["夜の窓に雨が降る"], LyricArt.Fit("夜の窓に雨が降る", BigType, 1).Rows);
        var (rows, size) = LyricArt.Fit("忘れたはずのメロディーがまだ胸の奥で小さく鳴っている", BigType, 1);
        Assert.Equal(16, size);
        Assert.StartsWith("忘れたはずの", Assert.Single(rows));
        Assert.EndsWith("…", rows[0]);
    }

    static (int Width, int Height, int[] Shades) Check(byte[] message, uint id, PictureOrder order, int kind)
    {
        Assert.Equal(id, BinaryPrimitives.ReadUInt32LittleEndian(message));
        Assert.Equal(order.Set, message[4]);
        Assert.Equal(kind, message[5]);
        int width = BinaryPrimitives.ReadUInt16LittleEndian(message.AsSpan(6)), height = message[8], stride = (width + 3) / 4;
        Assert.InRange(width, 1, order.Width);
        Assert.Equal(9 + stride * height, message.Length);
        var shades = new int[4];
        for (int y = 0; y < height; y++)
            for (int x = 0; x < stride * 4; x++)
            {
                int shade = message[9 + y * stride + x / 4] >> (6 - x % 4 * 2) & 3;
                if (x < width) shades[shade]++;
                else Assert.Equal(0, shade);
            }
        return (width, height, shades);
    }

    [Fact]
    public void DrawsFourShades()
    {
        foreach (var order in new[] { BigType, gauges })
        {
            var one = Check(LyricArt.Draw(0xDEADBEEF, "夜の窓に雨が降る", order, 0), 0xDEADBEEF, order, 0);
            Assert.Equal(32, one.Height);
            Assert.All(one.Shades, x => Assert.True(x > 20));
            var two = Check(LyricArt.Draw(7, "忘れたはずのメロディーがまだ胸の奥で小さく鳴っている", order, 0), 7, order, 0);
            Assert.InRange(two.Height, 40, order.Height);
            var small = Check(LyricArt.Draw(7, "夜の窓に雨が降る", order, 1), 7, order, 1);
            Assert.Equal(order.Small + 2, small.Height);
            Assert.True(small.Width < one.Width);
            // The largest message still fits between two spectrum frames.
            Assert.InRange(LyricArt.Draw(7, new string('鬱', 60), order, 0).Length, 1000, 3857);
        }
    }

    [Theory]
    [InlineData("gjpqy 夜")]
    [InlineData("Åラドﾟ鬱")]
    public void NothingIsCutOffAtTopOrBottom(string text)
    {
        var message = LyricArt.Draw(1, text, BigType, 0);
        int stride = (BinaryPrimitives.ReadUInt16LittleEndian(message.AsSpan(6)) + 3) / 4, height = message[8];
        // A strong row at the very edge would mean that the letters go on outside.
        foreach (int y in new[] { 0, height - 1 })
            Assert.DoesNotContain(message.AsSpan(9 + y * stride, stride).ToArray(), x => (x & 0xC0) == 0xC0 || (x & 0x30) == 0x30 || (x & 0x0C) == 0x0C || (x & 3) == 3);
    }

    [Fact]
    public void ParserKeepsTheOriginalOfJapaneseLines()
    {
        var lines = Lrc.Parse("[00:01.00]夜の窓\n[00:02.00]Good night\n[00:03.00]Oh 雨\n[00:04.00]♪\n[00:09.00]夜の窓");
        Assert.Equal(["夜の窓", null, "Oh 雨", null, "夜の窓"], lines.Select(x => x.Original));
        Assert.Equal("yoru no mado", lines[0].Text);
        Assert.NotNull(lines[0].Id);
        Assert.NotEqual(0u, lines[0].Id);
        Assert.Null(lines[1].Id);
        Assert.Equal(lines[0].Id, lines[4].Id);
        Assert.NotEqual(lines[0].Id, lines[2].Id);
        // Without kana the song is not Japanese.
        Assert.All(Lrc.Parse("[00:01.00]Good night 雨\n[00:02.00]Good night"), x => Assert.Null(x.Original));
    }
}
