namespace LogLens.Services.Readers;

public interface ILogFormatReader
{
    string FormatName { get; }
    float DetectConfidence(IReadOnlyList<string> sampleLines);
    IEnumerable<LogLens.Models.LogEntry> ReadEntries(IReadOnlyList<string> bufferedLines, StreamReader remaining);
}
