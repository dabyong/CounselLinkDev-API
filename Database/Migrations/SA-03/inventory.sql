IF @@TRANCOUNT<>1 OR DB_ID()<>90 OR DB_NAME()<>'CounselLink_SA03_Portal'
 OR NOT EXISTS(SELECT 1 FROM sys.extended_properties WHERE class=0 AND name='CounselLink.SA03Disposable'
 AND CONVERT(varchar(64),value)='SA03-Portal-ISOLATED') THROW 58302,'Wrong protected copy',1;
CREATE TABLE sa02.ReadPermission(
 Duty varchar(16) NOT NULL,Capability varchar(32) NOT NULL,
 CONSTRAINT PK_SA03_ReadPermission PRIMARY KEY(Duty,Capability));
INSERT sa02.ReadPermission VALUES ('ADMIN','admin.portal'),('ADMIN','admin.accounts.read'),
 ('ADMIN','admin.directors.read'),('ADMIN','admin.receipts.own');
GRANT SELECT ON sa02.ReadPermission TO sa02_host;
CREATE TABLE sa02.ReadAudit(
 Id bigint IDENTITY PRIMARY KEY,AtUtc datetime2 NOT NULL DEFAULT SYSUTCDATETIME(),
 Actor uniqueidentifier NULL,Subject uniqueidentifier NULL,ViewCode varchar(16) NOT NULL,
 RequestId uniqueidentifier UNIQUE NOT NULL,Allowed bit NOT NULL);
GRANT INSERT ON sa02.ReadAudit TO sa02_host;
GO
CREATE PROCEDURE sa02.Inventory @actor uniqueidentifier,@session uniqueidentifier,@view varchar(16),
 @search nvarchar(80),@state varchar(16),@role varchar(16),@page int,@size int AS
BEGIN
 SET NOCOUNT ON;
 DECLARE @now datetime2=SYSUTCDATETIME(),@day date=DATEADD(hour,8,SYSUTCDATETIME());
 IF @@TRANCOUNT<>1 OR NOT EXISTS(SELECT 1 FROM sa01.Installation WHERE Enabled=1)
 OR NOT EXISTS(SELECT 1 FROM sa01.ActiveDuty(@now) d
 JOIN sa01.PrivilegedSession s ON s.AccountId=d.AccountId AND s.Revision=d.Revision
 JOIN auth.Session a ON a.AccountId=d.AccountId AND a.SessionId=s.SessionId AND a.Generation=d.Generation
 WHERE d.AccountId=@actor AND d.Duty='ADMIN' AND s.SessionId=@session AND s.ExpiresUtc>@now
 AND a.RevokedUtc IS NULL AND a.DeadlineUtc>@now)
 OR (SELECT COUNT(DISTINCT AccountId) FROM sa01.ActiveDuty(@now) WHERE Duty='ADMIN')<2
 OR (SELECT COUNT(DISTINCT AccountId) FROM sa01.ActiveDuty(@now) WHERE Duty='CUSTODIAN' AND RecoveryReady=1)<2
 THROW 58303,'Denied',1;
 IF @view='receipts'
 BEGIN
  SELECT EventCode Action,RequestId Reference,AtUtc Occurred,'Recorded' Outcome,COUNT(*) OVER() Total
  FROM sa02.Alert WHERE Actor=@actor ORDER BY Id DESC OFFSET @page*@size ROWS FETCH NEXT @size ROWS ONLY;
  RETURN;
 END;
 IF @view='student'
 BEGIN
  SELECT CONCAT('*****',RIGHT(a.StudentId,2)) Masked,a.State,
   CASE WHEN a.State<>'ACTIVE' THEN 'Inactive'
    WHEN s.PersonID IS NULL OR r.AccountID IS NULL OR u.AccountStatus<>'UNPROVISIONED' THEN 'Unverified'
    ELSE 'Eligible identity' END Eligibility
  FROM auth.Account a LEFT JOIN [identity].UserAccount u ON u.AccountID=a.AccountId
  LEFT JOIN directory.Student s ON s.IDNumber=a.StudentId COLLATE Latin1_General_100_BIN2 AND s.PersonID=u.PersonID
  LEFT JOIN [identity].AccountRole r ON r.AccountID=a.AccountId AND r.RoleCode='STUDENT'
  WHERE a.StudentId=@search COLLATE Latin1_General_100_BIN2 AND a.EmployeeId IS NULL;
  RETURN;
 END;
 SELECT DISTINCT a.AccountId,a.EmployeeId,a.State,CONCAT(p.FirstName,' ',p.LastName) DisplayName,
  sp.Office,CASE WHEN e.PersonID IS NULL OR r.AccountID IS NULL THEN 'Unlinked'
    WHEN sp.N>1 THEN 'Conflicting' WHEN sp.N=0 OR sp.OK<>1 THEN 'Inactive'
    WHEN u.AccountStatus<>'UNPROVISIONED' THEN 'Unverified' ELSE 'Eligible' END Eligibility,
  CONVERT(int,ISNULL(st.Held,0)) Held,
  CASE WHEN ds.AccountId IS NOT NULL THEN 1 ELSE 0 END Director,
  CASE WHEN cs.EmployeeId IS NOT NULL AND a.State='ACTIVE' AND sp.N=1 AND sp.OK=1
    AND r.AccountID IS NOT NULL AND e.PersonID IS NOT NULL AND u.AccountStatus='UNPROVISIONED' THEN 1 ELSE 0 END Counselor,ad.Duty
 INTO #staff
 FROM auth.Account a LEFT JOIN [identity].UserAccount u ON u.AccountID=a.AccountId
 LEFT JOIN [identity].AccountRole r ON r.AccountID=a.AccountId AND r.RoleCode='EMPLOYEE'
 LEFT JOIN directory.Employee e ON e.EmployeeID=a.EmployeeId COLLATE Latin1_General_100_BIN2 AND e.PersonID=u.PersonID
 LEFT JOIN directory.Person p ON p.PersonID=e.PersonID
 OUTER APPLY(SELECT COUNT(*) N,CASE WHEN COUNT(*)=1 THEN MAX(o.OfficeName) END Office,
    MAX(CASE WHEN s.EmploymentStatus='ACTIVE' AND o.IsActive=1 THEN 1 ELSE 0 END) OK
    FROM directory.EmployeeServicePeriod s JOIN directory.Office o ON s.OfficeID=o.OfficeID
    WHERE s.EmployeeID=e.EmployeeID AND s.EffectiveFrom<=@day AND (s.EffectiveTo IS NULL OR s.EffectiveTo>@day)) sp
 OUTER APPLY(SELECT TOP(1) AccountId FROM clauth.DirectorScope(a.AccountId)) ds
 LEFT JOIN (SELECT DISTINCT EmployeeId FROM clauth.EffectiveCounselorScope(@day)) cs ON cs.EmployeeId=a.EmployeeId COLLATE Latin1_General_100_BIN2
 LEFT JOIN sa01.ActiveDuty(@now) ad ON ad.AccountId=a.AccountId
 LEFT JOIN sa01.AccessState st ON st.AccountId=a.AccountId
 WHERE a.EmployeeId IS NOT NULL AND a.StudentId IS NULL;
 IF @view='overview'
 BEGIN
  SELECT COUNT(*) Employees,SUM(IIF(State='ACTIVE',1,0)) Active,SUM(IIF(State='PENDING',1,0)) Pending,
   SUM(IIF(State='DISABLED',1,0)) Disabled,SUM(Director) Directors,
   SUM(IIF(Duty='ADMIN',1,0)) Administrators,SUM(IIF(Duty='CUSTODIAN',1,0)) Custodians,
   (SELECT COUNT(DISTINCT sc.DepartmentCode) FROM #staff x CROSS APPLY clauth.DirectorScope(x.AccountId) sc) Departments
  FROM #staff;
  RETURN;
 END;
 IF @view='directors'
 BEGIN
  SELECT s.EmployeeId,s.DisplayName,d.DesignatedUtc Starts,d.RevokedUtc Ends,
   CASE WHEN d.RevokedUtc<=@now THEN 'Revoked' WHEN d.DesignatedUtc>@now THEN 'Scheduled'
    WHEN s.Director=1 THEN 'Current' ELSE 'Scope unavailable' END Status,
   sc.SchoolYearStart SchoolYear,sc.DepartmentCode Department,sc.Capability
  FROM clauth.DirectorDesignation d LEFT JOIN #staff s ON s.AccountId=d.AccountId
  OUTER APPLY(SELECT * FROM clauth.DirectorScope(d.AccountId) WHERE d.RevokedUtc IS NULL AND d.DesignatedUtc<=@now) sc
  ORDER BY d.DesignatedUtc DESC,sc.DepartmentCode,sc.Capability;
  RETURN;
 END;
 IF @view='detail'
 BEGIN
  DECLARE @id uniqueidentifier=(SELECT AccountId FROM #staff WHERE EmployeeId=@search COLLATE Latin1_General_100_BIN2);
  SELECT s.*,act.LastActivity,act.Deadline FROM #staff s OUTER APPLY(
   SELECT MAX(z.LastActiveUtc) LastActivity,MAX(z.DeadlineUtc) Deadline FROM auth.Session z
   JOIN auth.Account a ON z.AccountId=a.AccountId AND z.Generation=a.Generation AND a.State='ACTIVE'
   WHERE z.AccountId=s.AccountId AND z.RevokedUtc IS NULL AND z.DeadlineUtc>@now) act WHERE s.AccountId=@id;
  SELECT Kind,Title,Department,SchoolYear,Starts,Ends,Status FROM (
   SELECT 'Technical' Kind,Duty COLLATE DATABASE_DEFAULT Title,CAST(NULL AS varchar(64)) COLLATE DATABASE_DEFAULT Department,NULL SchoolYear,StartsUtc Starts,COALESCE(RevokedUtc,EndsUtc) Ends,
    CASE WHEN RevokedUtc IS NOT NULL THEN 'Revoked' WHEN StartsUtc>@now THEN 'Scheduled'
     WHEN EndsUtc<=@now THEN 'Expired' ELSE 'Current' END Status FROM sa01.Appointment WHERE AccountId=@id
   UNION ALL SELECT 'Assignment','Counselor',Department COLLATE DATABASE_DEFAULT,YEAR(SchoolYear),
    DATEADD(hour,-8,CONVERT(datetime2,EffectiveFrom)),DATEADD(hour,-8,CONVERT(datetime2,EffectiveTo)),
    CASE WHEN EffectiveFrom>@day THEN 'Scheduled' WHEN EffectiveTo<=@day THEN 'Expired' ELSE 'Current' END
    FROM clauth.ResponsibilityPeriod WHERE EmployeeId=@search COLLATE Latin1_General_100_BIN2 AND @id IS NOT NULL
   UNION ALL SELECT 'Grant',g.Capability COLLATE DATABASE_DEFAULT,g.DepartmentCode COLLATE DATABASE_DEFAULT,g.SchoolYearStart,g.GrantedUtc,COALESCE(g.RevokedUtc,x.ExpiresUtc),
    CASE WHEN g.RevokedUtc IS NOT NULL THEN 'Revoked' WHEN g.GrantedUtc>@now THEN 'Scheduled'
     WHEN x.ExpiresUtc<=@now THEN 'Expired' ELSE 'Current' END
    FROM clauth.PermissionGrant g LEFT JOIN clauth.DirectorGrantExpiry x ON x.GrantId=g.GrantId WHERE g.AccountID=@id
   UNION ALL SELECT 'Effective',Capability COLLATE DATABASE_DEFAULT,DepartmentCode COLLATE DATABASE_DEFAULT,SchoolYearStart,NULL,NULL,'Current' FROM clauth.DirectorScope(@id)
   UNION ALL SELECT DISTINCT 'Effective',IIF(CanBook=1,'Counselor booking','Counselor scope'),Department COLLATE DATABASE_DEFAULT,YEAR(SchoolYear),NULL,NULL,'Current'
    FROM clauth.EffectiveCounselorScope(@day) WHERE EmployeeId=@search COLLATE Latin1_General_100_BIN2
    AND EXISTS(SELECT 1 FROM #staff WHERE AccountId=@id AND Counselor=1)
  ) terms ORDER BY Starts DESC,Title,Department;
  RETURN;
 END;
 IF @view<>'accounts' THROW 58304,'Scope',1;
 SELECT *,COUNT(*) OVER() Total FROM #staff WHERE (@state='' OR State=@state)
 AND (@role='' OR Duty=@role OR @role='Director' AND Director=1 OR @role='Counselor' AND Counselor=1)
 AND (@search='' OR EmployeeId=@search COLLATE Latin1_General_100_BIN2 OR LEN(@search)>=3 AND LEFT(DisplayName,LEN(@search))=@search)
 ORDER BY EmployeeId,AccountId OFFSET @page*@size ROWS FETCH NEXT @size ROWS ONLY;
END
GO
GRANT EXECUTE ON sa02.Inventory TO sa02_host;
DECLARE @pwd varchar(64)=CONVERT(varchar(64),CRYPT_GEN_RANDOM(32),2);
EXEC('CREATE CERTIFICATE SA03Read ENCRYPTION BY PASSWORD='''+@pwd+''' WITH SUBJECT=''Fictional inventory only''');
CREATE USER SA03Reader FROM CERTIFICATE SA03Read;
REVOKE CONNECT FROM SA03Reader;
-- READ_COLUMNS
GRANT SELECT ON directory.Person(PersonID,FirstName,LastName) TO SA03Reader;
GRANT SELECT ON directory.Student(IDNumber,PersonID) TO SA03Reader;
GRANT SELECT ON directory.Office(OfficeName) TO SA03Reader;
GRANT SELECT ON auth.Session(LastActiveUtc) TO SA03Reader;
GRANT SELECT ON clauth.DirectorDesignation(AccountId,DesignatedUtc) TO SA03Reader;
GRANT SELECT ON clauth.ResponsibilityPeriod(Department,SchoolYear,EffectiveFrom) TO SA03Reader;
GRANT SELECT ON clauth.PermissionGrant(AccountID,GrantID,Capability,DepartmentCode,SchoolYearStart,GrantedUtc,RevokedUtc) TO SA03Reader;
GRANT SELECT ON clauth.DirectorGrantExpiry(GrantId,ExpiresUtc) TO SA03Reader;
GRANT SELECT ON clauth.DirectorScope TO SA03Reader;
GRANT SELECT ON clauth.EffectiveCounselorScope TO SA03Reader;
EXEC('ADD SIGNATURE TO sa02.Inventory BY CERTIFICATE SA03Read WITH PASSWORD='''+@pwd+'''');
ALTER CERTIFICATE SA03Read REMOVE PRIVATE KEY;
