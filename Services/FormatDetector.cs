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

    private const int SampleLineCount = 200;

    // The user's own log types win a close call against the built-in readers
    private const float SavedTypeBonus = 0.05f;

    public static (ILogFormatReader reader, IReadOnlyList<string> bufferedLines, StreamReader remaining) Detect(Stream stream, string? forcedFormat = null)
    {
        var r = DetectWithScore(stream, forcedFormat, null);
        return (r.Reader, r.BufferedLines, r.Remaining);
    }

    public static DetectionResult DetectWithScore(Stream stream, string? forcedFormat, IReadOnlyList<ILogFormatReader>? savedTypes)
    {
        var sr = new StreamReader(stream, bufferSize: 4 * 1024 * 1024);
        var buffer = new List<string>();

        for (int i = 0; i < SampleLineCount; i++)
        {
            var line = sr.ReadLine();
            if (line == null) break;
            buffer.Add(line.TrimEnd('\r'));
        }

        var saved = savedTypes ?? [];
        var forced = saved.Concat(Readers).FirstOrDefault(r => r.FormatName == forcedFormat);
        if (forced != null) return new DetectionResult(forced, buffer, sr, forced.DetectConfidence(buffer));

        ILogFormatReader best = Readers[0];
        float bestScore = 0f;

        foreach (var reader in saved)
        {
            var score = reader.DetectConfidence(buffer) + SavedTypeBonus;
            if (score > bestScore) { bestScore = score; best = reader; }
        }
        foreach (var reader in Readers)
        {
            var score = reader.DetectConfidence(buffer);
            if (score > bestScore) { bestScore = score; best = reader; }
        }

        return new DetectionResult(best, buffer, sr, Math.Min(1f, bestScore));
    }
}
