using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using LogLens.Controllers;
using LogLens.Data;
using LogLens.Models;
using LogLens.Services;

namespace LogLens.Tests;

// Runs the session filters against a throwaway SQLite file, the way the app stores entries
public class SessionFilterTests : IDisposable
{
    private readonly string _dbPath = Path.Combine(Path.GetTempPath(), $"loglens-test-{Guid.NewGuid():N}.db");
    private readonly AppDbContext _db;
    private readonly int _sessionId;

    public SessionFilterTests()
    {
        _db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite($"Data Source={_dbPath};Pooling=False").Options);
        _db.Database.EnsureCreated();
        var session = new LogSession { Name = "test" };
        _db.LogSessions.Add(session);
        _db.SaveChanges();
        _sessionId = session.Id;

        // Two days; request r1 has 3 entries, r2 has 2; one entry has no request id
        Add("2026-11-24T23:59:00.000", "INFO", "Microsoft.EntityFrameworkCore.Database.Command", "Executed DbCommand 1", "r1");
        Add("2026-11-25T06:45:01.000", "ERROR", "TeoriBox.API.Middleware", "Request failed", "r1");
        Add("2026-11-25T06:45:02.000", "ERROR", "Serilog.AspNetCore.RequestLoggingMiddleware", "HTTP POST responded 500", "r1");
        Add("2026-11-25T06:46:00.000", "INFO", "Microsoft.EntityFrameworkCore.Database.Command", "Executed DbCommand 2", "r2");
        Add("2026-11-25T06:47:00.000", "WARN", "TeoriBox.API.Cache", "Slow cache", "r2");
        Add("2026-11-25T07:00:00.000", "INFO", "TeoriBox.API.Startup", "Started", null);
    }

    private void Add(string ts, string level, string source, string message, string? cid)
    {
        using var conn = new SqliteConnection(_db.Database.GetConnectionString());
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "INSERT INTO LogEntries (Timestamp, Level, Source, Message, CorrelationId, SessionId) VALUES ($ts, $l, $s, $m, $c, $sid)";
        cmd.Parameters.AddWithValue("$ts", ts);
        cmd.Parameters.AddWithValue("$l", level);
        cmd.Parameters.AddWithValue("$s", source);
        cmd.Parameters.AddWithValue("$m", message);
        cmd.Parameters.AddWithValue("$c", (object?)cid ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$sid", _sessionId);
        cmd.ExecuteNonQuery();
    }

    private LogsController Controller()
    {
        var c = new LogsController(_db, new LogParserService(), NullLogger<LogsController>.Instance,
            new LogTypeService(_db), new MemoryCache(new MemoryCacheOptions()));
        c.ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() };
        return c;
    }

    private async Task<(int total, List<JsonElement> entries)> Entries(string? level = null, string? from = null, string? to = null,
        List<string>? hide = null, bool group = false, string sortOrder = "asc")
    {
        var result = await Controller().EntriesApi(_sessionId, null, level, null, from, to, "Timestamp", sortOrder, 0, 100, false, hide, group);
        var json = JsonSerializer.Serialize(((JsonResult)result).Value);
        var root = JsonDocument.Parse(json).RootElement;
        return (root.GetProperty("totalCount").GetInt32(), root.GetProperty("entries").EnumerateArray().ToList());
    }

    private static string Messages(List<JsonElement> entries) =>
        string.Join("|", entries.Select(e => e.GetProperty("message").GetString()));

    [Fact]
    public async Task NoNewFiltersGivesEverything()
    {
        var (total, entries) = await Entries();
        Assert.Equal(6, total);
        Assert.All(entries, e => Assert.Equal(JsonValueKind.Null, e.GetProperty("groupCount").ValueKind));
    }

    [Fact]
    public async Task HiddenSourcesAreLeftOut()
    {
        var (total, entries) = await Entries(hide: ["Microsoft.EntityFrameworkCore.Database.Command"]);
        Assert.Equal(4, total);
        Assert.DoesNotContain("Executed DbCommand", Messages(entries));
    }

    [Fact]
    public async Task HidingSeveralSourcesWorksWithLevel()
    {
        var (total, entries) = await Entries(level: "ERROR", hide: ["Serilog.AspNetCore.RequestLoggingMiddleware", "TeoriBox.API.Cache"]);
        Assert.Equal(1, total);
        Assert.Equal("Request failed", Messages(entries));
    }

    [Fact]
    public async Task OldTimeOnlyFilterStillComparesTimeOfDay()
    {
        var (total, entries) = await Entries(from: "06:45", to: "06:46");
        Assert.Equal(3, total);
        Assert.Equal("Request failed|HTTP POST responded 500|Executed DbCommand 2", Messages(entries));
    }

    [Fact]
    public async Task DateAndTimeFilterUsesTheDate()
    {
        var (total, entries) = await Entries(from: "2026-11-24T23:00", to: "2026-11-25T06:45");
        Assert.Equal(3, total);
        Assert.Equal("Executed DbCommand 1|Request failed|HTTP POST responded 500", Messages(entries));
    }

    [Fact]
    public async Task InvalidTimeFilterIsIgnored()
    {
        var (total, _) = await Entries(from: "'; DROP TABLE LogEntries; --");
        Assert.Equal(6, total);
    }

    [Fact]
    public async Task GroupByRequestShowsOneRowPerRequest()
    {
        var (total, entries) = await Entries(group: true);
        Assert.Equal(3, total);
        Assert.Equal("Executed DbCommand 1|Executed DbCommand 2|Started", Messages(entries));
        Assert.Equal(3, entries[0].GetProperty("groupCount").GetInt32());
        Assert.Equal(2, entries[1].GetProperty("groupCount").GetInt32());
        Assert.Equal(JsonValueKind.Null, entries[2].GetProperty("groupCount").ValueKind);
    }

    [Fact]
    public async Task GroupByRequestKeepsTheFirstMatchingRow()
    {
        var (total, entries) = await Entries(level: "ERROR", group: true);
        Assert.Equal(1, total);
        Assert.Equal("Request failed", Messages(entries));
        Assert.Equal(3, entries[0].GetProperty("groupCount").GetInt32());
    }

    [Fact]
    public async Task ExportLeavesOutHiddenSources()
    {
        var c = Controller();
        var body = new MemoryStream();
        c.ControllerContext.HttpContext.Response.Body = body;
        await c.Export(_sessionId, "csv", null, null, ["Microsoft.EntityFrameworkCore.Database.Command", "TeoriBox.API.Startup"]);
        var csv = Encoding.UTF8.GetString(body.ToArray());
        Assert.DoesNotContain("Executed DbCommand", csv);
        Assert.DoesNotContain("Started", csv);
        Assert.Contains("Request failed", csv);
        Assert.Contains("Slow cache", csv);
    }

    [Fact]
    public async Task ExportWithoutHiddenSourcesIsUnchanged()
    {
        var c = Controller();
        var body = new MemoryStream();
        c.ControllerContext.HttpContext.Response.Body = body;
        await c.Export(_sessionId, "csv");
        var lines = Encoding.UTF8.GetString(body.ToArray()).Trim().Split('\n');
        Assert.Equal("Timestamp,Level,Source,Message", lines[0]);
        Assert.Equal(7, lines.Length);
    }

    public void Dispose()
    {
        _db.Dispose();
        SqliteConnection.ClearAllPools();
        try { File.Delete(_dbPath); } catch (IOException) { }
    }
}
