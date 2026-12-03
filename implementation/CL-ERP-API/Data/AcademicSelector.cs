using System.Globalization;

namespace CounselLink.Erp.Data;

internal readonly record struct AcademicSelector(int StartYear, string? PeriodKind, bool IncludeAnnual = false)
{
    // Local fixture selectors have a SYN prefix. CalendarAlias is reserved for approved institutional evidence.
    public static AcademicSelector? Parse(string value)
    {
        var parts = value.Split('-');
        if (parts.Length is < 3 or > 4 || parts[0] != "SYN" || parts[1].Length != 4 || parts[2].Length != 4
            || !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var start)
            || !int.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out var end)
            || start is < 1900 or > 2198 || end != start + 1)
            return null;

        if (parts.Length == 3)
            return new AcademicSelector(start, null);

        return parts[3] is "ANNUAL" or "SEM1" or "SEM2" or "SUMMER"
            ? new AcademicSelector(start, parts[3])
            : null;
    }

    public static AcademicSelector? ParsePortal(string value, bool includeAnnual = false)
    {
        if (value.StartsWith("SYN-", StringComparison.Ordinal))
            return Parse(value);

        if (value.Length is < 6 or > 7 || !value.All(char.IsAsciiDigit)
            || !int.TryParse(value.AsSpan(0, 4), NumberStyles.None, CultureInfo.InvariantCulture, out var start)
            || start is < 1900 or > 2198 || !value.AsSpan(4, 2).SequenceEqual(
                ((start + 1) % 100).ToString("D2", CultureInfo.InvariantCulture)))
            return null;

        if (value.Length == 6)
            return new AcademicSelector(start, null);

        return value[6] switch
        {
            '1' => new AcademicSelector(start, "SEM1", includeAnnual),
            '2' => new AcademicSelector(start, "SEM2", includeAnnual),
            '3' => new AcademicSelector(start, "SUMMER"),
            _ => null
        };
    }

    public static string FormatPortal(int startYear, string? periodKind)
    {
        var suffix = periodKind switch
        {
            "SEM1" => "1",
            "SEM2" => "2",
            "SUMMER" => "3",
            null or "ANNUAL" => "",
            _ => throw new ArgumentOutOfRangeException(nameof(periodKind))
        };
        return string.Create(CultureInfo.InvariantCulture, $"{startYear:D4}{(startYear + 1) % 100:D2}{suffix}");
    }
}
