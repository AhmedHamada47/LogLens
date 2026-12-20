using System.Globalization;
using System.Text.RegularExpressions;

namespace LogLens.Services.Learning;

// Finds a date/time anywhere in a line, in many styles. Times with an offset are converted to local time.
public static class TimestampFinder
{
    private const string Frac = @"(?:[.,]\d{1,9})?";
    private const string Offset = @"(?:\s?(?:Z|[+-]\d{2}:?\d{2}))?";

    private static readonly Regex[] Patterns =
    [
        // 0: 2026-12-05 10:00:00.123 +01:00 / 2026-12-05T10:00:00Z
        new(@"(?<!\d)(?<y>\d{4})-(?<mo>\d{2})-(?<d>\d{2})[T ](?<h>\d{2}):(?<mi>\d{2})(?::(?<s>\d{2})(?<f>" + Frac + @"))?(?<o>" + Offset + ")", RegexOptions.Compiled),
        // 1: 2026/12/05 10:00:00
        new(@"(?<!\d)(?<y>\d{4})/(?<mo>\d{2})/(?<d>\d{2})[T ](?<h>\d{2}):(?<mi>\d{2}):(?<s>\d{2})(?<f>" + Frac + @")(?<o>" + Offset + ")", RegexOptions.Compiled),
        // 2: 05.12.2026 10:00:00 / 05/12/2026 10:00:00 / 05-12-2026 10:00:00 (day or month first, learned)
        new(@"(?<!\d)(?<a>\d{1,2})[./-](?<b>\d{1,2})[./-](?<y>\d{4})[T ,]\s?(?<h>\d{1,2}):(?<mi>\d{2})(?::(?<s>\d{2})(?<f>" + Frac + @"))?(?<o>" + Offset + ")", RegexOptions.Compiled),
        // 3: 05/Dec/2026:10:00:00 +0100 (web server logs)
        new(@"(?<!\d)(?<d>\d{1,2})/(?<mon>[A-Za-z]{3})/(?<y>\d{4}):(?<h>\d{2}):(?<mi>\d{2}):(?<s>\d{2})(?<f>)(?<o>" + Offset + ")", RegexOptions.Compiled),
        // 4: 5 Dec 2026 10:00:00 / Dec 5, 2026 10:00:00
        new(@"(?<![A-Za-z])(?:(?<d>\d{1,2})\s(?<mon>[A-Za-z]{3})[a-z]*\s|(?<mon>[A-Za-z]{3})[a-z]*\s(?<d>\d{1,2}),?\s)(?<y>\d{4})\s(?<h>\d{2}):(?<mi>\d{2}):(?<s>\d{2})(?<f>" + Frac + @")(?<o>" + Offset + ")", RegexOptions.Compiled),
        // 5: Dec  5 10:00:00 (syslog, no year)
        new(@"(?<![A-Za-z])(?<mon>[A-Za-z]{3})\s{1,2}(?<d>\d{1,2})\s(?<h>\d{2}):(?<mi>\d{2}):(?<s>\d{2})(?<f>" + Frac + ")(?<o>)", RegexOptions.Compiled),
        // 6: 12-05 10:00:00.100 (Android, month-day, no year)
        new(@"(?<![\d-])(?<mo>\d{2})-(?<d>\d{2})\s(?<h>\d{2}):(?<mi>\d{2}):(?<s>\d{2})(?<f>" + Frac + ")(?<o>)", RegexOptions.Compiled),
        // 7: 10:00:00.123 (time only)
        new(@"(?<![\d:])(?<h>\d{2}):(?<mi>\d{2}):(?<s>\d{2})(?<f>" + Frac + @")(?<o>)(?![\d:])", RegexOptions.Compiled),
    ];

    public const int PatternCount = 8;

    private static readonly string[] Months = ["jan", "feb", "mar", "apr", "may", "jun", "jul", "aug", "sep", "oct", "nov", "dec"];

    // Day-first vs month-first evidence for pattern 2: +1 day-first, -1 month-first, 0 unknown
    public static int DayFirstEvidence(string line)
    {
        var m = Patterns[2].Match(line);
        if (!m.Success) return 0;
        int a = int.Parse(m.Groups["a"].Value), b = int.Parse(m.Groups["b"].Value);
        if (a > 12 && b <= 12) return 1;
        if (b > 12 && a <= 12) return -1;
        return 0;
    }

    public static TimestampMatch? Find(string line, DateTime baseDate, bool dayFirst = true, int onlyPattern = -1)
    {
        if (onlyPattern >= 0)
            return TryPattern(onlyPattern, line, baseDate, dayFirst);
        for (int i = 0; i < Patterns.Length; i++)
        {
            var r = TryPattern(i, line, baseDate, dayFirst);
            if (r != null) return r;
        }
        return null;
    }

    // A whole value (JSON field) that is a date: also accepts Unix seconds/milliseconds
    public static DateTime? ParseValue(string value, DateTime baseDate, bool dayFirst = true)
    {
        var v = value.Trim();
        if (v.Length >= 10 && v.Length <= 13 && long.TryParse(v, out var n))
            return FromEpoch(n);
        if (double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) && v.Contains('.') && d > 946684800 && d < 4102444800)
            return DateTimeOffset.FromUnixTimeMilliseconds((long)(d * 1000)).LocalDateTime;
        var m = Find(v, baseDate, dayFirst);
        if (m != null && m.Index <= 1 && m.Length >= v.Length - 2) return m.Value;
        if (DateTimeOffset.TryParse(v, CultureInfo.InvariantCulture, DateTimeStyles.None, out var dto) && v.Length >= 8 && v.Any(char.IsDigit) && v.Contains(':'))
            return dto.Offset == TimeSpan.Zero && !HasZone(v) ? dto.DateTime : dto.LocalDateTime;
        return null;
    }

    public static DateTime? FromEpoch(long n)
    {
        if (n > 946684800 && n < 4102444800) return DateTimeOffset.FromUnixTimeSeconds(n).LocalDateTime;
        if (n > 946684800000 && n < 4102444800000) return DateTimeOffset.FromUnixTimeMilliseconds(n).LocalDateTime;
        return null;
    }

    private static bool HasZone(string v) => v.EndsWith('Z') || Regex.IsMatch(v, @"[+-]\d{2}:?\d{2}$");

    private static TimestampMatch? TryPattern(int id, string line, DateTime baseDate, bool dayFirst)
    {
        var m = Patterns[id].Match(line);
        while (m.Success)
        {
            var value = Build(id, m, baseDate, dayFirst);
            if (value != null) return new TimestampMatch(id, m.Index, m.Length, value.Value);
            m = m.NextMatch();
        }
        return null;
    }

    private static DateTime? Build(int id, Match m, DateTime baseDate, bool dayFirst)
    {
        int Get(string g, int fallback) => m.Groups[g].Success && m.Groups[g].Value.Length > 0 ? int.Parse(m.Groups[g].Value) : fallback;

        int year = Get("y", baseDate.Year);
        int month, day;
        if (id == 2)
        {
            int a = Get("a", 1), b = Get("b", 1);
            bool df = a > 12 || (b <= 12 && dayFirst);
            (day, month) = df ? (a, b) : (b, a);
        }
        else if (m.Groups["mon"].Success && m.Groups["mon"].Value.Length > 0)
        {
            var idx = Array.IndexOf(Months, m.Groups["mon"].Value.ToLowerInvariant());
            if (idx < 0) return null;
            month = idx + 1;
            day = Get("d", 1);
        }
        else
        {
            month = Get("mo", baseDate.Month);
            day = Get("d", baseDate.Day);
        }

        int hour = Get("h", 0), minute = Get("mi", 0), second = Get("s", 0);
        if (month is < 1 or > 12 || day is < 1 or > 31 || hour > 23 || minute > 59 || second > 59) return null;
        if (day > DateTime.DaysInMonth(year, month)) return null;

        long ticks = 0;
        var f = m.Groups["f"].Value;
        if (f.Length > 1)
        {
            var digits = f[1..];
            if (digits.Length > 7) digits = digits[..7];
            ticks = long.Parse(digits.PadRight(7, '0'));
        }

        var local = new DateTime(year, month, day, hour, minute, second).AddTicks(ticks);

        var o = m.Groups["o"].Value.Trim();
        if (o.Length == 0) return local;
        TimeSpan offset;
        if (o == "Z") offset = TimeSpan.Zero;
        else
        {
            var digitsOnly = o.Replace(":", "");
            int sign = digitsOnly[0] == '-' ? -1 : 1;
            int oh = int.Parse(digitsOnly.Substring(1, 2)), om = int.Parse(digitsOnly.Substring(3, 2));
            offset = new TimeSpan(sign * oh, sign * om, 0);
        }
        return new DateTimeOffset(local, offset).LocalDateTime;
    }
}
