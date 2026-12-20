namespace LogLens.Services.Readers;

public interface ILogFormatReader
{
    string FormatName { get; }
    float DetectConfidence(IReadOnlyList<string> sampleLines);
    IEnumerable<LogLens.Models.LogEntry> ReadEntries(IReadOnlyList<string> bufferedLines, StreamReader remaining);
    // Same reading, from any line source (one part of a file, a file inside a .zip, joined JSON objects)
    IEnumerable<LogLens.Models.LogEntry> ReadLines(IEnumerable<string> lines);
}
