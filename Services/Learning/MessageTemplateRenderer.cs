using System.Text.RegularExpressions;

namespace LogLens.Services.Learning;

// Fills "{Name}", "{@Name}", "{$Name}", "{Name,10}", "{Name:format}" from the record's fields; "{{" and "}}" become braces
public static class MessageTemplateRenderer
{
    private static readonly Regex Token = new(
        @"\{\{|\}\}|\{[@$]?(?<name>[^{}:,@$\s]+)(?:,-?\d+)?(?::[^{}]*)?\}", RegexOptions.Compiled);

    public static string Render(string template, IReadOnlyDictionary<string, string> fields)
    {
        return Token.Replace(template, m =>
        {
            if (m.Value == "{{") return "{";
            if (m.Value == "}}") return "}";
            return fields.TryGetValue(m.Groups["name"].Value, out var v) ? v : m.Value;
        });
    }

    // At least one "{Name}" whose Name is another field of the same record
    public static bool LooksLikeTemplate(string value, IReadOnlyDictionary<string, string> fields)
    {
        foreach (Match m in Token.Matches(value))
            if (m.Groups["name"].Success && fields.ContainsKey(m.Groups["name"].Value)) return true;
        return false;
    }
}
