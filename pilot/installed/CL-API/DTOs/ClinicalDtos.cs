using System.ComponentModel.DataAnnotations;

namespace CounselLink.API.DTOs;

/// <summary>Input for spCounselingSession_Insert.</summary>
public class CounselingSessionDto
{
    /// <summary>Session id (0 for new).</summary>
    /// <example>0</example>
    public int SessionID { get; set; }

    /// <summary>Related appointment id.</summary>
    /// <example>1001</example>
    [Required]
    public int AppointmentID { get; set; }

    /// <summary>Counselor employee id (derived from the appointment if omitted).</summary>
    /// <example>EMP0001</example>
    public string? EmployeeID { get; set; }

    /// <summary>Student ID number (derived from the appointment if omitted).</summary>
    /// <example>2023001</example>
    public string? IDNumber { get; set; }

    /// <summary>Session type; defaults to 3 (Counseling). 1=For monitoring, 2=Follow-up.</summary>
    /// <example>3</example>
    public int? SessionTypeID { get; set; } = 3;

    /// <summary>Session date (Philippine wall time (legacy Z suffix preserves the clock digits)).</summary>
    /// <example>2026-10-26T08:30:00Z</example>
    [Required]
    public string? SessionDate { get; set; }

    /// <summary>Session start time (Philippine wall time (legacy Z suffix preserves the clock digits)); retained for existing clients.</summary>
    /// <example>2026-10-26T08:30:00Z</example>
    public string? SessionStartTime { get; set; }

    /// <summary>Preferred time-only start field (HH:mm:ss).</summary>
    public string? StartTime { get; set; }

    /// <summary>Preferred time-only end field (HH:mm:ss).</summary>
    public string? EndTime { get; set; }

    /// <summary>Session end time (Philippine wall time (legacy Z suffix preserves the clock digits)).</summary>
    /// <example>2026-10-26T09:15:00Z</example>
    public string? SessionEndTime { get; set; }

    /// <summary>General session notes (required by the procedure).</summary>
    /// <example>Discussed academic goals</example>
    [Required]
    public string GeneralNotes { get; set; } = string.Empty;
}

/// <summary>Filters for spCounselingSession_Select.</summary>
public class CounselingSessionFilterDto
{
    /// <summary>@SearchIDNumber</summary>
    /// <example>2023001</example>
    public string? SearchIDNumber { get; set; }

    /// <summary>@SearchEmployeeID</summary>
    /// <example>EMP0001</example>
    public string? SearchEmployeeID { get; set; }

    /// <summary>@SearchAppointmentID</summary>
    /// <example>1001</example>
    public int? SearchAppointmentID { get; set; }
}

/// <summary>Input for spStudentAssessment_Insert.</summary>
public class StudentAssessmentDto
{
    /// <summary>Assessment id (0 for new).</summary>
    /// <example>0</example>
    public int AssessmentID { get; set; }

    /// <summary>Related session id.</summary>
    /// <example>5001</example>
    [Required]
    public int SessionID { get; set; }

    /// <summary>Progress notes.</summary>
    /// <example>Client showing progress</example>
    public string? ProgressNotes { get; set; }

    /// <summary>Whether a follow-up is needed.</summary>
    /// <example>true</example>
    public bool IsFollowUpNeeded { get; set; }

    /// <summary>Whether the student is flagged for monitoring.</summary>
    /// <example>false</example>
    public bool IsForMonitoring { get; set; }

    /// <summary>Specialist referral id, if any.</summary>
    public int? SpecialistReferralID { get; set; }
}

/// <summary>Update an existing assessment and its monitoring/follow-up flags.</summary>
public class StudentAssessmentUpdateDto
{
    public string? ProgressNotes { get; set; }
    public bool IsFollowUpNeeded { get; set; }
    public bool IsForMonitoring { get; set; }
    public int? SpecialistReferralID { get; set; }
}

/// <summary>Filters for spStudentAssessment_Select.</summary>
public class StudentAssessmentFilterDto
{
    /// <summary>@SearchAssessmentID</summary>
    /// <example>6001</example>
    public int? SearchAssessmentID { get; set; }

    /// <summary>@SearchSessionID</summary>
    /// <example>5001</example>
    public int? SearchSessionID { get; set; }
}

/// <summary>Filter monitoring or follow-up-needed assessments by student and session.</summary>
public class ClinicalTrackingFilterDto
{
    public string? SearchIDNumber { get; set; }
    public string? SearchEmployeeID { get; set; }
    public int? SearchAppointmentID { get; set; }
    public int? SearchSessionID { get; set; }
}

/// <summary>Input for spSessionFollowUp_Insert.</summary>
public class SessionFollowUpDto
{
    /// <summary>Follow-up id (0 for new).</summary>
    /// <example>0</example>
    public int FollowUpID { get; set; }

    /// <summary>Related assessment id (not session id).</summary>
    /// <example>6001</example>
    [Required]
    public int AssessmentID { get; set; }

    /// <summary>Target date (YYYY-MM-DD).</summary>
    /// <example>2026-11-01</example>
    [Required]
    public DateTime TargetDate { get; set; }

    /// <summary>Status: Pending, Completed, or Cancelled. Defaults to Pending.</summary>
    /// <example>Pending</example>
    [RegularExpression("^(Pending|Completed|Cancelled)$")]
    public string? FollowUpStatus { get; set; } = "Pending";

    /// <summary>Action required (required by the procedure).</summary>
    /// <example>Check grade report</example>
    [Required]
    public string ActionRequired { get; set; } = string.Empty;

    /// <summary>Resolution notes, if any.</summary>
    public string? ResolutionNotes { get; set; }
}

/// <summary>Update follow-up status, action and schedule; all required fields must be sent.</summary>
public class SessionFollowUpUpdateDto
{
    /// <summary>Follow-up target date.</summary>
    /// <example>2026-11-01</example>
    [Required]
    public DateTime? TargetDate { get; set; }

    /// <summary>Pending, Completed or Cancelled.</summary>
    /// <example>Completed</example>
    [Required]
    [RegularExpression("^(Pending|Completed|Cancelled)$")]
    public string FollowUpStatus { get; set; } = string.Empty;

    /// <summary>What should be done.</summary>
    /// <example>Check grade report</example>
    [Required]
    public string ActionRequired { get; set; } = string.Empty;

    /// <summary>Summary of the outcome, optional.</summary>
    public string? ResolutionNotes { get; set; }
}

/// <summary>Filters for spSessionFollowUp_Select.</summary>
public class SessionFollowUpFilterDto
{
    /// <summary>@SearchAssessmentID</summary>
    /// <example>6001</example>
    public int? SearchAssessmentID { get; set; }

    /// <summary>@SearchStatus (Pending, Completed, Cancelled).</summary>
    /// <example>Pending</example>
    public string? SearchStatus { get; set; }
}

/// <summary>Filter joined follow-up records by student, counselor, session or status.</summary>
public class ClinicalFollowUpDetailsFilterDto
{
    public string? SearchIDNumber { get; set; }
    public string? SearchEmployeeID { get; set; }
    public int? SearchAppointmentID { get; set; }
    public int? SearchSessionID { get; set; }
    public int? SearchAssessmentID { get; set; }

    /// <summary>Pending, Completed, or Cancelled.</summary>
    public string? SearchStatus { get; set; }
}
