using System.Text.RegularExpressions;

namespace LogLens.Services.Learning;

// Splits the first line of an entry into cells (by the learned separator) and parts (by spaces, keeping [..] and ".." whole)
public static class HeaderTokenizer
{
    private const char TimeMark = '\u0001';

    private static readonly Regex KeyValuePattern = new(@"^([A-Za-z][\w.\-]{0,30})\s*[:=]\s*(.*)$", RegexOptions.Compiled);
    private static readonly Regex NumberPattern = new(@"^[#*]?\d[\d.,:/#*+\-]*$", RegexOptions.Compiled);
    private static readonly Regex DottedPattern = new(@"^[A-Za-z_][\w`]*(?:\.[\w`<>\-]+)+(?:\[\d+\])?$", RegexOptions.Compiled);

    public static List<LinePart> Tokenize(string line, TimestampMatch? ts, Regex? separator, int maxCells)
    {
        var w = line.ToCharArray();
        if (ts != null)
            for (int i = ts.Index; i < ts.Index + ts.Length && i < w.Length; i++) w[i] = TimeMark;

        // "[10:00:01 INF]": brackets around the time hold more parts, so open them up
        for (int i = 0; i < w.Length; i++)
        {
            if (w[i] != '[') continue;
            int close = Array.IndexOf(w, ']', i);
            if (close < 0) break;
            bool hasTime = false, hasOther = false;
            for (int j = i + 1; j < close; j++)
            {
                if (w[j] == TimeMark) hasTime = true;
                else if (!char.IsWhiteSpace(w[j])) hasOther = true;
            }
            if (hasTime) { w[i] = ' '; w[close] = ' '; }
            else if (!hasOther) { w[i] = ' '; w[close] = ' '; }
            i = close;
        }

        int s0 = 0;
        while (s0 < w.Length && (LineKinds.IsBoxChar(w[s0]) || char.IsWhiteSpace(w[s0]))) s0++;

        var work = new string(w);
        var cells = new List<(int start, int end)>();
        if (separator != null && maxCells > 1)
        {
            int pos = s0;
            var m = separator.Match(work, s0);
            while (m.Success && cells.Count < maxCells - 1)
            {
                cells.Add((pos, m.Index));
                pos = m.Index + m.Length;
                m = m.NextMatch();
            }
            cells.Add((pos, w.Length));
        }
        else
        {
            cells.Add((s0, w.Length));
        }

        var parts = new List<LinePart>();
        int cellIndex = 0;
        foreach (var (cs, ce) in cells)
        {
            int before = parts.Count;
            Atomize(line, w, cs, ce, cellIndex, parts);
            if (parts.Count > before) cellIndex++;
        }
        return parts;
    }

    private static void Atomize(string line, char[] w, int cs, int ce, int cellIndex, List<LinePart> parts)
    {
        int atom = 0;
        int i = cs;
        while (i < ce)
        {
            while (i < ce && char.IsWhiteSpace(w[i])) i++;
            if (i >= ce) break;
            int start = i;
            if (w[i] == TimeMark)
            {
                while (i < ce && w[i] == TimeMark) i++;
                parts.Add(new LinePart($"c{cellIndex}.a{atom++}", PartKind.Time, start, i, line[start..i], line[start..i], null));
                continue;
            }
            if (w[i] == '[')
            {
                int close = Array.IndexOf(w, ']', i, ce - i);
                i = close < 0 ? ce : close + 1;
            }
            else if (w[i] == '"')
            {
                int close = Array.IndexOf(w, '"', i + 1, ce - i - 1);
                i = close < 0 ? ce : close + 1;
            }
            else
            {
                while (i < ce && !char.IsWhiteSpace(w[i]) && w[i] != TimeMark) i++;
            }
            var text = line[start..i];
            parts.Add(Classify($"c{cellIndex}.a{atom++}", start, i, text));
        }
    }

    public static LinePart Classify(string slot, int start, int end, string text)
    {
        if (text.StartsWith('"')) return new(slot, PartKind.Quoted, start, end, text, text.Trim('"'), null);
        if (!text.Any(char.IsLetterOrDigit) && !text.Contains("!!")) return new(slot, PartKind.Dash, start, end, text, text, null);
        if (text.Contains("!!")) return new(slot, PartKind.Banner, start, end, text, text, null);

        bool bracketed = text.Length >= 2 && text[0] == '[' && text[^1] == ']';
        var inner = bracketed ? text[1..^1].Trim() : text;

        if (inner.TrimEnd(':').Length <= 12 && LevelVocabulary.Normalize(text) != null)
            return new(slot, PartKind.Level, start, end, text, inner.TrimEnd(':'), null);

        var kv = KeyValuePattern.Match(inner);
        if (kv.Success && (bracketed || inner.Contains('=') || kv.Groups[2].Value.Length > 0) && !inner.Contains("://"))
            return new(slot, PartKind.KeyValue, start, end, text, kv.Groups[2].Value.Trim(), kv.Groups[1].Value);

        if (NumberPattern.IsMatch(inner.TrimEnd(':'))) return new(slot, PartKind.Number, start, end, text, inner.TrimEnd(':'), null);
        if (!bracketed && text.Length > 1 && text.Length <= 64 && text.EndsWith(':'))
            return new(slot, PartKind.Tag, start, end, text, text[..^1], null);
        if (bracketed) return new(slot, PartKind.Bracket, start, end, text, inner, null);
        if (DottedPattern.IsMatch(text)) return new(slot, PartKind.Dotted, start, end, text, text, null);
        return new(slot, PartKind.Word, start, end, text, text, null);
    }

    public static bool IsStructuredKind(PartKind k) =>
        k is PartKind.Time or PartKind.Level or PartKind.KeyValue or PartKind.Bracket or PartKind.Number
            or PartKind.Tag or PartKind.Dotted or PartKind.Dash or PartKind.Banner;
}
