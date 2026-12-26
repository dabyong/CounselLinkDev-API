-- The runtime can invoke only the command. Its certificate principal is not a login.
IF @@TRANCOUNT<>1 OR XACT_STATE()<>1 OR OBJECT_ID('sa01.Command') IS NULL
 OR EXISTS(SELECT 1 FROM sa01.Installation) THROW 58005,'Installation guard',1;
DECLARE @pwd varchar(64)=CONVERT(varchar(64),CRYPT_GEN_RANDOM(32),2);
EXEC('CREATE CERTIFICATE SA01Read ENCRYPTION BY PASSWORD='''+@pwd+''' WITH SUBJECT=''SA01 identity predicates''');
CREATE USER SA01Reader FROM CERTIFICATE SA01Read;
REVOKE CONNECT FROM SA01Reader;
GRANT SELECT ON auth.Account(AccountId,EmployeeId,StudentId,Generation,State) TO SA01Reader;
GRANT SELECT ON auth.Session(SessionId,AccountId,Generation,RevokedUtc,AuthenticatedUtc,DeadlineUtc) TO SA01Reader;
GRANT SELECT ON [identity].UserAccount(AccountID,AccountStatus,PersonID) TO SA01Reader;
GRANT SELECT ON [identity].AccountRole(AccountID,RoleCode) TO SA01Reader;
GRANT SELECT ON directory.Employee(EmployeeID,PersonID) TO SA01Reader;
GRANT SELECT ON directory.EmployeeServicePeriod(EmployeeID,OfficeID,EffectiveFrom,EffectiveTo,EmploymentStatus) TO SA01Reader;
GRANT SELECT ON directory.Office(OfficeID,OfficeCode,IsActive) TO SA01Reader;
GRANT SELECT ON clauth.DirectorDesignation(EmployeeID,RevokedUtc) TO SA01Reader;
GRANT SELECT ON clauth.ResponsibilityPeriod(EmployeeId,EffectiveTo) TO SA01Reader;
EXEC('ADD SIGNATURE TO sa01.Command BY CERTIFICATE SA01Read WITH PASSWORD='''+@pwd+'''');
ALTER CERTIFICATE SA01Read REMOVE PRIVATE KEY;
GRANT EXECUTE ON OBJECT::sa01.Command TO cl_r4b_erp;
