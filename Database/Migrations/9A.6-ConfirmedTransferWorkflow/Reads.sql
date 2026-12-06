CREATE PROCEDURE clauth.ReadConfirmedTransfers
    @Actor uniqueidentifier,@Identity varchar(7),@Audience varchar(12),@Proposal uniqueidentifier=NULL,
    @Appointment int=NULL,@Year date=NULL,@Department varchar(10)=NULL
AS
BEGIN
    SET NOCOUNT ON;
    SELECT TOP(100) p.ProposalId,p.AppointmentId,p.CurrentOwner,p.Destination,
        CONCAT(src.FirstName,' ',src.LastName) AS CurrentCounselorName,
        CONCAT(dst.FirstName,' ',dst.LastName) AS DestinationCounselorName,
        p.AppointmentDate,p.StartTime,p.EndTime,p.CreatedUtc,p.ExpiresUtc,p.State,
        CONVERT(char(16),CONVERT(binary(8),p.Revision),2) AS Version,
        CASE WHEN @Audience='director' THEN p.ReasonCode END AS ReasonCode,
        CASE WHEN @Audience='director' THEN latest.ReasonCode END AS LastReasonCode,
        CASE WHEN @Audience='director' THEN CONVERT(bit,CASE WHEN p.State='Invalidated' AND
            a.EmployeeID=p.CurrentOwner AND a.AppointmentStatusID=2 THEN 1 ELSE 0 END) END AS NeedsBookingReview
    FROM clauth.ConfirmedTransferProposal p JOIN clauth.AppointmentScopeEvidence e ON e.AppointmentId=p.AppointmentId
    JOIN dbo.Appointment a ON a.AppointmentID=p.AppointmentId
    JOIN dbo.Counselor src ON src.EmployeeID=p.CurrentOwner JOIN dbo.Counselor dst ON dst.EmployeeID=p.Destination
    OUTER APPLY (SELECT TOP(1) event.ReasonCode FROM clauth.ConfirmedTransferEvent event
        WHERE event.ProposalId=p.ProposalId ORDER BY event.EventId DESC) latest
    WHERE (@Proposal IS NULL OR p.ProposalId=@Proposal) AND (@Appointment IS NULL OR p.AppointmentId=@Appointment)
      AND ((@Audience='student' AND e.StudentAccount=@Actor)
        OR (@Audience='counselor' AND @Identity IN(p.CurrentOwner,p.Destination))
        OR (@Audience='director' AND @Appointment=p.AppointmentId AND p.SchoolYear=@Year AND p.Department=@Department
          AND 2=(SELECT COUNT(DISTINCT g.Capability) FROM clauth.PermissionGrant g
              JOIN clauth.DirectorGrantExpiry x ON x.GrantId=g.GrantID
              WHERE g.AccountID=@Actor AND g.SchoolYearStart=YEAR(@Year) AND g.DepartmentCode=@Department
                AND g.Capability IN ('director_confirmed_work_read','director_confirmed_appointment_transfer')
                AND g.GrantedUtc<=SYSUTCDATETIME() AND g.RevokedUtc IS NULL AND x.ExpiresUtc>SYSUTCDATETIME())))
    ORDER BY p.CreatedUtc DESC,p.ProposalId DESC;
END;
GO
CREATE PROCEDURE clauth.ReadConfirmedTransferNotices @Audience varchar(12),@Recipient varchar(7),@After bigint
AS
BEGIN
    SET NOCOUNT ON;
    SELECT TOP(100) n.NoticeId,e.ProposalId,p.AppointmentId,e.Transition AS Event,p.AppointmentDate,p.StartTime,p.EndTime,
        p.Destination AS ProposedCounselor,CONCAT(c.FirstName,' ',c.LastName) AS ProposedCounselorName,e.OccurredUtc
    FROM clauth.ConfirmedTransferNotice n JOIN clauth.ConfirmedTransferEvent e ON e.EventId=n.EventId
    JOIN clauth.ConfirmedTransferProposal p ON p.ProposalId=e.ProposalId
    JOIN dbo.Counselor c ON c.EmployeeID=p.Destination
    WHERE n.Audience=@Audience AND n.Recipient=@Recipient AND n.NoticeId>@After ORDER BY n.NoticeId;
END;
GO
CREATE PROCEDURE clauth.ReadConfirmedTransferReconcile @After uniqueidentifier=NULL
AS
BEGIN
    SET NOCOUNT ON;
    SELECT TOP(32) ProposalId FROM clauth.ConfirmedTransferProposal
    WHERE State IN ('AwaitingCounselor','AwaitingStudent') AND (@After IS NULL OR ProposalId>@After) ORDER BY ProposalId;
END;
