:ON ERROR EXIT
SET XACT_ABORT ON;
SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
IF DB_NAME()<>'CounselLinkERP_Phase91B_Staging'
    OR ISNULL(CONVERT(varchar(32),SERVERPROPERTY('ProductVersion')),'')<>'15.0.4510.2'
    OR ISNULL(CONVERT(sysname,SERVERPROPERTY('InstanceName')),'')<>'CLSTAGING'
    OR ISNULL(CONVERT(int,SERVERPROPERTY('EngineEdition')),0)<>4
    OR ISNULL(CONVERT(varchar(40),CONNECTIONPROPERTY('net_transport')),'')<>'Shared memory'
    OR NOT EXISTS(SELECT 1 FROM sys.databases WHERE database_id=DB_ID() AND compatibility_level=150
        AND is_trustworthy_on=0 AND is_db_chaining_on=0)
    OR NOT EXISTS(SELECT 1 FROM sys.extended_properties WHERE class=0 AND name='CounselLinkERP.SyntheticStaging'
        AND CONVERT(varchar(36),value)='f9d8f52b-11a6-4afc-94f8-930e79d03119')
    OR EXISTS(SELECT 1 FROM sys.extended_properties WHERE class=0 AND name='CounselLink.RuntimeBoundary')
    THROW 56482,'Fresh ERP staging target required.',1;
IF EXISTS(SELECT 1 FROM auth.Account) OR EXISTS(SELECT 1 FROM auth.OpenIddictApplications)
    THROW 56482,'Fresh staging cannot contain preexisting authority state.',1;
BEGIN TRANSACTION;
GO
:r ../9A.1-RuntimeBoundary/ErpRoles.sql
GO
:r ./ErpProcedures.sql
GO
:r ./ErpPermissions.sql
GO
EXEC sys.sp_addextendedproperty @name=N'CounselLink.RuntimeBoundary',@value=N'9A.1B';
COMMIT;
GO
