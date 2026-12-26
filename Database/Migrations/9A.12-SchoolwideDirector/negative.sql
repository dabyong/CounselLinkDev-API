DECLARE @id uniqueidentifier=(SELECT AccountId FROM clauth.DirectorDesignation);
SAVE TRANSACTION revoked;
UPDATE clauth.DirectorDesignation SET RevokedUtc=SYSUTCDATETIME() WHERE AccountId=@id;
IF EXISTS(SELECT 1 FROM clauth.DirectorScope(@id)) THROW 56707,'Revocation failed.',1;
ROLLBACK TRANSACTION revoked;
SAVE TRANSACTION inactive;
UPDATE directory.Office SET IsActive=0 WHERE OfficeCode='GUIDANCE';
IF EXISTS(SELECT 1 FROM clauth.DirectorScope(@id)) THROW 56708,'Inactive office.',1;
ROLLBACK TRANSACTION inactive;
IF (SELECT COUNT(*) FROM clauth.DirectorScope(@id))<>45 THROW 56709,'Rollback failed.',1;

SAVE TRANSACTION ended;
UPDATE directory.EmployeeServicePeriod SET EffectiveTo=CONVERT(date,DATEADD(hour,8,SYSUTCDATETIME()))
WHERE EmployeeID='EMP0307' AND EffectiveFrom<CONVERT(date,DATEADD(hour,8,SYSUTCDATETIME()))
 AND (EffectiveTo IS NULL OR EffectiveTo>CONVERT(date,DATEADD(hour,8,SYSUTCDATETIME())));
IF @@ROWCOUNT<>1 OR EXISTS(SELECT 1 FROM clauth.DirectorScope(@id)) THROW 56711,'Ended service refused test failed.',1;
ROLLBACK TRANSACTION ended;
