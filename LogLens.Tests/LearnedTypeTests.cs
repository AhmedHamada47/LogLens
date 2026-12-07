using System.Globalization;
using System.Text;
using LogLens.Services;
using LogLens.Services.Learning;
using LogLens.Services.Readers;

namespace LogLens.Tests;

public class LearnedTypeTests
{
    private static List<LogLens.Models.LogEntry> LearnAndRead(string text, out LearnResult result)
    {
        var lines = text.Replace("\r\n", "\n").Split('\n');
        result = PatternLearner.Learn(lines);
        return new LearnedTypeReader("test", result.Definition).Read(lines, new ParseStats()).ToList();
    }

    public static IEnumerable<object[]> Styles() =>
    [
        ["nlog",
            "2026-12-05 10:00:00.1000|INFO|Demo.Api.Program|Started\n2026-12-05 10:00:01.1000|ERROR|Demo.Api.Orders|Order failed\n   at Demo.A()\n2026-12-05 10:00:02.1000|WARN|Demo.Api.Cache|Slow",
            "INFO,ERROR,WARN", "Demo.Api.Program,Demo.Api.Orders,Demo.Api.Cache", "Started,Order failed,Slow"],
        ["log4j",
            "2026-12-05 10:00:00,100 INFO  [main] com.demo.App - Started\n2026-12-05 10:00:01,100 ERROR [http-1] com.demo.Orders - Order failed\njava.lang.IllegalStateException: boom\n\tat com.demo.Orders.save(Orders.java:10)\n2026-12-05 10:00:02,100 WARN  [main] com.demo.Cache - Slow",
            "INFO,ERROR,WARN", "com.demo.App,com.demo.Orders,com.demo.Cache", "Started,Order failed\njava.lang.IllegalStateException: boom,Slow"],
        ["python",
            "2026-12-05 10:00:00,100 - demo.app - INFO - Started\n2026-12-05 10:00:01,100 - demo.orders - ERROR - Order failed\nTraceback (most recent call last):\n  File \"app.py\", line 10, in save\nValueError: boom\n2026-12-05 10:00:02,100 - demo.cache - WARNING - Slow",
            "INFO,ERROR,WARN", "demo.app,demo.orders,demo.cache", "Started,Order failed\nValueError: boom,Slow"],
        ["python-default",
            "INFO:demo.app:Started\nERROR:demo.orders:Order failed\nWARNING:demo.cache:Slow",
            "INFO,ERROR,WARN", "demo.app,demo.orders,demo.cache", "Started,Order failed,Slow"],
        ["syslog",
            "Dec  5 10:00:00 host1 sshd[123]: Accepted password for user\nDec  5 10:00:01 host1 kernel: error: disk failure\nDec  5 10:00:02 host1 cron[44]: warning: job slow",
            "INFO,ERROR,WARN", "sshd,kernel,cron", "Accepted password for user,error: disk failure,warning: job slow"],
        ["nginx-access",
            "10.0.0.1 - - [05/Dec/2026:10:00:00 +0100] \"GET /api/x HTTP/1.1\" 200 512 \"-\" \"curl\"\n10.0.0.2 - - [05/Dec/2026:10:00:01 +0100] \"POST /api/y HTTP/1.1\" 500 12 \"-\" \"curl\"\n10.0.0.3 - - [05/Dec/2026:10:00:02 +0100] \"GET /api/z HTTP/1.1\" 404 0 \"-\" \"curl\"",
            "INFO,ERROR,WARN", ",,", null],
        ["logfmt",
            "time=2026-12-05T10:00:00Z level=info msg=\"Started\" trace_id=t1\ntime=2026-12-05T10:00:01Z level=error msg=\"Order failed\" trace_id=t1\ntime=2026-12-05T10:00:02Z level=warn msg=\"Slow\" trace_id=t2",
            "INFO,ERROR,WARN", ",,", "Started,Order failed,Slow"],
        ["docker-json",
            "{\"log\":\"Started\\n\",\"stream\":\"stdout\",\"time\":\"2026-12-05T10:00:00.1Z\"}\n{\"log\":\"ERROR Order failed\\n\",\"stream\":\"stderr\",\"time\":\"2026-12-05T10:00:01.1Z\"}\n{\"log\":\"WARN Slow\\n\",\"stream\":\"stdout\",\"time\":\"2026-12-05T10:00:02.1Z\"}",
            "INFO,ERROR,WARN", ",,", "Started,ERROR Order failed,WARN Slow"],
        ["nested-json",
            "{\"@timestamp\":\"2026-12-05T10:00:00Z\",\"log\":{\"level\":\"info\",\"logger\":\"demo.app\"},\"message\":\"Started\"}\n{\"@timestamp\":\"2026-12-05T10:00:01Z\",\"log\":{\"level\":\"error\",\"logger\":\"demo.orders\"},\"message\":\"Order failed\",\"error\":{\"stack_trace\":\"at A()\"}}\n{\"@timestamp\":\"2026-12-05T10:00:02Z\",\"log\":{\"level\":\"warn\",\"logger\":\"demo.cache\"},\"message\":\"Slow\"}",
            "INFO,ERROR,WARN", "demo.app,demo.orders,demo.cache", "Started,Order failed,Slow"],
        ["android",
            "12-05 10:00:00.100  1234  1250 I DemoApp: Started\n12-05 10:00:01.100  1234  1250 E DemoApp: Order failed\n12-05 10:00:02.100  1234  1250 W DemoApp: Slow",
            "INFO,ERROR,WARN", "DemoApp,DemoApp,DemoApp", "Started,Order failed,Slow"],
        ["dotnet-console",
            "info: Microsoft.Hosting.Lifetime[0]\n      Now listening\nfail: Demo.Api.Orders[0]\n      Order failed\n      System.Exception: boom\n         at Demo.A()\nwarn: Demo.Api.Cache[0]\n      Slow",
            "INFO,ERROR,WARN", "Microsoft.Hosting.Lifetime,Demo.Api.Orders,Demo.Api.Cache", "Now listening,Order failed\nSystem.Exception: boom,Slow"],
        ["custom-pipe",
            "#1 | 05.12.2026 10:00:00 | I | Demo | Started\n#2 | 05.12.2026 10:00:01 | E | Demo | Order failed\n#3 | 05.12.2026 10:00:02 | W | Demo | Slow",
            "INFO,ERROR,WARN", "Demo,Demo,Demo", "Started,Order failed,Slow"],
    ];

    [Theory]
    [MemberData(nameof(Styles))]
    public void LearnsCommonStyles(string name, string text, string levels, string sources, string? messages)
    {
        var entries = LearnAndRead(text, out var result);
        Assert.True(result.Stats.Score >= 0.99f, $"{name}: score {result.Stats.Score}");
        Assert.Equal(levels, string.Join(",", entries.Select(e => e.Level)));
        Assert.Equal(sources, string.Join(",", entries.Select(e => e.Source)));
        if (messages != null) Assert.Equal(messages, string.Join(",", entries.Select(e => e.Message)));
        if (name != "python-default" && name != "dotnet-console")
            Assert.All(entries, e => Assert.NotEqual(default, e.Timestamp));
    }

    [Fact]
    public void LearnsStackTraceUnderEntry()
    {
        var entries = LearnAndRead(
            "2026-12-05 10:00:00,100 - demo.orders - ERROR - Order failed\nTraceback (most recent call last):\n  File \"app.py\", line 10, in save\nValueError: boom\n2026-12-05 10:00:02,100 - demo.cache - WARNING - Slow", out _);
        Assert.Equal(2, entries.Count);
        Assert.Contains("File \"app.py\", line 10", entries[0].StackTrace);
        Assert.Contains("ValueError: boom", entries[0].StackTrace);
    }

    private const string TeoriBoxBox =
        "┌─ 2026-01-02 10:00:00.100 +01:00 ─── [INF] ─── Demo.Api.Startup ─── CID:aaa111 ─── Thread:4\n" +
        "│  Application started\n" +
        "└──────────────────────────────────────────────────\n" +
        "\n" +
        "┌─ 2026-01-02 10:00:00.200 +01:00 ─── [DBG] ─── Demo.Api.Body ─── Thread:4\n" +
        "│  Body:\n" +
        "│  {\n" +
        "│    \"a\": 1\n" +
        "│  }\n" +
        "└──────────────────────────────────────────────────\n" +
        "\n" +
        "┏━ 2026-01-02 10:00:01.200 +01:00 ━━━ [WRN] ━━━ !! WARNING !! ━━━ Demo.Api.Cache ━━━ CID:bbb222 ━━━ Thread:5\n" +
        "┃  Cache is slow\n" +
        "┗━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━\n" +
        "\n" +
        "╔══ 2026-01-02 10:00:02.300 +01:00 ══ [ERR] ══ !! ERROR !! ══ Demo.Api.Orders\n" +
        "║  CID: ccc333  |  Machine: TESTBOX  |  Thread: 6\n" +
        "║  Order failed\n" +
        "║  ──── Exception ────\n" +
        "║  System.InvalidOperationException: Fake problem\n" +
        "║     at Demo.Api.Orders.Save() in C:\\src\\Orders.cs:line 10\n" +
        "╚══════════════════════════════════════════════════\n" +
        "\n" +
        "╔══ 2026-01-02 10:00:03.000 +01:00 ══ [FTL] ══ !! FATAL !!\n" +
        "║  Host died\n" +
        "╚══════════════════════════════════════════════════\n";

    [Fact]
    public void LearnsTeoriBoxBoxFormat()
    {
        var e = LearnAndRead(TeoriBoxBox, out var result);
        Assert.Equal(1f, result.Stats.Score);
        Assert.Equal("INFO,DEBUG,WARN,ERROR,FATAL", string.Join(",", e.Select(x => x.Level)));
        Assert.Equal("Demo.Api.Startup,Demo.Api.Body,Demo.Api.Cache,Demo.Api.Orders,", string.Join(",", e.Select(x => x.Source)));
        Assert.Equal("aaa111", e[0].CorrelationId);
        Assert.Null(e[1].CorrelationId);
        Assert.Equal("ccc333", e[3].CorrelationId);
        Assert.Equal("Body:\n{\n  \"a\": 1\n}", e[1].Message);
        Assert.StartsWith("Order failed", e[3].Message);
        Assert.Contains("Orders.cs:line 10", e[3].StackTrace);
        Assert.Equal(DateTimeOffset.Parse("2026-01-02 10:00:00.100 +01:00").LocalDateTime, e[0].Timestamp);
    }

    [Fact]
    public void LearnsSerilogCompactJson()
    {
        var e = LearnAndRead(
            "{\"@t\":\"2026-01-02T09:00:00Z\",\"@mt\":\"HTTP {Method} {Path} responded {StatusCode}\",\"Method\":\"GET\",\"Path\":\"/x\",\"StatusCode\":200,\"SourceContext\":\"Demo.Requests\",\"CorrelationId\":\"r1\"}\n" +
            "{\"@t\":\"2026-01-02T09:00:01Z\",\"@mt\":\"User {@User} slow {Ms} ms\",\"@l\":\"Warning\",\"User\":{\"Id\":5},\"Ms\":1500,\"SourceContext\":\"Demo.Cache\"}\n" +
            "{\"@t\":\"2026-01-02T09:00:02Z\",\"@mt\":\"Boom {{x}}\",\"@l\":\"Error\",\"@x\":\"System.Exception: fake\\n   at Demo.A()\",\"SourceContext\":\"Demo.Orders\",\"CorrelationId\":\"r2\"}\n",
            out var result);
        Assert.Equal(LogTypeDefinition.KindJson, result.Definition.Kind);
        Assert.Equal("INFO,WARN,ERROR", string.Join(",", e.Select(x => x.Level)));
        Assert.Equal("HTTP GET /x responded 200", e[0].Message);
        Assert.Equal("User {\"Id\":5} slow 1500 ms", e[1].Message);
        Assert.Equal("Boom {x}", e[2].Message);
        Assert.Equal("Demo.Orders", e[2].Source);
        Assert.Equal("r2", e[2].CorrelationId);
        Assert.Contains("at Demo.A()", e[2].StackTrace);
    }

    [Fact]
    public void LearnsPinoNumericLevels()
    {
        var e = LearnAndRead(
            "{\"level\":30,\"time\":1764928800000,\"msg\":\"started\",\"name\":\"api\"}\n" +
            "{\"level\":50,\"time\":1764928801000,\"msg\":\"db down\",\"name\":\"api\"}\n" +
            "{\"level\":40,\"time\":1764928802000,\"msg\":\"slow\",\"name\":\"api\"}\n", out _);
        Assert.Equal("INFO,ERROR,WARN", string.Join(",", e.Select(x => x.Level)));
        Assert.Equal(DateTimeOffset.FromUnixTimeMilliseconds(1764928800000).LocalDateTime, e[0].Timestamp);
    }

    // ───── Formats generated on the fly: proves the learner reads structure, not a list of known formats ─────

    private record Event(DateTime Time, string Level, string Source, string Message, string? Cid, bool Stack);

    private static readonly Event[] Events =
    [
        new(new DateTime(2026, 10, 21, 9, 0, 1), "INFO", "Shop.Api", "Server started on port 8080", "a1b2c3", false),
        new(new DateTime(2026, 10, 21, 9, 0, 2), "DEBUG", "Shop.Cache", "Cache warmed with 120 items", "a1b2c3", false),
        new(new DateTime(2026, 10, 21, 9, 0, 3), "WARN", "Shop.Cache", "Slow lookup for key products", "d4e5f6", false),
        new(new DateTime(2026, 10, 21, 9, 0, 4), "ERROR", "Shop.Orders", "Payment failed for order 7", "d4e5f6", true),
        new(new DateTime(2026, 10, 21, 9, 0, 5), "INFO", "Shop.Orders", "Order 42 saved for customer", "g7h8i9", false),
        new(new DateTime(2026, 10, 21, 9, 0, 6), "FATAL", "Shop.Api", "Host stopped unexpectedly", "g7h8i9", false),
        new(new DateTime(2026, 10, 21, 9, 0, 7), "INFO", "Shop.Api", "Request finished in 12 ms", "j1k2l3", false),
        new(new DateTime(2026, 10, 21, 9, 0, 8), "WARN", "Shop.Orders", "Retrying delivery for order 9", "j1k2l3", false),
    ];

    private static readonly string[] DateStyles = ["yyyy-MM-dd HH:mm:ss.fff", "yyyy-MM-ddTHH:mm:ss.fff", "yyyy/MM/dd HH:mm:ss", "dd.MM.yyyy HH:mm:ss", "dd/MMM/yyyy:HH:mm:ss"];

    private static readonly Dictionary<string, string[]> LevelStyles = new()
    {
        ["short"] = ["INF", "DBG", "WRN", "ERR", "FTL"],
        ["word"] = ["INFO", "DEBUG", "WARN", "ERROR", "FATAL"],
        ["lower"] = ["info", "debug", "warning", "error", "critical"],
        ["letter"] = ["I", "D", "W", "E", "F"],
        ["bracket"] = ["[INF]", "[DBG]", "[WRN]", "[ERR]", "[FTL]"],
    };

    private static readonly string[] Separators = [" | ", " - ", "\t", " "];

    private static readonly string[][] Orders =
    [
        ["time", "level", "source"], ["time", "source", "level"], ["level", "time", "source"],
        ["level", "source", "time"], ["source", "time", "level"], ["source", "level", "time"]
    ];

    private static string LevelText(string level, string[] style) => level switch
    {
        "INFO" => style[0], "DEBUG" => style[1], "WARN" => style[2], "ERROR" => style[3], _ => style[4]
    };

    [Fact]
    public void LearnsGeneratedFormats()
    {
        var failures = new List<string>();
        int tried = 0;
        foreach (var dateStyle in DateStyles)
        foreach (var (styleName, levelStyle) in LevelStyles)
        foreach (var sep in Separators)
        foreach (var order in Orders)
        foreach (var withCid in new[] { false, true })
        {
            tried++;
            var label = $"date='{dateStyle}' level={styleName} sep='{sep.Replace("\t", "\\t")}' order={string.Join("/", order)} cid={withCid}";
            var sb = new StringBuilder();
            foreach (var ev in Events)
            {
                var cells = order.Select(f => f switch
                {
                    "time" => ev.Time.ToString(dateStyle, CultureInfo.InvariantCulture),
                    "level" => LevelText(ev.Level, levelStyle),
                    _ => ev.Source
                }).ToList();
                if (withCid) cells.Add("cid=" + ev.Cid);
                cells.Add(ev.Message);
                sb.Append(string.Join(sep, cells)).Append('\n');
                if (ev.Stack)
                {
                    sb.Append("System.InvalidOperationException: Card declined\n");
                    sb.Append("   at Shop.Orders.Pay() in C:\\src\\Orders.cs:line 10\n");
                }
            }

            List<LogLens.Models.LogEntry> entries;
            try { entries = LearnAndRead(sb.ToString(), out _); }
            catch (Exception ex) { failures.Add($"{label}: threw {ex.GetType().Name} {ex.Message}"); continue; }

            if (entries.Count != Events.Length) { failures.Add($"{label}: {entries.Count} entries"); continue; }
            for (int i = 0; i < Events.Length; i++)
            {
                var ev = Events[i];
                var e = entries[i];
                string? problem = null;
                if (e.Level != ev.Level) problem = $"level '{e.Level}' != {ev.Level}";
                else if (e.Source != ev.Source) problem = $"source '{e.Source}' != {ev.Source}";
                else if (!e.Message.StartsWith(ev.Message)) problem = $"message '{e.Message}'";
                else if (e.Timestamp != ev.Time) problem = $"time {e.Timestamp:o}";
                else if (withCid && e.CorrelationId != ev.Cid) problem = $"cid '{e.CorrelationId}'";
                else if (ev.Stack && (e.StackTrace == null || !e.StackTrace.Contains("Orders.cs:line 10"))) problem = "stack trace missing";
                if (problem != null) { failures.Add($"{label}: entry {i} {problem}"); break; }
            }
        }

        Assert.True(failures.Count == 0, $"{failures.Count} of {tried} generated formats failed:\n" + string.Join("\n", failures.Take(25)));
    }

    // ───── Saved types in detection ─────

    [Fact]
    public void SavedTypeIsUsedOnUpload()
    {
        var sample = "#1 | 05.12.2026 10:00:00 | I | Demo | Started\n#2 | 05.12.2026 10:00:01 | E | Demo | Order failed\n#3 | 05.12.2026 10:00:02 | W | Demo | Slow";
        var def = PatternLearner.Learn(sample.Split('\n')).Definition;
        var saved = new List<ILogFormatReader> { new LearnedTypeReader("Log type: Pipes", def) };

        var file = "#7 | 06.12.2026 11:00:00 | E | Billing | Invoice failed\n#8 | 06.12.2026 11:00:01 | I | Billing | Invoice sent";
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(file));
        var result = new LogParserService().Parse(stream, null, saved);
        var entries = result.Entries.ToList();

        Assert.Equal("Log type: Pipes", result.FormatName);
        Assert.Equal("ERROR,INFO", string.Join(",", entries.Select(e => e.Level)));
        Assert.Equal("Billing", entries[0].Source);
        Assert.Equal("Invoice failed", entries[0].Message);
    }

    [Fact]
    public void SavedTypeDoesNotTakeOverOtherFiles()
    {
        var def = PatternLearner.Learn(TeoriBoxBox.Split('\n')).Definition;
        var saved = new List<ILogFormatReader> { new LearnedTypeReader("Log type: Box", def) };

        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(
            "2024-01-15 10:30:45 [INF] App - First\n2024-01-15 10:30:46 [ERR] App - Second\n2024-01-15 10:30:47 [WRN] App - Third"));
        var result = new LogParserService().Parse(stream, null, saved);
        Assert.Equal("Classic text", result.FormatName);
        Assert.Equal(3, result.Entries.Count());
    }

    [Fact]
    public void UserRoleOverrideChangesTheReading()
    {
        var text = "2026-12-05 10:00:00 INFO OrdersController Order created\n2026-12-05 10:00:01 WARN UsersController User locked\n2026-12-05 10:00:02 INFO ProductsController Product listed";
        var lines = text.Split('\n');
        var def = PatternLearner.Learn(lines).Definition;

        def.SlotRoles["c0.a2"] = "Source";
        var e = new LearnedTypeReader("t", def).Read(lines, new ParseStats()).ToList();
        Assert.Equal("OrdersController,UsersController,ProductsController", string.Join(",", e.Select(x => x.Source)));
        Assert.Equal("Order created", e[0].Message);
    }

    [Fact]
    public void FieldAfterTheMessageIsReadAsAField()
    {
        var text =
            "#1 | 21.10.2026 09:00:01 | I | Billing.Api | Invoice 42 created | req=abc123\n" +
            "#2 | 21.10.2026 09:00:02 | W | Billing.Cache | Slow lookup for customer 7 | req=abc123\n" +
            "#3 | 21.10.2026 09:00:03 | E | Billing.Orders | Payment failed | req=def456";
        var lines = text.Split('\n');
        var reader = new LearnedTypeReader("t", PatternLearner.Learn(lines).Definition);
        var e = reader.Read(lines, new ParseStats()).ToList();

        Assert.Equal("Invoice 42 created,Slow lookup for customer 7,Payment failed", string.Join(",", e.Select(x => x.Message)));
        Assert.Equal("abc123,abc123,def456", string.Join(",", e.Select(x => x.CorrelationId)));

        var roles = reader.DescribeHeader(lines[0]).Select(x => x.Role).ToList();
        Assert.Equal("Ignore,Time,Level,Source,Message,Message,Message,CorrelationId", string.Join(",", roles));
    }

    [Fact]
    public void LogWithoutDatesSplitsOnEveryUnindentedLine()
    {
        var e = LearnAndRead(
            ">> job:42 ~ started worker alpha\n>> job:42 ~ worker alpha finished 120 rows\n!! job:43 ~ worker beta crashed: out of memory\n>> job:44 ~ started worker gamma", out _);
        Assert.Equal(4, e.Count);
        Assert.DoesNotContain(e, x => x.Source == ">>");
    }

    [Fact]
    public void DefinitionSurvivesSaveAndLoad()
    {
        var def = PatternLearner.Learn(TeoriBoxBox.Split('\n')).Definition;
        def.LevelMap["oops"] = "ERROR";
        def.SlotRoles["c2.a0"] = "Source";

        var camel = System.Text.Json.JsonSerializer.Serialize(def, new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web));
        var back = LogTypeService.Deserialize(camel)!;

        Assert.Equal(def.StartPattern, back.StartPattern);
        Assert.Equal(def.Separator, back.Separator);
        Assert.Equal("ERROR", back.LevelMap["oops"]);
        Assert.Equal("Source", back.SlotRoles["c2.a0"]);
        Assert.Equal(def.StructuredSlots, back.StructuredSlots);
    }

    [Fact]
    public void BadStartPatternIsRejectedNotCrashing()
    {
        var def = new LogTypeDefinition { StartPattern = "([unclosed" };
        Assert.ThrowsAny<ArgumentException>(() => new LearnedTypeReader("bad", def));
    }

    [Fact]
    public void DateFromFileName()
    {
        Assert.Equal(new DateTime(2026, 12, 5), FileNameDate.Extract("teoribox-20261205.log"));
        Assert.Equal(new DateTime(2026, 12, 5), FileNameDate.Extract("app_2026-12-05.txt"));
        Assert.Null(FileNameDate.Extract("app.log"));
        Assert.Null(FileNameDate.Extract("build-20261341.log"));
    }
}
