CREATE TABLE clauth.DirectConfirmedTransfer
(
    TransferId uniqueidentifier NOT NULL CONSTRAINT PK_CLDirectConfirmedTransfer PRIMARY KEY,
    AppointmentId int NOT NULL REFERENCES clauth.AppointmentScopeEvidence(AppointmentId),
    OwnerEventId bigint NOT NULL CONSTRAINT UQ_CLDirectConfirmedTransfer_OwnerEvent UNIQUE REFERENCES clauth.AppointmentOwnerEvent(Id),
    DirectorAccount uniqueidentifier NOT NULL,
    DirectorSession uniqueidentifier NOT NULL,
    RequestId uniqueidentifier NOT NULL,
    PreviousOwner varchar(7) NOT NULL REFERENCES dbo.Counselor(EmployeeID),
    NewOwner varchar(7) NOT NULL REFERENCES dbo.Counselor(EmployeeID),
    PreviousCounselorName nvarchar(250) NOT NULL,
    NewCounselorName nvarchar(250) NOT NULL,
    SchoolYear date NOT NULL,
    Department varchar(10) NOT NULL,
    AppointmentDate date NOT NULL,
    StartTime time(0) NOT NULL,
    EndTime time(0) NOT NULL,
    ExpectedVersion char(64) COLLATE Latin1_General_100_BIN2 NOT NULL,
    Version char(64) COLLATE Latin1_General_100_BIN2 NOT NULL,
    ReasonCode varchar(32) NOT NULL,
    OccurredUtc datetime2(7) NOT NULL,
    CONSTRAINT UQ_CLDirectConfirmedTransfer_Request UNIQUE(DirectorAccount,RequestId),
    CONSTRAINT CK_CLDirectConfirmedTransfer_Snapshot CHECK(PreviousOwner<>NewOwner AND StartTime<EndTime
       AND ExpectedVersion NOT LIKE '%[^A-F0-9]%' AND Version NOT LIKE '%[^A-F0-9]%'
       AND ReasonCode IN ('COUNSELOR_UNAVAILABLE','WORKLOAD_BALANCING','STAFF_REASSIGNMENT','COUNSELOR_DEPARTURE',
                          'COVERAGE_CHANGE','ADMINISTRATIVE_CORRECTION'))
);
CREATE INDEX IX_CLDirectConfirmedTransfer_History ON clauth.DirectConfirmedTransfer(AppointmentId,SchoolYear,Department,OccurredUtc,TransferId);
CREATE TABLE clauth.DirectConfirmedTransferNotice
(
    NoticeId bigint IDENTITY CONSTRAINT PK_CLDirectConfirmedTransferNotice PRIMARY KEY,
    TransferId uniqueidentifier NOT NULL REFERENCES clauth.DirectConfirmedTransfer(TransferId),
    Audience varchar(12) NOT NULL,
    Recipient varchar(7) NOT NULL,
    StudentAccount uniqueidentifier NULL,
    CONSTRAINT CK_CLDirectConfirmedTransferNotice_Audience CHECK(
        (Audience='student' AND StudentAccount IS NOT NULL) OR (Audience='counselor' AND StudentAccount IS NULL)),
    CONSTRAINT UQ_CLDirectConfirmedTransferNotice_Recipient UNIQUE(TransferId,Audience,Recipient)
);
CREATE INDEX IX_CLDirectConfirmedTransferNotice_Inbox ON clauth.DirectConfirmedTransferNotice(Audience,Recipient,NoticeId);
