using LogLens.Services.Learning;
using LogLens.Services.Readers;

namespace LogLens.Services;

public class FormatDetector
{
    private static readonly ILogFormatReader[] Readers =
    [
        new BoxDrawnReader(),
        new ClefJsonReader(),
        new GenericJsonReader(),
        new ClassicTextReader(),
        new TimeOnlyTextReader(),
        new PlainTextFallbackReader()
    ];

    public static IReadOnlyList<string> FormatNames { get; } = Readers.Select(r => r.FormatName).ToArray();

    public static string FallbackName => Readers[^1].FormatName;

    public const string LearnedName = "Learned automatically";

    public const int SampleLineCount = 200;

    // The user's own log types win a close call against the built-in readers
    private const float SavedTypeBonus = 0.05f;

    // A reader that puts fewer than half the lines into entries isn't really reading the file
    public const float PoorCoverage = 0.5f;

    // A learned structure must read the sample this well to be used
    private const float MinLearnedScore = 0.6f;

    // Picks the reader for a sample: the user's choice, else the best saved or built-in reader as before.
    // Only when that reader is the plain-text fallback or covers the sample poorly is the structure learned.
    public static Choice Choose(IReadOnlyList<string> sample, string? forcedFormat,
        IReadOnlyList<ILogFormatReader>? savedTypes, DateTime? baseDate, bool allowLearning = true)
    {
        var saved = savedTypes ?? [];
        var forced = saved.Concat(Readers).FirstOrDefault(r => r.FormatName == forcedFormat);
        if (forced != null) return new Choice(forced, forced.DetectConfidence(sample), null);

        ILogFormatReader best = Readers[0];
        float bestScore = 0f;

        foreach (var reader in saved)
        {
            var score = reader.DetectConfidence(sample) + SavedTypeBonus;
            if (score > bestScore) { bestScore = score; best = reader; }
        }
        foreach (var reader in Readers)
        {
            var score = reader.DetectConfidence(sample);
            if (score > bestScore) { bestScore = score; best = reader; }
        }
        bestScore = Math.Min(1f, bestScore);

        if (!allowLearning || sample.All(string.IsNullOrWhiteSpace)) return new Choice(best, bestScore, null);

        bool isFallback = best.FormatName == FallbackName;
        float coverage = isFallback ? 0f : Coverage(best, sample);
        if (!isFallback && coverage >= PoorCoverage) return new Choice(best, bestScore, null);

        var learned = PatternLearner.Learn(sample, baseDate);
        if (IsUsable(learned) && learned.Stats.Score >= MinLearnedScore && learned.Stats.Score > coverage + 0.2f)
            return new Choice(new LearnedTypeReader(LearnedName, learned.Definition, baseDate), learned.Stats.Score, learned.Definition);

        // Nothing fits: plain text, split into paragraphs when the file is written in blocks
        return isFallback ? new Choice(new PlainTextFallbackReader(allowParagraphs: true), bestScore, null) : new Choice(best, bestScore, null);
    }

    // Share of the sample's lines that end up in an entry (lines before the first entry don't)
    public static float Coverage(ILogFormatReader reader, IReadOnlyList<string> sample)
    {
        var lines = sample.Where(l => !string.IsNullOrWhiteSpace(l)).ToList();
        if (lines.Count == 0) return 1f;
        LogLens.Models.LogEntry? first;
        try { first = reader.ReadLines(lines).FirstOrDefault(); }
        catch (System.Text.RegularExpressions.RegexMatchTimeoutException) { return 0f; }
        if (first?.RawLine == null) return 0f;

        var raw = first.RawLine;
        int index = lines.FindIndex(l => l == raw || l.TrimEnd() == raw || (raw.Length >= 500 && l.StartsWith(raw)));
        if (index < 0) index = lines.FindIndex(l => l.Contains(raw.Length > 60 ? raw[..60] : raw));
        if (index < 0) return 1f; // the entry was built from several lines (joined JSON); the start can't be pinned
        return (lines.Count - index) / (float)lines.Count;
    }

    // A learned structure is only worth more than the plain-text fallback when it found real structure:
    // dates, records with fields, levels in a column, or entries that span several lines
    private static bool IsUsable(LearnResult r)
    {
        var d = r.Definition;
        if (r.Stats.Entries == 0) return false;
        if (d.Kind != LogTypeDefinition.KindText) return true;
        return d.RequireTime || !d.GuessLevelFromText || r.Stats.Entries < r.Stats.NonEmptyLines * 0.9;
    }

    public record Choice(ILogFormatReader Reader, float Score, LogTypeDefinition? Learned);
}
