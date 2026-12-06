CREATE PROCEDURE clauth.ReadDirectConfirmedTransferHistory
    @Actor uniqueidentifier,@Appointment int,@Year date,@Department varchar(10)
AS
BEGIN
    SET NOCOUNT ON;
    IF (SELECT COUNT(DISTINCT g.Capability)
        FROM clauth.PermissionGrant g JOIN clauth.DirectorGrantExpiry e ON e.GrantId=g.GrantId
        WHERE g.AccountID=@Actor AND g.SchoolYearStart=YEAR(@Year) AND g.DepartmentCode=@Department
          AND g.Capability IN ('director_confirmed_work_read','director_confirmed_appointment_transfer')
          AND g.RevokedUtc IS NULL AND g.GrantedUtc<=SYSUTCDATETIME() AND e.ExpiresUtc>SYSUTCDATETIME())<>2
        THROW 56543,'Transfer history authority unavailable.',1;
    SELECT TransferId,RequestId,AppointmentId,PreviousOwner,NewOwner,AppointmentDate,StartTime,EndTime,Version,
        OccurredUtc,ReasonCode FROM clauth.DirectConfirmedTransfer
        WHERE AppointmentId=@Appointment AND SchoolYear=@Year AND Department=@Department
        ORDER BY OccurredUtc DESC,TransferId;
END;
GO
CREATE PROCEDURE clauth.ReadDirectConfirmedTransferNotices
    @Actor uniqueidentifier,@Recipient varchar(7),@Audience varchar(12),@After bigint
AS
BEGIN
    SET NOCOUNT ON;
    SELECT TOP(100) n.NoticeId,t.TransferId,t.AppointmentId,t.AppointmentDate,t.StartTime,t.EndTime,t.NewOwner,
        COALESCE(NULLIF(CONCAT_WS(' ',c.FirstName,c.LastName),''),t.NewOwner) AS NewCounselorName,t.OccurredUtc
    FROM clauth.DirectConfirmedTransferNotice n
    JOIN clauth.DirectConfirmedTransfer t ON t.TransferId=n.TransferId
    LEFT JOIN dbo.Counselor c ON c.EmployeeID=t.NewOwner
    WHERE n.Audience=@Audience AND n.Recipient=@Recipient AND n.NoticeId>@After
      AND (@Audience='counselor' OR (@Audience='student' AND n.StudentAccount=@Actor))
    ORDER BY n.NoticeId;
END;
