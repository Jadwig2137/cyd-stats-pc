using System.Globalization;
using System.Runtime.CompilerServices;
using YamlDotNet.Core;
using YamlDotNet.Core.Events;

namespace CydStats;

// LRCLIB's Lyricsfile is YAML with the start of each word and the end of each line, which LRC lacks.
public static class WordTimes
{
    const int MaxBytes = 1 << 20, MaxLines = 1000, MaxLineWords = 200;
    // What the display takes: its limits per line, a break worth showing and the range of a word's time.
    const int MinWords = 3, MaxWords = 32, MinBreak = 5000, MinSung = 500, MaxAfter = 65535;
    // The two texts of one entry often have line times up to half a second apart.
    const long MaxApart = 1000, MaxTime = 1_000_000_000;
    // A real file goes five deep. The parser slows down with the square of the depth.
    const int MaxDepth = 8;

    internal record Word(string Text, long? Start);
    internal record Sung(string? Text, long? Start, long? End, IReadOnlyList<Word> Words);
    record Parsed(IReadOnlyList<Sung>? Lines);
    // The same file is read for its lines and again to see whether it has words.
    static readonly ConditionalWeakTable<string, Parsed> parsed = [];

    public static bool HasWords(string? lyricsfile) => Read(lyricsfile)?.Any(x => x.Words.Count > 0) == true;

    // Adds word times and unmarked breaks. show turns raw text into display text, as for the lines themselves.
    public static IReadOnlyList<LyricLine> Add(IReadOnlyList<LyricLine> lines, string? lyricsfile, Func<string, string> show) =>
        Add(lines, Read(lyricsfile), show);

    internal static IReadOnlyList<LyricLine> Add(IReadOnlyList<LyricLine> lines, IReadOnlyList<Sung>? file, Func<string, string> show)
    {
        // Without words, the end of a line is just the start of the next one.
        if (file == null || !file.Any(x => x.Words.Count > 0)) return lines;
        var result = new List<LyricLine>();
        for (int i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            long at = Milliseconds(line.T);
            var sung = line.Text.Length == 0 ? null : file.Where(x => x.Start is { } start
                && Math.Abs(start - at) <= MaxApart && x.Text != null && show(x.Text) == line.Text).MinBy(x => Math.Abs(x.Start!.Value - at));
            result.Add(sung == null || line.Original != null ? line : line with { Words = Times(sung, line.Text, at, show) });
            if (sung?.End == null || i + 1 == lines.Count || lines[i + 1].Text.Length == 0) continue;
            long next = Milliseconds(lines[i + 1].T);
            // Another voice may still be singing.
            long end = Math.Max(End(sung), file.Where(x => x.Start < next - MaxApart).Select(End).DefaultIfEmpty().Max());
            if (next - end >= MinBreak && end - at >= MinSung) result.Add(new(end / 1000d, ""));
        }
        return result;
    }

    // Some files end a line before its last word is sung.
    static long End(Sung line) => Math.Max(line.End ?? 0, line.Words.Max(x => x.Start) + MinSung ?? 0);

    static long Milliseconds(double seconds) => (long)Math.Round(seconds * 1000);

    // Null unless the words are exactly the text of the line, in order.
    static string? Times(Sung sung, string text, long line, Func<string, string> show)
    {
        var found = new List<string>();
        int at = 0;
        long last = 0;
        foreach (var word in sung.Words)
        {
            var shown = show(word.Text);
            if (shown.Length == 0) continue;
            while (at < text.Length && text[at] == ' ') at++;
            if (word.Start is not { } start || start < last || found.Count == MaxWords
                || !text.AsSpan(at).StartsWith(shown, StringComparison.Ordinal)) return null;
            var after = Math.Max(0, (long)Math.Round((start - line) / 10d, MidpointRounding.AwayFromZero));
            if (after > MaxAfter) return null;
            // The display font has no characters beyond the first Unicode plane, so this index counts characters.
            found.Add(string.Create(CultureInfo.InvariantCulture, $"{at}:{after}"));
            at += shown.Length;
            last = start;
        }
        return found.Count >= MinWords && text.AsSpan(at).Trim().Length == 0 ? string.Join(',', found) : null;
    }

    // Null for anything but a well-formed version 1.0 file of a sensible size. Unknown keys are skipped.
    // The events are read one by one, so aliases cannot blow a small file up.
    static IReadOnlyList<Sung>? Read(string? yaml) =>
        yaml == null ? null : parsed.GetValue(yaml, x => new(Load(x))).Lines;

    static List<Sung>? Load(string yaml)
    {
        if (string.IsNullOrWhiteSpace(yaml) || Encoding.UTF8.GetByteCount(yaml) > MaxBytes) return null;
        try
        {
            var parser = new Parser(new StringReader(yaml));
            int nesting = 0;
            ParsingEvent Next()
            {
                if (!parser.MoveNext() || parser.Current is not { } next || next is AnchorAlias) throw new FormatException();
                // Only collections count, not the start of the stream and of the document.
                if (next is MappingStart or MappingEnd or SequenceStart or SequenceEnd) nesting += next.NestingIncrease;
                return nesting <= MaxDepth ? next : throw new FormatException();
            }
            T Expect<T>() where T : ParsingEvent => Next() as T ?? throw new FormatException();
            void Skip(ParsingEvent first)
            {
                for (int depth = first.NestingIncrease; depth > 0;) depth += Next().NestingIncrease;
            }
            void Mapping(Action<string, ParsingEvent> entry)
            {
                while (Next() is var key && key is not MappingEnd) entry((key as Scalar)?.Value ?? throw new FormatException(), Next());
            }
            void Sequence(ParsingEvent start, int limit, Action item)
            {
                if (Missing(start)) return;
                if (start is not SequenceStart) throw new FormatException();
                for (int count = 0; Next() is var next && next is not SequenceEnd; count++)
                {
                    if (next is not MappingStart || count == limit) throw new FormatException();
                    item();
                }
            }
            static bool Missing(ParsingEvent value) => value is Scalar { Style: ScalarStyle.Plain, Value: "" or "~" or "null" };
            static string Text(ParsingEvent value) => (value as Scalar)?.Value ?? throw new FormatException();
            static long? Time(ParsingEvent value) => Missing(value) ? null
                : long.Parse(Text(value), NumberStyles.None, CultureInfo.InvariantCulture) is var time && time <= MaxTime
                    ? time : throw new FormatException();

            var lines = new List<Sung>();
            var version = "";
            Expect<StreamStart>();
            Expect<DocumentStart>();
            Expect<MappingStart>();
            Mapping((key, value) =>
            {
                if (key == "version") version = Text(value);
                else if (key != "lines") Skip(value);
                else Sequence(value, MaxLines, () =>
                {
                    string? text = null;
                    long? start = null, end = null;
                    var words = new List<Word>();
                    Mapping((key, value) =>
                    {
                        if (key == "text") text = Text(value);
                        else if (key == "start_ms") start = Time(value);
                        else if (key == "end_ms") end = Time(value);
                        else if (key != "words") Skip(value);
                        else Sequence(value, MaxLineWords, () =>
                        {
                            var word = "";
                            long? sung = null;
                            Mapping((key, value) =>
                            {
                                if (key == "text") word = Text(value);
                                else if (key == "start_ms") sung = Time(value);
                                else Skip(value);
                            });
                            words.Add(new(word, sung));
                        });
                    });
                    lines.Add(new(text, start, end, words));
                });
            });
            Expect<DocumentEnd>();
            Expect<StreamEnd>();
            return version == "1.0" ? lines : null;
        }
        // Lyrics that work without word times must not get lost to a file that does not parse.
        catch (Exception) { return null; }
    }
}
