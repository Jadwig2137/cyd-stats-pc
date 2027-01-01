using System.Text;
using System.Text.Json;

namespace CydStats.Tests;

public class WordTimesTests
{
    // A line of a made-up Lyricsfile. Every word is "text|start" and keeps its trailing space.
    static string Line(string text, int start, int? end, params string[] words)
    {
        var yaml = new StringBuilder($"- text: {JsonSerializer.Serialize(text)}\n  start_ms: {start}\n");
        if (end != null) yaml.Append($"  end_ms: {end}\n");
        if (words.Length > 0) yaml.Append("  words:\n");
        foreach (var word in words)
        {
            var parts = word.Split('|');
            yaml.Append($"  - text: {JsonSerializer.Serialize(parts[0])}\n    start_ms: {parts[1]}\n    end_ms: {parts[1]}\n");
        }
        return yaml.ToString();
    }
    static string File(params string[] lines) =>
        "version: \"1.0\"\nmetadata:\n  title: Made up\n  tags: [a, {b: c}]\nlines:\n" + string.Concat(lines);

    const string Boats = "[00:10.00]Paper boats go home";
    static string BoatsFile => File(Line("Paper boats go home", 10000, 11500, "Paper |10000", "boats |10320", "go |10610", "home|11000"));

    [Fact]
    public void Words_are_character_and_hundredths() =>
        Assert.Equal([new LyricLine(10, "Paper boats go home", Words: "0:0,6:32,12:61,15:100")], Lrc.Parse(Boats, BoatsFile));

    [Fact]
    public void Plain_and_quoted_strings_are_read_alike() => Assert.Equal("0:0,4:50,8:100",
        Assert.Single(Lrc.Parse("[00:01.00]one two six", "version: '1.0'\nlines:\n- text: one two six\n  start_ms: 1000\n  words:\n"
            + "  - {text: 'one ', start_ms: 1000}\n  - {text: 'two ', start_ms: 1500}\n  - {text: six, start_ms: 2000, end_ms: null}\n")).Words);

    [Fact]
    public void Segments_of_one_word_stay_together() => Assert.Equal("0:0,3:20,8:50,13:90", Assert.Single(Lrc.Parse(
        "[00:05.00]Lantern glow now",
        File(Line("Lantern glow now", 5000, null, "Lan|5000", "tern |5200", "glow |5500", "now|5900")))).Words);

    [Fact]
    public void A_word_that_shows_as_nothing_is_skipped_and_early_starts_count_as_the_line() => Assert.Equal("0:0,4:0,8:30",
        Assert.Single(Lrc.Parse("[00:05.00]one two six",
            File(Line("♪ one two six", 5000, null, "♪ |4900", "one |4950", "two |5000", "six|5300")))).Words);

    [Theory]
    [InlineData("Paper boats come home", "Paper |10000", "boats |10320", "go |10610", "home|11000")] // Another word.
    [InlineData("Paper boats go home", "Paper |10000", "boats |10320", "go |10610", "house|11000")]
    [InlineData("Paper boats go home", "Paper |10000", "boats |10320", "home|11000")] // One is missing.
    [InlineData("Paper boats go home", "Paper |10000", "boats |10320", "go |10610")] // Text is left over.
    [InlineData("Paper boats go home", "Paper |10000", "boats |10700", "go |10610", "home|11000")] // Going back.
    [InlineData("Paper boats go home", "Paper |10000", "boats |10320", "go |10610", "home|700000")] // Too late for the display.
    public void Text_that_does_not_match_gets_no_words(string yaml, params string[] words)
    {
        var line = Assert.Single(Lrc.Parse(Boats, File(Line(yaml, 10000, null, words))));
        Assert.Equal(new LyricLine(10, "Paper boats go home"), line);
    }

    [Fact]
    public void A_line_cut_for_the_display_gets_no_words()
    {
        var text = new string('a', 100) + " " + new string('b', 100) + " end";
        var line = Assert.Single(Lrc.Parse("[00:01.00]" + text,
            File(Line(text, 1000, null, new string('a', 100) + " |1000", new string('b', 100) + " |2000", "end|3000"))));
        Assert.Equal(180, line.Text.Length);
        Assert.Null(line.Words);
    }

    [Fact]
    public void A_line_at_another_time_gets_no_words()
    {
        var yaml = File(Line("one two six", 2001, null, "one |2001", "two |2500", "six|3000"));
        Assert.Null(Assert.Single(Lrc.Parse("[00:01.00]one two six", yaml)).Words);
        Assert.Equal("0:99,4:149,8:199", Assert.Single(Lrc.Parse("[00:01.01]one two six", yaml)).Words);
    }

    // The two texts of one real entry were up to half a second apart, in both directions.
    [Fact]
    public void A_repeated_line_takes_the_words_of_the_nearest_one() => Assert.Equal(["0:30,3:60,6:90", "0:0,3:30,6:60"],
        Lrc.Parse("[00:01.00]la la la\n[00:02.20]la la la", File(
            Line("la la la", 1300, null, "la |1300", "la |1600", "la|1900"),
            Line("la la la", 2000, null, "la |2000", "la |2500", "la|2800"))).Select(x => x.Words));

    [Fact]
    public void A_next_line_that_starts_early_keeps_the_break() => Assert.Equal([10, 13, 30],
        Lrc.Parse("[00:10.00]one two six\n[00:30.00]home again now", File(
            Line("one two six", 10000, 13000, "one |10000", "two |11000", "six|12000"),
            Line("home again now", 29600, 32000, "home |29600", "again |30500", "now|31000"))).Select(x => x.T));

    [Fact]
    public void Two_words_are_too_few() => Assert.Null(Assert.Single(Lrc.Parse("[00:01.00]one two",
        File(Line("one two", 1000, null, "one |1000", "two|1500")))).Words);

    [Theory]
    [InlineData(32, true)]
    [InlineData(33, false)]
    public void Thirty_three_words_are_too_many(int count, bool timed)
    {
        var text = string.Join(' ', Enumerable.Repeat("la", count));
        var words = Enumerable.Range(0, count).Select(i => (i < count - 1 ? "la " : "la") + "|" + (1000 + 100 * i)).ToArray();
        Assert.Equal(timed, Assert.Single(Lrc.Parse("[00:01.00]" + text, File(Line(text, 1000, null, words)))).Words != null);
    }

    [Fact]
    public void Japanese_lines_get_no_words()
    {
        var line = Assert.Single(Lrc.Parse("[00:01.00]そら うみ かぜ",
            File(Line("そら うみ かぜ", 1000, null, "そら |1000", "うみ |1500", "かぜ|2000"))));
        Assert.NotNull(line.Original);
        Assert.Null(line.Words);
    }

    static string Pause(int? end, int next, bool words = true) => File(
        Line("one two six", 10000, end, words ? ["one |10000", "two |10100", "six|10200"] : []),
        Line("seven", next, next + 500));

    [Theory]
    [InlineData(12000, 17000, true)]
    [InlineData(12000, 16990, false)]
    [InlineData(12010, 17000, false)]
    [InlineData(10700, 17000, true)]
    public void A_long_pause_after_a_line_becomes_a_break(int end, int next, bool expected)
    {
        var lines = Lrc.Parse($"[00:10.00]one two six\n[00:{next / 1000d:00.00}]seven".Replace(',', '.'), Pause(end, next));
        (double, string)[] pause = expected ? [(end / 1000d, "")] : [];
        Assert.Equal([(10, "one two six"), .. pause, (next / 1000d, "seven")], lines.Select(l => (l.T, l.Text)));
    }

    // The end of the line says 10.2 s, but its last word only starts at 14 s.
    [Theory]
    [InlineData(19490, false)]
    [InlineData(19500, true)]
    public void A_break_never_starts_before_the_last_word_is_sung(int next, bool expected)
    {
        var file = File(Line("one two six", 10000, 10200, "one |10000", "two |12000", "six|14000"), Line("seven", next, next + 500));
        var lines = Lrc.Parse($"[00:10.00]one two six\n[00:19.{next % 1000 / 10:00}]seven", file);
        (double, string)[] pause = expected ? [(14.5, "")] : [];
        Assert.Equal([(10, "one two six"), .. pause, (next / 1000d, "seven")], lines.Select(l => (l.T, l.Text)));
    }

    [Theory]
    [InlineData(10490, false)] // An end this close to the start is not believable.
    [InlineData(10500, true)]
    public void A_line_that_ends_at_once_makes_no_break(int end, bool expected)
    {
        var file = File(Line("one", 10000, end), Line("seven up again", 30000, null, "seven |30000", "up |30100", "again|30200"));
        Assert.Equal(expected ? 3 : 2, Lrc.Parse("[00:10.00]one\n[00:30.00]seven up again", file).Count);
    }

    [Theory]
    [InlineData("10")]
    [InlineData("-10")]
    public void With_an_offset_there_are_no_words_and_no_breaks(string offset)
    {
        var lines = Lrc.Parse($"[offset:{offset}]\n[00:10.00]one two six\n[00:30.00]seven", Pause(12000, 30000));
        Assert.Equal(2, lines.Count);
        Assert.All(lines, x => Assert.Null(x.Words));
        Assert.Equal(3, Lrc.Parse("[offset:0]\n[00:10.00]one two six\n[00:30.00]seven", Pause(12000, 30000)).Count);
    }

    [Theory]
    [InlineData("version: \"1.0\"\nx: ", "[", "")]
    [InlineData("", "[", "")]
    [InlineData("version: \"1.0\"\nlines: ", "[", "")]
    [InlineData("version: \"1.0\"\nx: ", "{", "")]
    [InlineData("", "{a: ", "")]
    [InlineData("version: \"1.0\"\nx:\n", "- ", "")]
    [InlineData("", "- ", "")]
    [InlineData("", "? ", "")]
    public async Task Deep_nesting_is_given_up_quickly(string start, string nest, string end)
    {
        var yaml = start + string.Concat(Enumerable.Repeat(nest, 1_000_000 / nest.Length)) + end;
        var time = System.Diagnostics.Stopwatch.StartNew();
        Assert.False(await Task.Run(() => WordTimes.HasWords(yaml)).WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.True(time.Elapsed < TimeSpan.FromSeconds(1.5), time.Elapsed.ToString());
    }

    // Eight deep is read, nine is not.
    [Theory]
    [InlineData(6, true)]
    [InlineData(7, false)]
    public void Unknown_keys_may_nest_a_little(int brackets, bool read)
    {
        var nested = new string('[', brackets) + "a" + new string(']', brackets);
        Assert.Equal(read, Assert.Single(Lrc.Parse(Boats, BoatsFile.Replace("tags: [a, {b: c}]", "tags: " + nested))).Words != null);
    }

    [Fact]
    public void A_line_without_an_end_makes_no_break() =>
        Assert.Equal(2, Lrc.Parse("[00:10.00]one two six\n[00:30.00]seven", Pause(null, 30000)).Count);

    [Fact]
    public void A_voice_that_still_sings_delays_the_break()
    {
        var file = File(Line("one two six", 10000, 18000, "one |10000", "two |10500", "six|11000"),
            Line("eight", 11000, 12000), Line("seven", 30000, 31000));
        Assert.Equal([10, 11, 18, 30], Lrc.Parse("[00:10.00]one two six\n[00:11.00]eight\n[00:30.00]seven", file).Select(l => l.T));
    }

    [Fact]
    public void A_file_without_words_adds_no_break() =>
        Assert.Equal(2, Lrc.Parse("[00:10.00]one two six\n[00:30.00]seven", Pause(12000, 30000, words: false)).Count);

    [Fact]
    public void A_marked_break_is_not_doubled() => Assert.Equal([10, 14, 30],
        Lrc.Parse("[00:10.00]one two six\n[00:14.00]\n[00:30.00]seven", Pause(12000, 30000)).Select(l => l.T));

    [Theory]
    [InlineData("")]
    [InlineData("version: \"2.0\"\nlines: []")]
    [InlineData("lines: [")]
    [InlineData("\t: :")]
    [InlineData("- a list")]
    [InlineData("version: \"1.0\"\nlines: text")]
    [InlineData("version: \"1.0\"\nlines:\n- &a {text: x, start_ms: 1}\n- *a")]
    [InlineData("alias")]
    [InlineData("word start")]
    [InlineData("line start")]
    [InlineData("second")]
    [InlineData("many words")]
    [InlineData("many lines")]
    [InlineData("large")]
    public void Damaged_or_unknown_files_change_nothing(string kind)
    {
        var yaml = kind switch
        {
            "alias" => BoatsFile.Replace("title: Made up", "title: &t Made up\n  again: *t"),
            "word start" => BoatsFile.Replace("start_ms: 10320", "start_ms: soon"),
            "line start" => BoatsFile.Replace("\n  start_ms: 10000", "\n  start_ms: [1]"),
            "second" => BoatsFile + "---\nversion: \"1.0\"\n",
            "many words" => BoatsFile + Line("x", 20000, null, [.. Enumerable.Repeat("x|20000", 201)]),
            "many lines" => BoatsFile + string.Concat(Enumerable.Repeat(Line("x", 20000, null), 1000)),
            "large" => BoatsFile + "# " + new string('x', 1 << 20),
            _ => kind
        };
        Assert.Equal([new LyricLine(10, "Paper boats go home")], Lrc.Parse(Boats, yaml));
    }

    [Fact]
    public void Words_are_sent_only_when_present()
    {
        var sent = JsonSerializer.SerializeToNode(new LyricLine[] { new(1, "a b c", "d", "0:0,2:1,4:2"), new(2, "e") }, Wire.Json)!.AsArray();
        Assert.Equal(["t", "text", "words", "id"], sent[0]!.AsObject().Select(x => x.Key));
        Assert.Equal("0:0,2:1,4:2", (string?)sent[0]!["words"]);
        Assert.Equal(["t", "text"], sent[1]!.AsObject().Select(x => x.Key));
    }
}
