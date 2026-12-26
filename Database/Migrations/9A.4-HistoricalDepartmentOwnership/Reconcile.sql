-- Aggregate diagnostic. It makes no backfill or permission changes.
:ON ERROR EXIT
SET NOCOUNT ON;
:r .\Target.sql
:r .\Expected.sql
DECLARE @state varchar(12)='Applied';
:r .\VerifyState.sql

;WITH Classified AS (
    SELECT a.AppointmentStatusID,a.AttendanceStatusID,e.HistoricalCounselingDepartment,
           CASE WHEN e.HistoricalCounselingDepartment IS NOT NULL THEN 'verified_ownership'
                WHEN e.AppointmentId IS NULL THEN 'missing_scope_evidence'
                WHEN candidates.Departments>1 THEN 'competing_department_candidates'
                WHEN candidates.Periods>0 THEN 'dated_responsibility_candidate'
                ELSE 'enrollment_only' END AS Quality
    FROM dbo.Appointment a
    LEFT JOIN clauth.AppointmentScopeEvidence e ON e.AppointmentId=a.AppointmentID
    OUTER APPLY (
      SELECT COUNT_BIG(*) AS Periods,COUNT_BIG(DISTINCT r.Department) AS Departments
      FROM clauth.ResponsibilityPeriod r
      WHERE e.HistoricalCounselingDepartment IS NULL AND r.EmployeeId=e.OriginalEmployeeId
        AND r.SchoolYear=e.SchoolYear AND (r.Program IS NULL OR r.Program=e.Program)
        AND (r.Grade IS NULL OR r.Grade=e.Grade)
        AND r.EffectiveFrom<=CONVERT(date,DATEADD(hour,8,e.RecordedUtc))
        AND CONVERT(date,DATEADD(hour,8,e.RecordedUtc))<r.EffectiveTo
    ) candidates
), Statuses AS (
    SELECT Quality,CASE WHEN HistoricalCounselingDepartment IS NULL THEN 'unknown' ELSE 'verified' END AS OwnershipStatus,
           AppointmentStatusID,AttendanceStatusID FROM Classified
)
SELECT Quality,OwnershipStatus,COUNT_BIG(*) AS Appointments,
       COUNT_BIG(CASE WHEN AppointmentStatusID=3 AND AttendanceStatusID=2 THEN 1 END) AS CompletedAttended
FROM Statuses GROUP BY Quality,OwnershipStatus ORDER BY Quality;
