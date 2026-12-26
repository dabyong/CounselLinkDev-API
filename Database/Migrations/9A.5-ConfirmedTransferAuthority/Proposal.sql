CREATE TABLE clauth.ConfirmedTransferProposal
(
    ProposalId uniqueidentifier NOT NULL CONSTRAINT PK_CLConfirmedTransferProposal PRIMARY KEY,
    RequestId uniqueidentifier NOT NULL,
    AppointmentId int NOT NULL,
    DirectorAccount uniqueidentifier NOT NULL,
    CurrentOwner varchar(7) NOT NULL,
    Destination varchar(7) NOT NULL,
    ExpectedVersion char(64) COLLATE Latin1_General_100_BIN2 NOT NULL,
    SchoolYear date NOT NULL,
    Department varchar(10) NOT NULL,
    AppointmentDate date NOT NULL,
    StartTime time(0) NOT NULL,
    EndTime time(0) NOT NULL,
    CreatedUtc datetime2(7) NOT NULL,
    ExpiresUtc datetime2(7) NOT NULL,
    State varchar(20) COLLATE Latin1_General_100_BIN2 NOT NULL,
    CONSTRAINT FK_CLConfirmedTransferProposal_Evidence FOREIGN KEY(AppointmentId)
        REFERENCES clauth.AppointmentScopeEvidence(AppointmentId),
    CONSTRAINT FK_CLConfirmedTransferProposal_Source FOREIGN KEY(CurrentOwner) REFERENCES dbo.Counselor(EmployeeID),
    CONSTRAINT FK_CLConfirmedTransferProposal_Target FOREIGN KEY(Destination) REFERENCES dbo.Counselor(EmployeeID),
    CONSTRAINT UQ_CLConfirmedTransferProposal_Request UNIQUE(DirectorAccount,RequestId),
    CONSTRAINT CK_CLConfirmedTransferProposal_State CHECK
        (State IN ('AwaitingCounselor','AwaitingStudent','Committed','Declined','Expired','Withdrawn','Invalidated')),
    CONSTRAINT CK_CLConfirmedTransferProposal_Snapshot CHECK
        (CurrentOwner<>Destination AND StartTime<EndTime AND ExpiresUtc>CreatedUtc AND
         ExpiresUtc<=DATEADD(hour,24,CreatedUtc) AND
         ExpiresUtc<=DATEADD(second,DATEDIFF(second,CONVERT(time(0),'00:00'),StartTime),
             DATEADD(hour,-8,CONVERT(datetime2(7),AppointmentDate))) AND
         ExpectedVersion NOT LIKE '%[^A-F0-9]%')
);
CREATE UNIQUE INDEX UX_CLConfirmedTransferProposal_Open ON clauth.ConfirmedTransferProposal(AppointmentId)
WHERE State IN ('AwaitingCounselor','AwaitingStudent');
CREATE INDEX IX_CLConfirmedTransferProposal_Reconcile ON clauth.ConfirmedTransferProposal(State,ExpiresUtc,ProposalId);
