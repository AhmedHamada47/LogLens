namespace LogLens.Services;

// Filled while the entries are read: which formats the file used, and where
public class ParseInfo
{
    private readonly List<FormatSegment> _segments = new();

    // A format change found right at the start of a block can leave an empty segment; it isn't shown
    public IReadOnlyList<FormatSegment> Segments =>
        _segments.Count <= 1 ? _segments : _segments.Where(s => s.LineCount > 0).ToList();

    public void Add(FormatSegment segment) => _segments.Add(segment);

    public bool LearnedAutomatically => Segments.Any(s => s.LearnedDefinition != null);

    // "TeoriBox box-drawn" or "Classic text (lines 1–8,000) → Serilog compact JSON (CLEF) (lines 8,001–9,500)"
    public string Describe(string fallback)
    {
        var segments = Segments;
        if (segments.Count == 0) return fallback;
        if (segments.Count == 1) return segments[0].FormatName;
        return string.Join(" → ", segments.Select(s =>
            $"{s.FormatName} (lines {s.FirstLine:N0}–{s.FirstLine + Math.Max(0, s.LineCount - 1):N0})"));
    }
}
