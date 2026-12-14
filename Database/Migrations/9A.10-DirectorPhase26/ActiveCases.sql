ALTER PROCEDURE clauth.ReadDirectorActiveCases
    @Account uniqueidentifier,@Employee varchar(7),@Year int,@Department varchar(10),
    @IncludeStudent bit,@TransferEnabled bit,@After int,@Limit int
AS
BEGIN
    SET NOCOUNT ON;
    DECLARE @Now datetime2(7)=SYSUTCDATETIME(),@NowPh datetime2(7)=DATEADD(hour,8,SYSUTCDATETIME());
    IF @After<0 OR @Limit NOT BETWEEN 1 AND 50 THROW 56609,'Invalid Active Cases page.',1;
    DECLARE @CanReadStudent bit=0,@CanTransfer bit=0;
    SELECT @CanReadStudent=MAX(CASE WHEN g.Capability='director_student_id_read' THEN 1 ELSE 0 END),
           @CanTransfer=MAX(CASE WHEN g.Capability='director_confirmed_appointment_transfer' THEN 1 ELSE 0 END)
    FROM clauth.PermissionGrant g JOIN clauth.DirectorGrantExpiry x ON x.GrantId=g.GrantId
    WHERE g.AccountId=@Account AND g.SchoolYearStart=@Year AND g.DepartmentCode=@Department
      AND g.GrantedUtc<=@Now AND g.RevokedUtc IS NULL AND x.ExpiresUtc>@Now;
    IF NOT EXISTS
    (
        SELECT 1 FROM clauth.PermissionGrant g JOIN clauth.DirectorGrantExpiry x ON x.GrantId=g.GrantId
        WHERE g.AccountId=@Account AND g.SchoolYearStart=@Year AND g.DepartmentCode=@Department
          AND g.Capability='director_confirmed_work_read' AND g.GrantedUtc<=@Now AND g.RevokedUtc IS NULL AND x.ExpiresUtc>@Now
    ) THROW 56602,'Confirmed work is outside the authorized scope.',1;
    SELECT TOP (@Limit+1) a.AppointmentID,a.EmployeeID,
        CASE WHEN @CanReadStudent=1 AND @IncludeStudent=1
             AND (e.HistoricalCounselingDepartment IS NULL OR e.HistoricalCounselingDepartment=@Department)
             THEN a.IDNumber END StudentId,
        a.GradeOrYearLevel Grade,a.ProgramOrCourse Program,section.SectionCode Section,
        concerns.Labels Concern,a.ConcernDescription AppointmentReason,typ.AppointmentType,a.AppointmentDate Date,
        COALESCE(a.StartTime,a.AppointmentTime) Start,a.EndTime [End],e.HistoricalCounselingDepartment Department,
        CASE
            WHEN @TransferEnabled=0 OR ISNULL(@CanTransfer,0)=0 THEN 'transfer_not_authorized'
            WHEN e.HistoricalCounselingDepartment IS NULL THEN 'ownership_unresolved'
            WHEN e.HistoricalCounselingDepartment<>e.Department THEN 'transfer_scope_conflict'
            WHEN typ.AppointmentType IS NULL OR typ.AppointmentType<>'Student Initiated' THEN 'appointment_type_ineligible'
            WHEN att.AttendanceStatus<>'Pending' THEN 'attendance_ineligible'
            WHEN a.AppointmentDate IS NULL OR a.StartTime IS NULL OR a.EndTime IS NULL
                 OR a.StartTime>=a.EndTime OR a.AppointmentTime IS NULL OR a.AppointmentTime<>a.StartTime
                 THEN 'interval_unverified'
            WHEN a.AppointmentDate<CONVERT(date,@NowPh)
              OR a.AppointmentDate=CONVERT(date,@NowPh) AND a.StartTime<=CONVERT(time(7),@NowPh)
                 THEN 'appointment_started'
            WHEN conflict.HasConflict=1 THEN 'dependent_work'
            ELSE NULL
        END TransferBlock
    FROM dbo.Appointment a JOIN dbo.CONST_AppointmentStatus st ON st.AppointmentStatusID=a.AppointmentStatusID
    JOIN dbo.CONST_AttendanceStatus att ON att.AttendanceStatusID=a.AttendanceStatusID
    JOIN clauth.AppointmentScopeEvidence e ON e.AppointmentId=a.AppointmentID AND e.StudentId=a.IDNumber
    LEFT JOIN dbo.CONST_AppointmentType typ ON typ.AppointmentTypeID=a.AppointmentTypeID
    OUTER APPLY
    (
        SELECT STRING_AGG(CONVERT(nvarchar(max),concern.ConcernType),N', ')
            WITHIN GROUP (ORDER BY ac.ConcernTypeID) Labels
        FROM dbo.AppointmentConcern ac
        JOIN dbo.CONST_ConcernType concern ON concern.ConcernTypeID=ac.ConcernTypeID
        WHERE ac.AppointmentID=a.AppointmentID
    ) concerns
    LEFT JOIN academic.Enrollment enrollment ON enrollment.EnrollmentID=e.EnrollmentId
      AND enrollment.IDNumber=e.StudentId COLLATE Latin1_General_100_BIN2
    LEFT JOIN academic.ClassSection section ON section.SectionID=enrollment.SectionID
    CROSS APPLY clauth.ConfirmedTransferHasConflict(a.AppointmentID,@NowPh) conflict
    WHERE st.AppointmentStatus='Confirmed' AND a.EmployeeID=@Employee AND a.AppointmentID>@After
      AND e.SchoolYear=DATEFROMPARTS(@Year,8,1) AND e.Department=@Department
      AND (e.HistoricalCounselingDepartment=@Department OR e.HistoricalCounselingDepartment IS NULL OR EXISTS
          (SELECT 1 FROM clauth.PermissionGrant g JOIN clauth.DirectorGrantExpiry x ON x.GrantId=g.GrantId
           WHERE g.AccountId=@Account AND g.SchoolYearStart=@Year
             AND g.DepartmentCode=e.HistoricalCounselingDepartment COLLATE Latin1_General_100_BIN2
             AND g.Capability='director_confirmed_work_read' AND g.GrantedUtc<=@Now AND g.RevokedUtc IS NULL AND x.ExpiresUtc>@Now))
    ORDER BY a.AppointmentID;
END;
GO
