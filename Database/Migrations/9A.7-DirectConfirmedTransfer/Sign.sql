-- The certificate key exists only while this migration signs the static procedure.
-- SQL Server requires a literal private-key password in these two DDL statements.
DECLARE @signingPassword varchar(66)=CONVERT(varchar(66),CRYPT_GEN_RANDOM(32),1);
IF @signingPassword IS NULL THROW 56532,'Could not generate ephemeral signing material.',1;
EXEC(N'CREATE CERTIFICATE CL_REV11_AuthorityCert ENCRYPTION BY PASSWORD='''+@signingPassword+N'''
       WITH SUBJECT=''CounselLink REV-11 direct transfer authority'';');
CREATE USER CL_REV11_AuthoritySigner FROM CERTIFICATE CL_REV11_AuthorityCert;
REVOKE CONNECT FROM CL_REV11_AuthoritySigner;
GRANT SELECT ON OBJECT::auth.Account (AccountId,EmployeeId,StudentId,State) TO CL_REV11_AuthoritySigner;
GRANT SELECT ON OBJECT::[identity].UserAccount (AccountID,AccountStatus) TO CL_REV11_AuthoritySigner;
GRANT SELECT ON OBJECT::[identity].AccountRole (AccountID,RoleCode) TO CL_REV11_AuthoritySigner;
GRANT SELECT ON OBJECT::directory.EmployeeServicePeriod (EmployeeID,OfficeID,EffectiveFrom,EffectiveTo,EmploymentStatus)
    TO CL_REV11_AuthoritySigner;
GRANT SELECT ON OBJECT::directory.Office (OfficeID,OfficeCode,IsActive) TO CL_REV11_AuthoritySigner;
GRANT SELECT ON OBJECT::academic.Enrollment (EnrollmentID,IDNumber,PeriodID,ProgramID,GradeOrYearLevel,StatusCode)
    TO CL_REV11_AuthoritySigner;
GRANT SELECT ON OBJECT::academic.AcademicPeriod (PeriodID,SchoolYearID,StartDate,EndDate) TO CL_REV11_AuthoritySigner;
GRANT SELECT ON OBJECT::academic.SchoolYear (SchoolYearID,StartYear,StartDate) TO CL_REV11_AuthoritySigner;
GRANT SELECT ON OBJECT::academic.Program (ProgramID,DepartmentID,ProgramCode) TO CL_REV11_AuthoritySigner;
GRANT SELECT ON OBJECT::academic.Department (DepartmentID,DepartmentCode) TO CL_REV11_AuthoritySigner;
EXEC(N'ADD SIGNATURE TO OBJECT::clauth.CheckDirectConfirmedTransferAuthority BY CERTIFICATE CL_REV11_AuthorityCert
       WITH PASSWORD='''+@signingPassword+N''';');
ALTER CERTIFICATE CL_REV11_AuthorityCert REMOVE PRIVATE KEY;
