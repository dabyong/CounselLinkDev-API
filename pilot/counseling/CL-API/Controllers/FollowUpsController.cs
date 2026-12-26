using CounselLink.API.Authorization;
using System.Data;
using CounselLink.API.Data;
using Dapper;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;

namespace CounselLink.API.Controllers;

/// <summary>
/// Phase 4: Follow-up scheduling and rescheduling endpoints.
/// Requires the nine Phase 3B dbo.spCL_FollowUp_* stored procedures.
/// Date/time inputs are Philippine local time, WITHOUT a UTC offset.
/// This controller is additive; it does not modify ordinary appointments or drafts.
/// IMPORTANT: The existing API has no authenticated caller identity. The supplied
/// IDNumber/EmployeeID fields are therefore not proof of identity. Do not expose
/// live counseling data publicly without implementing caller authorization.
/// </summary>
[ApiController]
[Route("api/follow-ups")]
public sealed class FollowUpsController : ControllerBase
{
    private readonly IDbConnectionFactory _connections;
    public FollowUpsController(IDbConnectionFactory connections) => _connections = connections;

    private static bool ValidId(string? id) =>
        !string.IsNullOrWhiteSpace(id) && id.Length <= 7;

    private static bool ValidPeriod(DateTime start, DateTime end) =>
        start != default && end != default && end > start && start.Date == end.Date &&
        start.Kind != DateTimeKind.Utc && end.Kind != DateTimeKind.Utc;

    private static IActionResult? ValidatePeriod(ControllerBase controller, DateTime start, DateTime end) =>
        ValidPeriod(start, end) ? null : controller.BadRequest(new
        {
            error = "Provide a valid same-day start/end period using Philippine local date-times (for example 2026-11-24T09:00:00). End must be later than start."
        });

    // SQL 52xxx = follow-up business rule violations. Never report SQL internals for other failures.
    private IActionResult Failure(SqlException ex) => ScheduleWriteErrors.FromSql(ex.Number) ??
        (ex.Number >= 52000 && ex.Number < 53000
            ? BadRequest(new { error = ex.Message, sqlErrorNumber = ex.Number })
            : StatusCode(500, new { error = "Follow-up operation could not be completed." }));

    private async Task<IActionResult> Command(string proc, object args)
    {
        try
        {
            using var connection = _connections.CreateConnection();
            await connection.ExecuteAsync(proc, args, commandType: CommandType.StoredProcedure);
            return Ok(new { success = true, message = "Follow-up operation completed." });
        }
        catch (SqlException ex) { return Failure(ex); }
    }

    /// <summary>Student's active follow-ups or completed history; no clinical report is returned.</summary>
    [CounselingAccess(CounselingPolicy.Student)]
    [HttpGet("student")]
    public async Task<IActionResult> StudentList([FromQuery] string idNumber,
        [FromQuery] string view = "Active")
    {
        if (!ValidId(idNumber)) return BadRequest(new { error = "idNumber is required (up to 7 characters)." });
        if (view is not ("Active" or "History" or "All"))
            return BadRequest(new { error = "view must be Active, History, or All." });
        try
        {
            using var db = _connections.CreateConnection();
            var results = await db.QueryAsync("dbo.spCL_FollowUp_Select", new
            {
                OriginalAppointmentID = (int?)null, FollowUpID = (int?)null,
                IDNumber = idNumber, EmployeeID = (string?)null, View = view
            }, commandType: CommandType.StoredProcedure);
            return Ok(results);
        }
        catch (SqlException ex) { return Failure(ex); }
    }

    /// <summary>Counselor's follow-ups including individual counseling reports.</summary>
    [CounselingAccess(CounselingPolicy.Clinical)]
    [HttpGet("counselor")]
    public async Task<IActionResult> CounselorList([FromQuery] string employeeId,
        [FromQuery] int? originalAppointmentId = null, [FromQuery] string view = "All")
    {
        if (!ValidId(employeeId)) return BadRequest(new { error = "employeeId is required (up to 7 characters)." });
        if (originalAppointmentId is <= 0) return BadRequest(new { error = "originalAppointmentId must be positive." });
        if (view is not ("Active" or "History" or "All"))
            return BadRequest(new { error = "view must be Active, History, or All." });
        try
        {
            using var db = _connections.CreateConnection();
            var authorized = (int[])HttpContext.Items[CounselingAccessFilter.ReportCaseIds]!;
            var results = await db.QueryAsync("""
                SELECT f.FollowUpID,f.OriginalAppointmentID,f.FollowUpNumber,cs.IDNumber,
                    COALESCE(m.CurrentOwner,cs.EmployeeID) AS EmployeeID,f.AssessmentID,
                    f.ScheduledStartAt,f.ScheduledEndAt,f.ActualStartAt,f.ActualEndAt,
                    CASE WHEN f.FollowUpStatus='Pending' THEN 'Scheduled' ELSE f.FollowUpStatus END AS Status,
                    CAST(CASE WHEN f.FollowUpStatus='Pending' THEN 1 ELSE 0 END AS bit) AS IsActive,
                    f.CompletedAt,f.CounselingReport,
                    CASE WHEN m.CurrentOwner IS NULL OR m.CurrentOwner=cs.EmployeeID THEN f.ActionRequired END AS ActionRequired
                FROM dbo.SessionFollowUp f JOIN dbo.StudentAssessment sa ON sa.AssessmentID=f.AssessmentID
                JOIN dbo.CounselingSession cs ON cs.SessionID=sa.SessionID
                JOIN dbo.Appointment a ON a.AppointmentID=cs.AppointmentID AND a.AppointmentID=f.OriginalAppointmentID
                    AND a.IDNumber=cs.IDNumber AND a.EmployeeID=cs.EmployeeID
                LEFT JOIN clauth.ManagedFollowUpResponsibility m ON m.FollowUpId=f.FollowUpId AND m.CaseId=a.AppointmentId
                WHERE a.AppointmentID IN @Authorized AND COALESCE(m.CurrentOwner,cs.EmployeeID)=@EmployeeID AND f.FollowUpNumber IS NOT NULL
                    AND (@Original IS NULL OR a.AppointmentID=@Original)
                    AND (@View='All' OR (@View='Active' AND f.FollowUpStatus='Pending')
                        OR (@View='History' AND f.FollowUpStatus='Completed'))
                ORDER BY f.ScheduledStartAt DESC,f.FollowUpID DESC;
                """, new { Authorized = authorized, EmployeeID = employeeId, Original = originalAppointmentId, View = view });
            return Ok(results);
        }
        catch (SqlException ex) { return Failure(ex); }
    }

    /// <summary>Counselor creates a scheduled follow-up, automatically booking the counselor's slot.</summary>
    [CounselingAccess(CounselingPolicy.Clinical)]
    [HttpPost]
    public async Task<IActionResult> Create([FromBody] CreateFollowUpRequest body)
    {
        if (body.AssessmentID <= 0 || body.OriginalAppointmentID <= 0 || !ValidId(body.EmployeeID) ||
            string.IsNullOrWhiteSpace(body.ActionRequired))
            return BadRequest(new { error = "assessmentId, originalAppointmentId, employeeId and actionRequired are required." });
        var problem = ValidatePeriod(this, body.ScheduledStartAt, body.ScheduledEndAt);
        if (problem is not null) return problem;
        try
        {
            var p = new DynamicParameters();
            p.Add("@AssessmentID", body.AssessmentID);
            p.Add("@OriginalAppointmentID", body.OriginalAppointmentID);
            p.Add("@EmployeeID", body.EmployeeID);
            p.Add("@ScheduledStartAt", body.ScheduledStartAt);
            p.Add("@ScheduledEndAt", body.ScheduledEndAt);
            p.Add("@ActionRequired", body.ActionRequired);
            p.Add("@NewFollowUpID", dbType: DbType.Int32, direction: ParameterDirection.Output);
            using var db = _connections.CreateConnection();
            await db.ExecuteAsync("dbo.spCL_FollowUp_Create", p, commandType: CommandType.StoredProcedure);
            var followUpId = p.Get<int>("@NewFollowUpID");
            return Ok(new { success = true, followUpId, originalAppointmentId = body.OriginalAppointmentID, status = "Scheduled" });
        }
        catch (SqlException ex) { return Failure(ex); }
    }

    /// <summary>Student proposes a follow-up reschedule; existing Booked slot stays reserved.</summary>
    [CounselingAccess(CounselingPolicy.Student)]
    [HttpPost("{followUpId:int}/reschedule-requests")]
    public async Task<IActionResult> RequestReschedule(int followUpId, [FromBody] StudentFollowUpRescheduleRequest body)
    {
        if (followUpId <= 0 || !ValidId(body.IDNumber))
            return BadRequest(new { error = "Valid followUpId and idNumber are required." });
        var problem = ValidatePeriod(this, body.RequestedStartAt, body.RequestedEndAt);
        if (problem is not null) return problem;
        try
        {
            var p = new DynamicParameters();
            p.Add("@FollowUpID", followUpId);
            p.Add("@IDNumber", body.IDNumber);
            p.Add("@RequestedStartAt", body.RequestedStartAt);
            p.Add("@RequestedEndAt", body.RequestedEndAt);
            p.Add("@RequestNote", body.RequestNote);
            p.Add("@NewRequestID", dbType: DbType.Int32, direction: ParameterDirection.Output);
            using var db = _connections.CreateConnection();
            await db.ExecuteAsync("dbo.spCL_FollowUp_RequestReschedule", p, commandType: CommandType.StoredProcedure);
            return Ok(new { success = true, requestId = p.Get<int>("@NewRequestID"), status = "Pending" });
        }
        catch (SqlException ex) { return Failure(ex); }
    }

    /// <summary>Counselor retrieves reschedule requests (filter status=Pending for inbox).</summary>
    [CounselingAccess(CounselingPolicy.Counselor)]
    [HttpGet("reschedule-requests/counselor")]
    public async Task<IActionResult> CounselorRequests([FromQuery] string employeeId,
        [FromQuery] string? status = "Pending", [FromQuery] int? followUpId = null)
    {
        if (!ValidId(employeeId)) return BadRequest(new { error = "employeeId is required." });
        if (followUpId is <= 0) return BadRequest(new { error = "followUpId must be positive." });
        return await SelectRequests(followUpId, employeeId, null, status);
    }

    /// <summary>Student retrieves their own reschedule requests and decisions.</summary>
    [CounselingAccess(CounselingPolicy.Student)]
    [HttpGet("reschedule-requests/student")]
    public async Task<IActionResult> StudentRequests([FromQuery] string idNumber,
        [FromQuery] int? followUpId = null)
    {
        if (!ValidId(idNumber)) return BadRequest(new { error = "idNumber is required." });
        if (followUpId is <= 0) return BadRequest(new { error = "followUpId must be positive." });
        return await SelectRequests(followUpId, null, idNumber, null);
    }

    private async Task<IActionResult> SelectRequests(int? followUpId, string? employeeId,
        string? idNumber, string? status)
    {
        if (status is not null && status is not ("Pending" or "Approved" or "Declined" or "Superseded" or "Cancelled"))
            return BadRequest(new { error = "Invalid reschedule request status." });
        try
        {
            using var db = _connections.CreateConnection();
            var scope = employeeId is null ? "a.IDNumber=@IDNumber" :
                "COALESCE(m.CurrentOwner,cs.EmployeeID)=@EmployeeID AND a.AppointmentID IN @Authorized";
            var authorized = HttpContext.Items[CounselingAccessFilter.ReportCaseIds] as int[] ?? [];
            var rows = await db.QueryAsync("""
                SELECT r.RequestID,r.FollowUpID,r.RequestedBy,r.RequestedStartAt,r.RequestedEndAt,r.RequestStatus,
                    CASE WHEN @EmployeeID IS NULL THEN r.RequestNote ELSE NULL END AS RequestNote,
                    CASE WHEN @EmployeeID IS NULL THEN r.DecisionNote ELSE NULL END AS DecisionNote,
                    r.RequestedAt,r.DecidedAt,f.OriginalAppointmentID,f.FollowUpNumber,cs.IDNumber,
                    COALESCE(m.CurrentOwner,cs.EmployeeID) AS EmployeeID
                FROM dbo.FollowUpRescheduleRequest r JOIN dbo.SessionFollowUp f ON f.FollowUpID=r.FollowUpID
                JOIN dbo.StudentAssessment sa ON sa.AssessmentID=f.AssessmentID
                JOIN dbo.CounselingSession cs ON cs.SessionID=sa.SessionID
                JOIN dbo.Appointment a ON a.AppointmentID=cs.AppointmentID AND a.AppointmentID=f.OriginalAppointmentID
                    AND a.IDNumber=cs.IDNumber AND a.EmployeeID=cs.EmployeeID
                LEFT JOIN clauth.ManagedFollowUpResponsibility m ON m.FollowUpId=f.FollowUpId AND m.CaseId=a.AppointmentId
                WHERE
                """ + " " + scope + "\n" + """
                    AND (@FollowUpID IS NULL OR r.FollowUpID=@FollowUpID) AND (@Status IS NULL OR r.RequestStatus=@Status)
                ORDER BY r.RequestedAt DESC,r.RequestID DESC;
                """, new { FollowUpID = followUpId, EmployeeID = employeeId, IDNumber = idNumber, Status = status, Authorized = authorized });
            return Ok(rows);
        }
        catch (SqlException ex) { return Failure(ex); }
    }

    /// <summary>Counselor approves a student's pending reschedule request.</summary>
    [CounselingAccess(CounselingPolicy.Counselor)]
    [HttpPost("reschedule-requests/{requestId:int}/approve")]
    public Task<IActionResult> Approve(int requestId, [FromBody] CounselorDecisionRequest body)
    {
        if (requestId <= 0 || !ValidId(body.EmployeeID))
            return Task.FromResult<IActionResult>(BadRequest(new { error = "requestId and employeeId are required." }));
        return Command("dbo.spCL_FollowUp_ApproveReschedule", new
        { RequestID = requestId, body.EmployeeID, body.DecisionNote });
    }

    /// <summary>Counselor declines a student's pending reschedule request.</summary>
    [CounselingAccess(CounselingPolicy.Counselor)]
    [HttpPost("reschedule-requests/{requestId:int}/decline")]
    public Task<IActionResult> Decline(int requestId, [FromBody] CounselorDecisionRequest body)
    {
        if (requestId <= 0 || !ValidId(body.EmployeeID))
            return Task.FromResult<IActionResult>(BadRequest(new { error = "requestId and employeeId are required." }));
        return Command("dbo.spCL_FollowUp_DeclineReschedule", new
        { RequestID = requestId, body.EmployeeID, body.DecisionNote });
    }

    /// <summary>Counselor reschedules directly; pending student requests become Superseded.</summary>
    [CounselingAccess(CounselingPolicy.Counselor)]
    [HttpPut("{followUpId:int}/schedule")]
    public Task<IActionResult> CounselorReschedule(int followUpId, [FromBody] CounselorFollowUpRescheduleRequest body)
    {
        if (followUpId <= 0 || !ValidId(body.EmployeeID))
            return Task.FromResult<IActionResult>(BadRequest(new { error = "followUpId and employeeId are required." }));
        var problem = ValidatePeriod(this, body.NewStartAt, body.NewEndAt);
        if (problem is not null) return Task.FromResult(problem);
        return Command("dbo.spCL_FollowUp_CounselorReschedule", new
        { FollowUpID = followUpId, body.EmployeeID, body.NewStartAt, body.NewEndAt });
    }

    /// <summary>Counselor completes follow-up; writes private report and moves it into history.</summary>
    [CounselingAccess(CounselingPolicy.Clinical)]
    [HttpPost("{followUpId:int}/complete")]
    public Task<IActionResult> Complete(int followUpId, [FromBody] CompleteFollowUpRequest body)
    {
        if (followUpId <= 0 || !ValidId(body.EmployeeID) || string.IsNullOrWhiteSpace(body.CounselingReport))
            return Task.FromResult<IActionResult>(BadRequest(new { error = "followUpId, employeeId and counselingReport are required." }));
        if (body.ActualStartAt == default || body.ActualEndAt <= body.ActualStartAt ||
            body.ActualStartAt.Kind == DateTimeKind.Utc || body.ActualEndAt.Kind == DateTimeKind.Utc)
            return Task.FromResult<IActionResult>(BadRequest(new { error = "actualEndAt must be later than actualStartAt; supply Philippine local times." }));
        return Command("dbo.spCL_FollowUp_Complete", new
        { FollowUpID = followUpId, body.EmployeeID, body.ActualStartAt, body.ActualEndAt, body.CounselingReport });
    }

    /// <summary>Counselor cancels an active follow-up, releasing its Booked slot.</summary>
    [CounselingAccess(CounselingPolicy.Counselor)]
    [HttpPost("{followUpId:int}/cancel")]
    public Task<IActionResult> Cancel(int followUpId, [FromBody] CancelFollowUpRequest body)
    {
        if (followUpId <= 0 || !ValidId(body.EmployeeID))
            return Task.FromResult<IActionResult>(BadRequest(new { error = "followUpId and employeeId are required." }));
        return Command("dbo.spCL_FollowUp_Cancel", new
        { FollowUpID = followUpId, body.EmployeeID, body.Reason });
    }
}

// DTOs are kept alongside the new controller so installation requires only one .cs file.
public sealed class CreateFollowUpRequest
{
    public int AssessmentID { get; set; }
    public int OriginalAppointmentID { get; set; }
    public string EmployeeID { get; set; } = string.Empty;
    public DateTime ScheduledStartAt { get; set; }
    public DateTime ScheduledEndAt { get; set; }
    public string ActionRequired { get; set; } = string.Empty;
}
public sealed class StudentFollowUpRescheduleRequest
{
    public string IDNumber { get; set; } = string.Empty;
    public DateTime RequestedStartAt { get; set; }
    public DateTime RequestedEndAt { get; set; }
    public string? RequestNote { get; set; }
}
public sealed class CounselorDecisionRequest
{
    public string EmployeeID { get; set; } = string.Empty;
    public string? DecisionNote { get; set; }
}
public sealed class CounselorFollowUpRescheduleRequest
{
    public string EmployeeID { get; set; } = string.Empty;
    public DateTime NewStartAt { get; set; }
    public DateTime NewEndAt { get; set; }
}
public sealed class CompleteFollowUpRequest
{
    public string EmployeeID { get; set; } = string.Empty;
    public DateTime ActualStartAt { get; set; }
    public DateTime ActualEndAt { get; set; }
    public string CounselingReport { get; set; } = string.Empty;
}
public sealed class CancelFollowUpRequest
{
    public string EmployeeID { get; set; } = string.Empty;
    public string? Reason { get; set; }
}
