using System.ComponentModel.DataAnnotations;

namespace LogLens.Models;

// A log structure the user taught LogLens. DefinitionJson holds a LogTypeDefinition.
public class LogType
{
    public int Id { get; set; }

    [Required, MaxLength(100)]
    public string Name { get; set; } = string.Empty;

    public bool Enabled { get; set; } = true;

    [Required]
    public string DefinitionJson { get; set; } = "{}";

    // The sample it was learned from, kept so the type can be checked again later
    public string? SampleText { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}
