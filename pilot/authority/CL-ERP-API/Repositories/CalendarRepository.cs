using CounselLink.Erp.Data;

namespace CounselLink.Erp.Repositories;

public sealed class CalendarRepository(ErpDatabase database)
{
    private const string CollegePeriods = """
        SELECT CONVERT(int, y.StartYear) AS StartYear, p.PeriodKind,
               CONVERT(char(10), p.StartDate, 23) AS StartDate, CONVERT(char(10), p.EndDate, 23) AS EndDate
        FROM academic.AcademicPeriod AS p
        JOIN academic.SchoolYear AS y ON y.SchoolYearID = p.SchoolYearID
        WHERE p.ProgramLevelCode = 'COLLEGE'
        """;

    private const string SettingsSql = """
        SELECT DISTINCT CONVERT(int, y.StartYear) AS StartYear, p.PeriodKind,
               CONVERT(char(10), COALESCE(p.StartDate, y.StartDate), 23) AS StartDate,
               CONVERT(char(10), COALESCE(p.EndDate, y.EndDate), 23) AS EndDate
        FROM academic.SchoolYear AS y
        LEFT JOIN academic.AcademicPeriod AS p ON p.SchoolYearID = y.SchoolYearID AND p.PeriodKind = @PeriodKind
          AND (p.ProgramLevelCode = 'COLLEGE' OR (@PeriodKind = 'ANNUAL' AND p.ProgramLevelCode IN ('ELEM', 'JHS')))
        WHERE y.StartYear = @StartYear AND (@PeriodKind IS NULL OR p.PeriodID IS NOT NULL);
        """;

    internal sealed record Period(int StartYear, string? PeriodKind, string StartDate, string EndDate)
    {
        public string PortalCode => AcademicSelector.FormatPortal(StartYear, PeriodKind);
    }

    internal Task<List<Period>> ActiveAsync(DateOnly asOf, CancellationToken ct)
        => database.QueryAsync<Period>(CollegePeriods + " AND p.StartDate <= @AsOf AND @AsOf < p.EndDate;",
            new { AsOf = asOf.ToDateTime(TimeOnly.MinValue) }, ct);

    internal Task<List<Period>> OptionsAsync(CancellationToken ct)
        => database.QueryAsync<Period>(CollegePeriods + " ORDER BY p.StartDate DESC, p.PeriodID;", null, ct);

    internal Task<List<Period>> SettingsAsync(AcademicSelector selector, CancellationToken ct)
        => database.QueryAsync<Period>(SettingsSql, new { selector.StartYear, selector.PeriodKind }, ct);
}
