:ON ERROR EXIT
SET XACT_ABORT ON;
SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
SET ANSI_PADDING ON;
SET ANSI_WARNINGS ON;
SET ARITHABORT ON;
SET CONCAT_NULL_YIELDS_NULL ON;
SET NUMERIC_ROUNDABORT OFF;
IF DB_NAME()<>'CounselLink_Phase91B_Staging'
    OR ISNULL(CONVERT(varchar(32),SERVERPROPERTY('ProductVersion')),'')<>'15.0.4510.2'
    OR ISNULL(CONVERT(sysname,SERVERPROPERTY('InstanceName')),'')<>'CLSTAGING'
    OR ISNULL(CONVERT(int,SERVERPROPERTY('EngineEdition')),0)<>4
    OR ISNULL(CONVERT(varchar(40),CONNECTIONPROPERTY('net_transport')),'')<>'Shared memory'
    OR NOT EXISTS(SELECT 1 FROM sys.databases WHERE database_id=DB_ID() AND compatibility_level=150
        AND is_trustworthy_on=0 AND is_db_chaining_on=0)
    OR NOT EXISTS(SELECT 1 FROM sys.extended_properties WHERE class=0 AND name='CounselLink.SyntheticStaging'
        AND CONVERT(varchar(36),value)='058bc56c-9362-4bb0-8881-80063647dc7a')
    OR EXISTS(SELECT 1 FROM sys.extended_properties WHERE class=0 AND name='CounselLink.RuntimeBoundary')
    THROW 56481,'Fresh counseling staging target required.',1;
IF EXISTS(SELECT 1 FROM dbo.ClinicalCompletionRequest) OR EXISTS(SELECT 1 FROM clauth.DirectorCommandReceipt)
    THROW 56481,'Fresh staging cannot contain historical receipts.',1;
BEGIN TRANSACTION;
GO
:r ../9A.1-RuntimeBoundary/Counseling.sql
GO
:r ../9A.1-RuntimeBoundary/CounselingRoles.sql
GO
:r ./CounselingProcedures.sql
GO
:r ./CounselingPermissions.sql
GO
EXEC sys.sp_addextendedproperty @name=N'CounselLink.RuntimeBoundary',@value=N'9A.1B';
COMMIT;
GO
