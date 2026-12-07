namespace LogLens.Services.Learning;

public static class LevelVocabulary
{
    private static readonly Dictionary<string, string> Words = new(StringComparer.OrdinalIgnoreCase)
    {
        ["trace"] = "TRACE", ["trc"] = "TRACE", ["trce"] = "TRACE", ["verbose"] = "TRACE", ["vrb"] = "TRACE",
        ["debug"] = "DEBUG", ["dbg"] = "DEBUG", ["dbug"] = "DEBUG",
        ["info"] = "INFO", ["inf"] = "INFO", ["information"] = "INFO", ["notice"] = "INFO",
        ["warn"] = "WARN", ["warning"] = "WARN", ["wrn"] = "WARN",
        ["error"] = "ERROR", ["err"] = "ERROR", ["fail"] = "ERROR", ["failure"] = "ERROR", ["severe"] = "ERROR",
        ["fatal"] = "FATAL", ["ftl"] = "FATAL", ["crit"] = "FATAL", ["critical"] = "FATAL",
        ["emerg"] = "FATAL", ["emergency"] = "FATAL", ["alert"] = "FATAL"
    };

    // One-letter levels (Android, custom logs) count only when the whole part is that letter
    private static readonly Dictionary<string, string> Letters = new(StringComparer.OrdinalIgnoreCase)
    {
        ["V"] = "TRACE", ["T"] = "TRACE", ["D"] = "DEBUG", ["I"] = "INFO",
        ["W"] = "WARN", ["E"] = "ERROR", ["F"] = "FATAL"
    };

    public static readonly string[] Levels = ["TRACE", "DEBUG", "INFO", "WARN", "ERROR", "FATAL"];

    public static string? Normalize(string raw)
    {
        var v = raw.Trim().Trim('[', ']', '(', ')', '<', '>', ':', '!', ' ');
        if (v.Length == 0) return null;
        if (Words.TryGetValue(v, out var level)) return level;
        if (v.Length == 1 && Letters.TryGetValue(v, out level)) return level;
        return null;
    }

    public static string GuessFromText(string text)
    {
        var t = text.Length > 300 ? text[..300] : text;
        if (Contains(t, "fatal") || Contains(t, "critical")) return "FATAL";
        if (Contains(t, "error") || Contains(t, "exception") || Contains(t, "failed") || Contains(t, "fail")) return "ERROR";
        if (Contains(t, "warn") || Contains(t, "warning")) return "WARN";
        if (Contains(t, "debug")) return "DEBUG";
        return "INFO";
    }

    private static bool Contains(string text, string word)
    {
        int i = 0;
        while ((i = text.IndexOf(word, i, StringComparison.OrdinalIgnoreCase)) >= 0)
        {
            bool startOk = i == 0 || !char.IsLetter(text[i - 1]);
            int end = i + word.Length;
            bool endOk = end >= text.Length || !char.IsLetter(text[end]) || text[end] is 'e' or 'i' or 's';
            if (startOk && endOk) return true;
            i = end;
        }
        return false;
    }
}
