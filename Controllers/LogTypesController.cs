using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using LogLens.Data;
using LogLens.Models;
using LogLens.Services;
using LogLens.Services.Learning;
using LogLens.Services.Readers;

namespace LogLens.Controllers;

[AutoValidateAntiforgeryToken]
public class LogTypesController : Controller
{
    private const int MaxSampleChars = 2 * 1024 * 1024;
    private const int MaxStoredSampleChars = 200 * 1024;
    private const int MaxPreviewEntries = 100;
    private const string SampleCachePrefix = "logtype-sample:";

    private readonly AppDbContext _db;
    private readonly IMemoryCache _cache;

    public LogTypesController(AppDbContext db, IMemoryCache cache)
    {
        _db = db;
        _cache = cache;
    }

    [HttpGet]
    public async Task<IActionResult> Index()
    {
        var types = await _db.LogTypes.AsNoTracking().OrderBy(t => t.Name).ToListAsync();
        var items = types.Select(t => new LogTypeListItem
        {
            Id = t.Id,
            Name = t.Name,
            Kind = KindLabel(LogTypeService.Deserialize(t.DefinitionJson)?.Kind),
            Enabled = t.Enabled,
            UpdatedAt = t.UpdatedAt
        }).ToList();
        return View(items);
    }

    // "sample" is a key to lines kept from an upload that wasn't recognized well
    [HttpGet]
    public IActionResult Create(string? sample)
    {
        var model = new LogTypeEditViewModel();
        if (!string.IsNullOrEmpty(sample) && _cache.TryGetValue(SampleCachePrefix + sample, out string? text))
            model.SampleText = text;
        return View("Edit", model);
    }

    [HttpGet]
    public async Task<IActionResult> Edit(int id)
    {
        var t = await _db.LogTypes.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id);
        if (t == null) return NotFound();
        return View(new LogTypeEditViewModel
        {
            Id = t.Id,
            Name = t.Name,
            Enabled = t.Enabled,
            DefinitionJson = t.DefinitionJson,
            SampleText = t.SampleText
        });
    }

    [HttpPost]
    [RequestFormLimits(ValueLengthLimit = 50 * 1024 * 1024)]
    public IActionResult Learn([FromForm] string? sample, [FromForm] string? fileName)
    {
        var lines = SplitSample(sample);
        if (lines.Count == 0) return BadRequest(new { error = "Paste some log lines first." });

        var baseDate = FileNameDate.Extract(fileName);
        var result = PatternLearner.Learn(lines, baseDate);
        return Json(BuildPreview(result.Definition, lines, baseDate));
    }

    [HttpPost]
    [RequestFormLimits(ValueLengthLimit = 50 * 1024 * 1024)]
    public IActionResult Preview([FromForm] string? sample, [FromForm] string? definitionJson, [FromForm] string? fileName)
    {
        var lines = SplitSample(sample);
        var def = LogTypeService.Deserialize(definitionJson);
        if (lines.Count == 0 || def == null) return BadRequest(new { error = "Nothing to preview yet." });

        var error = Validate(def);
        if (error != null) return BadRequest(new { error });
        return Json(BuildPreview(def, lines, FileNameDate.Extract(fileName)));
    }

    [HttpPost]
    [RequestFormLimits(ValueLengthLimit = 50 * 1024 * 1024)]
    public async Task<IActionResult> Save(LogTypeEditViewModel model)
    {
        model.Name = model.Name?.Trim() ?? "";
        var def = LogTypeService.Deserialize(model.DefinitionJson);
        if (def == null)
            ModelState.AddModelError("", "Detect the pattern first (step 2), then save.");
        else if (Validate(def) is { } error)
            ModelState.AddModelError("", error);

        if (ModelState.IsValid && await _db.LogTypes.AnyAsync(t => t.Name == model.Name && t.Id != (model.Id ?? 0)))
            ModelState.AddModelError(nameof(model.Name), "A log type with this name already exists.");

        if (!ModelState.IsValid) return View("Edit", model);

        LogType? type;
        if (model.Id is int id)
        {
            type = await _db.LogTypes.FirstOrDefaultAsync(t => t.Id == id);
            if (type == null) return NotFound();
        }
        else
        {
            type = new LogType { CreatedAt = DateTime.UtcNow };
            _db.LogTypes.Add(type);
        }

        type.Name = model.Name;
        type.Enabled = model.Enabled;
        type.DefinitionJson = LogTypeService.Serialize(def!);
        var sample = model.SampleText ?? "";
        type.SampleText = sample.Length > MaxStoredSampleChars ? sample[..MaxStoredSampleChars] : sample;
        type.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync();

        TempData["LogTypeMessage"] = $"Saved \"{type.Name}\". Uploads now check it automatically.";
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    public async Task<IActionResult> Toggle(int id)
    {
        var t = await _db.LogTypes.FirstOrDefaultAsync(x => x.Id == id);
        if (t == null) return NotFound();
        t.Enabled = !t.Enabled;
        t.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync();
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    public async Task<IActionResult> Delete(int id)
    {
        var t = await _db.LogTypes.FirstOrDefaultAsync(x => x.Id == id);
        if (t == null) return NotFound();
        _db.LogTypes.Remove(t);
        await _db.SaveChangesAsync();
        TempData["LogTypeMessage"] = $"Deleted \"{t.Name}\". Sessions already uploaded with it are kept.";
        return RedirectToAction(nameof(Index));
    }

    public static string KeepSample(IMemoryCache cache, IReadOnlyList<string> lines)
    {
        var key = Guid.NewGuid().ToString("N");
        cache.Set(SampleCachePrefix + key, string.Join("\n", lines), TimeSpan.FromMinutes(30));
        return key;
    }

    private static List<string> SplitSample(string? sample)
    {
        if (string.IsNullOrWhiteSpace(sample)) return [];
        if (sample.Length > MaxSampleChars) sample = sample[..MaxSampleChars];
        return sample.Replace("\r\n", "\n").Split('\n').Select(l => l.TrimEnd('\r')).ToList();
    }

    private static string? Validate(LogTypeDefinition def)
    {
        try
        {
            _ = new LearnedTypeReader("check", def);
            return null;
        }
        catch (ArgumentException ex)
        {
            return "The start pattern or separator is not a valid regular expression: " + ex.Message;
        }
    }

    private static string KindLabel(string? kind) => kind switch
    {
        LogTypeDefinition.KindJson => "JSON",
        LogTypeDefinition.KindKeyValue => "key=value",
        LogTypeDefinition.KindText => "Text",
        _ => "?"
    };

    private static object BuildPreview(LogTypeDefinition def, List<string> lines, DateTime? baseDate)
    {
        var reader = new LearnedTypeReader("preview", def, baseDate);
        var stats = new ParseStats();
        List<LogEntry> entries;
        string? error = null;
        try
        {
            entries = reader.Read(lines, stats).ToList();
        }
        catch (System.Text.RegularExpressions.RegexMatchTimeoutException)
        {
            entries = [];
            error = "The start pattern is too slow on this sample. Simplify it.";
        }

        return new
        {
            definitionJson = LogTypeService.Serialize(def),
            definition = def,
            error,
            stats = new
            {
                lines = stats.NonEmptyLines,
                entries = stats.Entries,
                unmatched = stats.UnmatchedLines,
                odd = stats.OddLines,
                matchedPercent = stats.MatchedPercent,
                score = (int)Math.Round(stats.Score * 100)
            },
            headerParts = def.Kind == LogTypeDefinition.KindText ? HeaderParts(def, lines, baseDate, entries.FirstOrDefault()) : null,
            fields = def.Kind != LogTypeDefinition.KindText ? RecordFields(def, lines) : null,
            entries = entries.Take(MaxPreviewEntries).Select(e => new
            {
                time = e.Timestamp == default ? "" : e.Timestamp.ToString("yyyy-MM-dd HH:mm:ss.fff"),
                level = e.Level,
                source = e.Source,
                correlationId = e.CorrelationId,
                message = e.Message,
                stackLines = e.StackTrace?.Split('\n').Length ?? 0
            })
        };
    }

    // The first entry's first line, split into the parts the user can label
    private static object? HeaderParts(LogTypeDefinition def, List<string> lines, DateTime? baseDate, LogEntry? first)
    {
        if (first?.RawLine == null) return null;
        var line = lines.FirstOrDefault(l => l.TrimEnd() == first.RawLine || (first.RawLine.Length == 500 && l.StartsWith(first.RawLine)));
        if (line == null) return null;
        line = line.TrimEnd();

        var reader = new LearnedTypeReader("preview", def, baseDate);
        return reader.DescribeHeader(line).Select(x => new
        {
            slot = x.Part.Slot,
            text = x.Part.Text,
            kind = x.Part.Kind.ToString(),
            found = x.Role,
            userSet = def.SlotRoles.ContainsKey(x.Part.Slot)
        }).ToList();
    }

    private static List<string> RecordFields(LogTypeDefinition def, List<string> lines)
    {
        bool json = def.Kind == LogTypeDefinition.KindJson;
        return lines.Where(l => !string.IsNullOrWhiteSpace(l)).Take(500)
            .Select(l => json ? RecordFlattener.FromJson(l) : RecordFlattener.FromKeyValue(l))
            .Where(r => r != null)
            .SelectMany(r => r!.Keys)
            .Distinct()
            .OrderBy(k => k)
            .ToList();
    }
}
