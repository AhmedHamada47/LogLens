namespace LogLens.Services.Learning;

// What a saved log type knows about its files. Learned from a sample; every value can be edited.
public class LogTypeDefinition
{
    public const string KindText = "Text";
    public const string KindJson = "Json";
    public const string KindKeyValue = "KeyValue";

    public string Kind { get; set; } = KindText;

    // ── Text ──
    // Regex that the first line of every entry matches
    public string? StartPattern { get; set; }
    // The first line must also contain a date/time
    public bool RequireTime { get; set; }
    // Which date/time style (TimestampFinder pattern id), -1 = any
    public int TimePattern { get; set; } = -1;
    public bool DayFirst { get; set; } = true;
    // Regex between the parts of the first line ("|", " - ", box lines); empty = parts are separated by spaces
    public string? Separator { get; set; }
    public int MaxCells { get; set; }
    // Parts ("c0.a1" = cell 0, part 1) that belong to the header; the message starts at the first part not listed
    public List<string> StructuredSlots { get; set; } = new();
    // Header parts that are plain words with few different values (a host name, a short source)
    public List<string> WordSlots { get; set; } = new();
    // Parts the user fixed by hand: slot -> Time, Level, Source, CorrelationId, Message, Ignore
    public Dictionary<string, string> SlotRoles { get; set; } = new();
    // A part whose few values are the level, mapped through LevelMap
    public string? LevelSlot { get; set; }
    // A part with HTTP status codes: 5xx = error, 4xx = warning
    public string? StatusSlot { get; set; }
    // An entry ends at a line of only symbols (box borders, =====)
    public bool EndsWithSeparator { get; set; }

    // ── Json / KeyValue ── (field paths, nested ones joined with ".")
    public string? TimeField { get; set; }
    public string? LevelField { get; set; }
    public string? MessageField { get; set; }
    public bool MessageIsTemplate { get; set; }
    public string? SourceField { get; set; }
    public string? CorrelationField { get; set; }
    public string? ExceptionField { get; set; }

    // ── Shared ──
    // Raw level value (lower case) -> TRACE/DEBUG/INFO/WARN/ERROR/FATAL
    public Dictionary<string, string> LevelMap { get; set; } = new();
    // No level in the file: guess it from words such as "error" or "warning"
    public bool GuessLevelFromText { get; set; }

    public string? MapLevel(string raw)
    {
        if (LevelMap.TryGetValue(raw.Trim().ToLowerInvariant(), out var mapped)) return mapped;
        return LevelVocabulary.Normalize(raw);
    }
}
