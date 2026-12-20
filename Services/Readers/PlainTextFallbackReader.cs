using System.Text.RegularExpressions;
using LogLens.Models;

namespace LogLens.Services.Readers;

public class PlainTextFallbackReader : ILogFormatReader
{
    public string FormatName => "Plain text (fallback)";

    // Paragraphs only when LogLens falls back by itself; a user who picks plain text gets one entry per line
    private readonly bool _allowParagraphs;

    public PlainTextFallbackReader(bool allowParagraphs = false) => _allowParagraphs = allowParagraphs;

    private static readonly Regex LevelGuess = new(
        @"\b(ERROR|FATAL|CRITICAL|EXCEPTION|WARN|WARNING|INFO|DEBUG|TRACE)\b",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex TimestampGuess = new(
        @"\d{4}[-/]\d{2}[-/]\d{2}[T ]\d{2}:\d{2}:\d{2}",
        RegexOptions.Compiled);

    // Always matches — this is the fallback
    public float DetectConfidence(IReadOnlyList<string> sampleLines) => 0.01f;

    public IEnumerable<LogEntry> ReadEntries(IReadOnlyList<string> bufferedLines, StreamReader remaining) =>
        ReadLines(EnumerateLines(bufferedLines, remaining));

    // Lines looked at to decide between one entry per line and one entry per paragraph
    private const int DecideLines = 300;

    public IEnumerable<LogEntry> ReadLines(IEnumerable<string> lines)
    {
        var e = lines.GetEnumerator();
        var head = new List<string>();
        while (head.Count < DecideLines && e.MoveNext()) head.Add(e.Current);

        IEnumerable<string> All()
        {
            try
            {
                foreach (var l in head) yield return l;
                while (e.MoveNext()) yield return e.Current;
            }
            finally
            {
                e.Dispose();
            }
        }

        return _allowParagraphs && UseParagraphs(head) ? ReadParagraphs(All()) : ReadEachLine(All());
    }

    // Free text written in blocks separated by blank lines: most blocks have several lines
    private static bool UseParagraphs(List<string> head)
    {
        int paragraphs = 0, multiLine = 0, blanks = 0, size = 0;
        foreach (var l in head)
        {
            if (string.IsNullOrWhiteSpace(l))
            {
                blanks++;
                if (size > 0) { paragraphs++; if (size > 1) multiLine++; }
                size = 0;
            }
            else size++;
        }
        if (size > 0) { paragraphs++; if (size > 1) multiLine++; }
        return blanks >= 2 && paragraphs >= 2 && multiLine >= paragraphs * 0.5;
    }

    private static IEnumerable<LogEntry> ReadParagraphs(IEnumerable<string> lines)
    {
        var block = new List<string>();
        foreach (var line in lines)
        {
            if (!string.IsNullOrWhiteSpace(line)) { block.Add(line); continue; }
            if (block.Count > 0) yield return FromParagraph(block);
            block = new List<string>();
        }
        if (block.Count > 0) yield return FromParagraph(block);
    }

    private static LogEntry FromParagraph(List<string> block)
    {
        var text = string.Join("\n", block);
        DateTime ts = default;
        foreach (var l in block)
        {
            var m = Learning.TimestampFinder.Find(l, DateTime.Today);
            if (m != null) { ts = m.Value; break; }
        }
        var first = block[0];
        return new LogEntry
        {
            Timestamp = ts,
            Level = Learning.LevelVocabulary.GuessFromText(text),
            Message = text.Length > 2000 ? text[..2000] : text,
            RawLine = first.Length > 500 ? first[..500] : first
        };
    }

    private static IEnumerable<LogEntry> ReadEachLine(IEnumerable<string> lines)
    {
        foreach (var line in lines)
        {
            if (string.IsNullOrWhiteSpace(line)) continue;

            string level = "INFO";
            var lvlMatch = LevelGuess.Match(line);
            if (lvlMatch.Success)
                level = ClassicTextReader.NormalizeLevel(lvlMatch.Value);

            DateTime ts = default;
            var tsMatch = TimestampGuess.Match(line);
            if (tsMatch.Success)
                DateTime.TryParse(tsMatch.Value, out ts);

            var message = line.Length > 2000 ? line[..2000] : line;

            yield return new LogEntry
            {
                Timestamp = ts,
                Level = level,
                Message = message,
                RawLine = line.Length > 500 ? line[..500] : line
            };
        }
    }

    private static IEnumerable<string> EnumerateLines(IReadOnlyList<string> buffered, StreamReader remaining)
    {
        foreach (var l in buffered) yield return l;
        string? rawLine;
        while ((rawLine = remaining.ReadLine()) != null)
            yield return rawLine.TrimEnd('\r');
    }
}
