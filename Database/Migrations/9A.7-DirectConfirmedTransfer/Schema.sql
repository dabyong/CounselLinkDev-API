CREATE TABLE clauth.DirectConfirmedTransfer
(
    TransferId uniqueidentifier NOT NULL CONSTRAINT PK_CLDirectConfirmedTransfer PRIMARY KEY,
    RequestId uniqueidentifier NOT NULL,
    DirectorAccount uniqueidentifier NOT NULL,
    AppointmentId int NOT NULL REFERENCES clauth.AppointmentScopeEvidence(AppointmentId),
    PreviousOwner varchar(7) NOT NULL,
    NewOwner varchar(7) NOT NULL,
    SchoolYear date NOT NULL,
    Department varchar(10) NOT NULL,
    AppointmentDate date NOT NULL,
    StartTime time(0) NOT NULL,
    EndTime time(0) NOT NULL,
    PreviousVersion char(64) NOT NULL,
    Version char(64) NOT NULL,
    ReasonCode varchar(32) NOT NULL,
    OccurredUtc datetime2(7) NOT NULL,
    CONSTRAINT UQ_CLDirectConfirmedTransfer_Request UNIQUE(DirectorAccount,RequestId),
    CONSTRAINT CK_CLDirectConfirmedTransfer_Interval CHECK(EndTime>StartTime),
    CONSTRAINT CK_CLDirectConfirmedTransfer_Owners CHECK(NewOwner<>PreviousOwner),
    CONSTRAINT CK_CLDirectConfirmedTransfer_Reason CHECK(ReasonCode COLLATE Latin1_General_100_BIN2 IN
        ('COUNSELOR_UNAVAILABLE','WORKLOAD_BALANCING','STAFF_REASSIGNMENT','COUNSELOR_DEPARTURE',
         'COVERAGE_CHANGE','ADMINISTRATIVE_CORRECTION'))
);
CREATE INDEX IX_CLDirectConfirmedTransfer_History
    ON clauth.DirectConfirmedTransfer(AppointmentId,SchoolYear,Department,OccurredUtc DESC,TransferId);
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
CREATE INDEX IX_CLDirectConfirmedTransferNotice_Inbox
    ON clauth.DirectConfirmedTransferNotice(Audience,Recipient,NoticeId) INCLUDE(TransferId,StudentAccount);
