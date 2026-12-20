using System.Text.RegularExpressions;
using LogLens.Models;

namespace LogLens.Services.Readers;

public class TimeOnlyTextReader : ILogFormatReader
{
    public string FormatName => "Time-only text (Serilog console)";

    // [10:00:01 INF] Message
    private static readonly Regex TimeOnlyPattern = new(
        @"^\[(?<ts>\d{2}:\d{2}:\d{2})\s+(?<level>[A-Z]{3})\]\s*(?<msg>.+)",
        RegexOptions.Compiled);

    // ISO T dates: 2024-01-15T10:30:45 or with offset
    private static readonly Regex IsoTPattern = new(
        @"^(?<ts>\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}(?:[\.,]\d+)?(?:[+-]\d{2}:?\d{2}|Z)?)\s+\[?(?<level>TRACE|DEBUG|INFO|WARN|WARNING|ERROR|FATAL|CRITICAL|ERR|WRN|INF|DBG|FTL|TRC|VRB)\]?\s*(?<msg>.+)",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    // Day-first dates: 15/01/2024 10:30:45
    private static readonly Regex DayFirstPattern = new(
        @"^(?<ts>\d{2}[/\.]\d{2}[/\.]\d{4}\s+\d{2}:\d{2}:\d{2}(?:[\.,]\d+)?)\s+\[?(?<level>TRACE|DEBUG|INFO|WARN|WARNING|ERROR|FATAL|CRITICAL|ERR|WRN|INF|DBG|FTL|TRC|VRB)\]?\s*(?<msg>.+)",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex[] Patterns = [TimeOnlyPattern, IsoTPattern, DayFirstPattern];

    private static readonly string[] DayFirstFormats =
        new[] { "/", ".", "-" }.SelectMany(sep => new[] { "", ".f", ".ff", ".fff", ".ffff", ".fffff", ".ffffff", ".fffffff" }
            .Select(frac => $"dd'{sep}'MM'{sep}'yyyy HH:mm:ss{frac}")).ToArray();

    private const int MaxContinuationLines = 500;

    private static readonly Regex ExceptionHeader = new(
        @"^[\w.`+]*(?:Exception|Error)(?:\s*\(0x[0-9A-Fa-f]+\))?:", RegexOptions.Compiled);

    public float DetectConfidence(IReadOnlyList<string> sampleLines)
    {
        int matched = 0, total = 0;
        foreach (var line in sampleLines)
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            total++;
            foreach (var p in Patterns)
                if (p.IsMatch(line)) { matched++; break; }
            if (total >= 20) break;
        }
        if (total == 0) return 0f;
        return 0.7f * matched / total;
    }

    public IEnumerable<LogEntry> ReadEntries(IReadOnlyList<string> bufferedLines, StreamReader remaining) =>
        ReadLines(EnumerateLines(bufferedLines, remaining));

    public IEnumerable<LogEntry> ReadLines(IEnumerable<string> lines)
    {
        LogEntry? current = null;
        int continuationCount = 0;

        foreach (var line in lines)
        {
            if (string.IsNullOrWhiteSpace(line)) continue;

            LogEntry? entry = null;
            foreach (var p in Patterns)
            {
                var m = p.Match(line);
                if (!m.Success) continue;

                var tsStr = m.Groups["ts"].Value;
                DateTime ts = default;
                // Day-first dates are read with fixed patterns: the computer's own date order must not decide
                if (p == DayFirstPattern)
                {
                    if (DateTime.TryParseExact(tsStr.Replace(',', '.'), DayFirstFormats, System.Globalization.CultureInfo.InvariantCulture,
                            System.Globalization.DateTimeStyles.None, out var dayFirst))
                        ts = dayFirst;
                }
                else if (DateTimeOffset.TryParse(tsStr, out var dto))
                    ts = dto.LocalDateTime;
                else if (TimeSpan.TryParse(tsStr, out var timeOnly))
                    ts = DateTime.Today.Add(timeOnly);

                var level = ClassicTextReader.NormalizeLevel(m.Groups["level"].Value);
                var message = m.Groups["msg"].Success ? m.Groups["msg"].Value.Trim() : "(empty)";
                if (string.IsNullOrEmpty(message)) message = "(empty)";

                entry = new LogEntry
                {
                    Timestamp = ts,
                    Level = level,
                    Message = message.Length > 2000 ? message[..2000] : message,
                    RawLine = line.Length > 500 ? line[..500] : line
                };
                break;
            }

            if (entry != null)
            {
                if (current != null) yield return current;
                current = entry;
                continuationCount = 0;
            }
            else if (current != null && continuationCount < MaxContinuationLines)
            {
                continuationCount++;
                var trimmed = line.TrimStart();
                var isFrame = trimmed.StartsWith("at ") || trimmed.StartsWith("---");
                var isHeader = !isFrame && ExceptionHeader.IsMatch(trimmed);

                if (isFrame || isHeader)
                    current.StackTrace = string.IsNullOrEmpty(current.StackTrace)
                        ? line : current.StackTrace + "\n" + line;

                if (!isFrame && current.Message.Length < 2000)
                {
                    var extra = trimmed.Length > 500 ? trimmed[..500] : trimmed;
                    current.Message += " " + extra;
                }
            }
        }

        if (current != null) yield return current;
    }

    private static IEnumerable<string> EnumerateLines(IReadOnlyList<string> buffered, StreamReader remaining)
    {
        foreach (var line in buffered) yield return line;
        string? rawLine;
        while ((rawLine = remaining.ReadLine()) != null)
            yield return rawLine.TrimEnd('\r');
    }
}
