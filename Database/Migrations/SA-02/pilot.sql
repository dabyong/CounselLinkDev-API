IF @@TRANCOUNT<>1 OR XACT_STATE()<>1 OR SCHEMA_ID('sa02') IS NOT NULL
 OR NOT EXISTS(SELECT 1 FROM sys.extended_properties WHERE class=0 AND name='CounselLink.SA02Disposable'
 AND (DB_NAME()='CounselLink_SA02_Mutation' AND DB_ID()=81 AND CONVERT(varchar(64),value)='SA02-Mutation-ISOLATED'
 OR DB_NAME()='CounselLink_SA02_Concurrency' AND DB_ID()=82 AND CONVERT(varchar(64),value)='SA02-Concurrency-ISOLATED'))
 THROW 58200,'Disposable pilot only',1;
CREATE USER sa02_host WITHOUT LOGIN;
CREATE USER sa02_operator WITHOUT LOGIN;
EXEC('CREATE SCHEMA sa02 AUTHORIZATION sa01_owner');
CREATE TABLE sa02.Registry(Id int PRIMARY KEY CHECK(Id=1), Body nvarchar(max) NOT NULL CHECK(ISJSON(Body)=1),
 Digest binary(32) NOT NULL);
CREATE TABLE sa02.Binding(AccountId uniqueidentifier PRIMARY KEY REFERENCES sa01.AccessState,
 Alias varchar(7) COLLATE Latin1_General_100_BIN2 NOT NULL UNIQUE, Duty varchar(16) NOT NULL);
CREATE TABLE sa02.Alert(Id bigint IDENTITY PRIMARY KEY, AtUtc datetime2 DEFAULT SYSUTCDATETIME(),
 Actor uniqueidentifier, Subject uniqueidentifier, EventCode varchar(40) NOT NULL,
 RequestId uniqueidentifier NOT NULL, Revision bigint, SessionId uniqueidentifier);
CREATE TABLE sa02.Parent(SessionId uniqueidentifier PRIMARY KEY, AccountId uniqueidentifier REFERENCES sa02.Binding);
GO
CREATE PROCEDURE sa02.ReadPilot AS
BEGIN
 SELECT b.AccountId,b.Alias,b.Duty,s.Revision,e.Generation,c.PasswordHash,
 CONVERT(bit,CASE WHEN t.TermId IS NOT NULL THEN 1 ELSE 0 END) Appointed,
 t.EndsUtc,s.RecoveryReady
 FROM sa02.Binding b JOIN sa01.AccessState s ON b.AccountId=s.AccountId
 JOIN sa01.Eligible(SYSUTCDATETIME()) e ON e.AccountId=b.AccountId
 JOIN auth.Account a WITH(HOLDLOCK) ON a.AccountId=b.AccountId AND a.Alias=b.Alias AND a.EmployeeId=b.Alias
 JOIN auth.Credential c WITH(HOLDLOCK) ON c.AccountId=b.AccountId
 LEFT JOIN sa01.Appointment t ON t.AccountId=b.AccountId AND t.Duty=b.Duty AND t.RevokedUtc IS NULL
 AND t.StartsUtc<=SYSUTCDATETIME() AND (t.EndsUtc IS NULL OR t.EndsUtc>SYSUTCDATETIME())
 WHERE s.Held=0 AND e.OfficeCode=CASE b.Duty WHEN 'ADMIN' THEN 'IT' WHEN 'CUSTODIAN' THEN 'RECOVERY'
 WHEN 'OFFICIAL' THEN 'EXEC' END;
 SELECT s.SessionId,s.AccountId,s.DeadlineUtc,s.Generation FROM sa02.Parent p JOIN auth.Session s WITH(HOLDLOCK)
 ON p.SessionId=s.SessionId AND p.AccountId=s.AccountId
 WHERE s.RevokedUtc IS NULL AND s.DeadlineUtc>SYSUTCDATETIME();
END
GO
CREATE PROCEDURE sa02.OpenParent @id uniqueidentifier,@account uniqueidentifier,@generation int AS
BEGIN
 DECLARE @now datetime2(3)=SYSUTCDATETIME();
 INSERT sa02.Parent VALUES(@id,@account);
 INSERT auth.Session(SessionId,AccountId,Generation,AuthenticatedUtc,LastActiveUtc,DeadlineUtc)
 VALUES(@id,@account,@generation,@now,@now,DATEADD(hour,8,@now));
END
GO
CREATE PROCEDURE sa02.CloseParent @id uniqueidentifier AS
 UPDATE s SET RevokedUtc=SYSUTCDATETIME() FROM auth.Session s JOIN sa02.Parent p ON p.SessionId=s.SessionId
 WHERE p.SessionId=@id AND s.RevokedUtc IS NULL;
GO
CREATE PROCEDURE sa02.SyncAuthority @account uniqueidentifier,@ready bit,@appoint bit,@bump bit AS
BEGIN
 IF NOT EXISTS(SELECT 1 FROM sa02.Binding WHERE AccountId=@account) THROW 58201,'Account',1;
 IF @appoint=1
 BEGIN
  IF EXISTS(SELECT 1 FROM sa01.Appointment WHERE AccountId=@account) THROW 58202,'Already provisioned',1;
  INSERT sa01.Appointment(AccountId,Duty,StartsUtc) SELECT AccountId,Duty,SYSUTCDATETIME()
  FROM sa02.Binding WHERE AccountId=@account;
 END;
 UPDATE sa01.AccessState SET RecoveryReady=@ready,Revision=Revision+CONVERT(int,@bump) WHERE AccountId=@account;
END
GO
CREATE PROCEDURE sa02.SessionState @id uniqueidentifier,@account uniqueidentifier,@revision bigint,@expires datetime2=NULL AS
BEGIN
 IF @expires IS NULL
 BEGIN
  UPDATE sa01.PrivilegedSession SET ExpiresUtc=DATEADD(millisecond,1,MfaUtc)
  WHERE AccountId=@account AND ExpiresUtc>SYSUTCDATETIME();
  RETURN;
 END;
 IF NOT EXISTS(SELECT 1 FROM sa02.Parent WHERE SessionId=@id AND AccountId=@account)
 THROW 58203,'Parent',1;
 IF EXISTS(SELECT 1 FROM sa01.PrivilegedSession WHERE SessionId=@id)
 UPDATE sa01.PrivilegedSession SET ExpiresUtc=@expires WHERE SessionId=@id AND AccountId=@account
 AND Revision=@revision AND ExpiresUtc>SYSUTCDATETIME();
 ELSE INSERT sa01.PrivilegedSession VALUES(@id,@account,@revision,SYSUTCDATETIME(),@expires);
 IF @@ROWCOUNT<>1 THROW 58204,'Expired',1;
END
GO
CREATE VIEW sa02.Switch AS SELECT Enabled FROM sa01.Installation WHERE Id=1;
GO
GRANT SELECT ON sa02.Switch TO sa02_host,sa02_operator;
GRANT SELECT,UPDATE ON sa02.Registry TO sa02_host,sa02_operator;
GRANT INSERT,SELECT ON sa02.Alert TO sa02_host,sa02_operator;
GRANT EXECUTE ON sa02.ReadPilot TO sa02_host,sa02_operator;
GRANT EXECUTE ON sa02.OpenParent TO sa02_host;
GRANT EXECUTE ON sa02.CloseParent TO sa02_host;
GRANT EXECUTE ON sa02.SyncAuthority TO sa02_host,sa02_operator;
GRANT EXECUTE ON sa02.SessionState TO sa02_host,sa02_operator;
DECLARE @pwd varchar(64)=CONVERT(varchar(64),CRYPT_GEN_RANDOM(32),2);
EXEC('CREATE CERTIFICATE SA02Local ENCRYPTION BY PASSWORD='''+@pwd+''' WITH SUBJECT=''SA02 fictional ERP only''');
CREATE USER SA02Reader FROM CERTIFICATE SA02Local;
REVOKE CONNECT FROM SA02Reader;
GRANT SELECT ON auth.Account(Alias) TO SA02Reader;
GRANT SELECT ON auth.Credential(AccountId,PasswordHash) TO SA02Reader;
GRANT INSERT ON auth.Session TO SA02Reader;
GRANT UPDATE ON auth.Session(RevokedUtc) TO SA02Reader;
-- Identity column grants supplied from the pinned SA01 installer.
-- READ_COLUMNS
EXEC('ADD SIGNATURE TO sa02.ReadPilot BY CERTIFICATE SA02Local WITH PASSWORD='''+@pwd+'''');
EXEC('ADD SIGNATURE TO sa02.OpenParent BY CERTIFICATE SA02Local WITH PASSWORD='''+@pwd+'''');
EXEC('ADD SIGNATURE TO sa02.CloseParent BY CERTIFICATE SA02Local WITH PASSWORD='''+@pwd+'''');
ALTER CERTIFICATE SA02Local REMOVE PRIVATE KEY;
