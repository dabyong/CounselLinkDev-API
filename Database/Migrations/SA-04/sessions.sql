-- Appended to both guarded, transactional installations. Only the pilot role can call these routines.
IF @@TRANCOUNT<>1 OR NOT EXISTS(SELECT 1 FROM sys.extended_properties WHERE class=0
 AND name='CounselLink.SA04CDisposable' AND ((DB_ID()=96 AND DB_NAME()='CounselLink_SA04C_Portal'
 AND CONVERT(varchar(64),value)='SA04C-Portal-ISOLATED') OR (DB_ID()=97 AND DB_NAME()='CounselLink_SA04C_Login'
 AND CONVERT(varchar(64),value)='SA04C-Login-ISOLATED'))) THROW 58400,'Pilot only',1;
EXEC('CREATE SCHEMA sa04 AUTHORIZATION cl_erp_schema_owner');
CREATE TABLE sa04.Applied(RequestId uniqueidentifier PRIMARY KEY,AccountId uniqueidentifier NOT NULL,
 Selected uniqueidentifier,AppliedUtc datetime2 NOT NULL DEFAULT SYSUTCDATETIME());
GO
CREATE PROCEDURE sa04.Snapshot @employee varchar(7) AS
BEGIN
 SET NOCOUNT ON;
 SELECT a.AccountId,a.EmployeeId,a.Generation,a.State,
  CONVERT(bit,IIF(u.AccountStatus='UNPROVISIONED' AND e.PersonID IS NOT NULL AND ar.AccountID IS NOT NULL,1,0)) Linked,
  CONVERT(bit,IIF(sp.N=1 AND sp.OK=1,1,0)) Serving
 FROM auth.Account a WITH(HOLDLOCK)
 LEFT JOIN [identity].UserAccount u WITH(HOLDLOCK) ON u.AccountID=a.AccountId
 LEFT JOIN [identity].AccountRole ar WITH(HOLDLOCK) ON ar.AccountID=a.AccountId AND ar.RoleCode='EMPLOYEE'
 LEFT JOIN directory.Employee e WITH(HOLDLOCK) ON e.EmployeeID=a.EmployeeId COLLATE Latin1_General_100_BIN2 AND e.PersonID=u.PersonID
 OUTER APPLY(SELECT COUNT(*) N,MAX(IIF(p.EmploymentStatus='ACTIVE' AND o.IsActive=1,1,0)) OK
   FROM directory.EmployeeServicePeriod p WITH(HOLDLOCK) JOIN directory.Office o WITH(HOLDLOCK) ON p.OfficeID=o.OfficeID
   WHERE p.EmployeeID=e.EmployeeID AND p.EffectiveFrom<=CONVERT(date,DATEADD(hour,8,SYSUTCDATETIME()))
   AND (p.EffectiveTo IS NULL OR p.EffectiveTo>CONVERT(date,DATEADD(hour,8,SYSUTCDATETIME())))) sp
 WHERE a.EmployeeId=@employee COLLATE Latin1_General_100_BIN2 AND a.StudentId IS NULL;
 SELECT s.SessionId,s.AuthenticatedUtc Started,s.LastActiveUtc Activity,s.DeadlineUtc Deadline
 FROM auth.Session s WITH(HOLDLOCK) JOIN auth.Account a ON a.AccountId=s.AccountId
 WHERE a.EmployeeId=@employee COLLATE Latin1_General_100_BIN2 AND a.StudentId IS NULL AND s.RevokedUtc IS NULL
 AND s.Generation=a.Generation AND s.DeadlineUtc>SYSUTCDATETIME() AND DATEADD(minute,30,s.LastActiveUtc)>SYSUTCDATETIME()
 ORDER BY s.SessionId;
END
GO
CREATE PROCEDURE sa04.Cutoff @request uniqueidentifier,@actor uniqueidentifier,@employee varchar(7),
 @selected uniqueidentifier=NULL AS
BEGIN
 SET NOCOUNT ON; SET XACT_ABORT ON;
 IF @@TRANCOUNT<>1 THROW 58401,'Transaction required',1;
 DECLARE @lock int;
 EXEC @lock=sys.sp_getapplock @Resource='CounselLinkERP.Phase5B.Authority',@LockMode='Exclusive',
   @LockOwner='Transaction',@LockTimeout=5000,@DbPrincipal='public';
 IF @lock<0 THROW 58402,'Busy',1;
 IF NOT EXISTS(SELECT 1 FROM auth.Account WITH(HOLDLOCK) WHERE AccountId=@actor AND StudentId IS NULL
   AND EmployeeId=@employee COLLATE Latin1_General_100_BIN2) THROW 58403,'Mismatch',1;
 IF EXISTS(SELECT 1 FROM sa04.Applied WHERE RequestId=@request)
 BEGIN
  IF NOT EXISTS(SELECT 1 FROM sa04.Applied WHERE RequestId=@request AND AccountId=@actor
   AND (Selected=@selected OR Selected IS NULL AND @selected IS NULL)) THROW 58404,'Conflict',1;
  RETURN;
 END;
 IF @selected IS NULL EXEC auth.RevokeAuthorityAccountSessions @account=@actor;
 ELSE
 BEGIN
  IF NOT EXISTS(SELECT 1 FROM auth.Session WHERE SessionId=@selected AND AccountId=@actor) THROW 58405,'Unknown login',1;
  EXEC auth.RevokeAuthoritySession @id=@selected;
 END;
 UPDATE c SET ConsumedUtc=SYSUTCDATETIME() FROM auth.PasskeyCeremony c JOIN auth.Session s ON s.SessionId=c.SessionId
 WHERE s.AccountId=@actor AND (@selected IS NULL OR s.SessionId=@selected) AND c.ConsumedUtc IS NULL AND c.AttemptedUtc IS NOT NULL AND c.ProofExpiresUtc IS NOT NULL;
 UPDATE c SET ClosedUtc=SYSUTCDATETIME() FROM auth.PasskeyEnrollment c JOIN auth.Session s ON s.SessionId=c.SessionId
 WHERE s.AccountId=@actor AND (@selected IS NULL OR s.SessionId=@selected) AND c.ClosedUtc IS NULL;
 IF EXISTS(SELECT 1 FROM auth.Session WHERE AccountId=@actor AND (@selected IS NULL OR SessionId=@selected)
 AND RevokedUtc IS NULL) THROW 58406,'Unconfirmed',1;
 INSERT sa04.Applied(RequestId,AccountId,Selected) VALUES(@request,@actor,@selected);
END
GO
GRANT EXECUTE ON sa04.Snapshot TO PILOT_ROLE;
GRANT EXECUTE ON sa04.Cutoff TO PILOT_ROLE;
