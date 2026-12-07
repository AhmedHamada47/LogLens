using System.Text;
using LogLens.Services;

namespace LogLens.Tests;

public class FormatReaderTests
{
    private static (List<LogLens.Models.LogEntry> entries, string? format) Parse(string text)
    {
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(text));
        var result = new LogParserService().Parse(stream);
        return (result.Entries.ToList(), result.FormatName);
    }

    [Fact]
    public void ForcedFormat_OverridesDetection()
    {
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(BoxSample));
        var result = new LogParserService().Parse(stream, "Plain text (fallback)");
        Assert.Equal("Plain text (fallback)", result.FormatName);
        Assert.True(result.Entries.Count() > 4);
    }

    [Fact]
    public void UnknownForcedFormat_FallsBackToDetection()
    {
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(BoxSample));
        var result = new LogParserService().Parse(stream, "No such format");
        Assert.Equal("TeoriBox box-drawn", result.FormatName);
    }

    private const string BoxSample =
        "┌─ 2026-01-02 10:00:00.100 +01:00 ─── [INF] ─── Demo.Api.Startup ─── CID:aaa111 ─── Thread:4\n" +
        "│  Application started\n" +
        "│  second line\n" +
        "└──────────────────────────────────────────────────\n" +
        "\n" +
        "┏━ 2026-01-02 10:00:01.200 +01:00 ━━━ [WRN] ━━━ !! WARNING !! ━━━ Demo.Api.Cache ━━━ CID:bbb222 ━━━ Thread:5\n" +
        "┃  Cache is slow\n" +
        "┗━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━\n" +
        "\n" +
        "╔══ 2026-01-02 10:00:02.300 +01:00 ══ [ERR] ══ !! ERROR !! ══ Demo.Api.Orders\n" +
        "║  CID: ccc333  |  Machine: TESTBOX  |  Thread: 6\n" +
        "║  Order failed\n" +
        "║  ──── Exception ────\n" +
        "║  System.InvalidOperationException: Fake problem\n" +
        "║     at Demo.Api.Orders.Save() in C:\\src\\Orders.cs:line 10\n" +
        "╚══════════════════════════════════════════════════\n" +
        "\n" +
        "┌─ 2026-01-02 10:00:03.000 +01:00 ─── [INF] ─── SECURITY ─── CID:ddd444\n" +
        "│  Login ok\n" +
        "└──────────────────────────────────────────────────\n";

    [Fact]
    public void Box_DetectsFormat()
    {
        var (_, format) = Parse(BoxSample);
        Assert.Equal("TeoriBox box-drawn", format);
    }

    [Fact]
    public void Box_ParsesAllLevelsAndFields()
    {
        var (e, _) = Parse(BoxSample);
        Assert.Equal(4, e.Count);

        Assert.Equal("INFO", e[0].Level);
        Assert.Equal("Demo.Api.Startup", e[0].Source);
        Assert.Equal("aaa111", e[0].CorrelationId);
        Assert.Contains("Application started", e[0].Message);
        Assert.Contains("second line", e[0].Message);

        Assert.Equal("WARN", e[1].Level);
        Assert.Equal("Demo.Api.Cache", e[1].Source);
        Assert.Equal("bbb222", e[1].CorrelationId);

        Assert.Equal("ERROR", e[2].Level);
        Assert.Equal("Demo.Api.Orders", e[2].Source);
        Assert.Equal("ccc333", e[2].CorrelationId);
        Assert.Equal("Order failed", e[2].Message);
        Assert.Contains("InvalidOperationException", e[2].StackTrace);
        Assert.Contains("Orders.cs:line 10", e[2].StackTrace);

        Assert.Equal("SECURITY", e[3].Source);
    }

    [Fact]
    public void Box_ConvertsOffsetToLocalTime()
    {
        var (e, _) = Parse(BoxSample);
        var expected = DateTimeOffset.Parse("2026-01-02 10:00:00.100 +01:00").LocalDateTime;
        Assert.Equal(expected, e[0].Timestamp);
    }

    [Fact]
    public void Box_SourceWithoutCid_AndFatalWithoutSource_AndIndentKept()
    {
        var (e, _) = Parse(
            "┌─ 2026-01-02 10:00:00.100 +01:00 ─── [DBG] ─── Demo.Worker ─── Thread:7\n" +
            "│  {\n" +
            "│    \"a\": 1\n" +
            "│  }\n" +
            "└──────────────────────────────────────────────────\n" +
            "┏━ 2026-01-02 10:00:01.000 +01:00 ━━━ [WRN] ━━━ !! WARNING !! ━━━ CID:x1 ━━━ Thread:7\n" +
            "┃  no source\n" +
            "┗━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━\n" +
            "╔══ 2026-01-02 10:00:02.000 +01:00 ══ [FTL] ══ !! FATAL !!\n" +
            "║  Host died\n" +
            "╚══════════════════════════════════════════════════\n");
        Assert.Equal(3, e.Count);
        Assert.Equal("Demo.Worker", e[0].Source);
        Assert.Contains("\n  \"a\": 1", e[0].Message);
        Assert.Equal("", e[1].Source);
        Assert.Equal("x1", e[1].CorrelationId);
        Assert.Equal("", e[2].Source);
    }

    [Fact]
    public void Clef_RendersOperatorsAlignmentAndEscapes()
    {
        var (e, _) = Parse(
            "{\"@t\":\"2026-01-02T09:00:00Z\",\"@mt\":\"User {@User} kind {$Kind} id {Id,5} literal {{x}}\",\"User\":{\"Id\":5},\"Kind\":\"1.2\",\"Id\":7}\n");
        Assert.Equal("User {\"Id\":5} kind 1.2 id 7 literal {x}", e[0].Message);
    }

    [Fact]
    public void Box_FatalLevel()
    {
        var (e, _) = Parse(
            "╔══ 2026-01-02 10:00:02.300 +01:00 ══ [FTL] ══ !! FATAL !! ══ Demo.Host\n" +
            "║  Host crashed\n" +
            "╚══════════════════════════════════════════════════\n");
        Assert.Single(e);
        Assert.Equal("FATAL", e[0].Level);
        Assert.Equal("Demo.Host", e[0].Source);
    }

    private const string ClefSample =
        "{\"@t\":\"2026-01-02T09:00:00.1000000Z\",\"@mt\":\"HTTP {Method} {Path} responded {StatusCode}\",\"Method\":\"GET\",\"Path\":\"/api/x\",\"StatusCode\":200,\"SourceContext\":\"Demo.Requests\",\"CorrelationId\":\"r1\"}\n" +
        "{\"@t\":\"2026-01-02T09:00:01Z\",\"@mt\":\"Slow {Ms:0} ms\",\"@l\":\"Warning\",\"Ms\":1500}\n" +
        "{\"@t\":\"2026-01-02T09:00:02Z\",\"@mt\":\"Boom for {User}\",\"@l\":\"Error\",\"User\":\"u\\\"q\",\"@x\":\"System.Exception: fake\\n   at Demo.A()\"}\n";

    [Fact]
    public void Clef_DetectsAndRendersTemplates()
    {
        var (e, format) = Parse(ClefSample);
        Assert.Equal("Serilog compact JSON (CLEF)", format);
        Assert.Equal(3, e.Count);

        Assert.Equal("INFO", e[0].Level);
        Assert.Equal("HTTP GET /api/x responded 200", e[0].Message);
        Assert.Equal("Demo.Requests", e[0].Source);
        Assert.Equal("r1", e[0].CorrelationId);

        Assert.Equal("WARN", e[1].Level);
        Assert.Equal("Slow 1500 ms", e[1].Message);

        Assert.Equal("ERROR", e[2].Level);
        Assert.Equal("Boom for u\"q", e[2].Message);
        Assert.Contains("at Demo.A()", e[2].StackTrace);
    }

    [Fact]
    public void Clef_UtcConvertedToLocal()
    {
        var (e, _) = Parse(ClefSample);
        Assert.Equal(DateTimeOffset.Parse("2026-01-02T09:00:00.1Z").LocalDateTime, e[0].Timestamp);
    }

    [Fact]
    public void GenericJson_CommonKeys()
    {
        var (e, format) = Parse(
            "{\"timestamp\":\"2026-01-02T09:00:00Z\",\"level\":\"error\",\"msg\":\"db down\",\"logger\":\"Demo.Db\",\"traceId\":\"t1\",\"exception\":\"X: y\"}\n" +
            "{\"time\":\"2026-01-02T09:00:01Z\",\"severity\":\"WARNING\",\"message\":\"retry\"}\n" +
            "{\"time\":\"2026-01-02T09:00:02Z\",\"message\":\"ok\"}\n");
        Assert.Equal("JSON lines", format);
        Assert.Equal(3, e.Count);
        Assert.Equal("ERROR", e[0].Level);
        Assert.Equal("db down", e[0].Message);
        Assert.Equal("Demo.Db", e[0].Source);
        Assert.Equal("t1", e[0].CorrelationId);
        Assert.Equal("X: y", e[0].StackTrace);
        Assert.Equal("WARN", e[1].Level);
        Assert.Equal("INFO", e[2].Level);
    }

    [Fact]
    public void GenericJson_ArrayFile()
    {
        var (e, _) = Parse(
            "[\n" +
            "  {\"timestamp\":\"2026-01-02T09:00:00Z\",\"level\":\"info\",\"message\":\"a\"},\n" +
            "  {\"timestamp\":\"2026-01-02T09:00:01Z\",\"level\":\"error\",\"message\":\"b\"}\n" +
            "]\n");
        Assert.Equal(2, e.Count);
        Assert.Equal("ERROR", e[1].Level);
    }

    [Fact]
    public void TimeOnly_SerilogConsole()
    {
        var (e, format) = Parse(
            "[10:00:01 INF] Started\n" +
            "[10:00:02 WRN] Slow\n" +
            "[10:00:03 ERR] Failed\n" +
            "System.Exception: fake\n" +
            "   at Demo.B()\n");
        Assert.Equal("Time-only text (Serilog console)", format);
        Assert.Equal(3, e.Count);
        Assert.Equal("ERROR", e[2].Level);
        Assert.Contains("at Demo.B()", e[2].StackTrace);
        Assert.Equal(new TimeSpan(10, 0, 1), e[0].Timestamp.TimeOfDay);
    }

    [Fact]
    public void IsoTDates()
    {
        var (e, _) = Parse(
            "2026-01-02T10:00:00Z INFO one\n" +
            "2026-01-02T10:00:01Z ERROR two\n");
        Assert.Equal(2, e.Count);
        Assert.Equal("ERROR", e[1].Level);
    }

    [Fact]
    public void DayFirstDates()
    {
        var (e, _) = Parse(
            "21/10/2026 10:00:00 INFO one\n" +
            "21/10/2026 10:00:01 WARN two\n");
        Assert.Equal(2, e.Count);
        Assert.Equal("WARN", e[1].Level);
        Assert.Equal(21, e[0].Timestamp.Day);
        Assert.Equal(10, e[0].Timestamp.Month);
    }

    [Fact]
    public void UnknownFormat_FallsBackToPlainText()
    {
        var (e, format) = Parse(
            "something happened\n" +
            "an ERROR occurred here\n" +
            "warning: disk low\n");
        Assert.Equal("Plain text (fallback)", format);
        Assert.Equal(3, e.Count);
        Assert.Equal("INFO", e[0].Level);
        Assert.Equal("ERROR", e[1].Level);
        Assert.Equal("WARN", e[2].Level);
    }
}
