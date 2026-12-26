IF @@TRANCOUNT<>1 OR DB_ID()<>96 OR DB_NAME()<>'CounselLink_SA04C_Portal'
 OR NOT EXISTS(SELECT 1 FROM sys.extended_properties WHERE class=0 AND name='CounselLink.SA04CDisposable'
 AND CONVERT(varchar(64),value)='SA04C-Portal-ISOLATED') THROW 58410,'Pilot only',1;
CREATE TABLE sa02.AccessEvent(Id bigint IDENTITY PRIMARY KEY,AtUtc datetime2 NOT NULL DEFAULT SYSUTCDATETIME(),
 RequestId uniqueidentifier NOT NULL,Actor uniqueidentifier,Subject uniqueidentifier,ActionCode varchar(24),
 ReasonCode varchar(24),Outcome varchar(32) NOT NULL,BeforeRevision bigint,AfterRevision bigint,
 Recipient varchar(24),DueUtc datetime2);
CREATE INDEX IX_AccessEvents ON sa02.AccessEvent(RequestId,Id);
GRANT INSERT ON sa02.AccessEvent TO sa02_host;
CREATE TABLE sa02.LoginLink(Portal uniqueidentifier PRIMARY KEY,Legacy uniqueidentifier UNIQUE NOT NULL,
 AccountId uniqueidentifier NOT NULL REFERENCES sa01.AccessState,Reference uniqueidentifier UNIQUE NOT NULL DEFAULT NEWID());
GRANT SELECT,INSERT ON sa02.LoginLink TO sa02_host;
INSERT sa02.ReadPermission VALUES('ADMIN','admin.sessions.revoke'),('ADMIN','admin.accounts.suspend'),
 ('ADMIN','admin.accounts.reinstate'),('ADMIN','admin.recovery.refer');
GO
CREATE PROCEDURE sa04.Mirror @subject uniqueidentifier,@id uniqueidentifier,@generation int AS
BEGIN
 DECLARE @now datetime2(3)=SYSUTCDATETIME();
 INSERT auth.Session(SessionId,AccountId,Generation,AuthenticatedUtc,LastActiveUtc,DeadlineUtc)
 SELECT @id,AccountId,Generation,@now,@now,DATEADD(hour,8,@now) FROM auth.Account
 WHERE AccountId=@subject AND Generation=@generation AND State='ACTIVE' AND EmployeeId IS NOT NULL AND StudentId IS NULL;
 IF @@ROWCOUNT<>1 THROW 58411,'Login conflict',1;
END
GO
CREATE PROCEDURE sa02.Policy @subject uniqueidentifier AS
BEGIN
 SELECT s.Revision,s.Held,b.Duty,
 CONVERT(bit,IIF(EXISTS(SELECT 1 FROM clauth.DirectorDesignation d WITH(HOLDLOCK)
  WHERE d.AccountId=@subject AND d.RevokedUtc IS NULL),1,0)) Director,
 CASE WHEN EXISTS(SELECT 1 FROM dbo.Appointment t WITH(HOLDLOCK)
    WHERE t.EmployeeID=a.EmployeeId COLLATE Latin1_General_100_BIN2 AND t.AppointmentStatusID IN(1,2,5))
   OR EXISTS(SELECT 1 FROM clauth.ResponsibilityPeriod r WITH(HOLDLOCK)
    WHERE r.EmployeeId=a.EmployeeId COLLATE Latin1_General_100_BIN2 AND r.EffectiveTo>CONVERT(date,DATEADD(hour,8,SYSUTCDATETIME())))
  THEN 'Yes' WHEN EXISTS(SELECT 1 FROM dbo.Appointment t WITH(HOLDLOCK)
   WHERE t.EmployeeID=a.EmployeeId COLLATE Latin1_General_100_BIN2) THEN 'Unknown' ELSE 'No' END Work
 FROM sa01.AccessState s WITH(UPDLOCK,HOLDLOCK) JOIN auth.Account a ON a.AccountId=s.AccountId
 LEFT JOIN sa02.Binding b ON b.AccountId=s.AccountId
 WHERE s.AccountId=@subject AND a.StudentId IS NULL AND a.EmployeeId IS NOT NULL;
END
GO
CREATE PROCEDURE sa02.Advance @subject uniqueidentifier,@prior bigint,@hold bit AS
BEGIN
 IF @@TRANCOUNT<>1 THROW 58412,'Transaction required',1;
 UPDATE sa01.AccessState SET Revision=Revision+1,Held=@hold WHERE AccountId=@subject AND Revision=@prior;
 IF @@ROWCOUNT<>1 THROW 58413,'Stale version',1;
END
GO
GRANT EXECUTE ON sa04.Mirror TO sa02_host;
GRANT EXECUTE ON sa02.Policy TO sa02_host;
GRANT EXECUTE ON sa02.Advance TO sa02_host;
DECLARE @pwd varchar(64)=CONVERT(varchar(64),CRYPT_GEN_RANDOM(32),2);
EXEC('CREATE CERTIFICATE SA04CImpact ENCRYPTION BY PASSWORD='''+@pwd+''' WITH SUBJECT=''SA04C redacted continuity flag''');
CREATE USER SA04CImpactReader FROM CERTIFICATE SA04CImpact;
REVOKE CONNECT FROM SA04CImpactReader;
GRANT SELECT ON auth.Account(AccountId,EmployeeId,StudentId) TO SA04CImpactReader;
GRANT SELECT ON clauth.DirectorDesignation(AccountId,RevokedUtc) TO SA04CImpactReader;
GRANT SELECT ON clauth.ResponsibilityPeriod(EmployeeId,EffectiveTo) TO SA04CImpactReader;
GRANT SELECT ON dbo.Appointment(EmployeeID,AppointmentStatusID) TO SA04CImpactReader;
EXEC('ADD SIGNATURE TO sa02.Policy BY CERTIFICATE SA04CImpact WITH PASSWORD='''+@pwd+'''');
ALTER CERTIFICATE SA04CImpact REMOVE PRIVATE KEY;
