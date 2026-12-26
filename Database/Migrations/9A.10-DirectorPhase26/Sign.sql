DECLARE @password varchar(66)=CONVERT(varchar(66),CRYPT_GEN_RANDOM(32),1);
IF @password IS NULL THROW 56600,'Director read signing material unavailable.',1;
EXEC(N'CREATE CERTIFICATE CL_DirectorPhase26ReadCert ENCRYPTION BY PASSWORD='''+@password+
    N''' WITH SUBJECT=''CounselLink Director Phase 2.6 report and case reads'';');
CREATE USER CL_DirectorPhase26ReadSigner FROM CERTIFICATE CL_DirectorPhase26ReadCert;
REVOKE CONNECT FROM CL_DirectorPhase26ReadSigner;

GRANT SELECT ON OBJECT::directory.Student (IDNumber,PersonID) TO CL_DirectorPhase26ReadSigner;
GRANT SELECT ON OBJECT::directory.Person (PersonID,GenderCode) TO CL_DirectorPhase26ReadSigner;
GRANT SELECT ON OBJECT::academic.Enrollment (EnrollmentID,IDNumber,SectionID) TO CL_DirectorPhase26ReadSigner;
GRANT SELECT ON OBJECT::academic.ClassSection (SectionID,SectionCode) TO CL_DirectorPhase26ReadSigner;

GRANT SELECT ON OBJECT::academic.SchoolYear (StartYear,StartDate,EndDate) TO CL_DirectorPhase26ReadSigner;

DECLARE @sign nvarchar(max)=N' BY CERTIFICATE CL_DirectorPhase26ReadCert WITH PASSWORD='''+@password+N''';';
EXEC(N'ADD SIGNATURE TO OBJECT::clauth.ReadDirectorDashboardReport'+@sign);
EXEC(N'ADD SIGNATURE TO OBJECT::clauth.ReadDirectorActiveCases'+@sign);
ALTER CERTIFICATE CL_DirectorPhase26ReadCert REMOVE PRIVATE KEY;
