SET XACT_ABORT ON;
SET ANSI_NULLS ON;
SET ANSI_PADDING ON;
SET ANSI_WARNINGS ON;
SET ARITHABORT ON;
SET CONCAT_NULL_YIELDS_NULL ON;
SET QUOTED_IDENTIFIER ON;
SET NUMERIC_ROUNDABORT OFF;
BEGIN TRANSACTION;
DECLARE @lock int;
EXEC @lock=sys.sp_getapplock @Resource='CounselLink.Director.EffectiveScope',
 @LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=8000;
IF @lock<0 THROW 56420,'Scope lock unavailable.',1;
IF EXISTS(SELECT 1 FROM clauth.SchemaMigration WHERE VersionKey='003-director-management')
BEGIN
 IF NOT EXISTS(SELECT 1 FROM clauth.SchemaMigration WHERE VersionKey='003-director-management' AND ScriptSha256=__HASH__)
  THROW 56420,'Unexpected management receipt.',1;
 COMMIT;
 RETURN;
END;

IF NOT EXISTS(SELECT 1 FROM dbo.Counselor WHERE EmployeeID='EMP0306')
 OR EXISTS(SELECT 1 FROM dbo.CounselorAssignment WHERE EmployeeID='EMP0306')
 OR (SELECT COUNT(*) FROM dbo.CounselorAssignment a JOIN
     (VALUES(3,'EMP0301','SHAS'),(4,'EMP0302','SACE'),(5,'EMP0303','SECAP'),
            (6,'EMP0304','SABH'),(7,'EMP0305','BES')) x(Id,Employee,Department)
      ON a.AssignmentID=x.Id AND a.EmployeeID=x.Employee AND a.DepartmentID=x.Department
      WHERE a.SchoolYear='20300801' AND a.ProgramID IS NULL AND a.YearOrGradeLevel IS NULL)<>5
 THROW 56420,'Verified legacy roster mapping differs.',1;

CREATE TABLE clauth.RosterScopeAnchor (
 EmployeeId varchar(7) COLLATE SQL_Latin1_General_CP1_CI_AS NOT NULL CONSTRAINT PK_CLRosterScopeAnchor PRIMARY KEY,
 OfficeCode varchar(10) NOT NULL,
 EffectiveFrom date NOT NULL,
 EffectiveTo date NOT NULL,
 Provenance varchar(100) NOT NULL,
 CONSTRAINT FK_CLRosterScopeAnchor_Employee FOREIGN KEY(EmployeeId) REFERENCES dbo.Counselor(EmployeeID),
 CONSTRAINT CK_CLRosterScopeAnchor_Dates CHECK(EffectiveFrom<EffectiveTo)
);
CREATE TABLE clauth.RosterAnchorDepartment (
 EmployeeId varchar(7) COLLATE SQL_Latin1_General_CP1_CI_AS NOT NULL,
 Department varchar(10) NOT NULL,
 CONSTRAINT PK_CLRosterAnchorDepartment PRIMARY KEY(EmployeeId,Department),
 CONSTRAINT FK_CLRosterAnchorDepartment_Anchor FOREIGN KEY(EmployeeId) REFERENCES clauth.RosterScopeAnchor(EmployeeId)
);
CREATE TABLE clauth.DirectorGrantExpiry (
 GrantId bigint NOT NULL CONSTRAINT PK_CLDirectorGrantExpiry PRIMARY KEY,
 ExpiresUtc datetime2(3) NOT NULL,
 CONSTRAINT FK_CLDirectorGrantExpiry_Grant FOREIGN KEY(GrantId) REFERENCES clauth.PermissionGrant(GrantID)
);
CREATE TABLE clauth.EligibilityPeriod (
 Id bigint IDENTITY CONSTRAINT PK_CLEligibilityPeriod PRIMARY KEY,
 EmployeeId varchar(7) COLLATE SQL_Latin1_General_CP1_CI_AS NOT NULL,
 EffectiveFrom date NOT NULL,
 EffectiveTo date NULL,
 State varchar(12) NOT NULL,
 Provenance varchar(100) NOT NULL,
 Version rowversion,
 CONSTRAINT FK_CLEligibilityPeriod_Employee FOREIGN KEY(EmployeeId) REFERENCES dbo.Counselor(EmployeeID),
 CONSTRAINT CK_CLEligibilityPeriod_State CHECK(State IN ('ACTIVE','APPOINTED','INACTIVE')),
 CONSTRAINT CK_CLEligibilityPeriod_Dates CHECK(EffectiveTo IS NULL OR EffectiveFrom<=EffectiveTo)
);
CREATE UNIQUE INDEX UX_CLEligibilityPeriod_Open ON clauth.EligibilityPeriod(EmployeeId) WHERE EffectiveTo IS NULL;
CREATE INDEX IX_CLEligibilityPeriod_Dates ON clauth.EligibilityPeriod(EmployeeId,EffectiveFrom,EffectiveTo);

CREATE TABLE clauth.ResponsibilityPeriod (
 Id bigint IDENTITY CONSTRAINT PK_CLResponsibilityPeriod PRIMARY KEY,
 EmployeeId varchar(7) COLLATE SQL_Latin1_General_CP1_CI_AS NOT NULL,
 Department varchar(10) NOT NULL,
 Program varchar(10) NULL,
 Grade int NULL,
 SchoolYear date NOT NULL,
 EffectiveFrom date NOT NULL,
 EffectiveTo date NOT NULL,
 LegacyAssignmentId int NULL,
 PredecessorId bigint NULL,
 Provenance varchar(100) NOT NULL,
 Version rowversion,
 CONSTRAINT FK_CLResponsibility_Employee FOREIGN KEY(EmployeeId) REFERENCES dbo.Counselor(EmployeeID),
 CONSTRAINT FK_CLResponsibility_Legacy FOREIGN KEY(LegacyAssignmentId) REFERENCES dbo.CounselorAssignment(AssignmentID),
 CONSTRAINT FK_CLResponsibility_Predecessor FOREIGN KEY(PredecessorId) REFERENCES clauth.ResponsibilityPeriod(Id),
 CONSTRAINT CK_CLResponsibility_Dates CHECK(EffectiveFrom>=SchoolYear AND EffectiveFrom<=EffectiveTo AND EffectiveTo<=DATEADD(year,1,SchoolYear)),
 CONSTRAINT CK_CLResponsibility_Grade CHECK(Grade BETWEEN 1 AND 12)
);
CREATE INDEX IX_CLResponsibility_Scope ON clauth.ResponsibilityPeriod(SchoolYear,Department,Program,Grade,EffectiveFrom,EffectiveTo);
CREATE INDEX IX_CLResponsibility_Employee ON clauth.ResponsibilityPeriod(EmployeeId,SchoolYear,EffectiveFrom,EffectiveTo);
CREATE UNIQUE INDEX UX_CLResponsibility_Legacy ON clauth.ResponsibilityPeriod(LegacyAssignmentId) WHERE LegacyAssignmentId IS NOT NULL;
CREATE TABLE clauth.CoveragePeriod (
 Id bigint IDENTITY CONSTRAINT PK_CLCoveragePeriod PRIMARY KEY,
 ResponsibilityId bigint NOT NULL,
 SubstituteId varchar(7) COLLATE SQL_Latin1_General_CP1_CI_AS NOT NULL,
 EffectiveFrom date NOT NULL,
 EffectiveTo date NOT NULL,
 Version rowversion,
 CONSTRAINT FK_CLCoveragePeriod_Responsibility FOREIGN KEY(ResponsibilityId) REFERENCES clauth.ResponsibilityPeriod(Id),
 CONSTRAINT FK_CLCoveragePeriod_Substitute FOREIGN KEY(SubstituteId) REFERENCES dbo.Counselor(EmployeeID),
 CONSTRAINT CK_CLCoveragePeriod_Dates CHECK(EffectiveFrom<=EffectiveTo)
);
CREATE INDEX IX_CLCoveragePeriod_Source ON clauth.CoveragePeriod(ResponsibilityId,EffectiveFrom,EffectiveTo);

CREATE TABLE clauth.DirectorPreview (
 PreviewId uniqueidentifier NOT NULL CONSTRAINT PK_CLDirectorPreview PRIMARY KEY,
 AccountId uniqueidentifier NOT NULL,
 SessionId uniqueidentifier NOT NULL,
 RequestId uniqueidentifier NOT NULL,
 Operation varchar(48) NOT NULL,
 Target varchar(96) NOT NULL,
 Digest binary(32) NOT NULL,
 CommandJson nvarchar(2000) NOT NULL,
 ExpiresUtc datetime2(3) NOT NULL,
 CONSTRAINT CK_CLDirectorPreview_Json CHECK(ISJSON(CommandJson)=1)
);
CREATE INDEX IX_CLDirectorPreview_Expiry ON clauth.DirectorPreview(ExpiresUtc);
CREATE TABLE clauth.DirectorCommandReceipt (
 AccountId uniqueidentifier NOT NULL,
 RequestId uniqueidentifier NOT NULL,
 Digest binary(32) NOT NULL,
 ResultJson nvarchar(1000) NOT NULL,
 CONSTRAINT PK_CLDirectorCommandReceipt PRIMARY KEY(AccountId,RequestId),
 CONSTRAINT CK_CLDirectorCommandReceipt_Json CHECK(ISJSON(ResultJson)=1)
);
CREATE TABLE clauth.DirectorAuditEvent (
 Id bigint IDENTITY CONSTRAINT PK_CLDirectorAuditEvent PRIMARY KEY,
 OccurredUtc datetime2(3) NOT NULL,
 AccountId uniqueidentifier NOT NULL,
 SessionId uniqueidentifier NOT NULL,
 RequestId uniqueidentifier NOT NULL,
 Operation varchar(48) NOT NULL,
 Department varchar(10) NOT NULL,
 SchoolYear date NOT NULL,
 ReasonCode varchar(32) NOT NULL,
 Target varchar(96) NOT NULL,
 ChangeJson nvarchar(1500) NOT NULL,
 CONSTRAINT CK_CLDirectorAuditEvent_Json CHECK(ISJSON(ChangeJson)=1)
);

INSERT clauth.RosterScopeAnchor VALUES('EMP0306','GUIDANCE','20300801','20310801','Owner approved fictional Phase 7A.2B office anchor');
INSERT clauth.RosterAnchorDepartment VALUES('EMP0306','SHAS'),('EMP0306','SACE'),('EMP0306','SECAP'),('EMP0306','SABH'),('EMP0306','BES');
INSERT clauth.EligibilityPeriod(EmployeeId,EffectiveFrom,State,Provenance)
 SELECT EmployeeID,'20300801','ACTIVE','Accepted Phase 3B roster and Phase 5A pilot designation'
 FROM dbo.Counselor WHERE EmployeeID IN ('EMP0301','EMP0302','EMP0303','EMP0304','EMP0305','EMP0306');
INSERT clauth.ResponsibilityPeriod(EmployeeId,Department,Program,Grade,SchoolYear,EffectiveFrom,EffectiveTo,LegacyAssignmentId,Provenance)
 SELECT EmployeeID,DepartmentID,ProgramID,YearOrGradeLevel,SchoolYear,SchoolYear,DATEADD(year,1,SchoolYear),AssignmentID,
        'Verified Phase 3B and Phase 5A pilot assignment'
 FROM dbo.CounselorAssignment WHERE AssignmentID IN (3,4,5,6,7);

EXEC(N'CREATE FUNCTION clauth.EffectiveCounselorScope(@Day date) RETURNS TABLE AS RETURN
 WITH CurrentCoverage AS (
    SELECT c.Id,c.ResponsibilityId,c.SubstituteId FROM clauth.CoveragePeriod c
    JOIN clauth.EligibilityPeriod e ON e.EmployeeId=c.SubstituteId AND e.State=''ACTIVE''
      AND e.EffectiveFrom<=@Day AND (e.EffectiveTo IS NULL OR e.EffectiveTo>@Day)
    WHERE c.EffectiveFrom<=@Day AND c.EffectiveTo>@Day
 )
 SELECT r.Id,r.EmployeeId,r.Department,r.Program,r.Grade,r.SchoolYear,
    CONVERT(bit,CASE WHEN c.Id IS NULL THEN 1 ELSE 0 END) AS CanBook, CONVERT(bit,0) AS IsReplacement
 FROM clauth.ResponsibilityPeriod r
 JOIN clauth.EligibilityPeriod e ON e.EmployeeId=r.EmployeeId AND e.State=''ACTIVE''
   AND e.EffectiveFrom<=@Day AND (e.EffectiveTo IS NULL OR e.EffectiveTo>@Day)
 LEFT JOIN CurrentCoverage c ON c.ResponsibilityId=r.Id
 WHERE r.EffectiveFrom<=@Day AND r.EffectiveTo>@Day
 UNION ALL
 SELECT r.Id,c.SubstituteId,r.Department,r.Program,r.Grade,r.SchoolYear,CONVERT(bit,1),CONVERT(bit,1)
 FROM clauth.ResponsibilityPeriod r JOIN CurrentCoverage c ON c.ResponsibilityId=r.Id
 WHERE r.EffectiveFrom<=@Day AND r.EffectiveTo>@Day;');

INSERT clauth.SchemaMigration VALUES('003-director-management',__HASH__,SYSUTCDATETIME());
COMMIT;
