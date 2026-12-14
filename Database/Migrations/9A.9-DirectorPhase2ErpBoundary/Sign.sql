DECLARE @password varchar(66)=CONVERT(varchar(66),CRYPT_GEN_RANDOM(32),1);
IF @password IS NULL THROW 56600,'Director signing material unavailable.',1;
EXEC(N'CREATE CERTIFICATE CL_DirectorPhase2ErpCert ENCRYPTION BY PASSWORD='''+@password+
    N''' WITH SUBJECT=''CounselLink Director Phase 2 narrow ERP reads'';');
CREATE USER CL_DirectorPhase2ErpSigner FROM CERTIFICATE CL_DirectorPhase2ErpCert;
REVOKE CONNECT FROM CL_DirectorPhase2ErpSigner;

GRANT SELECT ON OBJECT::directory.Employee (EmployeeID,PersonID) TO CL_DirectorPhase2ErpSigner;
GRANT SELECT ON OBJECT::directory.Person (PersonID,FirstName,MiddleName,LastName,SuffixName,GenderCode) TO CL_DirectorPhase2ErpSigner;
GRANT SELECT ON OBJECT::directory.EmployeeServicePeriod (EmployeeID,OfficeID,EffectiveFrom,EffectiveTo,EmploymentStatus) TO CL_DirectorPhase2ErpSigner;
GRANT SELECT ON OBJECT::directory.Office (OfficeID,OfficeCode,IsActive) TO CL_DirectorPhase2ErpSigner;
GRANT SELECT ON OBJECT::directory.Student (IDNumber,PersonID) TO CL_DirectorPhase2ErpSigner;
GRANT SELECT ON OBJECT::academic.SchoolYear (StartYear,StartDate,EndDate) TO CL_DirectorPhase2ErpSigner;
GRANT SELECT ON OBJECT::academic.Department (DepartmentID,DepartmentCode,DepartmentName) TO CL_DirectorPhase2ErpSigner;
GRANT SELECT ON OBJECT::academic.Program (ProgramCode,ProgramName,DepartmentID) TO CL_DirectorPhase2ErpSigner;
GRANT SELECT ON OBJECT::academic.Enrollment (EnrollmentID,IDNumber,SectionID) TO CL_DirectorPhase2ErpSigner;
GRANT SELECT ON OBJECT::academic.ClassSection (SectionID,SectionCode) TO CL_DirectorPhase2ErpSigner;

DECLARE @sign nvarchar(max)=N' BY CERTIFICATE CL_DirectorPhase2ErpCert WITH PASSWORD='''+@password+N''';';
EXEC(N'ADD SIGNATURE TO OBJECT::clauth.SearchDirectorEmployees'+@sign);
EXEC(N'ADD SIGNATURE TO OBJECT::clauth.SetDirectorPersonnel'+@sign);
EXEC(N'ADD SIGNATURE TO OBJECT::clauth.ReadDirectorDashboardReport'+@sign);
EXEC(N'ADD SIGNATURE TO OBJECT::clauth.ReadDirectorReportOptions'+@sign);
EXEC(N'ADD SIGNATURE TO OBJECT::clauth.ReadDirectorActiveCases'+@sign);
ALTER CERTIFICATE CL_DirectorPhase2ErpCert REMOVE PRIVATE KEY;
