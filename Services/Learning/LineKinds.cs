using System.Text.RegularExpressions;

namespace LogLens.Services.Learning;

// Shapes of lines that are the same in almost every log: stack frames, separators, metadata
public static class LineKinds
{
    private static readonly Regex Frame = new(
        @"^\s*(?:at\s+\S|File\s+"".*"",\s+line\s+\d+|---\s*End of|-+>|Caused by:|\.\.\.\s+\d+\s+more|Traceback \(most recent call last\):)",
        RegexOptions.Compiled);

    private static readonly Regex ExceptionHeader = new(
        @"^\s*(?:-+>\s*)?[\w.$`+]*(?:Exception|Error|Throwable|Fault)\b(?:\s*\(0x[0-9A-Fa-f]+\))?(?::|$)",
        RegexOptions.Compiled);

    private static readonly Regex MetadataPair = new(
        @"^\s*[A-Za-z][\w\- ]{0,30}?\s*[:=]\s*[^|]*?\s*$", RegexOptions.Compiled);

    private static readonly Regex StackMarker = new(
        @"^[\s\p{P}\p{S}]*(?:Exception|Exceptions|Stack ?trace|Stacktrace)[\s\p{P}\p{S}]*$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    public static bool IsFrame(string line) => Frame.IsMatch(line);

    public static bool IsExceptionHeader(string line) => ExceptionHeader.IsMatch(line);

    public static bool IsStackMarker(string line) => StackMarker.IsMatch(line);

    public static bool IsBoxChar(char c) => c >= '─' && c <= '╿';

    // A line of only symbols (box borders, ====, ----, ****): it closes a block and is never content
    public static bool IsSeparator(string line)
    {
        var t = line.Trim();
        if (t.Length < 3) return false;
        foreach (var c in t)
            if (!(IsBoxChar(c) || char.IsWhiteSpace(c) || c is '-' or '=' or '*' or '_' or '#' or '~' or '+')) return false;
        return true;
    }

    // "CID: x  |  Machine: m  |  Thread: t": two or more key/value pairs and nothing else
    public static bool IsMetadata(string line)
    {
        var parts = line.Split('|');
        if (parts.Length < 2) return false;
        foreach (var p in parts)
            if (!MetadataPair.IsMatch(p)) return false;
        return true;
    }

    // Body lines of a box ("│  text") lose the border and the two spaces the writer adds
    public static string StripBodyPrefix(string line)
    {
        if (line.Length > 0 && (line[0] is '│' or '┃' or '║'))
        {
            var rest = line[1..];
            return rest.StartsWith("  ") ? rest[2..] : rest.TrimStart(' ');
        }
        return line;
    }

    public static bool LooksLikeContinuation(string line) =>
        line.Length > 0 && (char.IsWhiteSpace(line[0]) || IsBoxChar(line[0]) || IsFrame(line) || IsExceptionHeader(line)
            || line[0] is '{' or '}' or '[' or ']' or '"' || IsSeparator(line));
}
