CREATE SCHEMA auth AUTHORIZATION dbo;
GO
CREATE TABLE auth.Account (
    AccountId uniqueidentifier NOT NULL CONSTRAINT PK_AuthAccount PRIMARY KEY,
    Alias varchar(7) COLLATE Latin1_General_100_BIN2 NOT NULL CONSTRAINT UQ_AuthAccount_Alias UNIQUE,
    StudentId varchar(7) COLLATE Latin1_General_100_BIN2 NULL,
    EmployeeId varchar(7) COLLATE Latin1_General_100_BIN2 NULL,
    State varchar(12) NOT NULL CONSTRAINT DF_AuthAccount_State DEFAULT 'PENDING',
    Generation int NOT NULL CONSTRAINT DF_AuthAccount_Generation DEFAULT 0,
    CONSTRAINT FK_AuthAccount_Erp FOREIGN KEY (AccountId) REFERENCES [identity].UserAccount(AccountID),
    CONSTRAINT FK_AuthAccount_Student FOREIGN KEY (StudentId) REFERENCES directory.Student(IDNumber),
    CONSTRAINT FK_AuthAccount_Employee FOREIGN KEY (EmployeeId) REFERENCES directory.Employee(EmployeeID),
    CONSTRAINT CK_AuthAccount_Alias CHECK (
        DATALENGTH(Alias)=7 AND Alias NOT LIKE '%[^A-Z0-9]%' AND
        ((StudentId IS NOT NULL AND EmployeeId IS NULL AND Alias=StudentId) OR
         (EmployeeId IS NOT NULL AND StudentId IS NULL AND Alias=EmployeeId))),
    CONSTRAINT CK_AuthAccount_State CHECK (State IN ('PENDING','ACTIVE','DISABLED') AND Generation>=0)
);
GO
CREATE TRIGGER auth.TR_AccountBinding ON auth.Account AFTER INSERT, UPDATE
AS
BEGIN
    SET NOCOUNT ON;
    IF UPDATE(AccountId) AND EXISTS (SELECT 1 FROM deleted)
      THROW 56090, 'Authentication subject is immutable.', 1;
    IF EXISTS (SELECT 1 FROM inserted i JOIN deleted d ON d.AccountId=i.AccountId WHERE d.Alias<>i.Alias)
      THROW 56090, 'Authentication subtype binding is immutable.', 1;
    IF EXISTS (
      SELECT 1 FROM inserted i JOIN [identity].UserAccount a ON a.AccountID=i.AccountId
      LEFT JOIN directory.Student s ON s.PersonID=a.PersonID AND s.IDNumber=i.StudentId
      LEFT JOIN directory.Employee e ON e.PersonID=a.PersonID AND e.EmployeeID=i.EmployeeId
      WHERE (s.IDNumber IS NULL AND e.EmployeeID IS NULL)
        OR NOT EXISTS (SELECT 1 FROM [identity].AccountRole r WHERE r.AccountID=a.AccountID
            AND r.RoleCode=CASE WHEN s.IDNumber IS NOT NULL THEN 'STUDENT' ELSE 'EMPLOYEE' END)
    ) THROW 56090, 'Authentication subtype binding disagrees with ERP.', 1;
END;
GO
CREATE TABLE auth.Credential (
    AccountId uniqueidentifier NOT NULL CONSTRAINT PK_AuthCredential PRIMARY KEY,
    PasswordHash nvarchar(512) NOT NULL,
    ChangedUtc datetime2(3) NOT NULL,
    CONSTRAINT FK_AuthCredential_Account FOREIGN KEY (AccountId) REFERENCES auth.Account(AccountId)
);
CREATE TABLE auth.CredentialAction (
    ActionId uniqueidentifier NOT NULL CONSTRAINT PK_AuthCredentialAction PRIMARY KEY,
    AccountId uniqueidentifier NOT NULL,
    Purpose varchar(10) NOT NULL,
    Digest binary(32) NOT NULL CONSTRAINT UQ_AuthCredentialAction_Digest UNIQUE,
    ExpiresUtc datetime2(3) NOT NULL,
    EndedUtc datetime2(3) NULL,
    CONSTRAINT FK_AuthCredentialAction_Account FOREIGN KEY (AccountId) REFERENCES auth.Account(AccountId),
    CONSTRAINT CK_AuthCredentialAction_Purpose CHECK (Purpose IN ('ACTIVATE','RECOVER'))
);
CREATE UNIQUE INDEX UX_AuthCredentialAction_Open ON auth.CredentialAction(AccountId) WHERE EndedUtc IS NULL;
CREATE TABLE auth.Session (
    SessionId uniqueidentifier NOT NULL CONSTRAINT PK_AuthSession PRIMARY KEY,
    AccountId uniqueidentifier NOT NULL,
    Generation int NOT NULL,
    AuthenticatedUtc datetime2(3) NOT NULL,
    LastActiveUtc datetime2(3) NOT NULL,
    DeadlineUtc datetime2(3) NOT NULL,
    RevokedUtc datetime2(3) NULL,
    CONSTRAINT FK_AuthSession_Account FOREIGN KEY (AccountId) REFERENCES auth.Account(AccountId),
    CONSTRAINT CK_AuthSession_Times CHECK (LastActiveUtc>=AuthenticatedUtc AND DeadlineUtc>AuthenticatedUtc 
        AND DeadlineUtc<=DATEADD(day,7,AuthenticatedUtc))
);
CREATE INDEX IX_AuthSession_Account ON auth.Session(AccountId,RevokedUtc);
CREATE TABLE auth.SessionGrant (
    SessionId uniqueidentifier NOT NULL,
    Audience varchar(32) COLLATE Latin1_General_100_BIN2 NOT NULL,
    ClientId varchar(32) COLLATE Latin1_General_100_BIN2 NOT NULL,
    AuthorizationId nvarchar(450) NOT NULL CONSTRAINT UQ_AuthSessionGrant_Authorization UNIQUE,
    Issued bit NOT NULL CONSTRAINT DF_AuthSessionGrant_Issued DEFAULT 0,
    CONSTRAINT PK_AuthSessionGrant PRIMARY KEY (SessionId,Audience),
    CONSTRAINT FK_AuthSessionGrant_Session FOREIGN KEY (SessionId) REFERENCES auth.Session(SessionId),
    CONSTRAINT CK_AuthSessionGrant_Audience CHECK (
        (Audience='counsellink-api' AND ClientId='phase5b-counseling') OR
        (Audience='counsellink-erp-api' AND ClientId='phase5b-erp'))
);
CREATE TABLE auth.SecurityAudit (
    EventId bigint IDENTITY NOT NULL CONSTRAINT PK_AuthSecurityAudit PRIMARY KEY,
    OccurredUtc datetime2(3) NOT NULL,
    EventCode varchar(32) NOT NULL,
    AccountId uniqueidentifier NULL,
    SessionId uniqueidentifier NULL,
    CorrelationId uniqueidentifier NOT NULL
);
GO
