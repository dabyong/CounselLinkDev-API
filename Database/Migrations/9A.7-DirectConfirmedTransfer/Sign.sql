-- The certificate key exists only while this migration signs the static procedure.
-- SQL Server requires a literal private-key password in these two DDL statements.
DECLARE @signingPassword varchar(66)=CONVERT(varchar(66),CRYPT_GEN_RANDOM(32),1);
IF @signingPassword IS NULL THROW 56532,'Could not generate ephemeral signing material.',1;
EXEC(N'CREATE CERTIFICATE CL_REV11_DirectAuthorityCert ENCRYPTION BY PASSWORD='''+@signingPassword+N'''
       WITH SUBJECT=''CounselLink REV11 exact direct command authority'';');
CREATE USER CL_REV11_DirectAuthoritySigner FROM CERTIFICATE CL_REV11_DirectAuthorityCert;
REVOKE CONNECT FROM CL_REV11_DirectAuthoritySigner;
GRANT SELECT ON OBJECT::auth.Account (AccountId,EmployeeId,StudentId,State,Generation) TO CL_REV11_DirectAuthoritySigner;
GRANT SELECT ON OBJECT::auth.Session (SessionId,AccountId,Generation,RevokedUtc,DeadlineUtc,LastActiveUtc) TO CL_REV11_DirectAuthoritySigner;
GRANT SELECT ON OBJECT::auth.SessionGrant (SessionId,Audience,Issued) TO CL_REV11_DirectAuthoritySigner;
GRANT SELECT ON OBJECT::[identity].UserAccount (AccountID,AccountStatus) TO CL_REV11_DirectAuthoritySigner;
GRANT SELECT ON OBJECT::[identity].AccountRole (AccountID,RoleCode) TO CL_REV11_DirectAuthoritySigner;
GRANT SELECT ON OBJECT::directory.EmployeeServicePeriod (EmployeeID,OfficeID,EffectiveFrom,EffectiveTo,EmploymentStatus)
    TO CL_REV11_DirectAuthoritySigner;
GRANT SELECT ON OBJECT::directory.Office (OfficeID,OfficeCode,IsActive) TO CL_REV11_DirectAuthoritySigner;
GRANT SELECT ON OBJECT::academic.Enrollment (EnrollmentID,IDNumber,PeriodID,ProgramID,GradeOrYearLevel,StatusCode)
    TO CL_REV11_DirectAuthoritySigner;
GRANT SELECT ON OBJECT::academic.AcademicPeriod (PeriodID,SchoolYearID,StartDate,EndDate) TO CL_REV11_DirectAuthoritySigner;
GRANT SELECT ON OBJECT::academic.SchoolYear (SchoolYearID,StartYear,StartDate) TO CL_REV11_DirectAuthoritySigner;
GRANT SELECT ON OBJECT::academic.Program (ProgramID,DepartmentID,ProgramCode) TO CL_REV11_DirectAuthoritySigner;
GRANT SELECT ON OBJECT::academic.Department (DepartmentID,DepartmentCode) TO CL_REV11_DirectAuthoritySigner;
EXEC(N'ADD SIGNATURE TO OBJECT::clauth.CheckDirectConfirmedTransferAuthority BY CERTIFICATE CL_REV11_DirectAuthorityCert
       WITH PASSWORD='''+@signingPassword+N''';');
ALTER CERTIFICATE CL_REV11_DirectAuthorityCert REMOVE PRIVATE KEY;
