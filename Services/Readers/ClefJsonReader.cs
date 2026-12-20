using System.Text.Json;
using System.Text.RegularExpressions;
using LogLens.Models;

namespace LogLens.Services.Readers;

public class ClefJsonReader : ILogFormatReader
{
    public string FormatName => "Serilog compact JSON (CLEF)";

    // Escaped braces, or {Name}, {@Name}, {$Name}, {Name,10}, {Name:format}
    private static readonly Regex TemplateToken = new(
        @"\{\{|\}\}|\{[@$]?(?<name>[^{}:,@$]+)(?:,-?\d+)?(?::(?<fmt>[^{}]*))?\}", RegexOptions.Compiled);

    public float DetectConfidence(IReadOnlyList<string> sampleLines)
    {
        int clef = 0, total = 0;
        foreach (var line in sampleLines)
        {
            var trimmed = line.TrimStart();
            if (!trimmed.StartsWith('{')) continue;
            total++;
            try
            {
                using var doc = JsonDocument.Parse(trimmed);
                var root = doc.RootElement;
                if (root.TryGetProperty("@t", out _) && root.TryGetProperty("@mt", out _))
                    clef++;
            }
            catch { }
            if (clef >= 3) return 0.95f;
        }
        return total > 0 && clef > 0 ? 0.9f * clef / total : 0f;
    }

    public IEnumerable<LogEntry> ReadEntries(IReadOnlyList<string> bufferedLines, StreamReader remaining) =>
        ReadLines(EnumerateLines(bufferedLines, remaining));

    public IEnumerable<LogEntry> ReadLines(IEnumerable<string> lines)
    {
        foreach (var line in lines)
        {
            var trimmed = line.TrimStart();
            if (!trimmed.StartsWith('{')) continue;

            LogEntry? entry = null;
            try { entry = ParseClefLine(trimmed); }
            catch { }
            if (entry != null) yield return entry;
        }
    }

    private static LogEntry ParseClefLine(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        // Timestamp (@t) is UTC ISO 8601
        DateTime ts = default;
        if (root.TryGetProperty("@t", out var tProp))
        {
            if (DateTimeOffset.TryParse(tProp.GetString(), out var dto))
                ts = dto.LocalDateTime;
        }

        // Level (@l) — missing means Information
        string level = "INFO";
        if (root.TryGetProperty("@l", out var lProp))
            level = ClassicTextReader.NormalizeLevel(lProp.GetString() ?? "Information");

        // Message: render from @mt template + properties, or fall back to @m
        string message = "";
        if (root.TryGetProperty("@mt", out var mtProp))
        {
            var template = mtProp.GetString() ?? "";
            message = RenderTemplate(template, root);
        }
        if (string.IsNullOrEmpty(message) && root.TryGetProperty("@m", out var mProp))
            message = mProp.GetString() ?? "";
        if (string.IsNullOrEmpty(message)) message = "(empty)";

        // Exception (@x)
        string? stackTrace = null;
        if (root.TryGetProperty("@x", out var xProp))
            stackTrace = xProp.GetString();

        // Source
        string source = "";
        if (root.TryGetProperty("SourceContext", out var sc))
            source = sc.GetString() ?? "";

        // Correlation
        string? cid = null;
        if (root.TryGetProperty("CorrelationId", out var ci))
            cid = ci.GetString();
        if (string.IsNullOrEmpty(cid) && root.TryGetProperty("TraceId", out var ti))
            cid = ti.GetString();

        if (message.Length > 2000) message = message[..2000];
        if (source.Length > 200) source = source[..200];

        return new LogEntry
        {
            Timestamp = ts,
            Level = level,
            Source = source,
            Message = message,
            StackTrace = stackTrace,
            CorrelationId = string.IsNullOrEmpty(cid) ? null : cid,
            RawLine = json.Length > 500 ? json[..500] : json
        };
    }

    private static string RenderTemplate(string template, JsonElement root)
    {
        return TemplateToken.Replace(template, m =>
        {
            if (m.Value == "{{") return "{";
            if (m.Value == "}}") return "}";
            var name = m.Groups["name"].Value;
            if (root.TryGetProperty(name, out var val))
            {
                return val.ValueKind switch
                {
                    JsonValueKind.String => val.GetString() ?? "",
                    JsonValueKind.Number => val.GetRawText(),
                    JsonValueKind.True => "true",
                    JsonValueKind.False => "false",
                    JsonValueKind.Null => "",
                    _ => val.GetRawText()
                };
            }
            return m.Value;
        });
    }

    private static IEnumerable<string> EnumerateLines(IReadOnlyList<string> buffered, StreamReader remaining)
    {
        foreach (var line in buffered) yield return line;
        string? rawLine;
        while ((rawLine = remaining.ReadLine()) != null)
            yield return rawLine.TrimEnd('\r');
    }
}
