-- Only the guarded Python installer may start this transaction.
IF @@TRANCOUNT<>1 OR XACT_STATE()<>1
 OR NOT EXISTS(SELECT 1 FROM sys.extended_properties WHERE class=0 AND name='CounselLink.SA00Disposable'
 AND (DB_NAME()='CounselLink_SA00_Mutation' AND DB_ID()=79 AND CONVERT(varchar(64),value)='SA00-Mutation-ISOLATED'
 OR DB_NAME()='CounselLink_SA00_Concurrency' AND DB_ID()=80 AND CONVERT(varchar(64),value)='SA00-Concurrency-ISOLATED'))
 THROW 58011,'Wrong rollback binding.',1;
DECLARE @lock int;
EXEC @lock=sys.sp_getapplock @Resource='CounselLink.SA01.Authority',@LockMode='Exclusive',
 @LockOwner='Transaction',@LockTimeout=10000,@DbPrincipal='public';
IF @lock<0 THROW 58012,'Rollback busy.',1;
IF NOT EXISTS(SELECT 1 FROM sa01.Installation WITH(TABLOCKX,HOLDLOCK) WHERE Id=1 AND Enabled=0)
 OR EXISTS(SELECT 1 FROM sa01.Event WITH(TABLOCKX,HOLDLOCK))
 OR EXISTS(SELECT 1 FROM sa01.Receipt WITH(TABLOCKX,HOLDLOCK))
 OR EXISTS(SELECT 1 FROM sa01.AccessState WITH(TABLOCKX,HOLDLOCK))
 OR EXISTS(SELECT 1 FROM sa01.Appointment WITH(TABLOCKX,HOLDLOCK))
 OR EXISTS(SELECT 1 FROM sa01.PrivilegedSession WITH(TABLOCKX,HOLDLOCK))
 OR EXISTS(SELECT 1 FROM sa01.Intent WITH(TABLOCKX,HOLDLOCK))
 OR EXISTS(SELECT 1 FROM sa01.Decision WITH(TABLOCKX,HOLDLOCK))
 OR EXISTS(SELECT 1 FROM sa01.Attestation WITH(TABLOCKX,HOLDLOCK))
 THROW 58013,'In-use SA01. Preserve evidence and reconcile forward.',1;
DROP PROCEDURE sa01.Command;
DROP FUNCTION sa01.ActiveDuty;
DROP FUNCTION sa01.Eligible;
DROP TABLE sa01.Receipt,sa01.Event,sa01.Decision,sa01.Attestation,sa01.Intent,sa01.PrivilegedSession,
 sa01.Appointment,sa01.AccessState,sa01.Installation;
DROP SCHEMA sa01;
DROP USER SA01Reader;
DROP CERTIFICATE SA01Read;
DROP USER sa01_owner;
