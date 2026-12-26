-- The certificate key exists only while this migration signs the static procedure.
-- SQL Server requires a literal private-key password in these two DDL statements.
DECLARE @signingPassword varchar(66)=CONVERT(varchar(66),CRYPT_GEN_RANDOM(32),1);
IF @signingPassword IS NULL THROW 56532,'Could not generate ephemeral signing material.',1;
EXEC(N'CREATE CERTIFICATE CL_R4B_AuthorityCert ENCRYPTION BY PASSWORD='''+@signingPassword+N'''
       WITH SUBJECT=''CounselLink R4B exact proposal authority'';');
CREATE USER CL_R4B_AuthoritySigner FROM CERTIFICATE CL_R4B_AuthorityCert;
REVOKE CONNECT FROM CL_R4B_AuthoritySigner;
GRANT SELECT ON OBJECT::auth.Account (AccountId,EmployeeId,StudentId,State) TO CL_R4B_AuthoritySigner;
GRANT SELECT ON OBJECT::[identity].UserAccount (AccountID,AccountStatus) TO CL_R4B_AuthoritySigner;
GRANT SELECT ON OBJECT::[identity].AccountRole (AccountID,RoleCode) TO CL_R4B_AuthoritySigner;
GRANT SELECT ON OBJECT::directory.EmployeeServicePeriod (EmployeeID,OfficeID,EffectiveFrom,EffectiveTo,EmploymentStatus)
    TO CL_R4B_AuthoritySigner;
GRANT SELECT ON OBJECT::directory.Office (OfficeID,OfficeCode,IsActive) TO CL_R4B_AuthoritySigner;
GRANT SELECT ON OBJECT::academic.Enrollment (EnrollmentID,IDNumber,PeriodID,ProgramID,GradeOrYearLevel,StatusCode)
    TO CL_R4B_AuthoritySigner;
GRANT SELECT ON OBJECT::academic.AcademicPeriod (PeriodID,SchoolYearID,StartDate,EndDate) TO CL_R4B_AuthoritySigner;
GRANT SELECT ON OBJECT::academic.SchoolYear (SchoolYearID,StartYear,StartDate) TO CL_R4B_AuthoritySigner;
GRANT SELECT ON OBJECT::academic.Program (ProgramID,DepartmentID,ProgramCode) TO CL_R4B_AuthoritySigner;
GRANT SELECT ON OBJECT::academic.Department (DepartmentID,DepartmentCode) TO CL_R4B_AuthoritySigner;
EXEC(N'ADD SIGNATURE TO OBJECT::clauth.CheckConfirmedTransferAuthority BY CERTIFICATE CL_R4B_AuthorityCert
       WITH PASSWORD='''+@signingPassword+N''';');
ALTER CERTIFICATE CL_R4B_AuthorityCert REMOVE PRIVATE KEY;
