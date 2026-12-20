using System.IO.Compression;
using System.Text;
using LogLens.Services;
using LogLens.Services.Input;

namespace LogLens.Tests;

// Auto-learning, format changes inside a file, packed files, encodings, multi-line JSON and free text
public class AnyLogTests
{
    private static ParseResult Parse(string text, Encoding? encoding = null, bool bom = false)
    {
        var enc = encoding ?? new UTF8Encoding(false);
        var bytes = bom ? enc.GetPreamble().Concat(enc.GetBytes(text)).ToArray() : enc.GetBytes(text);
        return new LogParserService().Parse(new MemoryStream(bytes));
    }

    private static (ParseResult result, List<LogLens.Models.LogEntry> entries) ParseAll(string text, Encoding? encoding = null, bool bom = false)
    {
        var r = Parse(text, encoding, bom);
        return (r, r.Entries.ToList());
    }

    private const string NLogStyle =
        "2026-12-05 10:00:00.1000|INFO|Demo.Api.Program|Started\n" +
        "2026-12-05 10:00:01.1000|ERROR|Demo.Api.Orders|Order failed\n" +
        "   at Demo.A()\n" +
        "2026-12-05 10:00:02.1000|WARN|Demo.Api.Cache|Slow\n";

    // ── 1. Learned automatically ──

    [Fact]
    public void UnknownStructureIsLearnedOnUpload()
    {
        var (r, e) = ParseAll(NLogStyle);
        Assert.Equal(FormatDetector.LearnedName, r.FormatName);
        Assert.True(r.Info!.LearnedAutomatically);
        Assert.Equal("INFO,ERROR,WARN", string.Join(",", e.Select(x => x.Level)));
        Assert.Equal("Demo.Api.Program,Demo.Api.Orders,Demo.Api.Cache", string.Join(",", e.Select(x => x.Source)));
        Assert.Contains("at Demo.A()", e[1].StackTrace);
    }

    [Fact]
    public void KnownFormatsAreNotLearnedAgain()
    {
        var frames = string.Join("\n", Enumerable.Range(1, 60).Select(i => $"   at App.Frame{i}() in C:\\src\\App.cs:line {i}"));
        var (r, e) = ParseAll("2026-09-07 20:57:44.041 +02:00 [ERR] [MyApp] Failed\n" + frames + "\n2026-09-07 20:57:45.041 +02:00 [INF] [MyApp] Next");
        Assert.Equal("Classic text", r.FormatName);
        Assert.False(r.Info!.LearnedAutomatically);
        Assert.Equal(2, e.Count);

        var (t, _) = ParseAll("[10:00:01 INF] Started\n[10:00:02 WRN] Slow\n[10:00:03 ERR] Failed\n");
        Assert.Equal("Time-only text (Serilog console)", t.FormatName);
    }

    [Fact]
    public void FreeTextWithoutStructureStaysPlainText()
    {
        var (r, e) = ParseAll("something happened\nan ERROR occurred here\nwarning: disk low\n");
        Assert.Equal(FormatDetector.FallbackName, r.FormatName);
        Assert.Equal(3, e.Count);
    }

    [Fact]
    public void CsvLogIsLearned()
    {
        var (r, e) = ParseAll(
            "Timestamp,Level,Source,Message\n" +
            "2026-12-05 10:00:00,INFO,Api,Started\n" +
            "2026-12-05 10:00:01,ERROR,Orders,Order failed\n" +
            "2026-12-05 10:00:02,WARN,Cache,Slow lookup\n");
        Assert.Equal(FormatDetector.LearnedName, r.FormatName);
        Assert.Equal("INFO,ERROR,WARN", string.Join(",", e.Select(x => x.Level)));
        Assert.Equal("Started,Order failed,Slow lookup", string.Join(",", e.Select(x => x.Message)));
    }

    // ── 2. Format changes inside a file ──

    private static string Classic(int n) => string.Join("\n", Enumerable.Range(0, n).Select(i =>
        $"2026-12-05 10:{i / 60 % 60:00}:{i % 60:00}.000 +01:00 [{(i % 50 == 0 ? "ERR" : "INF")}] [Demo.Api] [CorrelationId:c{i}] Classic line {i}"));

    private static string Clef(int n) => string.Join("\n", Enumerable.Range(0, n).Select(i =>
        $"{{\"@t\":\"2026-12-05T11:{i / 60 % 60:00}:{i % 60:00}Z\",\"@mt\":\"Json line {{N}}\",\"N\":{i}{(i % 40 == 0 ? ",\"@l\":\"Warning\"" : "")},\"SourceContext\":\"Demo.Json\"}}"));

    [Fact]
    public void FormatChangeInsideAFileIsFollowed()
    {
        var (r, e) = ParseAll(Classic(1500) + "\n" + Clef(1500) + "\n");
        Assert.Equal(3000, e.Count);
        Assert.Equal(2, r.Info!.Segments.Count);
        Assert.Equal("Classic text", r.Info.Segments[0].FormatName);
        Assert.Equal("Serilog compact JSON (CLEF)", r.Info.Segments[1].FormatName);
        Assert.Equal("Classic line 1499", e[1499].Message);
        Assert.Equal("Json line 0", e[1500].Message);
        Assert.Equal("WARN", e[1500].Level);
        Assert.Contains("→", r.Info.Describe(r.FormatName));
    }

    [Fact]
    public void LongFileInOneFormatStaysOneSegment()
    {
        var withStacks = string.Join("\n", Enumerable.Range(0, 3000).Select(i => i % 100 == 0
            ? $"2026-12-05 10:00:00.000 +01:00 [ERR] [Demo] Failed {i}\nSystem.Exception: boom\n" + string.Join("\n", Enumerable.Range(0, 150).Select(f => $"   at Demo.F{f}()"))
            : $"2026-12-05 10:00:00.000 +01:00 [INF] [Demo] Line {i}"));
        var (r, e) = ParseAll(withStacks);
        Assert.Single(r.Info!.Segments);
        Assert.Equal(3000, e.Count);
    }

    [Fact]
    public void LongSqlInsideAnEntryIsNotANewFormat()
    {
        var sql = string.Join("\n", Enumerable.Range(0, 400).Select(i =>
            $"UPDATE [AuditLogs] SET [Hash] = @p{i * 2}, [PreviousHash] = @p{i * 2 + 1}\nOUTPUT 1\nWHERE [LogId] = @p{i};"));
        var (r, e) = ParseAll(Classic(1200) + "\n" +
            "2026-12-05 11:00:00.000 +01:00 [INF] [Ef.Command] [CorrelationId:x] Executed DbCommand (120ms)\nSET NOCOUNT ON;\n" + sql + "\n" +
            Classic(300) + "\n");
        Assert.Single(r.Info!.Segments);
        Assert.Equal("Classic text", r.FormatName);
        Assert.Equal(1501, e.Count);
    }

    // ── 3. Packed files ──

    [Fact]
    public void GzipIsUnpacked()
    {
        var packed = new MemoryStream();
        using (var gz = new GZipStream(packed, CompressionLevel.Fastest, leaveOpen: true))
            gz.Write(Encoding.UTF8.GetBytes(Classic(10)));
        packed.Position = 0;

        var parts = LogFileOpener.Open("app-20261205.log.gz", packed).ToList();
        Assert.Single(parts);
        Assert.Equal("app-20261205.log", parts[0].Name);
        Assert.Equal(10, new LogParserService().Parse(parts[0].Stream).Entries.Count());
    }

    [Fact]
    public void EveryLogInAZipIsRead()
    {
        var packed = new MemoryStream();
        using (var zip = new ZipArchive(packed, ZipArchiveMode.Create, leaveOpen: true))
        {
            void Add(string name, string text)
            {
                using var w = new StreamWriter(zip.CreateEntry(name).Open());
                w.Write(text);
            }
            Add("logs/b-json.json", Clef(5));
            Add("logs/a-app.log", Classic(7));
            Add("logs/readme.png", "not a log");
            Add("__MACOSX/logs/._a-app.log", "junk");
        }
        packed.Position = 0;

        var counts = new List<(string, int)>();
        foreach (var part in LogFileOpener.Open("bundle.zip", packed))
            counts.Add((part.Name, new LogParserService().Parse(part.Stream).Entries.Count()));
        Assert.Equal([("logs/a-app.log", 7), ("logs/b-json.json", 5)], counts);
    }

    [Fact]
    public void OversizedUnpackingIsStopped()
    {
        var limited = new SizeLimitedStream(new MemoryStream(new byte[100]), 50);
        Assert.Throws<InvalidDataException>(() => limited.CopyTo(Stream.Null));
    }

    [Fact]
    public void NewFileTypesAreAllowed()
    {
        foreach (var name in new[] { "a.log", "a.txt", "a.json", "a.out", "a.csv", "a.ndjson", "a.jsonl", "a.gz", "a.zip" })
            Assert.True(LogFileOpener.IsAllowed(name), name);
        Assert.False(LogFileOpener.IsAllowed("a.exe"));
    }

    // ── 4. Encodings ──

    [Fact]
    public void Utf16WithAndWithoutBomIsRead()
    {
        foreach (var bom in new[] { true, false })
        {
            var (r, e) = ParseAll(Classic(5), Encoding.Unicode, bom);
            Assert.Equal("Classic text", r.FormatName);
            Assert.Equal(5, e.Count);
            Assert.Equal("Classic line 4", e[4].Message);
        }
    }

    [Fact]
    public void AnsiTextIsReadWithoutBrokenCharacters()
    {
        var (_, e) = ParseAll("2026-12-05 10:00:00 [INF] Demo - Bruger logget ind: Søren Ærø\n", Encoding.Latin1);
        Assert.Contains("Søren Ærø", e[0].Message);
    }

    [Fact]
    public void DayFirstDatesDoNotDependOnTheComputersDateFormat()
    {
        var before = System.Globalization.CultureInfo.CurrentCulture;
        try
        {
            System.Globalization.CultureInfo.CurrentCulture = new System.Globalization.CultureInfo("en-US");
            var (_, e) = ParseAll("21/10/2026 10:00:00 INFO one\n21/10/2026 10:00:01 WARN two\n");
            Assert.Equal(new DateTime(2026, 10, 21, 10, 0, 0), e[0].Timestamp);
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentCulture = before;
        }
    }

    // ── 5. Multi-line JSON ──

    [Fact]
    public void PrettyPrintedJsonObjectsAreRead()
    {
        var (_, e) = ParseAll(
            "{\n  \"timestamp\": \"2026-12-05T10:00:00Z\",\n  \"level\": \"info\",\n  \"message\": \"Started\"\n}\n" +
            "{\n  \"timestamp\": \"2026-12-05T10:00:01Z\",\n  \"level\": \"error\",\n  \"message\": \"Failed {braces} \\\"quoted\\\"\",\n  \"error\": { \"stack\": \"at A()\\nat B()\" }\n}\n" +
            "{\n  \"timestamp\": \"2026-12-05T10:00:02Z\",\n  \"level\": \"warn\",\n  \"message\": \"Slow\"\n}\n");
        Assert.Equal(3, e.Count);
        Assert.Equal("INFO,ERROR,WARN", string.Join(",", e.Select(x => x.Level)));
        Assert.Equal("Failed {braces} \"quoted\"", e[1].Message);
    }

    // ── 6. Free text in paragraphs ──

    [Fact]
    public void FreeTextParagraphsBecomeEntries()
    {
        var (r, e) = ParseAll(
            "Nightly import started\nreading 12 files\n\n" +
            "Import of customers.csv FAILED\nrow 17 has no id\nskipping file\n\n" +
            "Warning: import finished with problems\n2 files skipped\n");
        Assert.Equal(FormatDetector.FallbackName, r.FormatName);
        Assert.Equal(3, e.Count);
        Assert.Equal("ERROR", e[1].Level);
        Assert.Contains("row 17 has no id", e[1].Message);
        Assert.Equal("WARN", e[2].Level);
    }

    [Fact]
    public void ChosenPlainTextStaysOneEntryPerLine()
    {
        var r = new LogParserService().Parse(new MemoryStream(Encoding.UTF8.GetBytes("a\nb\n\nc\nd\n")), FormatDetector.FallbackName);
        Assert.Equal(4, r.Entries.Count());
    }
}
