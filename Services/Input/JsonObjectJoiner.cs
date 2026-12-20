using System.Text;
using LogLens.Services.Learning;

namespace LogLens.Services.Input;

// Pretty-printed JSON logs spread one object over many lines; this turns each object back into one line
public static class JsonObjectJoiner
{
    // An object longer than this is left as separate lines (broken JSON should not swallow the file)
    private const int MaxObjectLines = 10_000;

    public static bool LooksLikeMultiLineJson(IReadOnlyList<string> sample)
    {
        var first = sample.FirstOrDefault(l => !string.IsNullOrWhiteSpace(l))?.Trim();
        if (first == null || !first.StartsWith('{') || RecordFlattener.FromJson(first) != null) return false;
        int objects = 0, tried = 0;
        foreach (var joined in Join(sample))
        {
            if (!joined.TrimStart().StartsWith('{')) continue;
            tried++;
            if (RecordFlattener.FromJson(joined) != null) objects++;
        }
        // The last object in the sample may be cut off
        return objects >= 1 && objects >= tried - 1;
    }

    public static IEnumerable<string> Join(IEnumerable<string> lines)
    {
        var buffer = new StringBuilder();
        var pending = new List<string>();
        int depth = 0;
        bool inString = false, escaped = false;

        foreach (var line in lines)
        {
            if (pending.Count == 0)
            {
                var t = line.TrimStart();
                if (!t.StartsWith('{')) { yield return line; continue; }
            }

            pending.Add(line);
            foreach (var c in line)
            {
                if (inString)
                {
                    if (escaped) escaped = false;
                    else if (c == '\\') escaped = true;
                    else if (c == '"') inString = false;
                    continue;
                }
                if (c == '"') inString = true;
                else if (c == '{' || c == '[') depth++;
                else if (c == '}' || c == ']') depth--;
            }

            if (depth <= 0)
            {
                buffer.Clear();
                foreach (var p in pending) buffer.Append(p.Trim()).Append(' ');
                yield return buffer.ToString().TrimEnd();
                pending.Clear();
                depth = 0; inString = false; escaped = false;
            }
            else if (pending.Count >= MaxObjectLines)
            {
                foreach (var p in pending) yield return p;
                pending.Clear();
                depth = 0; inString = false; escaped = false;
            }
        }
        foreach (var p in pending) yield return p;
    }
}
