using System.Text.Json;
using System.Text.RegularExpressions;

namespace LogLens.Services.Learning;

// Turns one JSON object or one "key=value key2=value2" line into flat fields ("log.level" for nested ones)
public static class RecordFlattener
{
    private static readonly Regex Pair = new(
        @"(?<![\w.\-@])(?<k>[A-Za-z_@][\w.\-@]*)=(?:""(?<v>(?:[^""\\]|\\.)*)""|(?<v>[^\s""]*))",
        RegexOptions.Compiled);

    private const int MaxDepth = 6;

    public static Dictionary<string, string>? FromJson(string line)
    {
        var t = line.Trim();
        if (t.Length < 2 || t[0] != '{') return null;
        try
        {
            using var doc = JsonDocument.Parse(t);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return null;
            var result = new Dictionary<string, string>(StringComparer.Ordinal);
            Flatten(doc.RootElement, "", result, 0);
            return result;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static void Flatten(JsonElement el, string prefix, Dictionary<string, string> into, int depth)
    {
        foreach (var p in el.EnumerateObject())
        {
            var key = prefix.Length == 0 ? p.Name : prefix + "." + p.Name;
            switch (p.Value.ValueKind)
            {
                case JsonValueKind.Object when depth < MaxDepth:
                    // Kept whole as well, so a template's "{@User}" can show the object
                    into[key] = p.Value.GetRawText();
                    Flatten(p.Value, key, into, depth + 1);
                    break;
                case JsonValueKind.String:
                    into[key] = p.Value.GetString() ?? "";
                    break;
                case JsonValueKind.Null:
                    break;
                case JsonValueKind.True:
                    into[key] = "true";
                    break;
                case JsonValueKind.False:
                    into[key] = "false";
                    break;
                default:
                    into[key] = p.Value.GetRawText();
                    break;
            }
        }
    }

    public static Dictionary<string, string>? FromKeyValue(string line)
    {
        var matches = Pair.Matches(line);
        if (matches.Count < 2) return null;
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (Match m in matches)
            result[m.Groups["k"].Value] = Regex.Unescape(m.Groups["v"].Value);
        return result;
    }

    // Most of the line is key=value pairs
    public static bool LooksLikeKeyValue(string line)
    {
        var matches = Pair.Matches(line);
        if (matches.Count < 2) return false;
        int covered = 0;
        foreach (Match m in matches) covered += m.Length;
        int nonSpace = line.Count(c => !char.IsWhiteSpace(c));
        return nonSpace > 0 && covered >= nonSpace * 0.6;
    }
}
