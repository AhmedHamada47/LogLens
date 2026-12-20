using System.ComponentModel.DataAnnotations;

namespace LogLens.Models;

public class LogTypeEditViewModel
{
    public int? Id { get; set; }

    [Required(ErrorMessage = "Give the log type a name."), MaxLength(100)]
    public string Name { get; set; } = string.Empty;

    public bool Enabled { get; set; } = true;

    public string? DefinitionJson { get; set; }

    public string? SampleText { get; set; }
}
