using System.ComponentModel.DataAnnotations;

namespace CounselLink.API.DTOs;

/// <summary>
/// Shared filter for the monthly report procedures. Maps to the
/// @SchoolYearStart, @ReportMonth, and optional @EmployeeID parameters.
/// </summary>
public class MonthlyReportFilterDto
{
    /// <summary>School year start (year).</summary>
    /// <example>2026</example>
    [Required]
    public int SchoolYearStart { get; set; }

    /// <summary>Report month (1-12).</summary>
    /// <example>9</example>
    [Required]
    [Range(1, 12)]
    public int ReportMonth { get; set; }

    /// <summary>Optional counselor employee id to scope the report.</summary>
    /// <example>EMP0001</example>
    [StringLength(7)]
    public string? EmployeeID { get; set; }
}

/// <summary>Inclusive Philippine appointment dates. An omitted bound is open.</summary>
public sealed class AppointmentReportingFilterDto
{
    public DateOnly? StartDate { get; set; }
    public DateOnly? EndDate { get; set; }
    [StringLength(7)]
    public string? EmployeeID { get; set; }
}

public sealed record AppointmentReportingTotals(int TotalAppointments, int CompletedAppointments, int NoShows);
public sealed record AppointmentReportingMode(int AppointmentTypeID, string ModeOfCounseling, int TotalCompletedSessions);
public sealed record AppointmentReportingConcern(string ConcernType, int FrequencyCount);
public sealed record AppointmentReportingStatusPair(int AppointmentStatusID, int AttendanceStatusID, int AppointmentCount);
public sealed record AppointmentReportingSummary(
    AppointmentReportingTotals Totals,
    IReadOnlyList<AppointmentReportingMode> Modes,
    IReadOnlyList<AppointmentReportingConcern> Concerns,
    IReadOnlyList<AppointmentReportingStatusPair> UnexpectedStatusPairs);
