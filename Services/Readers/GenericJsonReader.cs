using System.Text.Json;
using LogLens.Models;

namespace LogLens.Services.Readers;

public class GenericJsonReader : ILogFormatReader
{
    public string FormatName => "JSON lines";

    private static readonly string[] TimestampKeys = ["timestamp", "time", "Timestamp", "Time", "@timestamp", "date", "Date", "ts", "datetime"];
    private static readonly string[] LevelKeys = ["level", "Level", "severity", "Severity", "logLevel", "LogLevel", "lvl"];
    private static readonly string[] MessageKeys = ["message", "Message", "msg", "Msg", "text", "Text", "body"];
    private static readonly string[] ExceptionKeys = ["exception", "Exception", "error", "stackTrace", "stack_trace", "StackTrace"];
    private static readonly string[] SourceKeys = ["logger", "Logger", "category", "Category", "SourceContext", "source", "Source", "name"];
    private static readonly string[] CidKeys = ["correlationId", "CorrelationId", "traceId", "TraceId", "requestId", "RequestId", "trace_id", "correlation_id"];

    public float DetectConfidence(IReadOnlyList<string> sampleLines)
    {
        int jsonLines = 0, total = 0;
        foreach (var line in sampleLines)
        {
            var trimmed = line.TrimStart();
            if (!trimmed.StartsWith('{')) continue;
            total++;
            try
            {
                using var doc = JsonDocument.Parse(trimmed);
                var root = doc.RootElement;
                // Must have at least a timestamp or message key
                if (FindKey(root, TimestampKeys) != null || FindKey(root, MessageKeys) != null)
                    jsonLines++;
            }
            catch { }
            if (jsonLines >= 3) return 0.8f;
        }
        // Also handle JSON array files
        if (total == 0 && sampleLines.Count > 0 && IsJsonArrayStart(sampleLines[0]))
            return 0.5f;
        return total > 0 && jsonLines > 0 ? 0.75f * jsonLines / total : 0f;
    }

    public IEnumerable<LogEntry> ReadEntries(IReadOnlyList<string> bufferedLines, StreamReader remaining) =>
        ReadLines(EnumerateLines(bufferedLines, remaining));

    public IEnumerable<LogEntry> ReadLines(IEnumerable<string> lines)
    {
        // Check if it's a JSON array
        var allLines = lines;
        var enumerator = allLines.GetEnumerator();

        if (!enumerator.MoveNext()) yield break;

        var firstLine = enumerator.Current.TrimStart();
        if (IsJsonArrayStart(firstLine))
        {
            // JSON array: concatenate everything and parse
            var sb = new System.Text.StringBuilder(firstLine);
            while (enumerator.MoveNext()) sb.AppendLine(enumerator.Current);
            foreach (var entry in ParseJsonArray(sb.ToString()))
                yield return entry;
            yield break;
        }

        // JSON lines: parse first line + rest
        var e = TryParseLine(firstLine);
        if (e != null) yield return e;
        while (enumerator.MoveNext())
        {
            var trimmed = enumerator.Current.TrimStart();
            if (!trimmed.StartsWith('{')) continue;
            e = TryParseLine(trimmed);
            if (e != null) yield return e;
        }
    }

    private static IEnumerable<LogEntry> ParseJsonArray(string json)
    {
        JsonDocument doc;
        try { doc = JsonDocument.Parse(json); }
        catch { yield break; }

        using (doc)
        {
            if (doc.RootElement.ValueKind != JsonValueKind.Array) yield break;
            foreach (var element in doc.RootElement.EnumerateArray())
            {
                var entry = ElementToEntry(element);
                if (entry != null) yield return entry;
            }
        }
    }

    private static LogEntry? TryParseLine(string line)
    {
        try
        {
            using var doc = JsonDocument.Parse(line);
            return ElementToEntry(doc.RootElement, line);
        }
        catch { return null; }
    }

    private static LogEntry? ElementToEntry(JsonElement root, string? rawJson = null)
    {
        if (root.ValueKind != JsonValueKind.Object) return null;

        DateTime ts = default;
        var tsVal = FindKey(root, TimestampKeys);
        if (tsVal != null && DateTimeOffset.TryParse(GetStringValue(tsVal.Value), out var dto))
            ts = dto.LocalDateTime;

        string level = "INFO";
        var lvlVal = FindKey(root, LevelKeys);
        if (lvlVal != null) level = ClassicTextReader.NormalizeLevel(GetStringValue(lvlVal.Value));

        string message = "";
        var msgVal = FindKey(root, MessageKeys);
        if (msgVal != null) message = GetStringValue(msgVal.Value);
        if (string.IsNullOrEmpty(message)) message = "(empty)";

        string? stackTrace = null;
        var exVal = FindKey(root, ExceptionKeys);
        if (exVal != null) stackTrace = GetStringValue(exVal.Value);

        string source = "";
        var srcVal = FindKey(root, SourceKeys);
        if (srcVal != null) source = GetStringValue(srcVal.Value);

        string? cid = null;
        var cidVal = FindKey(root, CidKeys);
        if (cidVal != null) cid = GetStringValue(cidVal.Value);

        if (message.Length > 2000) message = message[..2000];
        if (source.Length > 200) source = source[..200];

        var raw = rawJson ?? root.GetRawText();
        return new LogEntry
        {
            Timestamp = ts,
            Level = level,
            Source = source,
            Message = message,
            StackTrace = stackTrace,
            CorrelationId = string.IsNullOrEmpty(cid) ? null : cid,
            RawLine = raw.Length > 500 ? raw[..500] : raw
        };
    }

    private static bool IsJsonArrayStart(string line)
    {
        var t = line.Trim();
        return t == "[" || (t.StartsWith('[') && t[1..].TrimStart().StartsWith('{'));
    }

    private static JsonElement? FindKey(JsonElement root, string[] keys)
    {
        foreach (var key in keys)
            if (root.TryGetProperty(key, out var val) && val.ValueKind != JsonValueKind.Null)
                return val;
        return null;
    }

    private static string GetStringValue(JsonElement el) => el.ValueKind switch
    {
        JsonValueKind.String => el.GetString() ?? "",
        JsonValueKind.Number => el.GetRawText(),
        JsonValueKind.True => "true",
        JsonValueKind.False => "false",
        _ => el.GetRawText()
    };

    private static IEnumerable<string> EnumerateLines(IReadOnlyList<string> buffered, StreamReader remaining)
    {
        foreach (var line in buffered) yield return line;
        string? rawLine;
        while ((rawLine = remaining.ReadLine()) != null)
            yield return rawLine.TrimEnd('\r');
    }
}
