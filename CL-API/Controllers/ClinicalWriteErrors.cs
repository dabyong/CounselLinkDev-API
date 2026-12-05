using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;

namespace CounselLink.API.Controllers;

internal static class ClinicalWriteErrors
{
    internal static ObjectResult Invalid(string message) =>
        ScheduleWriteErrors.Result(400, "invalid_clinical_input", message);

    internal static ObjectResult MissingAppointment() =>
        ScheduleWriteErrors.Result(404, "clinical_appointment_not_found", "The appointment could not be found.");

    internal static ObjectResult Unexpected() =>
        ScheduleWriteErrors.Result(500, "clinical_completion_failed", "The clinical operation could not be confirmed.");

    private static ObjectResult Duplicate(string kind) =>
        ScheduleWriteErrors.Result(409, "duplicate_clinical_" + kind, "A clinical " + kind + " already exists.");

    internal static ObjectResult IncompleteWrite(string? message) => message switch
    {
        "Error: Appointment does not exist." => MissingAppointment(),
        "Error: Counseling Session does not exist." => MissingSession(),
        "Duplicate Error: A counseling session already exists for this appointment." => Duplicate("session"),
        "Duplicate Error: An assessment already exists for this counseling session." => Duplicate("assessment"),
        "Error: Session end time must be after session start time." => Invalid("Session end time must be after session start time."),
        _ => Unexpected()
    };

    private static ObjectResult MissingSession() =>
        ScheduleWriteErrors.Result(404, "clinical_session_not_found", "The counseling session could not be found.");

    private static bool Mentions(SqlException error, string constraint) =>
        error.Errors.Cast<SqlError>().Any(item => item.Message.Contains("'" + constraint + "'", StringComparison.Ordinal) ||
            item.Message.Contains("\"" + constraint + "\"", StringComparison.Ordinal));

    internal static ObjectResult FromSql(SqlException error) => error.Number switch
    {
        53500 => Invalid("Provide valid clinical input."),
        53501 => MissingAppointment(),
        53502 => ScheduleWriteErrors.Result(409, "clinical_completion_conflict", "The appointment is no longer eligible for clinical completion."),
        53503 => ScheduleWriteErrors.Result(409, "clinical_request_conflict", "The request identifier was already used with different content."),
        53504 => Duplicate("session"),
        53506 => Invalid("The actual counseling session start and end times must not be in the future."),
        53507 => ScheduleWriteErrors.Result(409, "clinical_appointment_not_started",
            "This appointment cannot be marked as completed because its scheduled time has not started."),
        53348 => ScheduleWriteErrors.Result(409, "session_for_no_show", "A counseling session cannot be recorded for an appointment marked as No-Show."),
        2601 or 2627 when Mentions(error, "UQ_CounselingSession_Appointment") => Duplicate("session"),
        2601 or 2627 when Mentions(error, "UQ_StudentAssessment_Session") => Duplicate("assessment"),
        547 when Mentions(error, "FK_StudentAssessment_Session") => MissingSession(),
        547 when Mentions(error, "FK_CounselingSession_Appointment") => MissingAppointment(),
        547 when Mentions(error, "FK_CounselingSession_SessionType") ||
            Mentions(error, "FK_StudentAssessment_SpecialistReferral") => Invalid("The clinical lookup value is unsupported."),
        53432 or 51914 or 52006 or 52214 or 53105 or 53121 or 1205 or 1222 or -2 =>
            ScheduleWriteErrors.FromSql(error.Number)!,
        _ => Unexpected()
    };
}
