using System.Text.RegularExpressions;
using LogLens.Models;

namespace LogLens.Services.Readers;

public class PlainTextFallbackReader : ILogFormatReader
{
    public string FormatName => "Plain text (fallback)";

    private static readonly Regex LevelGuess = new(
        @"\b(ERROR|FATAL|CRITICAL|EXCEPTION|WARN|WARNING|INFO|DEBUG|TRACE)\b",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex TimestampGuess = new(
        @"\d{4}[-/]\d{2}[-/]\d{2}[T ]\d{2}:\d{2}:\d{2}",
        RegexOptions.Compiled);

    // Always matches — this is the fallback
    public float DetectConfidence(IReadOnlyList<string> sampleLines) => 0.01f;

    public IEnumerable<LogEntry> ReadEntries(IReadOnlyList<string> bufferedLines, StreamReader remaining)
    {
        foreach (var line in EnumerateLines(bufferedLines, remaining))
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
