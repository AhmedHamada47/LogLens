namespace LogLens.Models;

// What an upload turned into: the format(s) used, the entries saved, and a sample to offer as a new log type
public record ImportSummary(string FormatName, int Count, float Confidence, IReadOnlyList<string> Sample,
    bool LearnedAutomatically, int FileCount);
