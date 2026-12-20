using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using LogLens.Data;
using LogLens.Models;
using LogLens.Services.Learning;
using LogLens.Services.Readers;

namespace LogLens.Services;

public class LogTypeService
{
    public const string NamePrefix = "Log type: ";

    // Case-insensitive so the page can send the definition back in camelCase
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    private readonly AppDbContext _db;

    public LogTypeService(AppDbContext db) => _db = db;

    public static string Serialize(LogTypeDefinition definition) => JsonSerializer.Serialize(definition, JsonOptions);

    public static LogTypeDefinition? Deserialize(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try { return JsonSerializer.Deserialize<LogTypeDefinition>(json, JsonOptions); }
        catch (JsonException) { return null; }
    }

    public static string ReaderName(LogType type) => NamePrefix + type.Name;

    public async Task<List<ILogFormatReader>> GetEnabledReadersAsync(DateTime? baseDate)
    {
        var types = await _db.LogTypes.AsNoTracking().Where(t => t.Enabled).OrderBy(t => t.Name).ToListAsync();
        var readers = new List<ILogFormatReader>();
        foreach (var t in types)
        {
            var def = Deserialize(t.DefinitionJson);
            if (def == null) continue;
            try { readers.Add(new LearnedTypeReader(ReaderName(t), def, baseDate)); }
            catch (ArgumentException) { }
        }
        return readers;
    }

    public async Task<List<string>> GetEnabledNamesAsync() =>
        (await _db.LogTypes.AsNoTracking().Where(t => t.Enabled).OrderBy(t => t.Name).Select(t => t.Name).ToListAsync())
        .Select(n => NamePrefix + n).ToList();
}
