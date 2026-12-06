:ON ERROR EXIT
:r .\Variables.sql
:r .\Guard.sql
SET XACT_ABORT ON;
SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
BEGIN TRANSACTION;
:r .\Lock.sql
:r .\VerifyState.sql
IF EXISTS(SELECT 1 FROM clauth.DirectConfirmedTransfer WITH(UPDLOCK,HOLDLOCK))
    OR EXISTS(SELECT 1 FROM clauth.DirectConfirmedTransferNotice WITH(UPDLOCK,HOLDLOCK))
    THROW 56551,'Direct transfer evidence exists. Rollback refused.',1;
GO
:r ..\9A.6-ConfirmedTransferWorkflow\Schedule.sql
GO
DROP PROCEDURE clauth.ReadDirectConfirmedTransferNotices,clauth.ReadDirectConfirmedTransferHistory,
    clauth.ExecuteConfirmedTransfer,clauth.CheckDirectConfirmedTransferAuthority;
DROP USER CL_REV11_AuthoritySigner;
DROP CERTIFICATE CL_REV11_AuthorityCert;
DROP TABLE clauth.DirectConfirmedTransferNotice,clauth.DirectConfirmedTransfer;
GRANT EXECUTE ON clauth.CreateConfirmedTransfer TO cl9a_counseling_runtime;
GRANT EXECUTE ON clauth.DecideConfirmedTransfer TO cl9a_counseling_runtime;
GRANT EXECUTE ON clauth.ReadConfirmedTransfers TO cl9a_counseling_runtime;
GRANT EXECUTE ON clauth.ReadConfirmedTransferNotices TO cl9a_counseling_runtime;
GRANT EXECUTE ON clauth.ReadConfirmedTransferReconcile TO cl9a_counseling_runtime;
DELETE FROM clauth.SchemaMigration WHERE VersionKey='012-rev11-direct-confirmed-transfer';
:r ..\9A.6-ConfirmedTransferWorkflow\VerifyState.sql
COMMIT TRANSACTION;
