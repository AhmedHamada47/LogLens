using LogLens.Models;

namespace LogLens.Services;

public record ParseResult(string FormatName, IEnumerable<LogEntry> Entries, float Confidence = 1f,
    IReadOnlyList<string>? SampleLines = null, ParseInfo? Info = null);
