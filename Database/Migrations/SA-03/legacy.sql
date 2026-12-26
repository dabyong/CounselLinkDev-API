IF @@TRANCOUNT<>1 OR DB_ID()<>91 OR DB_NAME()<>'CounselLink_SA03_Login'
 OR NOT EXISTS(SELECT 1 FROM sys.extended_properties WHERE class=0 AND name='CounselLink.SA03Disposable'
 AND CONVERT(varchar(64),value)='SA03-Login-ISOLATED') THROW 58300,'Wrong legacy copy',1;
CREATE USER sa03_gateway WITHOUT LOGIN;
EXEC('CREATE SCHEMA sa03 AUTHORIZATION cl_erp_schema_owner');
CREATE TABLE sa03.Roster(AccountId uniqueidentifier PRIMARY KEY REFERENCES auth.Account,
 EmployeeId varchar(7) COLLATE Latin1_General_100_BIN2 NOT NULL UNIQUE);
CREATE TABLE sa03.Parent(SessionId uniqueidentifier PRIMARY KEY REFERENCES auth.Session,AccountId uniqueidentifier REFERENCES sa03.Roster);
CREATE TABLE sa03.Switch(Id int PRIMARY KEY CHECK(Id=1),Enabled bit NOT NULL DEFAULT 0,Package binary(32) NOT NULL);
GO
CREATE PROCEDURE sa03.Credentials @alias varchar(7) AS
 SELECT a.AccountId,a.EmployeeId,a.Generation,c.PasswordHash
 FROM sa03.Roster r JOIN auth.Account a ON a.AccountId=r.AccountId AND a.EmployeeId=r.EmployeeId
 JOIN auth.Credential c ON c.AccountId=a.AccountId
 WHERE a.EmployeeId=@alias AND a.State='ACTIVE' AND a.StudentId IS NULL AND a.Alias=@alias;
GO
CREATE PROCEDURE sa03.OpenParent @id uniqueidentifier,@actor uniqueidentifier,@generation int AS
BEGIN
 DECLARE @now datetime2(3)=SYSUTCDATETIME();
 INSERT auth.Session(SessionId,AccountId,Generation,AuthenticatedUtc,LastActiveUtc,DeadlineUtc)
 SELECT @id,a.AccountId,a.Generation,@now,@now,DATEADD(hour,8,@now)
 FROM auth.Account a JOIN sa03.Roster r ON r.AccountId=a.AccountId AND a.EmployeeId=r.EmployeeId
 WHERE a.AccountId=@actor AND a.State='ACTIVE' AND a.Generation=@generation;
 IF @@ROWCOUNT<>1 THROW 58301,'Denied',1;
 INSERT sa03.Parent VALUES(@id,@actor);
END
GO
CREATE PROCEDURE sa03.Live @id uniqueidentifier AS
 SELECT a.AccountId,a.EmployeeId,a.Generation,s.DeadlineUtc FROM sa03.Parent p
 JOIN auth.Session s ON s.SessionId=p.SessionId AND s.AccountId=p.AccountId
 JOIN auth.Account a ON a.AccountId=s.AccountId AND a.Generation=s.Generation
 JOIN sa03.Roster r ON r.AccountId=a.AccountId AND r.EmployeeId=a.EmployeeId
 JOIN [identity].UserAccount u ON u.AccountID=a.AccountId AND u.AccountStatus='UNPROVISIONED'
 JOIN directory.Employee e ON e.EmployeeID=a.EmployeeId COLLATE Latin1_General_100_BIN2 AND e.PersonID=u.PersonID
 JOIN [identity].AccountRole ar ON ar.AccountID=a.AccountId AND ar.RoleCode='EMPLOYEE'
 WHERE s.RevokedUtc IS NULL AND s.DeadlineUtc>SYSUTCDATETIME() AND a.State='ACTIVE'
 AND a.StudentId IS NULL AND p.SessionId=@id;
GO
CREATE PROCEDURE sa03.CloseParent @id uniqueidentifier AS
 UPDATE s SET RevokedUtc=SYSUTCDATETIME() FROM auth.Session s
 JOIN sa03.Parent p ON p.SessionId=s.SessionId WHERE p.SessionId=@id AND s.RevokedUtc IS NULL;
GO
GRANT SELECT ON sa03.Switch TO sa03_gateway;
GRANT EXECUTE ON SCHEMA::sa03 TO sa03_gateway;
