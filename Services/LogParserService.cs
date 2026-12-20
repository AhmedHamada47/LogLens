using LogLens.Models;
using LogLens.Services.Input;
using LogLens.Services.Readers;

namespace LogLens.Services;

public class LogParserService
{
    // After each block, the next lines are checked against the current format
    private const int BlockLines = 1000;
    private const int CheckLines = 100;
    // Too few lines left to judge a format change
    private const int MinCheckLines = 20;
    // Another format must fit this well before the file is treated as having changed format
    private const float SwitchScore = 0.8f;

    public ParseResult Parse(Stream stream, string? format = null, IReadOnlyList<ILogFormatReader>? savedTypes = null,
        DateTime? baseDate = null)
    {
        var source = new PeekableLines(TextDecoding.Lines(TextDecoding.OpenText(stream)));
        var sample = source.Peek(FormatDetector.SampleLineCount);
        if (JsonObjectJoiner.LooksLikeMultiLineJson(sample))
        {
            source = new PeekableLines(JsonObjectJoiner.Join(source.Rest()));
            sample = source.Peek(FormatDetector.SampleLineCount);
        }

        bool userChose = format != null;
        var choice = FormatDetector.Choose(sample, format, savedTypes, baseDate);
        var info = new ParseInfo();
        var entries = ReadAll(source, choice, userChose, savedTypes, baseDate, info);
        return new ParseResult(choice.Reader.FormatName, entries, choice.Score, sample, info);
    }

    public IEnumerable<LogEntry> ParseStreamEnumerable(Stream stream) => Parse(stream).Entries;

    public List<LogEntry> ParseStream(Stream stream)
    {
        return ParseStreamEnumerable(stream).ToList();
    }

    private static IEnumerable<LogEntry> ReadAll(PeekableLines source, FormatDetector.Choice first, bool userChose,
        IReadOnlyList<ILogFormatReader>? savedTypes, DateTime? baseDate, ParseInfo info)
    {
        var choice = first;
        int lineNo = 1;
        while (true)
        {
            var segment = new FormatSegment
            {
                FormatName = choice.Reader.FormatName,
                FirstLine = lineNo,
                LearnedDefinition = choice.Learned,
                SampleLines = source.Peek(FormatDetector.SampleLineCount)
            };
            info.Add(segment);

            FormatDetector.Choice? next = null;
            var current = choice;

            // Lines are handed out a block at a time, and only after the lines after the block were checked,
            // so a format change is caught at the exact line where it happens
            IEnumerable<string> SegmentLines()
            {
                var block = new List<string>(BlockLines);
                while (true)
                {
                    block.Clear();
                    while (block.Count < BlockLines && source.TryNext(out var l)) block.Add(l);
                    if (block.Count == 0) yield break;

                    int keep = block.Count;
                    if (!userChose)
                    {
                        var ahead = source.Peek(CheckLines);
                        var known = block.Concat(ahead).ToList();
                        var probe = known.Skip(Math.Max(0, known.Count - CheckLines)).ToList();
                        var alt = Changed(current, probe, savedTypes, baseDate);
                        if (alt != null)
                        {
                            keep = FirstLineOfNewFormat(current, known, block.Count);
                            next = alt;
                        }
                    }

                    for (int i = 0; i < keep; i++)
                    {
                        segment.LineCount++;
                        lineNo++;
                        yield return block[i];
                    }
                    if (next != null)
                    {
                        source.PushFront(block.GetRange(keep, block.Count - keep));
                        yield break;
                    }
                }
            }

            foreach (var entry in current.Reader.ReadLines(SegmentLines()))
                yield return entry;

            if (next == null) yield break;
            choice = next;
        }
    }

    // A different format when the current reader no longer covers these lines and another one fits well
    private static FormatDetector.Choice? Changed(FormatDetector.Choice current, List<string> probe,
        IReadOnlyList<ILogFormatReader>? savedTypes, DateTime? baseDate)
    {
        if (probe.Count(l => !string.IsNullOrWhiteSpace(l)) < MinCheckLines) return null;
        bool isFallback = current.Reader.FormatName == FormatDetector.FallbackName;
        if (!isFallback && FormatDetector.Coverage(current.Reader, probe) >= FormatDetector.PoorCoverage) return null;

        // Plain text is only left for a known format, so a free-text file isn't learned again on every block
        var alt = FormatDetector.Choose(probe, null, savedTypes, baseDate, allowLearning: !isFallback);
        if (alt.Score < SwitchScore) return null;
        // Inside a file, text without dates is a long message (SQL, a data dump), not a new log format
        if (alt.Learned is { Kind: Learning.LogTypeDefinition.KindText, RequireTime: false }) return null;
        if (alt.Learned == null && alt.Reader.FormatName == current.Reader.FormatName) return null;
        if (isFallback && alt.Reader.FormatName == FormatDetector.FallbackName) return null;
        return alt;
    }

    // The first line from which the current reader finds no more entries: a window starting before the change
    // still begins with an old entry, one starting at the change has none, so a binary search finds the line
    private static int FirstLineOfNewFormat(FormatDetector.Choice current, List<string> known, int blockCount)
    {
        if (current.Reader.FormatName == FormatDetector.FallbackName) return blockCount;
        int lo = 0, hi = blockCount;
        while (lo < hi)
        {
            int mid = (lo + hi) / 2;
            var window = known.Skip(mid).Take(CheckLines).ToList();
            if (FormatDetector.Coverage(current.Reader, window) < FormatDetector.PoorCoverage) hi = mid;
            else lo = mid + 1;
        }
        return lo;
    }
}
