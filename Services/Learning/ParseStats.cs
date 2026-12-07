namespace LogLens.Services.Learning;

public class ParseStats
{
    public int NonEmptyLines { get; set; }
    public int Entries { get; set; }
    // Lines that belong to no entry (before the first one, or outside a closed block)
    public int UnmatchedLines { get; set; }
    // Lines added to an entry that don't look like part of one (no indent, no border, no stack trace)
    public int OddLines { get; set; }

    public float Score
    {
        get
        {
            if (Entries == 0 || NonEmptyLines == 0) return 0f;
            var good = NonEmptyLines - UnmatchedLines - OddLines * 0.5f;
            var score = Math.Max(0f, good / NonEmptyLines);
            // One entry swallowing a whole file means the start of an entry wasn't found
            if (Entries == 1 && NonEmptyLines > 20) score *= 0.3f;
            return score;
        }
    }

    public int MatchedPercent => (int)Math.Round(100.0 * (NonEmptyLines - UnmatchedLines) / Math.Max(1, NonEmptyLines));
}
