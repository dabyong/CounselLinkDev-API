CREATE PROCEDURE clauth.ReadDirectConfirmedTransfers
    @Actor uniqueidentifier,@Appointment int,@Year date,@Department varchar(10)
AS
BEGIN
    SET NOCOUNT ON;
    SELECT TOP(100) t.TransferId,t.AppointmentId,t.RequestId,t.PreviousOwner,t.NewOwner,
        t.PreviousCounselorName,t.NewCounselorName,t.AppointmentDate,t.StartTime,t.EndTime,
        'Committed' AS Outcome,'Confirmed' AS AppointmentStatus,t.Version,t.ReasonCode,t.OccurredUtc
    FROM clauth.DirectConfirmedTransfer t
    WHERE t.AppointmentId=@Appointment AND t.SchoolYear=@Year AND t.Department=@Department
      AND 2=(SELECT COUNT(DISTINCT g.Capability) FROM clauth.PermissionGrant g
          JOIN clauth.DirectorGrantExpiry x ON x.GrantId=g.GrantID
          WHERE g.AccountID=@Actor AND g.SchoolYearStart=YEAR(@Year) AND g.DepartmentCode=@Department
            AND g.Capability IN ('director_confirmed_work_read','director_confirmed_appointment_transfer')
            AND g.GrantedUtc<=SYSUTCDATETIME() AND g.RevokedUtc IS NULL AND x.ExpiresUtc>SYSUTCDATETIME())
    ORDER BY t.OccurredUtc DESC,t.OwnerEventId DESC;
END;
GO
CREATE PROCEDURE clauth.ReadDirectConfirmedTransferNotices
    @Actor uniqueidentifier,@Audience varchar(12),@Recipient varchar(7),@After bigint
AS
BEGIN
    SET NOCOUNT ON;
    SELECT TOP(100) n.NoticeId,t.TransferId,t.AppointmentId,'Committed' AS Event,t.AppointmentDate,t.StartTime,t.EndTime,
        t.NewOwner AS ProposedCounselor,t.NewCounselorName AS ProposedCounselorName,t.OccurredUtc
    FROM clauth.DirectConfirmedTransferNotice n JOIN clauth.DirectConfirmedTransfer t ON t.TransferId=n.TransferId
    JOIN clauth.AppointmentScopeEvidence e ON e.AppointmentId=t.AppointmentId
    WHERE n.Audience=@Audience AND n.Recipient=@Recipient AND n.NoticeId>@After
      AND ((@Audience='student' AND n.StudentAccount=@Actor AND e.StudentAccount=@Actor AND e.StudentId=@Recipient)
          OR (@Audience='counselor' AND @Recipient IN(t.PreviousOwner,t.NewOwner)))
    ORDER BY n.NoticeId;
END;
