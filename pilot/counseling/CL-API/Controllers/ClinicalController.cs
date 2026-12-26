using CounselLink.API.Authorization;
using CounselLink.API.DTOs;
using CounselLink.API.Repositories;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;

namespace CounselLink.API.Controllers;

[ApiController]
[Route("api/clinical")]
public class ClinicalController : ControllerBase
{
    private readonly IClinicalRepository _repository;
    private int[] Authorized => (int[])HttpContext.Items[CounselingAccessFilter.ReportCaseIds]!;
    private string ActorId => PolicyGate.Get(HttpContext).Actor.Id;

    public ClinicalController(IClinicalRepository repository) => _repository = repository;

    /// <summary>POST /api/clinical/sessions -> dbo.spCounselingSession_Insert (defaults to Counseling = 3).</summary>
    [CounselingAccess(CounselingPolicy.Clinical)]
    [HttpPost("sessions")]
    public async Task<IActionResult> InsertSession([FromBody] CounselingSessionDto dto)
    {
        if (dto.AppointmentID <= 0 || (dto.EmployeeID is not null && !AppointmentInput.CanBindId(dto.EmployeeID)) ||
            (dto.IDNumber is not null && !AppointmentInput.CanBindId(dto.IDNumber)) ||
            dto.SessionTypeID is not (null or 1 or 2 or 3) || !ClinicalInput.Report(dto.GeneralNotes))
            return ClinicalWriteErrors.Invalid("Provide a valid appointment, session type and report.");
        try
        {
            var result = await _repository.InsertSessionAsync(dto);
            return result.NewId > 0 ? Ok(result) : ClinicalWriteErrors.IncompleteWrite(result.Message);
        }
        catch (ArgumentException) { return ClinicalWriteErrors.Invalid("Enter valid actual session times on the reported date, with end after start."); }
        catch (SqlException ex) { return ClinicalWriteErrors.FromSql(ex); }
    }

    /// <summary>GET /api/clinical/sessions -> dbo.spCounselingSession_Select</summary>
    [CounselingAccess(CounselingPolicy.Clinical)]
    [HttpGet("sessions")]
    [ProducesResponseType<IEnumerable<CounselingSessionResponse>>(200)]
    public async Task<IActionResult> SelectSessions([FromQuery] CounselingSessionFilterDto filter)
    {
        try { return Ok(await _repository.SelectSessionsAsync(filter, Authorized, ActorId)); }
        catch (SqlException ex) { return ClinicalWriteErrors.FromSql(ex); }
    }

    /// <summary>POST /api/clinical/assessments -> dbo.spStudentAssessment_Insert (monitoring/follow-up flags).</summary>
    [CounselingAccess(CounselingPolicy.Clinical)]
    [HttpPost("assessments")]
    public async Task<IActionResult> InsertAssessment([FromBody] StudentAssessmentDto dto)
    {
        if (dto.SessionID <= 0 || dto.SpecialistReferralID is <= 0 || !ClinicalInput.CanBindText(dto.ProgressNotes))
            return ClinicalWriteErrors.Invalid("Provide a valid session and assessment.");
        try
        {
            var result = await _repository.InsertAssessmentAsync(dto);
            return result.NewId > 0 ? Ok(result) : ClinicalWriteErrors.IncompleteWrite(result.Message);
        }
        catch (SqlException ex) { return ClinicalWriteErrors.FromSql(ex); }
    }

    /// <summary>PUT /api/clinical/assessments/{assessmentId} -> dbo.spStudentAssessment_Update</summary>
    [CounselingAccess(CounselingPolicy.Clinical)]
    [HttpPut("assessments/{assessmentId:int}")]
    public async Task<IActionResult> UpdateAssessment(int assessmentId, [FromBody] StudentAssessmentUpdateDto dto)
    {
        try { return Ok(await _repository.UpdateAssessmentAsync(assessmentId, dto)); }
        catch (SqlException ex) { return BadRequest(new { error = ex.Message }); }
    }

    /// <summary>GET /api/clinical/assessments -> dbo.spStudentAssessment_Select</summary>
    [CounselingAccess(CounselingPolicy.Clinical)]
    [HttpGet("assessments")]
    public async Task<IActionResult> SelectAssessments([FromQuery] StudentAssessmentFilterDto filter)
    {
        try { return Ok(await _repository.SelectAssessmentsAsync(filter, Authorized, ActorId)); }
        catch (SqlException ex) { return BadRequest(new { error = ex.Message }); }
    }

    /// <summary>GET /api/clinical/monitoring -> dbo.spClinicalMonitoring_Select (only flagged assessments, with student and session).</summary>
    [CounselingAccess(CounselingPolicy.Clinical)]
    [HttpGet("monitoring")]
    public async Task<IActionResult> SelectMonitoring([FromQuery] ClinicalTrackingFilterDto filter)
    {
        try { return Ok(await _repository.SelectMonitoringAsync(filter, Authorized, ActorId)); }
        catch (SqlException ex) { return BadRequest(new { error = ex.Message }); }
    }

    /// <summary>GET /api/clinical/follow-up-needs -> dbo.spClinicalFollowUpNeeds_Select (assessments flagged as needing follow-up).</summary>
    [CounselingAccess(CounselingPolicy.Clinical)]
    [HttpGet("follow-up-needs")]
    public async Task<IActionResult> SelectFollowUpNeeds([FromQuery] ClinicalTrackingFilterDto filter)
    {
        try { return Ok(await _repository.SelectFollowUpNeedsAsync(filter, Authorized, ActorId)); }
        catch (SqlException ex) { return BadRequest(new { error = ex.Message }); }
    }

    /// <summary>Creates an unscheduled historical follow-up action (defaults status to Pending).</summary>
    /// <remarks>Deprecated for scheduling. Use POST /api/follow-ups to reserve a managed follow-up slot. Unscheduled action creation remains supported.</remarks>
    [Obsolete("Deprecated for scheduling. Unscheduled action creation remains supported. Use POST /api/follow-ups for scheduling.")]
    [CounselingAccess(CounselingPolicy.Clinical)]
    [HttpPost("follow-ups")]
    public async Task<IActionResult> InsertFollowUp([FromBody] SessionFollowUpDto dto)
    {
        try { return Ok(await _repository.InsertFollowUpAsync(dto)); }
        catch (SqlException ex) { return BadRequest(new { error = ex.Message }); }
    }

    /// <summary>Edits an unscheduled historical follow-up action.</summary>
    /// <remarks>Managed follow-up edits return 409 with code managed_follow_up_edit_forbidden. Use the dedicated managed workflow.</remarks>
    [CounselingAccess(CounselingPolicy.Clinical)]
    [HttpPut("follow-ups/{followUpId:int}")]
    public async Task<IActionResult> UpdateFollowUp(int followUpId, [FromBody] SessionFollowUpUpdateDto dto)
    {
        try { return Ok(await _repository.UpdateFollowUpAsync(followUpId, dto)); }
        catch (SqlException ex) when (ScheduleWriteErrors.FromSql(ex.Number) is not null)
        { return ScheduleWriteErrors.FromSql(ex.Number)!; }
        catch (SqlException)
        { return ScheduleWriteErrors.Result(500, "follow_up_update_failed", "The follow-up could not be updated."); }
    }

    /// <summary>GET /api/clinical/follow-ups -> dbo.spSessionFollowUp_Select</summary>
    [CounselingAccess(CounselingPolicy.Clinical)]
    [HttpGet("follow-ups")]
    public async Task<IActionResult> SelectFollowUps([FromQuery] SessionFollowUpFilterDto filter)
    {
        try { return Ok(await _repository.SelectFollowUpsAsync(filter, Authorized, ActorId)); }
        catch (SqlException ex) { return BadRequest(new { error = ex.Message }); }
    }

    /// <summary>GET /api/clinical/follow-ups/details -> dbo.spClinicalFollowUpDetails_Select (joined to student/session).</summary>
    [CounselingAccess(CounselingPolicy.Clinical)]
    [HttpGet("follow-ups/details")]
    public async Task<IActionResult> SelectFollowUpDetails([FromQuery] ClinicalFollowUpDetailsFilterDto filter)
    {
        try { return Ok(await _repository.SelectFollowUpDetailsAsync(filter, Authorized, ActorId)); }
        catch (SqlException ex) { return BadRequest(new { error = ex.Message }); }
    }
}
