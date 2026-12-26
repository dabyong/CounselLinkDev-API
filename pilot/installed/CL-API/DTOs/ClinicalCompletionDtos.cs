using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Text.Json.Serialization;

namespace CounselLink.API.DTOs;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class ClinicalCompletionRequest
{
    [Required] public string? RequestId { get; set; }
    [Required] public string? EmployeeId { get; set; }
    [Required] public string? SessionDate { get; set; }
    public string? SessionStartTime { get; set; }
    public string? SessionEndTime { get; set; }
    public string? StartTime { get; set; }
    public string? EndTime { get; set; }
    [Required] public string? GeneralNotes { get; set; }
    [Required] public string? Outcome { get; set; }
    public int? SpecialistReferralId { get; set; }
}

public sealed class ClinicalCompletionResult
{
    public Guid RequestId { get; set; }
    public int AppointmentId { get; set; }
    public int SessionId { get; set; }
    public int AssessmentId { get; set; }
    public string Message => "Session saved successfully.";
}

public sealed record ClinicalError(string Code, string Message)
{
    public string Error => Message;
}

public sealed class CounselingSessionResponse
{
    [JsonPropertyName("SessionID")] public int SessionID { get; set; }
    [JsonPropertyName("AppointmentID")] public int AppointmentID { get; set; }
    [JsonPropertyName("IDNumber")] public string IDNumber { get; set; } = "";
    [JsonPropertyName("GradeOrYearLevel")] public int? GradeOrYearLevel { get; set; }
    [JsonPropertyName("EmployeeID")] public string EmployeeID { get; set; } = "";
    [JsonPropertyName("ProgramOrCourse")] public string? ProgramOrCourse { get; set; }
    [JsonPropertyName("AppointmentStatusID")] public int AppointmentStatusID { get; set; }
    [JsonPropertyName("SessionDate")] public DateTime SessionDate { get; set; }
    [JsonPropertyName("SessionTypeID")] public int? SessionTypeID { get; set; }
    [JsonPropertyName("GeneralNotes")] public string GeneralNotes { get; set; } = "";
    [JsonPropertyName("SessionStartTime")] public DateTime SessionStartTime { get; set; }
    [JsonPropertyName("SessionEndTime")] public DateTime? SessionEndTime { get; set; }
    [JsonPropertyName("StartTime")] public string StartTime => SessionStartTime.ToString("HH:mm:ss", CultureInfo.InvariantCulture);
    [JsonPropertyName("EndTime")] public string? EndTime => SessionEndTime?.ToString("HH:mm:ss", CultureInfo.InvariantCulture);
}
