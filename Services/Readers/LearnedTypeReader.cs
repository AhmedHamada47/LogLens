using System.Text.RegularExpressions;
using LogLens.Models;
using LogLens.Services.Learning;

namespace LogLens.Services.Readers;

// Reads a file with a log type the user saved (or the learner just found)
public class LearnedTypeReader : ILogFormatReader
{
    private const int MaxBodyLines = 500;

    private static readonly Regex CidKey = new(
        @"^(?:cid|correlation[-_]?id|corr[-_]?id|trace[-_]?id|traceid|request[-_]?id|req|req[-_]?id|rid|operation[-_]?id|activity[-_]?id|x-correlation-id|x-request-id)$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex CidAnywhere = new(
        @"\b(?:cid|correlation[-_ ]?id|corr[-_]?id|trace[-_]?id|request[-_]?id|operation[-_]?id|activity[-_]?id|x-correlation-id)\s*[:=]\s*""?([^\s""|,;\]\[]+)",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    // "Microsoft.Hosting.Lifetime[0]" -> "Microsoft.Hosting.Lifetime" (.NET console event id)
    private static readonly Regex TrailingIndex = new(@"\[\d+\]$", RegexOptions.Compiled);

    private readonly LogTypeDefinition _def;
    private readonly DateTime _baseDate;
    private readonly Regex? _start;
    private readonly Regex? _separator;
    private readonly HashSet<string> _structured;
    private readonly HashSet<string> _wordSlots;

    public LearnedTypeReader(string name, LogTypeDefinition definition, DateTime? baseDate = null)
    {
        FormatName = name;
        _def = definition;
        _baseDate = baseDate ?? DateTime.Today;
        _start = string.IsNullOrEmpty(definition.StartPattern) ? null : new Regex(definition.StartPattern, RegexOptions.Compiled, TimeSpan.FromSeconds(1));
        _separator = string.IsNullOrEmpty(definition.Separator) ? null : new Regex(definition.Separator, RegexOptions.Compiled, TimeSpan.FromSeconds(1));
        _structured = new HashSet<string>(definition.StructuredSlots);
        _wordSlots = new HashSet<string>(definition.WordSlots);
    }

    public string FormatName { get; }

    public float DetectConfidence(IReadOnlyList<string> sampleLines)
    {
        var stats = new ParseStats();
        try
        {
            foreach (var _ in Read(sampleLines, stats)) { }
        }
        catch (RegexMatchTimeoutException)
        {
            return 0f;
        }
        return stats.Score;
    }

    public IEnumerable<LogEntry> ReadEntries(IReadOnlyList<string> bufferedLines, StreamReader remaining) =>
        Read(EnumerateLines(bufferedLines, remaining), new ParseStats());

    public IEnumerable<LogEntry> ReadLines(IEnumerable<string> lines) => Read(lines, new ParseStats());

    public IEnumerable<LogEntry> Read(IEnumerable<string> lines, ParseStats stats) =>
        _def.Kind == LogTypeDefinition.KindText ? ReadText(lines, stats) : ReadRecords(lines, stats);

    // ───────────── JSON and key=value: one record per line ─────────────

    private IEnumerable<LogEntry> ReadRecords(IEnumerable<string> lines, ParseStats stats)
    {
        bool json = _def.Kind == LogTypeDefinition.KindJson;
        foreach (var raw in lines)
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            stats.NonEmptyLines++;
            var fields = json ? RecordFlattener.FromJson(raw) : RecordFlattener.FromKeyValue(raw);
            var entry = fields == null ? null : FromRecord(fields, raw);
            if (entry == null) { stats.UnmatchedLines++; continue; }
            stats.Entries++;
            yield return entry;
        }
    }

    private LogEntry? FromRecord(Dictionary<string, string> f, string raw)
    {
        string? Get(string? key) => key != null && f.TryGetValue(key, out var v) && v.Length > 0 ? v : null;

        var timeRaw = Get(_def.TimeField);
        var msgRaw = Get(_def.MessageField);
        if (timeRaw == null && msgRaw == null) return null;

        DateTime ts = default;
        if (timeRaw != null) ts = TimestampFinder.ParseValue(timeRaw, _baseDate, _def.DayFirst) ?? default;

        var message = msgRaw ?? "";
        if (_def.MessageIsTemplate && message.Length > 0) message = MessageTemplateRenderer.Render(message, f);
        message = message.TrimEnd('\r', '\n');

        var levelRaw = Get(_def.LevelField);
        var level = levelRaw != null ? _def.MapLevel(levelRaw) ?? levelRaw.ToUpperInvariant()
            : _def.GuessLevelFromText ? LevelVocabulary.GuessFromText(message) : "INFO";

        var cid = Get(_def.CorrelationField);
        return Build(ts, level, Get(_def.SourceField) ?? "", message, Get(_def.ExceptionField), cid, raw);
    }

    // ───────────── Text: an entry starts at a matching line, the lines under it belong to it ─────────────

    private IEnumerable<LogEntry> ReadText(IEnumerable<string> lines, ParseStats stats)
    {
        Pending? current = null;

        foreach (var rawLine in lines)
        {
            if (string.IsNullOrWhiteSpace(rawLine)) continue;
            stats.NonEmptyLines++;
            var line = rawLine.TrimEnd();

            var ts = StartsEntry(line, out var isStart);
            if (isStart)
            {
                if (current != null) { stats.Entries++; yield return current.ToEntry(this); }
                current = StartEntry(line, ts);
                continue;
            }

            if (current == null || current.Closed)
            {
                if (!LineKinds.IsSeparator(line)) stats.UnmatchedLines++;
                continue;
            }

            if (LineKinds.IsSeparator(line))
            {
                if (_def.EndsWithSeparator) current.Closed = true;
                continue;
            }

            if (current.BodyCount++ >= MaxBodyLines) continue;
            if (!LineKinds.LooksLikeContinuation(line) && !current.InStack) stats.OddLines++;
            AddBodyLine(current, line);
        }

        if (current != null) { stats.Entries++; yield return current.ToEntry(this); }
    }

    private TimestampMatch? StartsEntry(string line, out bool isStart)
    {
        isStart = false;
        if (_start != null && !_start.IsMatch(line)) return null;
        var ts = TimestampFinder.Find(line, _baseDate, _def.DayFirst, _def.TimePattern);
        if (_def.RequireTime && ts == null) return null;
        isStart = _start != null || ts != null;
        return ts;
    }

    // How each part of an entry's first line is read: Time, Level, Source, CorrelationId, Message or Ignore
    public List<(LinePart Part, string Role)> DescribeHeader(string line)
    {
        var ts = TimestampFinder.Find(line, _baseDate, _def.DayFirst, _def.TimePattern);
        var roles = new List<(LinePart, string)>();
        StartEntry(line, ts, roles);
        return roles;
    }

    private static string CellOf(string slot) => slot[..slot.IndexOf('.')];

    // With a separator, a cell holding one word, with more cells after it, is a field (a source), not the message:
    // the message is the free text that comes last ("2026-12-05,INFO,Orders,Order failed")
    private bool IsLoneWordBeforeMoreCells(List<LinePart> parts, int i)
    {
        if (_separator == null || parts[i].Kind is not (PartKind.Word or PartKind.Dotted)) return false;
        var cell = CellOf(parts[i].Slot);
        int inCell = 0;
        bool later = false;
        foreach (var p in parts)
        {
            var c = CellOf(p.Slot);
            if (c == cell) inCell++;
            else if (int.Parse(c[1..]) > int.Parse(cell[1..])) later = true;
        }
        return inCell == 1 && later;
    }

    private Pending StartEntry(string line, TimestampMatch? ts, List<(LinePart, string)>? roles = null)
    {
        var p = new Pending { Header = line, Timestamp = ts?.Value ?? default };
        var parts = HeaderTokenizer.Tokenize(line, ts, _separator, _def.MaxCells);
        var role = new string[parts.Count];

        int tag = -1, dotted = -1, bracket = -1, word = -1, forcedSource = -1;
        int messageStart = -1;      // part index where the message begins
        string? messageCell = null; // with a separator, the message is one cell; later cells are fields again
        bool messageToEnd = false;
        bool startMessageNext = false;

        for (int i = 0; i < parts.Count; i++)
        {
            var part = parts[i];

            if (messageStart >= 0 && (messageToEnd || _separator == null || CellOf(part.Slot) == messageCell))
            {
                role[i] = "Message";
                continue;
            }

            if (_def.SlotRoles.TryGetValue(part.Slot, out var forced))
            {
                role[i] = forced;
                switch (forced)
                {
                    case "Message": messageStart = i; messageCell = CellOf(part.Slot); break;
                    case "Level": p.Level ??= _def.MapLevel(part.Value) ?? part.Value.ToUpperInvariant(); break;
                    case "Source": if (forcedSource < 0) forcedSource = i; break;
                    case "CorrelationId": p.CorrelationId ??= NonEmpty(part.Value); break;
                }
                continue;
            }

            bool consumed = !startMessageNext && part.Kind != PartKind.Quoted &&
                ((_structured.Contains(part.Slot) && HeaderTokenizer.IsStructuredKind(part.Kind))
                 || (_wordSlots.Contains(part.Slot) && part.Kind is PartKind.Word or PartKind.Dotted or PartKind.Bracket)
                 || part.Kind == PartKind.Time
                 || (messageStart < 0 && IsLoneWordBeforeMoreCells(parts, i)));
            if (!consumed)
            {
                // A second unknown part after the message: the message really runs to the end of the line
                if (messageStart >= 0) messageToEnd = true;
                else { messageStart = i; messageCell = CellOf(part.Slot); }
                role[i] = "Message";
                continue;
            }

            role[i] = part.Kind == PartKind.Time ? "Time" : "Ignore";
            if (part.Slot == _def.LevelSlot) { p.Level ??= _def.MapLevel(part.Value); role[i] = "Level"; continue; }
            switch (part.Kind)
            {
                case PartKind.Level: p.Level ??= _def.MapLevel(part.Value); role[i] = "Level"; break;
                case PartKind.KeyValue when part.Key != null && CidKey.IsMatch(part.Key):
                    p.CorrelationId ??= NonEmpty(part.Value); role[i] = "CorrelationId"; break;
                case PartKind.Tag:
                    if (tag < 0) tag = i;
                    // "DemoApp: message" / "sshd[123]: message": the message follows the tag
                    startMessageNext = true;
                    break;
                case PartKind.Dotted: if (dotted < 0) dotted = i; break;
                case PartKind.Bracket when part.Value.Length > 0: if (bracket < 0) bracket = i; break;
                case PartKind.Word: if (word < 0) word = i; break;
            }
        }

        // A status code can sit anywhere in the line, also after the message starts
        if (_def.StatusSlot != null)
        {
            int s = parts.FindIndex(x => x.Slot == _def.StatusSlot);
            if (s >= 0 && int.TryParse(parts[s].Value, out var code) && code is >= 100 and <= 599)
            {
                p.StatusLevel ??= code >= 500 ? "ERROR" : code >= 400 ? "WARN" : "INFO";
                if (role[s] != "Message") role[s] = "Level";
            }
        }

        int sourceIndex = forcedSource >= 0 ? forcedSource : tag >= 0 ? tag : dotted >= 0 ? dotted : bracket >= 0 ? bracket : word;
        if (sourceIndex >= 0)
        {
            p.Source = TrailingIndex.Replace(parts[sourceIndex].Value, "");
            role[sourceIndex] = "Source";
        }

        if (messageStart >= 0)
        {
            int end = line.Length;
            if (!messageToEnd && _separator != null)
                end = parts.Where(x => CellOf(x.Slot) == messageCell).Max(x => x.End);
            p.AddMessage(line[parts[messageStart].Start..end].Trim());
        }

        p.MetaText = line;
        if (roles != null)
            for (int i = 0; i < parts.Count; i++) roles.Add((parts[i], role[i] ?? "Ignore"));
        return p;
    }

    private static void AddBodyLine(Pending p, string line)
    {
        bool boxed = line.Length > 0 && LineKinds.IsBoxChar(line[0]);
        var content = boxed ? LineKinds.StripBodyPrefix(line) : line;
        var trimmed = content.TrimStart();

        if (LineKinds.IsStackMarker(trimmed)) { p.InStack = true; return; }
        if (!p.InStack && LineKinds.IsMetadata(trimmed)) { p.MetaText += "\n" + trimmed; return; }

        bool header = LineKinds.IsExceptionHeader(trimmed);
        if (header || LineKinds.IsFrame(trimmed)) p.InStack = true;

        if (p.InStack)
        {
            p.Stack.Add(boxed ? content : line);
            // Exception names and messages stay searchable
            if (header) p.AddMessage(trimmed);
            return;
        }
        p.AddMessage(boxed ? content : trimmed);
    }

    private static string? NonEmpty(string v)
    {
        var t = v.Trim();
        return t.Length == 0 || t.Trim(':', '-') .Length == 0 ? null : t;
    }

    internal LogEntry Finish(Pending p)
    {
        var message = p.Message.ToString();
        var level = p.Level ?? p.StatusLevel ?? (_def.GuessLevelFromText ? LevelVocabulary.GuessFromText(p.Header + " " + message) : "INFO");
        if (p.Level == null && p.StatusLevel == null && !_def.GuessLevelFromText && p.Stack.Count > 0) level = "ERROR";

        var cid = p.CorrelationId;
        if (cid == null)
        {
            var m = CidAnywhere.Match(p.MetaText);
            if (m.Success) cid = NonEmpty(m.Groups[1].Value);
        }
        return Build(p.Timestamp, level, p.Source, message, p.Stack.Count > 0 ? string.Join("\n", p.Stack) : null, cid, p.Header);
    }

    private static LogEntry Build(DateTime ts, string level, string source, string message, string? stack, string? cid, string raw)
    {
        if (string.IsNullOrWhiteSpace(message)) message = "(empty)";
        return new LogEntry
        {
            Timestamp = ts,
            Level = level.Length > 20 ? level[..20] : level,
            Source = source.Length > 200 ? source[..200] : source,
            Message = message.Length > 2000 ? message[..2000] : message,
            StackTrace = stack,
            CorrelationId = cid == null ? null : cid.Length > 200 ? cid[..200] : cid,
            RawLine = raw.Length > 500 ? raw[..500] : raw
        };
    }

    private static IEnumerable<string> EnumerateLines(IReadOnlyList<string> buffered, StreamReader remaining)
    {
        foreach (var line in buffered) yield return line;
        string? rawLine;
        while ((rawLine = remaining.ReadLine()) != null)
            yield return rawLine.TrimEnd('\r');
    }

    internal class Pending
    {
        public string Header = "";
        public DateTime Timestamp;
        public string? Level;
        public string? StatusLevel;
        public string Source = "";
        public string? CorrelationId;
        public string MetaText = "";
        public readonly System.Text.StringBuilder Message = new();
        public readonly List<string> Stack = new();
        public bool InStack;
        public bool Closed;
        public int BodyCount;

        public void AddMessage(string text)
        {
            if (Message.Length >= 2000) return;
            if (Message.Length > 0) Message.Append('\n');
            Message.Append(text.Length > 500 ? text[..500] : text);
        }

        public LogEntry ToEntry(LearnedTypeReader reader) => reader.Finish(this);
    }
}
