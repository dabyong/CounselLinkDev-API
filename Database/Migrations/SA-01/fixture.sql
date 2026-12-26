-- Synthetic test-only enrollment. No credentials, deployable MFA issuer or ERP role changes.
IF @@TRANCOUNT<>1 OR XACT_STATE()<>1 OR EXISTS(SELECT 1 FROM sa01.AccessState)
 OR NOT EXISTS(SELECT 1 FROM sys.extended_properties WHERE class=0 AND name='CounselLink.SA00Disposable'
 AND (DB_NAME()='CounselLink_SA00_Mutation' AND DB_ID()=79 AND CONVERT(varchar(64),value)='SA00-Mutation-ISOLATED'
 OR DB_NAME()='CounselLink_SA00_Concurrency' AND DB_ID()=80 AND CONVERT(varchar(64),value)='SA00-Concurrency-ISOLATED'))
 THROW 58010,'Fixture guard',1;
-- Match auth.Session millisecond precision before binding the simulated second factor.
DECLARE @now datetime2(3)=DATEADD(second,-1,SYSUTCDATETIME());
INSERT directory.Office(OfficeCode,OfficeName,IsActive)
VALUES('IT','Fictional IT',1),('EXEC','Fictional executive',1),('RECOVERY','Fictional recovery',1),('AUDIT','Fictional review',1);
DECLARE @i int=0,@id varchar(7),@account uniqueidentifier,@session uniqueidentifier,@office varchar(10),@duty varchar(16),@person int;
WHILE @i<13
BEGIN
 SET @id=CONCAT('SA',RIGHT('00000'+CONVERT(varchar(5),@i),5));
 SET @account=NEWID(); SET @session=NEWID();
 SET @office=CASE WHEN @i=2 THEN 'EXEC' WHEN @i IN(3,4) THEN 'RECOVERY' WHEN @i=5 THEN 'AUDIT'
                  WHEN @i IN (6,12) THEN 'GUIDANCE' ELSE 'IT' END;
 SET @duty=CASE WHEN @i=2 THEN 'OFFICIAL' WHEN @i IN(3,4) THEN 'CUSTODIAN' WHEN @i=5 THEN 'REVIEWER' ELSE 'ADMIN' END;
 INSERT directory.Person(FirstName,LastName) VALUES('Fictional',@id);
 SET @person=SCOPE_IDENTITY();
 INSERT directory.Employee(EmployeeID,PersonID) VALUES(@id,@person);
 INSERT directory.EmployeeServicePeriod(EmployeeID,EffectiveFrom,OfficeID,PositionTitle,EmploymentStatus)
 SELECT @id,'20260101',OfficeID,'Synthetic pilot','ACTIVE' FROM directory.Office WHERE OfficeCode=@office;
 INSERT [identity].UserAccount(AccountID,PersonID,AccountStatus,CreatedAtUtc) VALUES(@account,@person,'UNPROVISIONED',@now);
 INSERT [identity].AccountRole(AccountID,RoleCode) VALUES(@account,'EMPLOYEE');
 INSERT auth.Account(AccountId,Alias,EmployeeId,State,Generation) VALUES(@account,@id,@id,'ACTIVE',1);
 INSERT auth.Session(SessionId,AccountId,Generation,AuthenticatedUtc,LastActiveUtc,DeadlineUtc)
 VALUES(@session,@account,1,@now,@now,DATEADD(hour,1,@now));
 INSERT sa01.AccessState(AccountId,RecoveryReady) VALUES(@account,IIF(@i=11,0,1));
 INSERT sa01.PrivilegedSession VALUES(@session,@account,0,@now,DATEADD(hour,1,@now));
 IF @i NOT IN (7,11,12)
 INSERT sa01.Appointment(AccountId,Duty,StartsUtc,EndsUtc,RevokedUtc)
 VALUES(@account,@duty,DATEADD(day,IIF(@i=10,1,-2),@now),IIF(@i=8,DATEADD(day,-1,@now),NULL),IIF(@i=9,@now,NULL));
 SET @i+=1;
END;
UPDATE sa01.Installation SET Enabled=1 WHERE Id=1;
