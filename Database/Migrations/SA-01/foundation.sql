-- Execute only via the guarded pilot installer. The owner cannot sign in.
IF @@TRANCOUNT<>1 OR XACT_STATE()<>1 OR SCHEMA_ID('sa01') IS NOT NULL
 OR NOT EXISTS(SELECT 1 FROM sys.extended_properties WHERE class=0 AND name='CounselLink.SA00Disposable'
 AND (DB_NAME()='CounselLink_SA00_Mutation' AND DB_ID()=79 AND CONVERT(varchar(64),value)='SA00-Mutation-ISOLATED'
 OR DB_NAME()='CounselLink_SA00_Concurrency' AND DB_ID()=80 AND CONVERT(varchar(64),value)='SA00-Concurrency-ISOLATED'))
 THROW 58001,'Expected a fresh marked SA-00 copy.',1;
CREATE USER sa01_owner WITHOUT LOGIN;
EXEC('CREATE SCHEMA sa01 AUTHORIZATION sa01_owner');
CREATE TABLE sa01.Installation(
 Id tinyint PRIMARY KEY CHECK(Id=1), Enabled bit NOT NULL DEFAULT 0,
 PackageHash binary(32) NOT NULL, InstalledUtc datetime2 NOT NULL DEFAULT SYSUTCDATETIME());
CREATE TABLE sa01.AccessState(
 AccountId uniqueidentifier PRIMARY KEY REFERENCES auth.Account(AccountId),
 Revision bigint NOT NULL DEFAULT 0 CHECK(Revision>=0),
 Held bit NOT NULL DEFAULT 0, RecoveryReady bit NOT NULL DEFAULT 0);
CREATE TABLE sa01.Appointment(
 TermId bigint IDENTITY PRIMARY KEY, AccountId uniqueidentifier NOT NULL REFERENCES sa01.AccessState,
 Duty varchar(16) NOT NULL CHECK(Duty IN ('ADMIN','OFFICIAL','CUSTODIAN','REVIEWER')),
 StartsUtc datetime2 NOT NULL, EndsUtc datetime2 NULL, RevokedUtc datetime2 NULL,
 CHECK(EndsUtc IS NULL OR StartsUtc<EndsUtc));
CREATE INDEX IX_SA01_Terms ON sa01.Appointment(AccountId,Duty,StartsUtc);
CREATE TABLE sa01.PrivilegedSession(
 SessionId uniqueidentifier PRIMARY KEY REFERENCES auth.Session,
 AccountId uniqueidentifier NOT NULL REFERENCES sa01.AccessState,
 Revision bigint NOT NULL, MfaUtc datetime2 NOT NULL, ExpiresUtc datetime2 NOT NULL,
 CHECK(ExpiresUtc>MfaUtc));
-- Pending requests are immutable. Approval and confirmation reference this exact request.
CREATE TABLE sa01.Intent(
 RequestId uniqueidentifier PRIMARY KEY,
 Actor uniqueidentifier NOT NULL REFERENCES sa01.AccessState,
 ActorRevision bigint NOT NULL, Target uniqueidentifier NOT NULL REFERENCES sa01.AccessState,
 TargetRevision bigint NOT NULL, ActionCode varchar(24) NOT NULL,
 ReasonCode varchar(24) NOT NULL, CreatedUtc datetime2 NOT NULL, ExpiresUtc datetime2 NOT NULL,
 CHECK(Actor<>Target AND CreatedUtc<ExpiresUtc),
 CHECK(ActionCode IN ('GRANT_ADMIN','END_ADMIN','HOLD','RELEASE','REVOKE_SESSIONS','RECOVERY_HOLD')),
 CHECK(ReasonCode IN ('STAFF_CHANGE','SECURITY','RECOVERY','ACCESS_REVIEW')));
-- Only a future trusted authentication ceremony can populate these attestations.
CREATE TABLE sa01.Attestation(
 ProofId uniqueidentifier PRIMARY KEY, RequestId uniqueidentifier NOT NULL REFERENCES sa01.Intent,
 SessionId uniqueidentifier NOT NULL REFERENCES sa01.PrivilegedSession, Purpose varchar(8) NOT NULL,
 IssuedUtc datetime2 NOT NULL, ExpiresUtc datetime2 NOT NULL, UsedUtc datetime2 NULL,
 CHECK(Purpose IN ('APPROVE','REJECT','COMMIT') AND IssuedUtc<ExpiresUtc));
CREATE TABLE sa01.Decision(
 RequestId uniqueidentifier PRIMARY KEY REFERENCES sa01.Intent,
 Reviewer uniqueidentifier NOT NULL REFERENCES sa01.AccessState, Revision bigint NOT NULL,
 Approved bit NOT NULL, AtUtc datetime2 NOT NULL, ProofId uniqueidentifier NOT NULL UNIQUE REFERENCES sa01.Attestation);
CREATE TABLE sa01.Event(
 EventId bigint IDENTITY PRIMARY KEY, RequestId uniqueidentifier NOT NULL,
 Actor uniqueidentifier NOT NULL, Target uniqueidentifier NULL,
 ActionCode varchar(24) NOT NULL, ReasonCode varchar(24) NULL, Outcome varchar(32) NOT NULL,
 Reviewer uniqueidentifier NULL, PriorRevision bigint NULL, NewRevision bigint NULL,
 OccurredUtc datetime2 NOT NULL);
CREATE INDEX IX_SA01_History ON sa01.Event(RequestId,EventId);
CREATE TABLE sa01.Receipt(
 RequestId uniqueidentifier PRIMARY KEY REFERENCES sa01.Intent,
 EventId bigint NOT NULL UNIQUE REFERENCES sa01.Event,
 Revision bigint NOT NULL, CommittedUtc datetime2 NOT NULL);
GO
CREATE TRIGGER sa01.ImmutableEvents ON sa01.Event INSTEAD OF UPDATE, DELETE AS
 THROW 58002,'Audit history is append-only.',1;
GO
-- Trusted employee identity and active service are independently re-evaluated.
CREATE FUNCTION sa01.Eligible(@now datetime2)
RETURNS TABLE AS RETURN
 WITH staff AS (
 SELECT a.AccountId,a.Generation,a.EmployeeId,o.OfficeCode,p.EffectiveTo,
 COUNT_BIG(*) OVER(PARTITION BY a.AccountId) AS Periods,
 p.EmploymentStatus,o.IsActive
 FROM auth.Account a WITH(HOLDLOCK)
 JOIN [identity].UserAccount u WITH(HOLDLOCK) ON u.AccountID=a.AccountId
 JOIN [identity].AccountRole r WITH(HOLDLOCK) ON r.AccountID=u.AccountID AND r.RoleCode='EMPLOYEE'
 JOIN directory.Employee e WITH(HOLDLOCK) ON e.EmployeeID=a.EmployeeId COLLATE Latin1_General_100_BIN2 AND e.PersonID=u.PersonID
 JOIN directory.EmployeeServicePeriod p WITH(HOLDLOCK) ON p.EmployeeID=e.EmployeeID COLLATE Latin1_General_100_BIN2
 JOIN directory.Office o WITH(HOLDLOCK) ON o.OfficeID=p.OfficeID
 WHERE a.State='ACTIVE' AND a.StudentId IS NULL AND u.AccountStatus='UNPROVISIONED'
 AND p.EffectiveFrom<=CONVERT(date,DATEADD(hour,8,@now))
 AND (p.EffectiveTo IS NULL OR p.EffectiveTo>CONVERT(date,DATEADD(hour,8,@now))))
 SELECT s.* FROM staff s WHERE Periods=1 AND EmploymentStatus='ACTIVE' AND IsActive=1
 AND NOT EXISTS(SELECT 1 FROM clauth.DirectorDesignation d WITH(HOLDLOCK)
 WHERE d.EmployeeID=s.EmployeeId COLLATE Latin1_General_100_BIN2 AND d.RevokedUtc IS NULL)
 AND NOT EXISTS(SELECT 1 FROM clauth.ResponsibilityPeriod t WITH(HOLDLOCK)
 WHERE t.EmployeeId=s.EmployeeId COLLATE Latin1_General_100_BIN2 AND t.EffectiveTo>CONVERT(date,DATEADD(hour,8,@now)));
GO
CREATE FUNCTION sa01.ActiveDuty(@now datetime2)
RETURNS TABLE AS RETURN
 SELECT a.AccountId,a.Duty,a.EndsUtc,e.EffectiveTo,e.Generation,s.Revision,s.RecoveryReady
 FROM sa01.Appointment a WITH(HOLDLOCK)
 JOIN sa01.AccessState s WITH(HOLDLOCK) ON s.AccountId=a.AccountId
 JOIN sa01.Eligible(@now) e ON e.AccountId=a.AccountId
 WHERE s.Held=0 AND a.RevokedUtc IS NULL AND a.StartsUtc<=@now AND (a.EndsUtc IS NULL OR @now<a.EndsUtc)
 AND ((a.Duty='ADMIN' AND e.OfficeCode='IT' AND s.RecoveryReady=1)
 OR (a.Duty='OFFICIAL' AND e.OfficeCode='EXEC')
 OR (a.Duty='CUSTODIAN' AND e.OfficeCode='RECOVERY')
 OR (a.Duty='REVIEWER' AND e.OfficeCode='AUDIT'));
GO
CREATE PROCEDURE sa01.Command
 @Session uniqueidentifier, @Actor uniqueidentifier, @ActorRevision bigint, @Stage varchar(32),
 @Request uniqueidentifier, @Target uniqueidentifier=NULL, @TargetRevision bigint=NULL,
 @Action varchar(64)=NULL, @Reason varchar(64)=NULL, @Proof uniqueidentifier=NULL
AS
BEGIN
 SET NOCOUNT ON;
 SET XACT_ABORT ON;
 IF @@TRANCOUNT<>0 THROW 58003,'Independent transaction required.',1;
 BEGIN TRY
 BEGIN TRANSACTION;
 DECLARE @lock int;
 EXEC @lock=sys.sp_getapplock @Resource='CounselLink.SA01.Authority',@LockMode='Exclusive',
      @LockOwner='Transaction',@LockTimeout=10000,@DbPrincipal='public';
 IF @lock<0 THROW 58004,'Authority busy.',1;
 DECLARE @now datetime2=SYSUTCDATETIME(),@duty varchar(16),@out varchar(32)='denied',
 @op varchar(24),@why varchar(24),@subject uniqueidentifier,@owner uniqueidentifier,
 @old bigint,@next bigint,@authorVersion bigint,@until datetime2,@reviewer uniqueidentifier,
 @approved bit,@reviewVersion bigint,@held bit,@event bigint,@date datetime2;
 IF NOT EXISTS(SELECT 1 FROM sa01.Installation WITH(HOLDLOCK) WHERE Id=1 AND Enabled=1)
 BEGIN ROLLBACK; SELECT 'disabled' Outcome,CAST(NULL AS bigint) Revision,CAST(NULL AS datetime2) CommittedUtc; RETURN; END;
 SELECT @duty=d.Duty FROM sa01.ActiveDuty(@now) d
 JOIN sa01.PrivilegedSession p WITH(HOLDLOCK) ON p.AccountId=d.AccountId AND p.Revision=d.Revision
 JOIN auth.Session s WITH(HOLDLOCK) ON s.SessionId=p.SessionId AND s.AccountId=p.AccountId AND s.Generation=d.Generation
 WHERE p.SessionId=@Session AND p.AccountId=@Actor AND d.Revision=@ActorRevision
 AND s.RevokedUtc IS NULL AND s.AuthenticatedUtc<=p.MfaUtc AND p.MfaUtc<=@now
 AND s.DeadlineUtc>@now AND p.ExpiresUtc>@now;
 IF @duty IS NULL GOTO Finish;
 IF @Stage='ENTER'
 BEGIN
   IF @duty='ADMIN' BEGIN SET @out='allowed'; SET @next=@ActorRevision; END;
   GOTO Finish;
 END;
 SELECT @owner=Actor,@subject=Target,@op=ActionCode,@why=ReasonCode,@old=TargetRevision,
 @authorVersion=ActorRevision,@until=ExpiresUtc FROM sa01.Intent WHERE RequestId=@Request;
 IF @Stage='PREPARE'
 BEGIN
   IF @owner IS NOT NULL BEGIN SET @out='request_conflict'; GOTO Finish; END;
   IF @Action IS NULL OR @Reason IS NULL OR @Target IS NULL OR @Target=@Actor OR @TargetRevision IS NULL
     OR @Action NOT IN ('GRANT_ADMIN','END_ADMIN','HOLD','RELEASE','REVOKE_SESSIONS','RECOVERY_HOLD')
     OR @Reason NOT IN ('STAFF_CHANGE','SECURITY','RECOVERY','ACCESS_REVIEW')
     OR @duty<>CASE WHEN @Action='RECOVERY_HOLD' THEN 'CUSTODIAN' ELSE 'ADMIN' END GOTO Finish;
   SELECT @subject=@Target,@op=@Action,@why=@Reason,@old=@TargetRevision;
   IF NOT EXISTS(SELECT 1 FROM sa01.AccessState WHERE AccountId=@Target AND Revision=@old)
     BEGIN SET @out='stale'; GOTO Finish; END;
   INSERT sa01.Intent VALUES(@Request,@Actor,@ActorRevision,@Target,@old,@op,@why,@now,DATEADD(minute,5,@now));
   SET @out='prepared'; GOTO Finish;
 END;
 IF @owner IS NULL GOTO Finish;
 IF @Stage IN ('COMMIT','RECEIPT') AND @owner=@Actor
 BEGIN
   SELECT @next=Revision,@date=CommittedUtc FROM sa01.Receipt WHERE RequestId=@Request;
   IF @next IS NOT NULL BEGIN SET @out='replayed'; GOTO Finish; END;
 END;
 IF @Stage NOT IN ('APPROVE','REJECT','COMMIT') OR @Stage IS NULL OR @subject=@Actor GOTO Finish;
 IF @until<=@now BEGIN SET @out='expired'; GOTO Finish; END;
 SELECT @held=Held FROM sa01.AccessState WITH(UPDLOCK,HOLDLOCK) WHERE AccountId=@subject AND Revision=@old;
 IF @held IS NULL BEGIN SET @out='stale'; GOTO Finish; END;
 IF @Stage='COMMIT' AND (@owner<>@Actor OR @authorVersion<>@ActorRevision
   OR @duty<>CASE WHEN @op='RECOVERY_HOLD' THEN 'CUSTODIAN' ELSE 'ADMIN' END) GOTO Finish;
 IF @Stage IN ('APPROVE','REJECT') AND (@Actor=@owner OR
   @duty<>CASE WHEN @op='RECOVERY_HOLD' THEN 'CUSTODIAN' ELSE 'OFFICIAL' END) GOTO Finish;
 UPDATE p SET UsedUtc=@now FROM sa01.Attestation p JOIN sa01.Intent i ON i.RequestId=p.RequestId
 WHERE p.ProofId=@Proof AND p.RequestId=@Request AND p.SessionId=@Session AND p.Purpose=@Stage
 AND p.UsedUtc IS NULL AND p.IssuedUtc>=i.CreatedUtc AND p.IssuedUtc<=@now AND p.ExpiresUtc>@now
 AND p.IssuedUtc>DATEADD(minute,-5,@now);
 IF @@ROWCOUNT<>1 BEGIN SET @out='proof_required'; GOTO Finish; END;
 IF @Stage IN ('APPROVE','REJECT')
 BEGIN
   IF EXISTS(SELECT 1 FROM sa01.Decision WHERE RequestId=@Request) BEGIN SET @out='already_decided'; GOTO Finish; END;
   INSERT sa01.Decision VALUES(@Request,@Actor,@ActorRevision,IIF(@Stage='APPROVE',1,0),@now,@Proof);
   SET @out=IIF(@Stage='APPROVE','approved','rejected'); GOTO Finish;
 END;
 SELECT @approved=Approved,@reviewer=Reviewer,@reviewVersion=Revision FROM sa01.Decision WHERE RequestId=@Request;
 IF @approved=0 OR (@op IN ('GRANT_ADMIN','END_ADMIN','RELEASE','RECOVERY_HOLD') AND NOT EXISTS(
 SELECT 1 FROM sa01.ActiveDuty(@now) WHERE AccountId=@reviewer AND Revision=@reviewVersion
 AND Duty=CASE WHEN @op='RECOVERY_HOLD' THEN 'CUSTODIAN' ELSE 'OFFICIAL' END))
 BEGIN SET @out='approval_required'; GOTO Finish; END;
 -- Check before any change so that a refusal still consumes the proof.
 IF @op IN ('HOLD','END_ADMIN') AND NOT EXISTS(
   SELECT 1 FROM sa01.ActiveDuty(@now) WHERE Duty='ADMIN' AND AccountId<>@subject AND EndsUtc IS NULL AND EffectiveTo IS NULL)
 BEGIN SET @out='last_admin'; GOTO Finish; END;
 IF @op='GRANT_ADMIN'
 BEGIN
   IF @held=1 OR NOT EXISTS(SELECT 1 FROM sa01.Eligible(@now) e JOIN sa01.AccessState s ON s.AccountId=e.AccountId
       WHERE e.AccountId=@subject AND e.OfficeCode='IT' AND s.RecoveryReady=1)
     OR EXISTS(SELECT 1 FROM sa01.Appointment WHERE AccountId=@subject AND RevokedUtc IS NULL AND (EndsUtc IS NULL OR EndsUtc>@now))
     GOTO Finish;
   INSERT sa01.Appointment(AccountId,Duty,StartsUtc) VALUES(@subject,'ADMIN',@now);
 END
 ELSE IF @op='END_ADMIN'
 BEGIN
   UPDATE sa01.Appointment SET RevokedUtc=@now WHERE AccountId=@subject AND Duty='ADMIN'
   AND RevokedUtc IS NULL AND (EndsUtc IS NULL OR EndsUtc>@now);
   IF @@ROWCOUNT=0 GOTO Finish;
 END
 ELSE IF @op IN ('HOLD','RECOVERY_HOLD','RELEASE')
 BEGIN
   IF @held=IIF(@op='RELEASE',0,1) GOTO Finish;
   IF @op='RECOVERY_HOLD' AND NOT EXISTS(SELECT 1 FROM sa01.ActiveDuty(@now) WHERE AccountId=@subject AND Duty='ADMIN') GOTO Finish;
   IF @op='RELEASE' AND NOT EXISTS(SELECT 1 FROM sa01.Eligible(@now) WHERE AccountId=@subject) GOTO Finish;
   UPDATE sa01.AccessState SET Held=1-Held WHERE AccountId=@subject;
 END;
 SET @next=@old+1;
 UPDATE sa01.AccessState SET Revision=@next WHERE AccountId=@subject;
 SET @out='committed'; SET @date=@now;
 Finish:
 INSERT sa01.Event(RequestId,Actor,Target,ActionCode,ReasonCode,Outcome,Reviewer,PriorRevision,NewRevision,OccurredUtc)
 VALUES(@Request,@Actor,@subject,COALESCE(@op,'ACCESS'),@why,@out,@reviewer,@old,@next,@now);
 SET @event=SCOPE_IDENTITY();
 IF @out='committed' INSERT sa01.Receipt VALUES(@Request,@event,@next,@now);
 COMMIT;
 SELECT @out Outcome,@next Revision,@date CommittedUtc;
 END TRY
 BEGIN CATCH
 IF XACT_STATE()<>0 ROLLBACK;
 THROW;
 END CATCH
END;

