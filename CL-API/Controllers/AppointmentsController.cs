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

    [CounselingAccess(CounselingPolicy.StudentOrCounselor)]
    [HttpPut("{id:int}/concern")]
    public async Task<IActionResult> EditConcern(int id,[FromBody] EditAppointmentConcern dto)
    {
        if (id<=0 || dto.ConcernTypeID<=0 || string.IsNullOrWhiteSpace(dto.ConcernDescription) ||
            dto.ConcernDescription.Length>1000)
            return BadRequest(ClientError("invalid_input","Select a concern and enter its details."));
        var actor=PolicyGate.Get(HttpContext).Actor;
        try { return Ok(await _repository.EditConcernAsync(id,actor.Id,actor.Student,dto)); }
        catch (SqlException ex) when (ex.Number==51950)
        { return NotFound(ClientError("resource_not_found","Appointment not found.")); }
        catch (SqlException ex) when (ex.Number==51954)
        { return Conflict(ClientError("appointment_changed","Refresh the appointment before editing its concern.")); }
        catch (SqlException ex) when (ex.Number==51953)
        { return BadRequest(ClientError("invalid_input","Select a valid concern.")); }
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

    /// <summary>Legacy reschedule history restricted to the authorized schedule records.</summary>
    [CounselingAccess(CounselingPolicy.Historical)]
    [HttpGet("reschedule-history")]
    public async Task<IActionResult> RescheduleHistory([FromQuery] string? employeeId)
    {
        var historyIds = HttpContext.Items[CounselingAccessFilter.HistoryIds] as int[];
        if (historyIds is null) return StatusCode(503, new { code = "authorization_unavailable" });
        return Ok(await _repository.GetRescheduleHistoryAsync(PolicyGate.Get(HttpContext).Actor.Id, historyIds));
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
}
