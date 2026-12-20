using LogLens.Services.Learning;

namespace LogLens.Services;

// A run of lines in one format; a file whose format changes partway has several
public class FormatSegment
{
    public string FormatName { get; init; } = "";
    public int FirstLine { get; init; }
    public int LineCount { get; set; }
    // Set when no known type fitted and the structure was learned from the file itself
    public LogTypeDefinition? LearnedDefinition { get; init; }
    public IReadOnlyList<string> SampleLines { get; init; } = [];
}
