using System.Text.RegularExpressions;

namespace LogLens.Services.Learning;

// "teoribox-20261205.log", "app_2026-12-05.txt" -> 5 Dec 2026, used when log lines have no date or no year
public static class FileNameDate
{
    private static readonly Regex Pattern = new(@"(?<!\d)(20\d{2})[-_.]?(\d{2})[-_.]?(\d{2})(?!\d)", RegexOptions.Compiled);

    public static DateTime? Extract(string? fileName)
    {
        if (string.IsNullOrEmpty(fileName)) return null;
        var m = Pattern.Match(fileName);
        if (!m.Success) return null;
        int y = int.Parse(m.Groups[1].Value), mo = int.Parse(m.Groups[2].Value), d = int.Parse(m.Groups[3].Value);
        if (mo is < 1 or > 12 || d < 1 || d > DateTime.DaysInMonth(y, mo)) return null;
        return new DateTime(y, mo, d);
    }
}
