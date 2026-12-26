:ON ERROR EXIT
:r .\Variables.sql
:r .\Guard.sql
SET NOCOUNT ON;
SET XACT_ABORT ON;
SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
IF @@TRANCOUNT<>0 THROW 56539,'Direct transfer migration must own its transaction.',1;
BEGIN TRANSACTION;
DECLARE @lock int;
EXEC @lock=sys.sp_getapplock @Resource='CounselLink.Director.EffectiveScope',@LockMode='Exclusive',
    @LockOwner='Transaction',@DbPrincipal='public',@LockTimeout=8000;
IF @lock<0 THROW 56539,'Direct transfer migration scope lock unavailable.',1;
:r .\Predecessor.sql
IF EXISTS(SELECT 1 FROM clauth.ConfirmedTransferProposal WITH(UPDLOCK,HOLDLOCK)
    WHERE State IN ('AwaitingCounselor','AwaitingStudent'))
 THROW 56538,'Open legacy proposals require an explicitly approved archival disposition; no migration changes made.',1;
IF OBJECT_ID('clauth.DirectConfirmedTransfer') IS NOT NULL OR OBJECT_ID('clauth.DirectConfirmedTransferNotice') IS NOT NULL
 OR OBJECT_ID('clauth.CheckDirectConfirmedTransferAuthority') IS NOT NULL OR OBJECT_ID('clauth.ExecuteDirectConfirmedTransfer') IS NOT NULL
 OR OBJECT_ID('clauth.ReadDirectConfirmedTransfers') IS NOT NULL OR OBJECT_ID('clauth.ReadDirectConfirmedTransferNotices') IS NOT NULL
 OR CERT_ID('CL_REV11_DirectAuthorityCert') IS NOT NULL OR USER_ID('CL_REV11_DirectAuthoritySigner') IS NOT NULL
 THROW 56539,'Direct transfer migration baseline differs.',1;
:r .\PreserveLegacyBefore.sql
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
:r .\Retire.sql
INSERT clauth.SchemaMigration(VersionKey,ScriptSha256,AppliedUtc)
VALUES('012-rev11-direct-confirmed-transfer',$(PackageHash),SYSUTCDATETIME());
:r .\VerifyState.sql
:r .\PreserveLegacyAfter.sql
COMMIT TRANSACTION;
