-- Add the reviewed 2026 calendar. Use Rollback for rehearsal.
-- Use hosted Commit only during an approved, quiescent, backed-up cutover.
SET NOCOUNT ON;
SET XACT_ABORT ON;
SET ANSI_NULLS ON;
SET ANSI_PADDING ON;
SET ANSI_WARNINGS ON;
SET ARITHABORT ON;
SET CONCAT_NULL_YIELDS_NULL ON;
SET QUOTED_IDENTIFIER ON;
SET NUMERIC_ROUNDABORT OFF;

DECLARE @mode varchar(10)='$(CalendarMode)', @target varchar(20)='$(CalendarTarget)';
IF @mode NOT IN ('Rollback','Commit') OR @target NOT IN ('Disposable','SmartAspSynthetic')
 THROW 56100,'Explicit calendar target and mode required.',1;
IF (@target='Disposable' AND (DB_NAME()<>'CounselLink_Phase6A_Passwords_Verify'
 OR CONVERT(sysname,SERVERPROPERTY('InstanceName'))<>'SQLEXPRESS'
 OR ISNULL(CONVERT(nvarchar(40),CONNECTIONPROPERTY('net_transport')),'')<>'Shared memory'))
 OR (@target='SmartAspSynthetic' AND (DB_NAME()<>'db_ad0f7f_counsellinkdev'
 OR ISNULL(CONVERT(nvarchar(40),CONNECTIONPROPERTY('net_transport')),'')<>'TCP'
 OR ISNULL(CONVERT(nvarchar(40),CONNECTIONPROPERTY('auth_scheme')),'')<>'SQL'
 OR ISNULL(CONVERT(varchar(30),SERVERPROPERTY('ProductVersion')),'') NOT IN ('15.0.4430.1','15.0.4510.2')))
 OR NOT EXISTS (SELECT 1 FROM sys.databases WHERE database_id=DB_ID() AND compatibility_level=150)
 OR NOT EXISTS (SELECT 1 FROM sys.extended_properties WHERE class=0
     AND name='CounselLink.CombinedSynthetic' AND CONVERT(varchar(36),value)='e4475aa9-0ccc-42e4-b319-960cf3ee86fd')
 OR NOT EXISTS (SELECT 1 FROM sys.extended_properties WHERE class=0
     AND name='CounselLink.RuntimeBoundary' AND CONVERT(varchar(16),value)='9A.1B')
 OR NOT EXISTS (SELECT 1 FROM sys.extended_properties WHERE class=0
     AND name='CounselLinkERP.SyntheticStaging' AND CONVERT(varchar(36),value)='f9d8f52b-11a6-4afc-94f8-930e79d03119')
 THROW 56100,'Approved synthetic calendar target refused.',1;

DECLARE @start date='20260801', @finish date='20270801', @asOf date='20261204',
    @baseline binary(32)=0xCC143A6FD8A730EAEDAC80DFA037618E2C6A51AA9817C9600829176B510931F5,
    @candidate binary(32)=0x95EB2B2A261CCD9A2CD50884929DD532AA2FB6EC9E42A26040801EA3D70CE927,
    @manifest binary(32)=HASHBYTES('SHA2_256','GUIDANCE_DEMO:2:Academic2026:additive'),
    @digest binary(32), @rowCount bigint, @lock int;
BEGIN TRANSACTION;
EXEC @lock=sys.sp_getapplock @Resource='CounselLinkERP.Phase5B.Authority',
     @LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=8000;
IF @lock<0 THROW 56100,'Authority lock unavailable.',1;
EXEC @lock=sys.sp_getapplock @Resource='CounselLinkERP.Integrity',
     @LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=8000;
IF @lock<0 THROW 56100,'Fixture lock unavailable.',1;
EXEC @lock=sys.sp_getapplock @Resource='CounselLink.Director.EffectiveScope',
     @LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=8000;
IF @lock<0 THROW 56100,'Scope lock unavailable.',1;

IF NOT EXISTS (SELECT 1 FROM sys.sql_modules WHERE object_id=OBJECT_ID('ops.GetFixtureDigest','P')
 AND HASHBYTES('SHA2_256',REPLACE(definition,CHAR(13),''))=
     0xD85E6EA4D3132AD45744B13BD8B3BA1AFA289485EE078DCECF1275A5A71B9EA0)
 THROW 56100,'Fixture digest module refused.',1;
EXEC ops.GetFixtureDigest @digest OUTPUT,@rowCount OUTPUT;
IF @digest=@candidate AND @rowCount=647
 AND EXISTS (SELECT 1 FROM ops.SeedManifest WHERE ManifestKey='GUIDANCE_DEMO'
  AND ManifestVersion=2 AND ManifestSha256=@manifest AND DataSha256=@candidate)
 AND (SELECT COUNT(*) FROM ops.SeedManifest)=2
 AND (SELECT COUNT(*) FROM clauth.EffectiveCounselorScope(@asOf) WHERE SchoolYear=@start AND CanBook=1)=5
BEGIN
    ROLLBACK TRANSACTION;
    SELECT 'CALENDAR_NOOP' AS Result, CONVERT(char(64),@digest,2) AS CandidateDigest, @rowCount AS CandidateRows;
    RETURN;
END;
IF @digest<>@baseline OR @rowCount<>430
 OR NOT EXISTS (SELECT 1 FROM ops.SeedManifest WHERE ManifestKey='GUIDANCE_DEMO'
  AND ManifestVersion=1 AND DataSha256=@baseline)
 OR EXISTS (SELECT 1 FROM academic.SchoolYear WHERE StartDate<@finish AND EndDate>@start)
 OR (SELECT COUNT(*) FROM auth.Account)<>32 OR (SELECT COUNT(*) FROM auth.Credential)<>32
 THROW 56100,'Original fixture, calendar, or account inventory refused.',1;

-- New rows only. Explicit synthetic IDs make the candidate ERP digest repeatable.
DECLARE @older int=(SELECT SchoolYearID FROM academic.SchoolYear WHERE StartYear=2030),
        @year int=106000,
        @appointmentCount bigint=(SELECT COUNT_BIG(*) FROM dbo.Appointment),
        @sessionCount bigint=(SELECT COUNT_BIG(*) FROM dbo.CounselingSession);
SET IDENTITY_INSERT academic.SchoolYear ON;
INSERT academic.SchoolYear(SchoolYearID,StartYear,StartDate,EndDate) VALUES(@year,2026,@start,@finish);
SET IDENTITY_INSERT academic.SchoolYear OFF;

SET IDENTITY_INSERT academic.AcademicPeriod ON;
INSERT academic.AcademicPeriod(PeriodID,SchoolYearID,ProgramLevelCode,PeriodKind,StartDate,EndDate)
SELECT 106000+p.PeriodID,@year,p.ProgramLevelCode,p.PeriodKind,DATEADD(year,-4,p.StartDate),DATEADD(year,-4,p.EndDate)
FROM academic.AcademicPeriod p WHERE p.SchoolYearID=@older;
SET IDENTITY_INSERT academic.AcademicPeriod OFF;

DECLARE @periods table(OldId int NOT NULL,NewId int NOT NULL PRIMARY KEY,OffsetId int NOT NULL);
INSERT @periods
SELECT p.PeriodID,106000+p.PeriodID,106000 FROM academic.AcademicPeriod p
WHERE p.SchoolYearID=@older AND p.PeriodKind IN ('SEM2','ANNUAL')
UNION ALL
SELECT p.PeriodID,106000+opening.PeriodID,107000
FROM academic.AcademicPeriod p JOIN academic.AcademicPeriod opening
 ON opening.SchoolYearID=p.SchoolYearID AND opening.ProgramLevelCode=p.ProgramLevelCode AND opening.PeriodKind='SEM1'
WHERE p.SchoolYearID=@older AND p.PeriodKind='SEM2';

SET IDENTITY_INSERT academic.ClassSection ON;
INSERT academic.ClassSection(SectionID,PeriodID,ProgramID,GradeOrYearLevel,SectionCode,SectionName)
SELECT m.OffsetId+s.SectionID,m.NewId,s.ProgramID,s.GradeOrYearLevel,s.SectionCode,s.SectionName
FROM academic.ClassSection s JOIN @periods m ON m.OldId=s.PeriodID
WHERE EXISTS (SELECT 1 FROM academic.Enrollment e WHERE e.SectionID=s.SectionID AND e.StatusCode='ENROLLED');
SET IDENTITY_INSERT academic.ClassSection OFF;

SET IDENTITY_INSERT academic.Enrollment ON;
INSERT academic.Enrollment(EnrollmentID,IDNumber,PeriodID,ProgramID,GradeOrYearLevel,SectionID,StatusCode,EnrollmentTypeCode,RecordedOn)
SELECT m.OffsetId+e.EnrollmentID,e.IDNumber,m.NewId,e.ProgramID,e.GradeOrYearLevel,
       m.OffsetId+e.SectionID,e.StatusCode,e.EnrollmentTypeCode,p.StartDate
FROM academic.Enrollment e JOIN @periods m ON m.OldId=e.PeriodID
JOIN academic.AcademicPeriod p ON p.PeriodID=m.NewId WHERE e.StatusCode='ENROLLED';
SET IDENTITY_INSERT academic.Enrollment OFF;

SET IDENTITY_INSERT academic.SubjectOffering ON;
INSERT academic.SubjectOffering(OfferingID,PeriodID,SubjectID,SectionID,ClassCode,OfferedUnits)
SELECT m.OffsetId+o.OfferingID,m.NewId,o.SubjectID,m.OffsetId+o.SectionID,o.ClassCode,o.OfferedUnits
FROM academic.SubjectOffering o JOIN @periods m ON m.OldId=o.PeriodID
WHERE o.SectionID IS NULL OR EXISTS (SELECT 1 FROM academic.ClassSection s WHERE s.SectionID=m.OffsetId+o.SectionID);
SET IDENTITY_INSERT academic.SubjectOffering OFF;

INSERT academic.EnrolledSubject(EnrollmentID,OfferingID)
SELECT m.OffsetId+r.EnrollmentID,m.OffsetId+r.OfferingID
FROM academic.EnrolledSubject r JOIN academic.Enrollment e ON e.EnrollmentID=r.EnrollmentID
JOIN @periods m ON m.OldId=e.PeriodID
JOIN academic.SubjectOffering o ON o.OfferingID=m.OffsetId+r.OfferingID
WHERE e.StatusCode='ENROLLED';

INSERT academic.ClassMeeting(OfferingID,WeekdayNumber,StartTime,EndTime,RoomCode)
SELECT m.OffsetId+c.OfferingID,c.WeekdayNumber,c.StartTime,c.EndTime,c.RoomCode
FROM academic.ClassMeeting c JOIN academic.SubjectOffering o ON o.OfferingID=c.OfferingID
JOIN @periods m ON m.OldId=o.PeriodID
JOIN academic.SubjectOffering n ON n.OfferingID=m.OffsetId+c.OfferingID;

INSERT directory.EmployeeServicePeriod(EmployeeID,EffectiveFrom,EffectiveTo,OfficeID,PositionTitle,EmploymentStatus)
SELECT EmployeeID,@start,@finish,OfficeID,PositionTitle,EmploymentStatus
FROM directory.EmployeeServicePeriod
WHERE EffectiveFrom='20300801' AND EmployeeID IN ('EMP0301','EMP0302','EMP0303','EMP0304','EMP0305','EMP0306','EMP0307');
IF @@ROWCOUNT<>7 THROW 56100,'Service inventory refused.',1;

INSERT clauth.EligibilityPeriod(EmployeeId,EffectiveFrom,EffectiveTo,State,Provenance)
SELECT EmployeeId,@start,@finish,State,'Approved synthetic academic calendar 2026'
FROM clauth.EligibilityPeriod WHERE EffectiveFrom='20300801' AND State='ACTIVE'
  AND EmployeeId IN ('EMP0301','EMP0302','EMP0303','EMP0304','EMP0305','EMP0306');
IF @@ROWCOUNT<>6 THROW 56100,'Eligibility inventory refused.',1;

DECLARE @assignments table(AssignmentId int,EmployeeId varchar(7));
INSERT dbo.CounselorAssignment(EmployeeID,DepartmentID,ProgramID,YearOrGradeLevel,SchoolYear)
OUTPUT inserted.AssignmentID,inserted.EmployeeID INTO @assignments
SELECT a.EmployeeID,a.DepartmentID,a.ProgramID,a.YearOrGradeLevel,@start
FROM dbo.CounselorAssignment a WHERE a.AssignmentID IN (3,4,5,6,7) AND a.SchoolYear='20300801';
IF @@ROWCOUNT<>5 THROW 56100,'Legacy assignment inventory refused.',1;

INSERT clauth.ResponsibilityPeriod(EmployeeId,Department,Program,Grade,SchoolYear,EffectiveFrom,EffectiveTo,LegacyAssignmentId,Provenance)
SELECT r.EmployeeId,r.Department,r.Program,r.Grade,@start,@start,@finish,a.AssignmentId,'Approved synthetic academic calendar 2026'
FROM clauth.ResponsibilityPeriod r JOIN @assignments a ON a.EmployeeId=r.EmployeeId
WHERE r.SchoolYear='20300801' AND r.LegacyAssignmentId IN (3,4,5,6,7);
IF @@ROWCOUNT<>5 THROW 56100,'Normalized responsibility inventory refused.',1;

IF (SELECT COUNT(*) FROM clauth.EffectiveCounselorScope(@asOf) WHERE SchoolYear=@start AND CanBook=1)<>5
 OR (SELECT COUNT(*) FROM academic.Enrollment e JOIN academic.AcademicPeriod p ON p.PeriodID=e.PeriodID
    WHERE p.SchoolYearID=@year AND p.StartDate<=@asOf AND @asOf<p.EndDate AND e.StatusCode='ENROLLED')<>25
 OR @appointmentCount<>(SELECT COUNT_BIG(*) FROM dbo.Appointment)
 OR @sessionCount<>(SELECT COUNT_BIG(*) FROM dbo.CounselingSession)
 THROW 56100,'Corrected date, scope or preservation postflight refused.',1;

EXEC ops.GetFixtureDigest @digest OUTPUT,@rowCount OUTPUT;
IF @digest<>@candidate OR @rowCount<>647 THROW 56100,'Candidate fixture digest refused.',1;
INSERT ops.SeedManifest(ManifestKey,ManifestVersion,ManifestSha256,DataSha256,AppliedAtUtc)
VALUES('GUIDANCE_DEMO',2,@manifest,@digest,SYSUTCDATETIME());
SELECT CONVERT(char(64),@digest,2) AS CandidateDigest,@rowCount AS CandidateRows;
SELECT EmployeeId,Department,CanBook FROM clauth.EffectiveCounselorScope(@asOf) ORDER BY EmployeeId;
IF @mode='Commit' COMMIT TRANSACTION;
ELSE ROLLBACK TRANSACTION;
