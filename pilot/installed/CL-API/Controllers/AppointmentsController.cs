using Dapper;
using CounselLink.API.Authorization;
using CounselLink.API.DTOs;
using CounselLink.API.Repositories;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;

namespace CounselLink.API.Controllers;

[ApiController]
[Route("api/appointments")]
public class AppointmentsController : ControllerBase
{
    private readonly IAppointmentRepository _repository;
    private readonly ILogger<AppointmentsController> _logger;

    public AppointmentsController(IAppointmentRepository repository, ILogger<AppointmentsController> logger)
    {
        _repository = repository;
        _logger = logger;
    }

    /// <summary>GET /api/appointments -> dbo.spAppointment_Select (with query filters)</summary>
    [CounselingAccess(CounselingPolicy.AppointmentRead)]
    [HttpGet]
    public async Task<IActionResult> Select([FromQuery] AppointmentFilterDto filter)
    {
        var permitted = HttpContext.Items[CounselingAccessFilter.ReportCaseIds] as int[];
        try { return Ok(await _repository.SelectAuthorizedAsync(filter, permitted)); }
        catch (SqlException ex) { return BadRequest(new { error = ex.Message }); }
    }

    /// <summary>POST /api/appointments -> dbo.spAppointment_Insert</summary>
    [CounselingAccess(CounselingPolicy.StudentBooking)]
    [HttpPost]
    public async Task<IActionResult> Insert([FromBody] CreateAppointmentDto dto)
    {
        try
        {
            var result=await _repository.InsertAsync(dto);
            if (result.NewId is >0 && HttpContext.Items[CounselingAccessFilter.BookingEnrollment] is EnrollmentFact fact)
                await HttpContext.RequestServices.GetRequiredService<AppointmentProvenance>().CaptureAssigned(
                    result.NewId.Value,PolicyGate.Get(HttpContext),fact,"student_booking",HttpContext.RequestAborted);
            return Ok(result);
        }
        catch (SqlException ex) { return BookingFailure(ex); }
    }

    /// <summary>PUT /api/appointments/{id} -> dbo.spAppointment_Update</summary>
    [CounselingAccess(CounselingPolicy.Counselor)]
    [HttpPut("{id:int}")]
    public async Task<IActionResult> Update(int id, [FromBody] UpdateAppointmentDto dto)
    {
        try { return Ok(await _repository.UpdateAsync(id, dto)); }
        catch (SqlException ex) when (ex.Number == 53347)
        {
            return Conflict(ClientError("dedicated_no_show_required",
                "Use the dedicated No-Show action to mark a No-Show. This update cannot clear a recorded No-Show."));
        }
        catch (SqlException ex) { return BadRequest(new { error = ex.Message }); }
    }

    /// <summary>Cancel the student's own pending ordinary appointment and preserve its history.</summary>
    [CounselingAccess(CounselingPolicy.StudentCancelOrMaintenance)]
    [HttpDelete("{id:int}")]
    public async Task<IActionResult> Delete(int id)
    {
        if (id <= 0) return BadRequest(ClientError("invalid_input", "A valid appointment ID is required."));
        var actor = PolicyGate.Get(HttpContext).Actor;
        if (!actor.Student) return StatusCode(403);
        try { return Ok(await _repository.CancelStudentAsync(id, actor.Account, actor.Id)); }
        catch (SqlException ex) when (ex.Number == 56404)
        { return NotFound(ClientError("resource_not_found", "Appointment not found.")); }
        catch (SqlException ex) when (ex.Number is 56405 or 56406)
        { return Conflict(ClientError("cancellation_ineligible", "The appointment can no longer be cancelled.")); }
        catch (SqlException ex) { return BookingFailure(ex); }
    }

    /// <summary>PUT /api/appointments/{id}/confirm -> dbo.spConfirmAppointment</summary>
    [CounselingAccess(CounselingPolicy.Counselor)]
    [HttpPut("{id:int}/confirm")]
    public async Task<IActionResult> Confirm(int id, [FromBody] ConfirmAppointmentDto dto)
    {
        if (!AppointmentInput.CanBindId(dto.EmployeeID))
            return BadRequest(ClientError("invalid_counselor_id",
                "Enter a valid counselor ID of up to seven supported characters."));
        try { return Ok(await _repository.ConfirmAsync(id, dto)); }
        catch (SqlException ex) when (ex.Number == 53461)
        {
            return Conflict(ClientError("counselor_confirmation_ineligible",
                "Ordinary counselor confirmation is available for student-initiated, walk-in and referred appointments."));
        }
        catch (SqlException ex) { return BookingFailure(ex); }
    }

    /// <summary>PUT /api/appointments/{id}/student-confirm -> dbo.spStudentConfirmAppointment</summary>
    [CounselingAccess(CounselingPolicy.Student)]
    [HttpPut("{id:int}/student-confirm")]
    public async Task<IActionResult> StudentConfirm(int id, [FromBody] ConditionalStudentConfirmDto dto)
    {
        if (!AppointmentInput.CanBindId(dto.IDNumber))
        {
            return BadRequest(ClientError("invalid_student_id",
                "Enter a valid student ID of up to seven supported characters."));
        }

        var expected = dto.ExpectedSchedule;
        if (expected is null || !AppointmentInput.CanBindId(expected.CounselorId) ||
            !AppointmentInput.TryWallTime($"{expected.Date}T{expected.StartTime}", out var start) ||
            !AppointmentInput.TryWallTime($"{expected.Date}T{expected.EndTime}", out var end) || end <= start)
            return BadRequest(ClientError("invalid_reviewed_schedule", "Provide the counselor and the schedule you reviewed."));

        try { return Ok(await _repository.StudentConfirmAsync(id, dto.IDNumber, new ReviewedSchedule(expected.CounselorId, start, end))); }
        catch (SqlException ex) when (ex.Number == 53460)
        {
            return Conflict(ClientError("student_confirmation_ineligible",
                "Only counselor-initiated appointments can be confirmed by the student."));
        }
        catch (SqlException ex) { return BookingFailure(ex); }
    }

    /// <summary>PUT /api/appointments/{id}/complete -> dbo.spCompleteAppointment</summary>
    /// <remarks>Retained for status-only compatibility. Use PUT /api/appointments/{id}/clinical-completion for clinical documentation and attendance together.</remarks>
    [Obsolete("Use PUT /api/appointments/{id}/clinical-completion for new clinical completion workflows.")]
    [CounselingAccess(CounselingPolicy.Counselor)]
    [HttpPut("{id:int}/complete")]
    public async Task<IActionResult> Complete(int id)
    {
        try { return Ok(await _repository.CompleteAsync(id)); }
        catch (SqlException ex) when (ex.Number == 53346)
        {
            return Conflict(ClientError("completion_conflict",
                "This appointment is no longer eligible to be marked as completed. Refresh it and try again."));
        }
        catch (SqlException ex) { return BookingFailure(ex); }
    }

    /// <summary>POST /api/appointments/{id}/reschedule -> dbo.spRescheduleAppointment</summary>
    /// <remarks>Use POST /api/appointments/{id}/reschedule-v2/proposals for new proposals. Legacy acceptance and history remain available.</remarks>
    [Obsolete("Use POST /api/appointments/{id}/reschedule-v2/proposals for new proposals.")]
    [CounselingAccess(CounselingPolicy.Counselor)]
    [HttpPost("{id:int}/reschedule")]
    public async Task<IActionResult> Reschedule(int id, [FromBody] RescheduleDto dto)
    {
        try { return Ok(await _repository.RescheduleAsync(id, dto)); }
        catch (ArgumentException ex) { return BadRequest(new { error = ex.Message }); }
        catch (SqlException ex) { return BookingFailure(ex); }
    }

    /// <summary>PUT /api/appointments/{id}/accept-reschedule -> dbo.spStudentAcceptReschedule</summary>
    [CounselingAccess(CounselingPolicy.Student)]
    [HttpPut("{id:int}/accept-reschedule")]
    public async Task<IActionResult> AcceptReschedule(int id, [FromBody] StudentIdNumberDto dto)
    {
        try { return Ok(await _repository.AcceptRescheduleAsync(id, dto.IDNumber)); }
        catch (SqlException ex) { return BookingFailure(ex); }
    }

    /// <summary>PUT /api/appointments/{id}/no-show -> dbo.spSetAppointmentNoShow</summary>
    [CounselingAccess(CounselingPolicy.Counselor)]
    [HttpPut("{id:int}/no-show")]
    public async Task<IActionResult> NoShow(int id)
    {
        if (id <= 0)
            return BadRequest(ClientError("invalid_appointment_id", "Enter a valid appointment ID."));

        try
        {
            var result = await _repository.SetNoShowAsync(id);
            if (result.Message == "Appointment attendance marked as No-Show.")
                return Ok(result);

            _logger.LogError("No-Show procedure returned an unexpected result for appointment {AppointmentId}", id);
            return NoShowFailure();
        }
        catch (SqlException ex)
        {
            var scheduleError = ScheduleWriteErrors.FromSql(ex.Number);
            if (scheduleError is not null)
                return scheduleError;
            switch (ex.Number)
            {
                case 53340:
                    return NotFound(ClientError("appointment_not_found", "Appointment not found."));
                case 53341:
                    return Conflict(ClientError("no_show_ineligible",
                        "Only confirmed appointments with pending attendance can be marked as No-Show."));
                case 53342:
                    return Conflict(ClientError("already_no_show", "This appointment is already marked as No-Show."));
                case 53343:
                    return Conflict(ClientError("invalid_scheduled_end",
                        "This appointment has no valid scheduled end time. Review its schedule before marking it as No-Show."));
                case 53344:
                    return Conflict(ClientError("scheduled_end_not_reached",
                        "You can mark this appointment as No-Show only after its scheduled end time has been reached (Philippine time)."));
                case 53349:
                    return Conflict(ClientError("counseling_session_exists",
                        "This appointment already has a recorded counseling session and cannot be marked as No-Show."));
                case 53230:
                    return Conflict(ClientError("appointment_changed", "The appointment changed. Refresh it and try again."));
                default:
                    _logger.LogError(ex, "No-Show update failed for appointment {AppointmentId}", id);
                    return NoShowFailure();
            }
        }
    }

    /// <summary>GET /api/appointments/reschedule-history/permanent -> dbo.spCL_AppointmentRescheduleHistory_Select</summary>
    [CounselingAccess(CounselingPolicy.StudentOrHistorical)]
    [HttpGet("reschedule-history/permanent")]
    public async Task<IActionResult> PermanentRescheduleHistory(
        [FromQuery] int? appointmentId,
        [FromQuery] string? employeeId,
        [FromQuery] string? idNumber)
    {
        if (appointmentId.HasValue && appointmentId.Value <= 0)
            return BadRequest(new { error = "appointmentId must be a positive integer." });

        try
        {
            var actor = PolicyGate.Get(HttpContext).Actor;
            var historyIds = actor.Student ? null : (int[])HttpContext.Items[CounselingAccessFilter.HistoryIds]!;
            return Ok(await _repository.GetAuthorizedProposalHistoryAsync(appointmentId, employeeId, idNumber, historyIds));
        }
        catch (SqlException ex) { return BadRequest(new { error = ex.Message }); }
    }

    /// <summary>GET /api/appointments/reschedule-history returns scoped legacy reschedule rows.</summary>
    [CounselingAccess(CounselingPolicy.Historical)]
    [HttpGet("reschedule-history")]
    public async Task<IActionResult> RescheduleHistory([FromQuery] string? employeeId)
    {
        try
        {
            var actor = PolicyGate.Get(HttpContext).Actor;
            var authorized = (int[])HttpContext.Items[CounselingAccessFilter.ReportCaseIds]!;
            return Ok(await _repository.GetRescheduleHistoryAsync(actor.Id, authorized));
        }
        catch (SqlException ex) { return BadRequest(new { error = ex.Message }); }
    }
    private IActionResult BookingFailure(SqlException ex)
    {
        var scheduledFailure = ScheduleWriteErrors.FromSql(ex.Number);
        if (scheduledFailure is not null)
            return scheduledFailure;

        if (ex.Number is 51940 or 51941 or 51942 or 51970 or 51971 or
            51972 or 51973 or 51974 or 51975 or 52301 or 52302 or 52715)
            return BadRequest(new { error = ex.Message });

        _logger.LogError(ex, "Appointment booking operation failed");
        return ScheduleWriteErrors.Result(500, "schedule_write_failed", "The appointment operation could not be completed.");
    }

    private ObjectResult NoShowFailure() => StatusCode(StatusCodes.Status500InternalServerError,
        ClientError("no_show_failed", "Could not mark this appointment as No-Show. Please try again."));

    private static object ClientError(string code, string message) => new { code, message, error = message };

    // The two local catalogs have independent identity sequences. Never pass these keys to a legacy command.
    [HttpGet("director-transfers")]
    [CounselingAccess(CounselingPolicy.CounselorSelf)]
    public async Task<IActionResult> DirectorTransfers()
    {
        var actor=PolicyGate.Get(HttpContext).Actor;
        if (actor.Student || Request.Query.Count!=0 || HttpContext.Items[CounselingAccessFilter.ScopeDay] is not DateOnly day)
            return StatusCode(403);
        if (HttpContext.RequestServices.GetRequiredService<IConfiguration>()["DirectorIntegration:Enabled"]!="true")
            return NotFound();
        using var db=HttpContext.RequestServices.GetRequiredService<CounselLink.API.Data.IDbConnectionFactory>().CreateConnection();
        const string sql="""
IF DB_NAME()<>'CounselLink_LegacyERP_Recovery' OR @@SERVICENAME<>'SQLEXPRESS'
 OR CONVERT(varchar(30),CONNECTIONPROPERTY('net_transport'))<>'Shared memory'
 OR NOT EXISTS (SELECT 1 FROM sys.extended_properties WHERE class=0 AND name='CounselLink.SmartAspManifestDisposable' AND CONVERT(nvarchar(64),value)='LEGACY-ERP-RECOVERY-20261218')
 OR NOT EXISTS (SELECT 1 FROM CounselLink_DirectorPhase29G.sys.extended_properties WHERE class=0 AND name='CounselLink.DirectorPhase29GDisposable' AND CONVERT(nvarchar(64),value)='DIRECTOR-PHASE29G-HANDSON')
 OR NOT EXISTS (SELECT 1 FROM CounselLink_DirectorPhase29G.clauth.SchemaMigration WHERE VersionKey='021-director-cross-department' AND ScriptSha256=0x9B225BAE4968086DE1427AAC808A712262FA6997F44ED7EE4AFAC4EA5605562E)
 THROW 57120,'Transfer source unavailable',1;
DECLARE @today date=CONVERT(date,DATEADD(hour,8,SYSUTCDATETIME()));
USE [CounselLink_DirectorPhase29G];
SELECT t.AppointmentId AS CaseNumber,e.StudentId,t.Department,CONVERT(char(10),a.AppointmentDate,23) AS ServiceDate,
 CONVERT(char(8),a.StartTime,108) AS Starts,CONVERT(char(8),a.EndTime,108) AS Ends,e.Program,e.Grade
FROM clauth.DirectConfirmedTransfer t
JOIN clauth.AppointmentOwnerEvent o ON o.Id=t.OwnerEventId AND o.AppointmentId=t.AppointmentId AND o.NewOwner=t.NewOwner
 AND o.AccountId=t.DirectorAccount AND o.RequestId=t.RequestId
JOIN dbo.Appointment a ON a.AppointmentId=t.AppointmentId AND a.EmployeeID=t.NewOwner
JOIN clauth.AppointmentScopeEvidence e ON e.AppointmentId=t.AppointmentId AND e.Department=t.Department
 AND e.HistoricalCounselingDepartment=t.Department AND e.SchoolYear=t.SchoolYear AND e.StudentId=a.IDNumber
 AND e.Program=a.ProgramOrCourse AND e.Grade=a.GradeOrYearLevel
JOIN auth.Account u ON u.AccountId=@account AND u.EmployeeId=@employee AND u.State='ACTIVE'
JOIN academic.Enrollment en ON en.EnrollmentID=e.EnrollmentId AND en.IDNumber=e.StudentId COLLATE Latin1_General_100_BIN2
 AND en.StatusCode='ENROLLED' AND en.GradeOrYearLevel=e.Grade
JOIN academic.Program pr ON pr.ProgramID=en.ProgramID AND pr.ProgramCode=e.Program COLLATE Latin1_General_100_BIN2
JOIN academic.Department dep ON dep.DepartmentID=pr.DepartmentID AND dep.DepartmentCode=e.Department COLLATE Latin1_General_100_BIN2
JOIN academic.AcademicPeriod per ON per.PeriodID=en.PeriodID AND per.StartDate<=@today AND per.EndDate>@today
JOIN academic.SchoolYear sy ON sy.SchoolYearID=per.SchoolYearID AND sy.StartDate=e.SchoolYear
WHERE t.NewOwner=@employee AND t.SchoolYear=@start AND a.AppointmentStatusID=2 AND a.AttendanceStatusID=1 AND a.AppointmentTypeID=1
 AND NOT EXISTS(SELECT 1 FROM clauth.AppointmentOwnerEvent h WHERE h.AppointmentId=t.AppointmentId AND h.Id>o.Id)
 AND 1=(SELECT COUNT(*) FROM directory.EmployeeServicePeriod p WHERE p.EmployeeID=u.EmployeeId
     AND p.EffectiveFrom<=@today AND (p.EffectiveTo IS NULL OR p.EffectiveTo>@today))
 AND EXISTS(SELECT 1 FROM directory.EmployeeServicePeriod p JOIN directory.Office office ON office.OfficeID=p.OfficeID
     WHERE p.EmployeeID=u.EmployeeId AND p.EmploymentStatus='ACTIVE' AND office.OfficeCode='GUIDANCE' AND office.IsActive=1
     AND p.EffectiveFrom<=@today AND (p.EffectiveTo IS NULL OR p.EffectiveTo>@today))
 AND EXISTS(SELECT 1 FROM clauth.EffectiveCounselorScope(@today) s WHERE s.EmployeeId=t.NewOwner AND s.SchoolYear=t.SchoolYear
    AND ((s.Department=e.Department AND (s.Program IS NULL OR s.Program=e.Program) AND (s.Grade IS NULL OR s.Grade=e.Grade))
      OR EXISTS(SELECT 1 FROM clauth.CurrentTransferredAppointment x WHERE x.AppointmentId=t.AppointmentId AND x.NewOwner=t.NewOwner AND x.EnrollmentId=e.EnrollmentId)))
ORDER BY a.AppointmentDate,a.StartTime,t.AppointmentId;
""";
        try
        {
            return Ok(await db.QueryAsync<ReceivedAppointment>(new CommandDefinition(sql,
                new {account=actor.Account,employee=actor.Id,start=new DateTime(CounselingScope.AcademicYear(day),8,1)},
                commandTimeout:5,cancellationToken:HttpContext.RequestAborted)));
        }
        catch (SqlException) { return StatusCode(503,new {code="transfer_source_unavailable"}); }
    }

    private sealed record ReceivedAppointment(int CaseNumber,string StudentId,string Department,string ServiceDate,
        string Starts,string Ends,string Program,int Grade);
}
