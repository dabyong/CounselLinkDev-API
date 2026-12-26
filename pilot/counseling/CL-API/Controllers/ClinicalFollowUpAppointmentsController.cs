using CounselLink.API.Authorization;
using System.ComponentModel.DataAnnotations;
using System.Data;
using CounselLink.API.Data;
using Dapper;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;

namespace CounselLink.API.Controllers;

/// <summary>Schedule a counselor-initiated follow-up separately from marking it needed.
/// Requires Stage 1 SQL: spClinicalFollowUpAppointment_Link and spClinicalCounselingForm_Select.</summary>
[ApiController]
[Route("api/clinical")]
public sealed class ClinicalFollowUpAppointmentsController : ControllerBase
{
    private readonly IDbConnectionFactory _factory;

    public ClinicalFollowUpAppointmentsController(IDbConnectionFactory factory) => _factory = factory;

    public sealed class ScheduleFollowUpRequest
    {
        /// <summary>Pending SessionFollowUp.FollowUpID for a flagged assessment.</summary>
        [Range(1, int.MaxValue)]
        public int FollowUpID { get; set; }

        /// <summary>Initial or preceding appointment in the same counseling case.</summary>
        [Range(1, int.MaxValue)]
        public int ParentAppointmentID { get; set; }

        /// <summary>Date of the follow-up appointment, YYYY-MM-DD.</summary>
        [Required]
        public DateTime? AppointmentDate { get; set; }

        /// <summary>Time-only start, HH:mm:ss.</summary>
        [Required]
        public TimeSpan? StartTime { get; set; }

        /// <summary>Time-only end, HH:mm:ss.</summary>
        [Required]
        public TimeSpan? EndTime { get; set; }

        /// <summary>Optional concern category from the existing lookup.</summary>
        public int? ConcernTypeID { get; set; }

        /// <summary>Optional appointment concern description.</summary>
        public string? ConcernDescription { get; set; }
    }

    /// <summary>
    /// Creates Requested (1) follow-up appointment using the current appointment insert SP,
    /// then links it to the Pending follow-up action within ONE SQL transaction.
    /// The student must still use the existing student-confirm endpoint.
    /// The follow-up action must already exist; marking an assessment does not auto-schedule.
    /// </summary>
    /// <remarks>Deprecated for new follow-ups. Use POST /api/follow-ups for managed scheduling.</remarks>
    [Obsolete("Use POST /api/follow-ups for managed scheduling.")]
    [CounselingAccess(CounselingPolicy.Clinical)]
    [HttpPost("follow-ups/appointments")]
    public async Task<IActionResult> Schedule([FromBody] ScheduleFollowUpRequest request)
    {
        if (request.AppointmentDate is null || request.StartTime is null || request.EndTime is null)
            return BadRequest(new { error = "appointmentDate, startTime and endTime are required." });
        if (request.StartTime.Value < TimeSpan.Zero || request.EndTime.Value > TimeSpan.FromDays(1)
            || request.EndTime <= request.StartTime)
            return BadRequest(new { error = "endTime must be later than startTime and within the selected date." });

        try
        {
            var permit = (ClinicalWritePermit)HttpContext.Items[CounselingAccessFilter.ClinicalPermit]!;
            using var db = _factory.CreateConnection();
            db.Open();
            // Resolve the destination key before the Serializable transaction retains source locks.
            var employeeId = await db.QuerySingleOrDefaultAsync<string?>(@"
                SELECT a.EmployeeID
                FROM dbo.SessionFollowUp f
                JOIN dbo.StudentAssessment sa ON sa.AssessmentID = f.AssessmentID
                JOIN dbo.CounselingSession cs ON cs.SessionID = sa.SessionID
                JOIN dbo.Appointment a ON a.AppointmentID = cs.AppointmentID
                WHERE f.FollowUpID = @FollowUpID AND f.FollowUpStatus = 'Pending'
                  AND f.FollowUpAppointmentID IS NULL AND a.EmployeeID=@Employee AND a.IDNumber=@Student
                  AND (sa.IsFollowUpNeeded = 1 OR sa.IsForMonitoring = 1);", new
            {
                request.FollowUpID, Employee = CounselingScope.Id(permit.Actor.Id),
                Student = CounselingScope.Id(permit.Enrollment.IdNumber)
            });
            if (employeeId is null)
                return Conflict(new { error = "Follow-up action must be Pending, unlinked, and from a flagged assessment with an assigned counselor." });

            using var tx = db.BeginTransaction(IsolationLevel.Serializable);
            await db.ExecuteAsync(ManagementStore.ScopeLockSql,new { Mode="Shared" },tx);
            await db.ExecuteAsync("dbo.spCL_LockCounselorDays",
                new { EmployeeID = employeeId, FirstDate = request.AppointmentDate.Value.Date }, tx,
                commandType: CommandType.StoredProcedure);

            var stillAllowed = await db.ExecuteScalarAsync<bool>("""
                SELECT CONVERT(bit,CASE WHEN EXISTS(
                    SELECT 1 FROM clauth.EffectiveCounselorScope(@AsOf) a
                    JOIN clauth.PermissionGrant g WITH(HOLDLOCK) ON g.DepartmentCode=a.Department COLLATE Latin1_General_100_BIN2
                    WHERE a.EmployeeID=@Employee AND a.SchoolYear=@SchoolYear AND a.Department=@Department
                      AND (a.Program IS NULL OR a.Program=@Program)
                      AND (a.Grade IS NULL OR a.Grade=@Grade)
                      AND g.Capability='legacy_clinical_write' AND g.AccountID=@Account AND g.SchoolYearStart=YEAR(@SchoolYear)
                      AND g.GrantedUtc<=SYSUTCDATETIME() AND g.RevokedUtc IS NULL) THEN 1 ELSE 0 END);
                """, new
            {
                Employee = CounselingScope.Id(permit.Actor.Id), Account = permit.Actor.Account,
                AsOf=ManagementStore.Day(permit.AsOf),
                SchoolYear = new DateTime(permit.Enrollment.StartYear,8,1), Department = permit.Enrollment.DepartmentCode,
                Program = permit.Enrollment.ProgramCode, Grade = permit.Enrollment.Grade
            }, tx);
            if (!stillAllowed) return StatusCode(403, new { code = "operation_forbidden" });

            // Source identity is derived from the stored follow-up/assessment/session/appointment;
            // never trust caller-supplied student, counselor, or appointment status IDs.
            var source = await db.QuerySingleOrDefaultAsync<FollowUpSource>(@"
SELECT a.IDNumber, a.GradeOrYearLevel, a.ProgramOrCourse, a.EmployeeID,
       a.AppointmentTypeID, a.ConcernDescription, a.ReferredBy, a.ReferralDate
FROM dbo.SessionFollowUp f WITH (UPDLOCK, HOLDLOCK)
JOIN dbo.StudentAssessment sa ON sa.AssessmentID = f.AssessmentID
JOIN dbo.CounselingSession cs ON cs.SessionID = sa.SessionID
JOIN dbo.Appointment a ON a.AppointmentID = cs.AppointmentID
WHERE f.FollowUpID = @FollowUpID AND a.AppointmentID=@ParentAppointmentID AND a.IDNumber=@Student
  AND f.FollowUpStatus = 'Pending'
  AND f.FollowUpAppointmentID IS NULL
  AND a.EmployeeID = @employeeId AND cs.EmployeeID=a.EmployeeID AND cs.IDNumber=a.IDNumber
  AND (sa.IsFollowUpNeeded = 1 OR sa.IsForMonitoring = 1);",
                new { request.FollowUpID, request.ParentAppointmentID, employeeId, Student = CounselingScope.Id(permit.Enrollment.IdNumber) }, tx);
            if (source is null)
            {
                tx.Rollback();
                return Conflict(new { error = "Follow-up action must be Pending, unlinked, and from a flagged assessment." });
            }

            // Exactly the existing repository's spAppointment_Insert parameter shape.
            // Keep status 1 (Requested) and attendance 1 (Pending). Do not confirm/book here.
            var create = new DynamicParameters();
            create.Add("@IDNumber", source.IDNumber);
            create.Add("@GradeOrYearLevel", source.GradeOrYearLevel);
            create.Add("@ProgramOrCourse", source.ProgramOrCourse);
            create.Add("@EmployeeID", source.EmployeeID);
            create.Add("@AppointmentDate", request.AppointmentDate.Value.Date);
            create.Add("@AppointmentTime", request.StartTime.Value);
            create.Add("@StartTime", request.StartTime.Value);
            create.Add("@EndTime", request.EndTime.Value);
            create.Add("@AppointmentTypeID", 3); // Counselor Initiated in existing lookup
            create.Add("@ConcernTypeID", request.ConcernTypeID, DbType.Int32);
            create.Add("@AppointmentStatusID", 1, DbType.Int32);
            create.Add("@AttendanceStatusID", 1, DbType.Int32);
            create.Add("@ConcernDescription", request.ConcernDescription ?? source.ConcernDescription);
            create.Add("@ReferredBy", source.ReferredBy);
            create.Add("@ReferralDate", source.ReferralDate);
            create.Add("@NewID", dbType: DbType.Int32, direction: ParameterDirection.Output);
            create.Add("@Message", dbType: DbType.String, direction: ParameterDirection.Output, size: 255);

            await db.ExecuteAsync("dbo.spAppointment_Insert", create, tx, commandType: CommandType.StoredProcedure);
            var createdId = create.Get<int?>("@NewID");
            var createMessage = create.Get<string>("@Message");
            if (createdId is not > 0 || !string.Equals(createMessage, "Appointment inserted successfully.", StringComparison.OrdinalIgnoreCase))
            {
                tx.Rollback();
                return Conflict(new { error = createMessage ?? "The appointment could not be created." });
            }

            var link = new DynamicParameters();
            link.Add("@FollowUpID", request.FollowUpID);
            link.Add("@AppointmentID", createdId.Value);
            link.Add("@ParentAppointmentID", request.ParentAppointmentID);
            link.Add("@Message", dbType: DbType.String, direction: ParameterDirection.Output, size: 255);
            await db.ExecuteAsync("dbo.spClinicalFollowUpAppointment_Link", link, tx, commandType: CommandType.StoredProcedure);

            tx.Commit();
            return Ok(new
            {
                appointmentId = createdId.Value,
                followUpId = request.FollowUpID,
                parentAppointmentId = request.ParentAppointmentID,
                appointmentStatusId = 1,
                appointmentStatus = "Requested",
                startTime = request.StartTime.Value,
                endTime = request.EndTime.Value,
                message = link.Get<string>("@Message")
            });
        }
        catch (SqlException ex) when (ScheduleWriteErrors.FromSql(ex.Number) is not null)
        {
            return ScheduleWriteErrors.FromSql(ex.Number)!;
        }
        catch (SqlException ex) when (ex.Number >= 52000 && ex.Number <= 52012)
        {
            return ScheduleWriteErrors.Result(409, "linked_follow_up_conflict", ex.Message);
        }
        catch (SqlException)
        {
            return ScheduleWriteErrors.Result(500, "schedule_write_failed", "The follow-up appointment could not be scheduled.");
        }
    }

    /// <summary>Returns original appointment and linked follow-up encounters in report order.</summary>
    [CounselingAccess(CounselingPolicy.Clinical)]
    [HttpGet("counseling-form/{appointmentId:int}")]
    public async Task<IActionResult> Form(int appointmentId)
    {
        if (appointmentId <= 0) return BadRequest(new { error = "appointmentId must be positive." });
        try
        {
            using var db = _factory.CreateConnection();
            var authorized = (int[])HttpContext.Items[CounselingAccessFilter.ReportCaseIds]!;
            var employee = PolicyGate.Get(HttpContext).Actor.Id;
            var rows = (await db.QueryAsync("""
                DECLARE @RootID int,@Student varchar(7);
                SELECT @RootID=COALESCE(InitialAppointmentID,AppointmentID),@Student=IDNumber
                  FROM dbo.Appointment WHERE AppointmentID=@AppointmentID AND AppointmentID IN @Authorized AND EmployeeID=@Employee;
                IF NOT EXISTS(SELECT 1 FROM dbo.Appointment WHERE AppointmentID=@RootID AND AppointmentID IN @Authorized
                              AND EmployeeID=@Employee AND IDNumber=@Student) THROW 52012,'Appointment not found.',1;
                SELECT a.AppointmentID,@RootID AS InitialAppointmentID,parent.AppointmentID AS ParentAppointmentID,
                       a.IDNumber,a.EmployeeID,a.GradeOrYearLevel,a.ProgramOrCourse,
                       a.AppointmentDate,a.AppointmentTime,a.AppointmentTypeID,a.AppointmentStatusID,
                       a.AttendanceStatusID,a.ReferredBy,a.ReferralDate,a.ConcernDescription,
                       cs.SessionID,cs.SessionDate,cs.SessionStartTime,cs.SessionEndTime,cs.SessionTypeID,st.SessionType,
                       cs.GeneralNotes AS CounselingReport,sa.AssessmentID,sa.IsFollowUpNeeded,sa.IsForMonitoring,
                       sa.ProgressNotes,sa.SpecialistReferralID,f.FollowUpID AS ActionFollowUpID,
                       f.FollowUpStatus AS ActionFollowUpStatus,f.TargetDate AS ActionTargetDate,f.ActionRequired,
                       CASE WHEN a.AppointmentID=@RootID THEN 0 ELSE 1 END AS IsFollowUpVisit
                FROM dbo.Appointment a
                LEFT JOIN dbo.Appointment parent ON parent.AppointmentID=a.ParentAppointmentID AND parent.AppointmentID IN @Authorized
                    AND parent.IDNumber=a.IDNumber AND parent.EmployeeID=a.EmployeeID
                LEFT JOIN dbo.CounselingSession cs ON cs.AppointmentID=a.AppointmentID AND cs.IDNumber=a.IDNumber AND cs.EmployeeID=a.EmployeeID
                LEFT JOIN dbo.CONST_SessionType st ON st.SessionTypeID=cs.SessionTypeID
                LEFT JOIN dbo.StudentAssessment sa ON sa.SessionID=cs.SessionID
                LEFT JOIN dbo.SessionFollowUp f ON f.FollowUpAppointmentID=a.AppointmentID AND NOT EXISTS(
                    SELECT 1 FROM clauth.ManagedFollowUpResponsibility owner
                    WHERE owner.FollowUpId=f.FollowUpId AND owner.CurrentOwner<>a.EmployeeID) AND EXISTS(
                    SELECT 1 FROM dbo.StudentAssessment actionAssessment
                    JOIN dbo.CounselingSession actionSession ON actionSession.SessionID=actionAssessment.SessionID
                    WHERE actionAssessment.AssessmentID=f.AssessmentID AND actionSession.AppointmentID IN @Authorized
                      AND actionSession.IDNumber=a.IDNumber AND actionSession.EmployeeID=a.EmployeeID)
                WHERE (a.AppointmentID=@RootID OR a.InitialAppointmentID=@RootID) AND a.AppointmentID IN @Authorized
                  AND a.IDNumber=@Student AND a.EmployeeID=@Employee
                ORDER BY CASE WHEN a.AppointmentID=@RootID THEN 0 ELSE 1 END,a.AppointmentDate,a.AppointmentTime,a.AppointmentID;
                """, new { AppointmentID = appointmentId, Authorized = authorized, Employee = CounselingScope.Id(employee) })).ToList();
            return Ok(new { requestedAppointmentId = appointmentId, visits = rows });
        }
        catch (SqlException ex) when (ex.Number == 52012)
        {
            return NotFound(new { error = ex.Message });
        }
        catch (SqlException ex)
        {
            return BadRequest(new { error = ex.Message });
        }
    }

    private sealed class FollowUpSource
    {
        public string IDNumber { get; set; } = string.Empty;
        public int? GradeOrYearLevel { get; set; }
        public string? ProgramOrCourse { get; set; }
        public string EmployeeID { get; set; } = string.Empty;
        public int AppointmentTypeID { get; set; }
        public string? ConcernDescription { get; set; }
        public string? ReferredBy { get; set; }
        public DateTime? ReferralDate { get; set; }
    }
}
