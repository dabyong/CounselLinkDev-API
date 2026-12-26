:ON ERROR EXIT
:r .\Variables.sql
:r .\Guard.sql
SET NOCOUNT ON;
SET XACT_ABORT ON;
SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
IF @@TRANCOUNT<>0 THROW 56536,'Transfer authority migration must own its transaction.',1;
BEGIN TRANSACTION;
DECLARE @lock int;
EXEC @lock=sys.sp_getapplock @Resource='CounselLink.Director.EffectiveScope',@LockMode='Exclusive',
    @LockOwner='Transaction',@LockTimeout=8000,@DbPrincipal='public';
IF @lock<0 THROW 56536,'Effective scope lock unavailable for transfer authority migration.',1;
IF (SELECT COUNT(*) FROM clauth.SchemaMigration)<>9 OR OBJECT_ID('clauth.ConfirmedTransferProposal') IS NOT NULL
 OR OBJECT_ID('clauth.CheckConfirmedTransferAuthority') IS NOT NULL OR CERT_ID('CL_R4B_AuthorityCert') IS NOT NULL
 OR USER_ID('CL_R4B_AuthoritySigner') IS NOT NULL
 THROW 56536,'Transfer authority migration baseline differs.',1;
GO
:r .\Proposal.sql
GO
:r .\Authority.sql
GO
:r .\Sign.sql
GO
:r .\VerifyObjects.sql
INSERT clauth.SchemaMigration(VersionKey,ScriptSha256,AppliedUtc)
 VALUES('010-r4b-confirmed-transfer-authority',$(PackageHash),SYSUTCDATETIME());
COMMIT TRANSACTION;
