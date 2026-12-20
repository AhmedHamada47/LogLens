using System.Text.RegularExpressions;
using LogLens.Models;

namespace LogLens.Services.Readers;

public class BoxDrawnReader : ILogFormatReader
{
    public string FormatName => "TeoriBox box-drawn";

    // Info:    ┌─ 2026-12-03 10:13:57.804 +01:00 ─── [INF] ─── Source ─── CID:x ─── Thread:y
    // Warning: ┏━ 2026-12-03 10:13:57.804 +01:00 ━━━ [WRN] ━━━ !! WARNING !! ━━━ Source ━━━ CID:x ━━━ Thread:y
    // Error:   ╔══ 2026-12-03 10:13:57.804 +01:00 ══ [ERR] ══ !! ERROR !! ══ Source
    private static readonly Regex HeaderPattern = new(
        @"^[┌┏╔][─━═]+\s+(?<ts>\d{4}-\d{2}-\d{2}\s+\d{2}:\d{2}:\d{2}(?:\.\d+)?(?:\s+[+-]\d{2}:\d{2})?)\s+[─━═]+\s+\[(?<level>[A-Z]{3})\]",
        RegexOptions.Compiled);

    // After the level: ─── Source or ━━━ !! WARNING !! ━━━ Source or ══ !! ERROR !! ══ Source
    private static readonly Regex SourceAfterLevel = new(
        @"\[(?:INF|DBG|VRB|TRC|WRN|ERR|FTL)\]\s*[─━═]+\s*(?:!!\s*(?:WARNING|ERROR|FATAL)\s*!!\s*[─━═]+\s*)?(?<source>[^─━═\n]+?)(?:\s*[─━═]+\s*(?:CID|Thread)|\s*$)",
        RegexOptions.Compiled);

    // CID from header line
    private static readonly Regex CidPattern = new(
        @"CID:?\s*(?<cid>[^\s─━═]+)", RegexOptions.Compiled);

    // Thread from header line
    private static readonly Regex ThreadPattern = new(
        @"Thread:?\s*(?<thread>[^\s─━═]+)", RegexOptions.Compiled);

    // Error metadata line: ║  CID: x  |  Machine: m  |  Thread: t
    private static readonly Regex MetadataLine = new(
        @"^║\s+(?=CID:|Machine:|Thread:)", RegexOptions.Compiled);

    private static readonly Regex MetaCid = new(@"CID:\s*(?<v>[^|]+)", RegexOptions.Compiled);
    private static readonly Regex MetaMachine = new(@"Machine:\s*(?<v>[^|]+)", RegexOptions.Compiled);
    private static readonly Regex MetaThread = new(@"Thread:\s*(?<v>[^|]+)", RegexOptions.Compiled);

    // Closing lines
    private static readonly Regex ClosingLine = new(@"^[└┗╚][─━═]+", RegexOptions.Compiled);

    // Body prefixes
    private static readonly char[] BodyPrefixes = ['│', '┃', '║'];

    // Exception separator inside error box
    private static readonly Regex ExceptionSeparator = new(@"^[║┃│]\s+[─━═]+\s*Exception\s*[─━═]+", RegexOptions.Compiled);

    public float DetectConfidence(IReadOnlyList<string> sampleLines)
    {
        int headers = 0;
        int closings = 0;
        foreach (var line in sampleLines)
        {
            if (HeaderPattern.IsMatch(line)) headers++;
            else if (ClosingLine.IsMatch(line)) closings++;
            if (headers >= 3) return 0.95f;
        }
        if (headers >= 1 && closings >= 1) return 0.85f;
        if (headers >= 1) return 0.6f;
        return 0f;
    }

    public IEnumerable<LogEntry> ReadEntries(IReadOnlyList<string> bufferedLines, StreamReader remaining) =>
        ReadLines(EnumerateLines(bufferedLines, remaining));

    public IEnumerable<LogEntry> ReadLines(IEnumerable<string> lines)
    {
        LogEntry? current = null;
        bool inException = false;

        foreach (var line in lines)
        {
            if (string.IsNullOrWhiteSpace(line)) continue;

            var headerMatch = HeaderPattern.Match(line);
            if (headerMatch.Success)
            {
                if (current != null) yield return current;
                current = BuildFromHeader(headerMatch, line);
                inException = false;
                continue;
            }

            if (ClosingLine.IsMatch(line))
            {
                if (current != null) { yield return current; current = null; }
                inException = false;
                continue;
            }

            if (current == null) continue;

            // Error metadata line
            if (MetadataLine.IsMatch(line))
            {
                var cidM = MetaCid.Match(line);
                if (cidM.Success && string.IsNullOrEmpty(current.CorrelationId))
                    current.CorrelationId = cidM.Groups["v"].Value.Trim();
                continue;
            }

            // Exception separator
            if (ExceptionSeparator.IsMatch(line))
            {
                inException = true;
                continue;
            }

            // Strip body prefix
            var content = StripBodyPrefix(line);

            if (inException)
            {
                current.StackTrace = string.IsNullOrEmpty(current.StackTrace)
                    ? content : current.StackTrace + "\n" + content;
            }
            else
            {
                if (current.Message == "(empty)")
                    current.Message = content.Length > 2000 ? content[..2000] : content;
                else if (current.Message.Length < 2000)
                    current.Message += "\n" + (content.Length > 500 ? content[..500] : content);
            }
        }

        if (current != null) yield return current;
    }

    private static LogEntry BuildFromHeader(Match headerMatch, string fullLine)
    {
        var tsStr = headerMatch.Groups["ts"].Value;
        DateTimeOffset.TryParse(tsStr, out var dto);

        var level = ClassicTextReader.NormalizeLevel(headerMatch.Groups["level"].Value);

        string source = "";
        var srcMatch = SourceAfterLevel.Match(fullLine);
        if (srcMatch.Success)
        {
            source = srcMatch.Groups["source"].Value.Trim();
            // No source written: what's left is the banner or a CID/Thread field
            if (source.StartsWith("!!") || source.StartsWith("CID:") || source.StartsWith("Thread:"))
                source = "";
        }

        string? cid = null;
        var cidMatch = CidPattern.Match(fullLine);
        if (cidMatch.Success) cid = cidMatch.Groups["cid"].Value.Trim();

        return new LogEntry
        {
            Timestamp = dto.LocalDateTime,
            Level = level,
            Source = source.Length > 200 ? source[..200] : source,
            Message = "(empty)",
            CorrelationId = string.IsNullOrEmpty(cid) ? null : cid,
            RawLine = fullLine.Length > 500 ? fullLine[..500] : fullLine
        };
    }

    private static string StripBodyPrefix(string line)
    {
        if (line.Length >= 1 && BodyPrefixes.Contains(line[0]))
        {
            // The formatter writes the prefix plus exactly two spaces; deeper indentation belongs to the message
            var rest = line.Length > 1 ? line[1..] : "";
            return rest.StartsWith("  ") ? rest[2..] : rest.TrimStart(' ');
        }
        return line;
    }

    private static IEnumerable<string> EnumerateLines(IReadOnlyList<string> buffered, StreamReader remaining)
    {
        foreach (var line in buffered) yield return line;
        string? rawLine;
        while ((rawLine = remaining.ReadLine()) != null)
            yield return rawLine.TrimEnd('\r');
    }
}
