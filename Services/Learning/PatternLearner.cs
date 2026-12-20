using System.Text;
using System.Text.RegularExpressions;
using LogLens.Services.Readers;

namespace LogLens.Services.Learning;

// Works out the structure of a log from a sample: where entries start, and which part is the time, level, source,
// request id and message. Decisions come from the values in the sample, not from a list of known formats.
public static class PatternLearner
{
    private const int MaxSampleLines = 5000;

    private static readonly Regex TimeName = new(@"(^|[._@])(t|ts|time|timestamp|date|datetime|@t|@timestamp)$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex LevelName = new(@"(^|[._@])(l|level|lvl|severity|loglevel|log_level|priority|@l)$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex MessageName = new(@"(^|[._@])(m|mt|message|msg|text|log|body|event|@m|@mt)$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex ExceptionName = new(@"(^|[._@])(x|exception|exc|stack|stacktrace|stack_trace|error_stack|@x)$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex SourceName = new(@"(^|[._@])(logger|logger_name|category|sourcecontext|source|module|component|class|service|caller|name)$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex CidName = new(@"(^|[._@])(cid|correlation[-_]?id|corr[-_]?id|trace[-_]?id|request[-_]?id|operation[-_]?id|activity[-_]?id|x-correlation-id)$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex Dotted = new(@"^[A-Za-z_][\w`]*(?:\.[\w`<>\-]+)+$", RegexOptions.Compiled);

    private static readonly string[] SeparatorCandidates =
    [
        @"\s*[─-╿]{2,}\s*",
        @"\s*\|\s*",
        @"\t",
        @"\s+-\s+"
    ];

    public static LearnResult Learn(IReadOnlyList<string> lines, DateTime? baseDate = null)
    {
        var date = baseDate ?? DateTime.Today;
        var sample = lines.Where(l => !string.IsNullOrWhiteSpace(l)).Select(l => l.TrimEnd()).Take(MaxSampleLines).ToList();

        LogTypeDefinition def;
        if (sample.Count == 0)
            def = new LogTypeDefinition();
        else if (sample.Count(l => RecordFlattener.FromJson(l) != null) >= sample.Count * 0.8)
            def = LearnRecords(sample.Select(RecordFlattener.FromJson).Where(r => r != null).ToList()!, LogTypeDefinition.KindJson, date);
        else if (sample.Count(RecordFlattener.LooksLikeKeyValue) >= sample.Count * 0.8)
            def = LearnRecords(sample.Select(RecordFlattener.FromKeyValue).Where(r => r != null).ToList()!, LogTypeDefinition.KindKeyValue, date);
        else
            def = LearnText(sample, date);

        var stats = new ParseStats();
        foreach (var _ in new LearnedTypeReader("preview", def, date).Read(sample, stats)) { }
        return new LearnResult(def, stats);
    }

    // ───────────── JSON / key=value ─────────────

    private static LogTypeDefinition LearnRecords(List<Dictionary<string, string>> rows, string kind, DateTime date)
    {
        var def = new LogTypeDefinition { Kind = kind };
        int n = rows.Count;
        // Whole objects ({...}) are kept only for templates, never chosen as a field
        var fields = rows.SelectMany(r => r.Keys).Distinct()
            .Where(f => !rows.Any(r => r.TryGetValue(f, out var v) && v.StartsWith('{') && v.EndsWith('}')))
            .ToList();
        var values = fields.ToDictionary(f => f, f => rows.Where(r => r.TryGetValue(f, out var v) && v.Length > 0).Select(r => r[f]).ToList());
        var used = new HashSet<string>();
        double Coverage(string f) => values[f].Count / (double)n;

        int evidence = values.Values.SelectMany(v => v).Sum(TimestampFinder.DayFirstEvidence);
        def.DayFirst = evidence >= 0;

        // Time: (nearly) every value is a date
        def.TimeField = fields
            .Where(f => Coverage(f) >= 0.8 && values[f].Count(v => TimestampFinder.ParseValue(v, date, def.DayFirst) != null) >= values[f].Count * 0.9)
            .OrderByDescending(f => Coverage(f) + (TimeName.IsMatch(f) ? 1 : 0))
            .FirstOrDefault();
        if (def.TimeField != null) used.Add(def.TimeField);

        // Level: few different values that read as levels (missing values count as Information, as in Serilog JSON)
        var pino = new Dictionary<string, string> { ["10"] = "TRACE", ["20"] = "DEBUG", ["30"] = "INFO", ["40"] = "WARN", ["50"] = "ERROR", ["60"] = "FATAL" };
        foreach (var f in fields.Where(f => !used.Contains(f) && Coverage(f) >= 0.3)
                     .OrderByDescending(f => (LevelName.IsMatch(f) ? 2 : 0) + Coverage(f)))
        {
            var vals = values[f];
            if (vals.Distinct().Count() > 12) continue;
            if (vals.Count(v => LevelVocabulary.Normalize(v) != null) >= vals.Count * 0.8)
            {
                def.LevelField = f;
                break;
            }
            if (LevelName.IsMatch(f) && vals.All(pino.ContainsKey))
            {
                def.LevelField = f;
                foreach (var kv in pino) def.LevelMap[kv.Key] = kv.Value;
                break;
            }
            if (LevelName.IsMatch(f) && vals.Distinct().Count() <= 8 && vals.All(v => v.Length <= 12))
            {
                def.LevelField = f;
                foreach (var v in vals.Distinct())
                    def.LevelMap[v.ToLowerInvariant()] = LevelVocabulary.Normalize(v) ?? LevelVocabulary.GuessFromText(v);
                break;
            }
        }
        if (def.LevelField != null) used.Add(def.LevelField);

        // Exception: values that look like a stack trace
        def.ExceptionField = fields
            .Where(f => !used.Contains(f) && values[f].Any(LooksLikeStack))
            .OrderByDescending(f => values[f].Count(LooksLikeStack) + (ExceptionName.IsMatch(f) ? n : 0))
            .FirstOrDefault();
        if (def.ExceptionField != null) used.Add(def.ExceptionField);

        // Message: the longest, most varied text that most records have
        def.MessageField = fields
            .Where(f => !used.Contains(f) && Coverage(f) >= 0.5)
            .Select(f => (f, score: MessageScore(values[f], n) * (MessageName.IsMatch(f) ? 3 : 1)))
            .Where(x => x.score > 0)
            .OrderByDescending(x => x.score)
            .Select(x => x.f)
            .FirstOrDefault();
        if (def.MessageField != null)
        {
            used.Add(def.MessageField);
            var withField = rows.Where(r => r.ContainsKey(def.MessageField)).ToList();
            def.MessageIsTemplate = withField.Count(r => MessageTemplateRenderer.LooksLikeTemplate(r[def.MessageField], r)) >= Math.Max(1, withField.Count * 0.3);
        }

        // Request id: a field named like one, with values without spaces
        def.CorrelationField = fields
            .Where(f => !used.Contains(f) && CidName.IsMatch(f) && values[f].All(v => !v.Contains(' ')))
            .OrderByDescending(Coverage)
            .FirstOrDefault();
        if (def.CorrelationField != null) used.Add(def.CorrelationField);

        // Source: dotted names (Namespace.Class) or a field named like a logger
        def.SourceField = fields
            .Where(f => !used.Contains(f) && Coverage(f) >= 0.3)
            .Select(f => (f, score: values[f].Count(v => Dotted.IsMatch(v)) / (double)values[f].Count * 2 + (SourceName.IsMatch(f) ? 1.5 : 0)))
            .Where(x => x.score >= 1)
            .OrderByDescending(x => x.score)
            .Select(x => x.f)
            .FirstOrDefault();

        bool serilogStyle = fields.Contains("@mt") || fields.Contains("@m");
        def.GuessLevelFromText = def.LevelField == null && !serilogStyle;
        return def;
    }

    private static bool LooksLikeStack(string v) =>
        v.Split('\n').Any(l => LineKinds.IsFrame(l)) || (v.Contains('\n') && LineKinds.IsExceptionHeader(v.Split('\n')[0]));

    private static double MessageScore(List<string> vals, int n)
    {
        if (vals.Count == 0) return 0;
        if (vals.All(v => double.TryParse(v, out _) || v is "true" or "false")) return 0;
        double avgLen = Math.Min(200, vals.Average(v => v.Length));
        double spaced = vals.Count(v => v.Contains(' ')) / (double)vals.Count;
        double distinct = vals.Distinct().Count() / (double)vals.Count;
        return vals.Count / (double)n * avgLen * (1 + spaced) * (0.5 + distinct);
    }

    // ───────────── Text ─────────────

    private static LogTypeDefinition LearnText(List<string> sample, DateTime date)
    {
        var def = new LogTypeDefinition { Kind = LogTypeDefinition.KindText };

        // 1. Where entries start: lines grouped by how they begin; prefer groups that carry a date/time
        var groups = new Dictionary<string, (string regex, List<int> idx)>();
        for (int i = 0; i < sample.Count; i++)
        {
            var line = sample[i];
            if (char.IsWhiteSpace(line[0]) || LineKinds.IsSeparator(line)) continue;
            var (key, rx) = HeadShape(line);
            if (!groups.TryGetValue(key, out var g)) groups[key] = g = (rx, new List<int>());
            g.idx.Add(i);
        }
        if (groups.Count == 0) return def;

        var timeRate = groups.ToDictionary(g => g.Key,
            g => g.Value.idx.Count(i => TimestampFinder.Find(sample[i], date) != null) / (double)g.Value.idx.Count);
        var timed = groups.Where(g => timeRate[g.Key] >= 0.8).OrderByDescending(g => g.Value.idx.Count).ToList();

        List<KeyValuePair<string, (string regex, List<int> idx)>> chosen;
        if (timed.Count > 0)
        {
            int biggest = timed[0].Value.idx.Count;
            chosen = timed.Where(g => g.Value.idx.Count >= Math.Max(1, biggest * 0.1)).ToList();
            def.RequireTime = true;
        }
        else
        {
            // No dates to go by: every group of unindented lines starts entries, except stack-trace lines
            int biggest = groups.Max(g => g.Value.idx.Count);
            chosen = groups
                .Where(g => g.Value.idx.Count >= Math.Max(1, biggest * 0.1))
                .Where(g => !g.Value.idx.Any(i => LineKinds.IsFrame(sample[i]) || LineKinds.IsExceptionHeader(sample[i])))
                .ToList();
            if (chosen.Count == 0) chosen = [groups.OrderByDescending(g => g.Value.idx.Count).First()];
        }

        def.StartPattern = "^(?:" + string.Join("|", chosen.Select(g => g.Value.regex)) + ")";
        var headerIdx = chosen.SelectMany(g => g.Value.idx).OrderBy(i => i).ToList();
        var headers = headerIdx.Select(i => sample[i]).ToList();

        // 2. Date/time style and day/month order
        var styles = headers.Select(h => TimestampFinder.Find(h, date)).Where(t => t != null).ToList();
        if (styles.Count >= headers.Count * 0.5)
            def.TimePattern = styles.GroupBy(t => t!.PatternId).OrderByDescending(g => g.Count()).First().Key;
        def.DayFirst = headers.Sum(TimestampFinder.DayFirstEvidence) >= 0;
        var stamps = headers.Select(h => def.TimePattern >= 0 ? TimestampFinder.Find(h, date, def.DayFirst, def.TimePattern) : null).ToList();

        // 3. The separator between header parts, if one is used on (nearly) every first line
        var work = headers.Select((h, i) => Blank(h, stamps[i])).ToList();
        foreach (var candidate in SeparatorCandidates)
        {
            var rx = new Regex(candidate);
            var counts = work.Select(w => rx.Matches(w).Count).ToList();
            if (counts.Count(c => c > 0) < headers.Count * 0.9) continue;
            def.Separator = candidate;
            def.MaxCells = CellLimit(counts);
            break;
        }
        if (def.Separator == null)
        {
            // CSV-style logs: commas or semicolons, the same number on (nearly) every line
            foreach (var candidate in new[] { @"\s*,\s*", @"\s*;\s*" })
            {
                var rx = new Regex(candidate);
                var counts = work.Select(w => rx.Matches(w).Count).ToList();
                var mode = counts.GroupBy(c => c).OrderByDescending(g => g.Count()).First();
                if (mode.Key < 2 || mode.Count() < headers.Count * 0.9) continue;
                def.Separator = candidate;
                def.MaxCells = mode.Key + 1;
                break;
            }
        }
        if (def.Separator == null)
        {
            // "INFO:demo.app:message": colons right after the first word
            var colonCounts = work.Select(w =>
            {
                int c = w.IndexOf(':');
                return c > 0 && c <= 20 && !w[..c].Any(ch => char.IsWhiteSpace(ch) || ch == '\u0001') ? w.Count(ch => ch == ':') : 0;
            }).ToList();
            if (colonCounts.Count(c => c > 0) >= headers.Count * 0.9)
            {
                def.Separator = ":";
                def.MaxCells = CellLimit(colonCounts);
            }
        }

        // 4. Which header parts are fields (and which start the message), judged by their values
        var sep = def.Separator == null ? null : new Regex(def.Separator);
        var tokenized = headers.Select((h, i) => HeaderTokenizer.Tokenize(h, stamps[i], sep, def.MaxCells)).ToList();
        var bySlot = tokenized.SelectMany(t => t).GroupBy(p => p.Slot).ToDictionary(g => g.Key, g => g.ToList());
        foreach (var (slot, parts) in bySlot)
        {
            int present = parts.Count;
            int structured = parts.Count(p => HeaderTokenizer.IsStructuredKind(p.Kind));
            var wordish = parts.Where(p => p.Kind is PartKind.Word or PartKind.Dotted or PartKind.Bracket).ToList();
            bool fewValues = wordish.Count > 0 && wordish.Select(p => p.Value).Distinct().Count() <= Math.Max(1, present * 0.34);
            int lowDistinctWords = fewValues ? parts.Count(p => p.Kind == PartKind.Word) : 0;

            if (structured + lowDistinctWords < present * 0.8) continue;
            if (structured > 0) def.StructuredSlots.Add(slot);
            if (fewValues && lowDistinctWords >= present * 0.5 && present >= headers.Count * 0.5) def.WordSlots.Add(slot);
        }

        // 5. Level: level words in the header; otherwise a short field with few values; otherwise HTTP status codes
        // Only level words before a "name:" tag count; after it they are part of the message
        int withLevel = tokenized.Count(parts => parts
            .TakeWhile((p, i) => i == 0 || parts[i - 1].Kind != PartKind.Tag)
            .Any(p => p.Kind == PartKind.Level && def.StructuredSlots.Contains(p.Slot)));
        if (withLevel < headers.Count * 0.5)
        {
            var levelSlot = bySlot
                .Where(s => def.WordSlots.Contains(s.Key) || def.StructuredSlots.Contains(s.Key))
                .Where(s => s.Value.All(p => p.Kind is PartKind.Word or PartKind.Bracket && p.Value.Length <= 10))
                .Select(s => (s.Key, distinct: s.Value.Select(p => p.Value).Distinct().ToList()))
                .Where(s => s.distinct.Count is > 1 and <= 8)
                .OrderBy(s => s.distinct.Count)
                .FirstOrDefault();
            if (levelSlot.Key != null)
            {
                def.LevelSlot = levelSlot.Key;
                foreach (var v in levelSlot.distinct)
                    def.LevelMap[v.ToLowerInvariant()] = LevelVocabulary.Normalize(v) ?? LevelVocabulary.GuessFromText(v);
            }
            else
            {
                def.StatusSlot = bySlot
                    .Where(s => s.Value.Count >= headers.Count * 0.8 && s.Value.Count(p => int.TryParse(p.Value, out var c) && c is >= 100 and <= 599) >= s.Value.Count * 0.9)
                    .Select(s => s.Key)
                    .FirstOrDefault();
            }
            def.GuessLevelFromText = def.LevelSlot == null && def.StatusSlot == null;
        }

        // 6. Blocks closed by a border line (└──── / ╚════)
        int closed = 0, entries = 0;
        for (int h = 0; h < headerIdx.Count; h++)
        {
            int end = h + 1 < headerIdx.Count ? headerIdx[h + 1] : sample.Count;
            if (end - headerIdx[h] < 2) continue;
            entries++;
            if (LineKinds.IsSeparator(sample[end - 1])) closed++;
        }
        def.EndsWithSeparator = entries > 0 && closed >= entries * 0.8;

        return def;
    }

    private static int CellLimit(List<int> counts)
    {
        var present = counts.Where(c => c > 0).ToList();
        var mode = present.GroupBy(c => c).OrderByDescending(g => g.Count()).First();
        return mode.Count() >= present.Count * 0.7 ? mode.Key + 1 : present.Max() + 1;
    }

    private static string Blank(string line, TimestampMatch? ts)
    {
        var w = line.ToCharArray();
        if (ts != null)
            for (int i = ts.Index; i < ts.Index + ts.Length && i < w.Length; i++) w[i] = '\u0001';
        int s0 = 0;
        while (s0 < w.Length && (LineKinds.IsBoxChar(w[s0]) || char.IsWhiteSpace(w[s0]))) s0++;
        return new string(w, s0, w.Length - s0);
    }

    // The first three "tokens" of a line: a run of digits, letters, box characters or spaces, or one symbol
    public static (string key, string regex) HeadShape(string line)
    {
        var key = new StringBuilder();
        var rx = new StringBuilder();
        int i = 0, tokens = 0;
        while (i < line.Length && tokens < 3)
        {
            char c = line[i];
            if (LineKinds.IsBoxChar(c)) { while (i < line.Length && LineKinds.IsBoxChar(line[i])) i++; key.Append('B'); rx.Append(@"[─-╿]+"); }
            else if (char.IsDigit(c)) { while (i < line.Length && char.IsDigit(line[i])) i++; key.Append('9'); rx.Append(@"\d+"); }
            else if (char.IsLetter(c)) { while (i < line.Length && char.IsLetter(line[i])) i++; key.Append('a'); rx.Append(@"\p{L}+"); }
            else if (char.IsWhiteSpace(c)) { while (i < line.Length && char.IsWhiteSpace(line[i])) i++; key.Append('_'); rx.Append(@"\s+"); }
            else { key.Append(c); rx.Append(Regex.Escape(c.ToString())); i++; }
            tokens++;
        }
        return (key.ToString(), rx.ToString());
    }
}
