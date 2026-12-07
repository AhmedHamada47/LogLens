using LogLens.Models;
using LogLens.Services.Readers;

namespace LogLens.Services;

public class LogParserService
{
    public ParseResult Parse(Stream stream, string? format = null, IReadOnlyList<ILogFormatReader>? savedTypes = null)
    {
        var d = FormatDetector.DetectWithScore(stream, format, savedTypes);
        return new ParseResult(d.Reader.FormatName, d.Reader.ReadEntries(d.BufferedLines, d.Remaining), d.Score, d.BufferedLines);
    }

    public IEnumerable<LogEntry> ParseStreamEnumerable(Stream stream) => Parse(stream).Entries;

    public List<LogEntry> ParseStream(Stream stream)
    {
        return ParseStreamEnumerable(stream).ToList();
    }
}
