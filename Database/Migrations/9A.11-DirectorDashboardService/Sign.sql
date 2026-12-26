DECLARE @Password varchar(66)=CONVERT(varchar(66),CRYPT_GEN_RANDOM(32),1);
IF @Password IS NULL THROW 56600,'Director dashboard authorization signing material unavailable.',1;
EXEC(N'CREATE CERTIFICATE CL_DirectorDashboardServiceCert ENCRYPTION BY PASSWORD='''+@Password+
    N''' WITH SUBJECT=''CounselLink Director dashboard service authorization'';');
CREATE USER CL_DirectorDashboardServiceSigner FROM CERTIFICATE CL_DirectorDashboardServiceCert;
REVOKE CONNECT FROM CL_DirectorDashboardServiceSigner;
GRANT SELECT ON OBJECT::directory.EmployeeServicePeriod
    (EmployeeID,OfficeID,EffectiveFrom,EffectiveTo,EmploymentStatus) TO CL_DirectorDashboardServiceSigner;
GRANT SELECT ON OBJECT::directory.Office (OfficeID,OfficeCode,IsActive) TO CL_DirectorDashboardServiceSigner;
EXEC(N'ADD SIGNATURE TO OBJECT::clauth.CheckDirectorDashboardService BY CERTIFICATE CL_DirectorDashboardServiceCert
    WITH PASSWORD='''+@Password+N''';');
ALTER CERTIFICATE CL_DirectorDashboardServiceCert REMOVE PRIVATE KEY;
GRANT EXECUTE ON OBJECT::clauth.CheckDirectorDashboardService TO cl9a_counseling_runtime;
