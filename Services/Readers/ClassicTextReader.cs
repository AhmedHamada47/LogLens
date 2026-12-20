using System.Text.RegularExpressions;
using LogLens.Models;

namespace LogLens.Services.Readers;

public class ClassicTextReader : ILogFormatReader
{
    public string FormatName => "Classic text";

    private static readonly Regex SerilogTz = new(
        @"^(?<ts>\d{4}-\d{2}-\d{2}\s+\d{2}:\d{2}:\d{2}(?:[\.,]\d+)?)\s+[+-]\d{2}:\d{2}\s+\[(?<level>[A-Za-z]+)\]\s+\[(?<source>[^\]]+)\](?:\s*\[[^\]]*\])*\s*(?<msg>.*)",
        RegexOptions.Compiled);

    private static readonly Regex SerilogNoTz = new(
        @"^(?<ts>\d{4}-\d{2}-\d{2}\s+\d{2}:\d{2}:\d{2}(?:[\.,]\d+)?)\s+\[(?<level>[A-Za-z]+)\]\s+(?<source>\S+)?\s*[-:]?\s*(?<msg>.+)",
        RegexOptions.Compiled);

    private static readonly Regex Standard = new(
        @"^(?<ts>\d{4}-\d{2}-\d{2}\s+\d{2}:\d{2}:\d{2}(?:[\.,]\d+)?)\s+(?<level>TRACE|DEBUG|INFO|WARN|WARNING|ERROR|FATAL|CRITICAL|ERR|WRN|INF|DBG|FTL|TRC|VRB)\s+(?<source>\S+)?\s*[-:]?\s*(?<msg>.+)",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex Bracketed = new(
        @"^\[?(?<ts>\d{4}-\d{2}-\d{2}[T ]\d{2}:\d{2}:\d{2}(?:[\.,]\d+)?)\]?\s*\[?(?<level>TRACE|DEBUG|INFO|WARN|WARNING|ERROR|FATAL|CRITICAL|ERR|WRN|INF|DBG|FTL|TRC|VRB)\]?\s*(?<msg>.+)",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex[] Patterns = [SerilogTz, SerilogNoTz, Standard, Bracketed];

    private const int MaxContinuationLines = 500;

    private static readonly Regex ExceptionHeader = new(
        @"^[\w.`+]*(?:Exception|Error)(?:\s*\(0x[0-9A-Fa-f]+\))?:", RegexOptions.Compiled);

    private static readonly Regex CorrelationIdPattern = new(
        @"\[CorrelationId:?\s*([^\]\s:][^\]]*)\]", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    public float DetectConfidence(IReadOnlyList<string> sampleLines)
    {
        int matched = 0;
        int total = 0;
        foreach (var line in sampleLines)
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            total++;
            if (TryParseLine(line, out _) != null) matched++;
            if (total >= 20) break;
        }
        if (total == 0) return 0f;
        return matched / (float)total;
    }

    public IEnumerable<LogEntry> ReadEntries(IReadOnlyList<string> bufferedLines, StreamReader remaining) =>
        ReadLines(EnumerateLines(bufferedLines, remaining));

    public IEnumerable<LogEntry> ReadLines(IEnumerable<string> lines)
    {
        LogEntry? current = null;
        int continuationCount = 0;
        Regex? detectedPattern = null;
        int detectLines = 0;

        foreach (var line in lines)
        {
            if (string.IsNullOrWhiteSpace(line)) continue;

            LogEntry? entry;
            if (detectedPattern != null)
            {
                entry = TryParseWithPattern(line, detectedPattern);
                if (entry == null && detectLines < 50)
                    entry = TryParseLine(line, out _);
            }
            else
            {
                entry = TryParseLine(line, out var matched);
                if (matched != null && ++detectLines >= 3)
                    detectedPattern = matched;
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
                var isFrameOrMarker = trimmed.StartsWith("at ") || trimmed.StartsWith("---") || trimmed.StartsWith("Exception");
                var isHeader = !isFrameOrMarker && ExceptionHeader.IsMatch(trimmed);

                if (isFrameOrMarker || isHeader)
                {
                    current.StackTrace = string.IsNullOrEmpty(current.StackTrace)
                        ? line : current.StackTrace + "\n" + line;
                }

                if (!isFrameOrMarker)
                {
                    var extra = trimmed.Length > 500 ? trimmed[..500] : trimmed;
                    if (current.Message.Length < 2000)
                        current.Message += " " + extra;
                }
            }
        }

        if (current != null) yield return current;
    }

    private static IEnumerable<string> EnumerateLines(IReadOnlyList<string> buffered, StreamReader remaining)
    {
        foreach (var line in buffered)
            yield return line;
        string? rawLine;
        while ((rawLine = remaining.ReadLine()) != null)
            yield return rawLine.TrimEnd('\r');
    }

    private static LogEntry? TryParseLine(string line, out Regex? matched)
    {
        foreach (var pattern in Patterns)
        {
            var entry = TryParseWithPattern(line, pattern);
            if (entry != null) { matched = pattern; return entry; }
        }
        matched = null;
        return null;
    }

    private static LogEntry? TryParseWithPattern(string line, Regex pattern)
    {
        var match = pattern.Match(line);
        if (!match.Success) return null;

        var tsStr = match.Groups["ts"].Value.Replace(',', '.');
        DateTime.TryParse(tsStr, out var timestamp);

        var level = NormalizeLevel(match.Groups["level"].Value);
        var source = match.Groups["source"].Success ? match.Groups["source"].Value : "";
        var message = match.Groups["msg"].Success ? match.Groups["msg"].Value.Trim() : "";

        if (string.IsNullOrEmpty(message)) message = "(empty)";

        string? correlationId = null;
        var corrMatch = CorrelationIdPattern.Match(line);
        if (corrMatch.Success) correlationId = corrMatch.Groups[1].Value.Trim();

        return new LogEntry
        {
            Timestamp = timestamp,
            Level = level,
            Source = source.Length > 200 ? source[..200] : source,
            Message = message.Length > 2000 ? message[..2000] : message,
            CorrelationId = correlationId,
            RawLine = line.Length > 500 ? line[..500] : line
        };
    }

    internal static string NormalizeLevel(string level)
    {
        return level.ToUpperInvariant() switch
        {
            "ERR" or "ERROR" => "ERROR",
            "WRN" or "WARN" or "WARNING" => "WARN",
            "INF" or "INFO" or "INFORMATION" => "INFO",
            "DBG" or "DEBUG" => "DEBUG",
            "FTL" or "FATAL" or "CRITICAL" => "FATAL",
            "TRC" or "TRACE" or "VERBOSE" or "VRB" => "TRACE",
            _ => level.ToUpperInvariant()
        };
    }
}
