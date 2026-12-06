:ON ERROR EXIT
:r .\Variables.sql
:r .\Guard.sql
SET XACT_ABORT ON;
SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
BEGIN TRANSACTION;
:r .\Lock.sql
:r ..\9A.6-ConfirmedTransferWorkflow\VerifyState.sql
IF EXISTS(SELECT 1 FROM clauth.ConfirmedTransferProposal WITH(UPDLOCK,HOLDLOCK)
    WHERE State IN ('AwaitingCounselor','AwaitingStudent'))
    THROW 56550,'Unresolved consent proposals require reviewed closure.',1;
GO
:r .\Schema.sql
GO
:r .\Authority.sql
GO
:r .\Sign.sql
GO
:r .\Commands.sql
GO
:r .\Reads.sql
GO
:r .\Schedule.sql
GO
REVOKE EXECUTE ON clauth.CreateConfirmedTransfer FROM cl9a_counseling_runtime;
REVOKE EXECUTE ON clauth.DecideConfirmedTransfer FROM cl9a_counseling_runtime;
REVOKE EXECUTE ON clauth.ReadConfirmedTransfers FROM cl9a_counseling_runtime;
REVOKE EXECUTE ON clauth.ReadConfirmedTransferNotices FROM cl9a_counseling_runtime;
REVOKE EXECUTE ON clauth.ReadConfirmedTransferReconcile FROM cl9a_counseling_runtime;
GRANT EXECUTE ON clauth.ExecuteConfirmedTransfer TO cl9a_counseling_runtime;
GRANT EXECUTE ON clauth.ReadDirectConfirmedTransferHistory TO cl9a_counseling_runtime;
GRANT EXECUTE ON clauth.ReadDirectConfirmedTransferNotices TO cl9a_counseling_runtime;
INSERT clauth.SchemaMigration(VersionKey,ScriptSha256,AppliedUtc)
    VALUES('012-rev11-direct-confirmed-transfer',$(DirectPackageHash),SYSUTCDATETIME());
:r .\VerifyState.sql
COMMIT TRANSACTION;
