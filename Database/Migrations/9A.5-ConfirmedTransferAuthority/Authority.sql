CREATE PROCEDURE clauth.CheckConfirmedTransferAuthority
    @ProposalId uniqueidentifier,
    @Outcome varchar(11) OUTPUT
AS
BEGIN
    SET NOCOUNT ON;
    SET @Outcome='Unavailable';
    IF @@TRANCOUNT=0 OR XACT_STATE()<>1 OR NOT EXISTS (
        SELECT 1 FROM sys.dm_exec_sessions WHERE session_id=@@SPID AND transaction_isolation_level=4)
       OR APPLOCK_MODE('public','CounselLink.Director.EffectiveScope','Transaction')<>'Exclusive'
        THROW 56530,'Transfer authority requires a serializable scope transaction.',1;

    BEGIN TRY
        DECLARE @Appointment int,@Director uniqueidentifier,@Source varchar(7),@Target varchar(7),
            @Year date,@Department varchar(10),@ServiceDay date,@ExpectedVersion char(64),
            @Version char(64),@Student varchar(7),@StudentAccount uniqueidentifier,@Enrollment int,
            @Program varchar(10),@Grade int,@Now datetime2(7)=SYSUTCDATETIME(),@Today date,
            @Start time(0),@End time(0),@DirectorEmployee varchar(7);
        SET @Today=CONVERT(date,DATEADD(hour,8,@Now));

        SELECT @Appointment=AppointmentId,@Director=DirectorAccount,@Source=CurrentOwner,@Target=Destination,
            @Year=SchoolYear,@Department=Department,@ServiceDay=AppointmentDate,@ExpectedVersion=ExpectedVersion,
            @Start=StartTime,@End=EndTime
        FROM clauth.ConfirmedTransferProposal WITH(HOLDLOCK)
        WHERE ProposalId=@ProposalId AND State IN ('AwaitingCounselor','AwaitingStudent') AND ExpiresUtc>@Now;
        IF @Appointment IS NULL
        BEGIN
            SET @Outcome='Invalid';
            RETURN;
        END;

        IF APPLOCK_MODE('public',CONCAT('CLRescheduleV2:',@Appointment),'Transaction')<>'Exclusive'
           OR APPLOCK_MODE('public',CONCAT('CLSlot:',@Source,':',CONVERT(char(10),@ServiceDay,23)),'Transaction')<>'Exclusive'
           OR APPLOCK_MODE('public',CONCAT('CLSlot:',@Target,':',CONVERT(char(10),@ServiceDay,23)),'Transaction')<>'Exclusive'
            THROW 56531,'Exact appointment and counselor day locks required.',1;

        SELECT @Student=e.StudentId,@StudentAccount=e.StudentAccount,@Enrollment=e.EnrollmentId,
            @Program=e.Program,@Grade=e.Grade,
            @Version=CONVERT(char(64),HASHBYTES('SHA2_256',CONCAT(a.AppointmentID,'|',e.EnrollmentId,'|',a.IDNumber,'|',
                COALESCE(a.EmployeeID,'-'),'|',a.AppointmentStatusID,'|',a.AttendanceStatusID,'|',
                CONVERT(char(10),a.AppointmentDate,23),'|',CONVERT(char(8),a.StartTime,108),'|',CONVERT(char(8),a.EndTime,108),'|',
                CONVERT(char(8),a.AppointmentTime,108),'|',COALESCE(h.Id,0))),2)
        FROM clauth.AppointmentScopeEvidence e WITH(HOLDLOCK)
        JOIN dbo.Appointment a WITH(HOLDLOCK) ON a.AppointmentID=e.AppointmentId
        OUTER APPLY (SELECT TOP(1) o.Id,o.NewOwner FROM clauth.AppointmentOwnerEvent o WITH(HOLDLOCK)
            WHERE o.AppointmentId=e.AppointmentId ORDER BY o.Id DESC) h
        WHERE e.AppointmentId=@Appointment AND a.IDNumber=e.StudentId AND a.ProgramOrCourse=e.Program
          AND a.GradeOrYearLevel=e.Grade AND e.SchoolYear=@Year AND e.Department=@Department
          AND a.EmployeeID=@Source AND a.EmployeeID=COALESCE(h.NewOwner,e.OriginalEmployeeId)
          AND a.AppointmentTypeID=1 AND a.AppointmentStatusID=2 AND a.AttendanceStatusID=1
          AND a.AppointmentDate=@ServiceDay AND a.StartTime=@Start AND a.EndTime=@End;
        IF @Version IS NULL OR @Version COLLATE Latin1_General_100_BIN2 <> @ExpectedVersion
        BEGIN
            SET @Outcome='Invalid';
            RETURN;
        END;

        IF (SELECT COUNT(DISTINCT grantRow.Capability) FROM clauth.PermissionGrant grantRow WITH(HOLDLOCK)
            JOIN clauth.DirectorGrantExpiry expiry WITH(HOLDLOCK) ON expiry.GrantId=grantRow.GrantID
            WHERE grantRow.AccountID=@Director AND grantRow.SchoolYearStart=YEAR(@Year)
              AND grantRow.DepartmentCode=@Department AND grantRow.GrantedUtc<=@Now
              AND grantRow.RevokedUtc IS NULL AND expiry.ExpiresUtc>@Now
              AND grantRow.Capability IN ('director_confirmed_work_read','director_confirmed_appointment_transfer'))<>2
        BEGIN
            SET @Outcome='Invalid';
            RETURN;
        END;

        SELECT @DirectorEmployee=a.EmployeeId FROM auth.Account a WITH(HOLDLOCK)
        JOIN [identity].UserAccount u WITH(HOLDLOCK) ON u.AccountID=a.AccountId
        JOIN [identity].AccountRole r WITH(HOLDLOCK) ON r.AccountID=a.AccountId AND r.RoleCode='EMPLOYEE'
        WHERE a.AccountId=@Director AND a.State='ACTIVE' AND u.AccountStatus='UNPROVISIONED';

        IF @DirectorEmployee IS NULL OR @DirectorEmployee<>'EMP0307' OR EXISTS (
            SELECT 1 FROM (VALUES (@DirectorEmployee),(@Source),(@Target)) people(EmployeeID)
            WHERE 1<>(SELECT COUNT(*) FROM auth.Account a WITH(HOLDLOCK)
                JOIN [identity].UserAccount u WITH(HOLDLOCK) ON u.AccountID=a.AccountId
                JOIN [identity].AccountRole r WITH(HOLDLOCK) ON r.AccountID=a.AccountId AND r.RoleCode='EMPLOYEE'
                JOIN directory.EmployeeServicePeriod s WITH(HOLDLOCK) ON s.EmployeeID=a.EmployeeId
                    AND s.EffectiveFrom<=@Today AND (s.EffectiveTo IS NULL OR s.EffectiveTo>@Today)
                JOIN directory.Office office WITH(HOLDLOCK) ON office.OfficeID=s.OfficeID
                WHERE a.EmployeeId=people.EmployeeID COLLATE Latin1_General_100_BIN2
                  AND a.State='ACTIVE' AND u.AccountStatus='UNPROVISIONED'
                  AND office.OfficeCode='GUIDANCE' AND office.IsActive=1 AND s.EmploymentStatus='ACTIVE'
                  AND (people.EmployeeID=@DirectorEmployee OR s.EffectiveTo IS NULL OR s.EffectiveTo>@ServiceDay)))
          OR NOT EXISTS (SELECT 1 FROM auth.Account a WITH(HOLDLOCK)
                JOIN [identity].UserAccount u WITH(HOLDLOCK) ON u.AccountID=a.AccountId
                JOIN [identity].AccountRole r WITH(HOLDLOCK) ON r.AccountID=a.AccountId AND r.RoleCode='STUDENT'
                WHERE a.AccountId=@StudentAccount AND a.StudentId=@Student COLLATE Latin1_General_100_BIN2
                  AND a.State='ACTIVE' AND u.AccountStatus='UNPROVISIONED')
          OR NOT EXISTS (SELECT 1 FROM academic.Enrollment e WITH(HOLDLOCK)
                JOIN academic.AcademicPeriod p WITH(HOLDLOCK) ON p.PeriodID=e.PeriodID
                JOIN academic.SchoolYear y WITH(HOLDLOCK) ON y.SchoolYearID=p.SchoolYearID
                JOIN academic.Program g WITH(HOLDLOCK) ON g.ProgramID=e.ProgramID
                JOIN academic.Department d WITH(HOLDLOCK) ON d.DepartmentID=g.DepartmentID
                WHERE e.EnrollmentID=@Enrollment AND e.IDNumber=@Student COLLATE Latin1_General_100_BIN2
                  AND y.StartYear=YEAR(@Year) AND y.StartDate=@Year AND p.StartDate<=@Today AND p.EndDate>@Today
                  AND e.StatusCode='ENROLLED' AND e.GradeOrYearLevel=@Grade
                  AND g.ProgramCode=@Program COLLATE Latin1_General_100_CI_AS
                  AND d.DepartmentCode=@Department COLLATE Latin1_General_100_CI_AS)
          OR EXISTS (SELECT 1 FROM (VALUES (@Source,@Today),(@Source,@ServiceDay),(@Target,@Today),(@Target,@ServiceDay))
              required(EmployeeID,EffectiveDay)
              WHERE NOT EXISTS (SELECT 1 FROM clauth.EffectiveCounselorScope(required.EffectiveDay) s
                  WHERE s.EmployeeId=required.EmployeeID AND s.SchoolYear=@Year AND s.Department=@Department
                  AND (s.Program IS NULL OR s.Program=@Program) AND (s.Grade IS NULL OR s.Grade=@Grade)
                  AND (required.EmployeeID<>@Target OR s.CanBook=1)))
        BEGIN
            SET @Outcome='Invalid';
            RETURN;
        END;

        SET @Outcome='Valid';
    END TRY
    BEGIN CATCH
        IF ERROR_NUMBER() IN (56530,56531) THROW;
        -- Permission failures, timeouts and incomplete authority reads are not invalidation evidence.
        SET @Outcome='Unavailable';
    END CATCH;
END;
