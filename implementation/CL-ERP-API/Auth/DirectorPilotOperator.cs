using Dapper;
using CounselLink.Erp.Data;
using CounselLink.Erp.Hosting;
using Microsoft.Data.SqlClient;

namespace CounselLink.Erp.Auth;

internal static class DirectorPilotOperator
{
    private static readonly string[] Caps=["portal_director","director_roster","director_assignments",
        "director_eligibility_write","director_assignment_write","director_coverage_read","director_coverage_write",
        "director_intake_allocate","director_appointment_transfer","director_work_review","director_workload_read",
        "director_aggregate","director_audit_read","director_case_transfer","director_schedule_read","director_schedule_write"];
    private static readonly string[] Departments=["SHAS","SACE","SECAP","SABH","BES"];
    private static readonly string[] OperationalCaps=["portal_director","director_coverage_read","director_intake_allocate",
        "director_appointment_transfer","director_work_review","director_workload_read","director_aggregate","director_audit_read"];

    internal static async Task Run(string operation,AuthorityData data,IConfiguration configuration,SyntheticFixture fixture)
    {
        if (!Console.IsInputRedirected) throw new InvalidOperationException("Local operator input required.");
        var capability=await Console.In.ReadLineAsync();
        var department=await Console.In.ReadLineAsync();
        var alias="EMP0307";
        var clinical=false;
        if (capability?.Split('/') is [var subject,var named] && department=="SECAP" &&
            (subject=="EMP0306" && named is "clinical_handoff_authorize" or "clinical_read" or "clinical_followup" or "clinical_completion" or "history_read" ||
             subject=="EMP0304" && named is "clinical_handoff_accept" or "clinical_read" or "clinical_followup"))
        {
            alias=subject;
            capability=named;
            clinical=true;
        }
        if (capability is null || department is null ||
            !clinical && capability is not ("ALL" or "OPERATIONS") && !Caps.Contains(capability,StringComparer.Ordinal) ||
            department!="ALL" && !Departments.Contains(department,StringComparer.Ordinal) ||
            capability=="OPERATIONS" && (operation!="director-pilot-issue" || department!="ALL") ||
            operation!="director-pilot-issue" && (capability=="ALL" ^ department=="ALL"))
            throw new InvalidOperationException("Pilot grant selectors refused.");
        var asOf=fixture.AsOf.ToDateTime(TimeOnly.MinValue);
        var year=fixture.PilotYear;
        Account actor;
        await using (var erp=await data.Begin())
        {
            actor=await data.GetAccount(alias) ?? throw new InvalidOperationException("Pilot subject missing.");
            if (actor.EmployeeId!=alias || actor.State!="ACTIVE" || await data.One<int>("""
                SELECT COUNT(*) FROM directory.EmployeeServicePeriod s JOIN directory.Office o ON o.OfficeId=s.OfficeId
                WHERE s.EmployeeId=@alias AND o.OfficeCode='GUIDANCE' AND o.IsActive=1 AND s.EmploymentStatus='ACTIVE'
                  AND s.EffectiveFrom<=@asOf AND (s.EffectiveTo IS NULL OR s.EffectiveTo>@asOf);
                """,new { alias,asOf })!=1)
                throw new InvalidOperationException("Pilot subject or office refused.");
            await erp.CommitAsync();
        }

        var hosted=HostedStage.Enabled(configuration);
        await using var cl=new SqlConnection(hosted
            ? HostedStage.Connection(configuration,enlist:false) : AuthorityData.Connection);
        await cl.OpenAsync();
        if (hosted) await HostedStage.VerifySql(cl, configuration);
        await using var tx=await cl.BeginTransactionAsync();
        await cl.ExecuteAsync("""
            SET XACT_ABORT ON; SET NOCOUNT ON; SET ANSI_NULLS ON; SET ANSI_PADDING ON; SET ANSI_WARNINGS ON;
            SET ARITHABORT ON; SET CONCAT_NULL_YIELDS_NULL ON; SET QUOTED_IDENTIFIER ON; SET NUMERIC_ROUNDABORT OFF;
            IF (@hosted=0 AND (DB_NAME()<>'CounselLinkDev'
              OR NOT EXISTS(SELECT 1 FROM sys.extended_properties WHERE class=0 AND name='CounselLink.CombinedSynthetic' AND CONVERT(varchar(36),value)='e4475aa9-0ccc-42e4-b319-960cf3ee86fd')
              OR ISNULL(IS_MEMBER('cl9a_security_operator'),0)<>1
              OR ISNULL(IS_MEMBER('cl9a_erp_security_operator'),0)<>1
              OR ISNULL(IS_MEMBER('cl9a_counseling_runtime'),0)<>0
              OR ISNULL(IS_MEMBER('cl9a_erp_runtime'),0)<>0
              OR ISNULL(IS_MEMBER('db_owner'),0)<>0 OR ISNULL(IS_SRVROLEMEMBER('sysadmin'),0)<>0
              OR CONVERT(varchar(32),SERVERPROPERTY('ProductVersion'))<>'15.0.4510.2'
              OR CONVERT(int,SERVERPROPERTY('EngineEdition'))<>4 OR CONVERT(sysname,SERVERPROPERTY('InstanceName'))<>'CLSTAGING'
              OR CONVERT(nvarchar(40),CONNECTIONPROPERTY('net_transport'))<>'Shared memory'
              OR CONVERT(nvarchar(40),CONNECTIONPROPERTY('auth_scheme')) NOT IN ('NTLM','KERBEROS','NEGOTIATE')
              ))
              OR NOT EXISTS(SELECT 1 FROM sys.extended_properties WHERE class=0
                  AND name='CounselLink.SyntheticStaging'
                  AND CONVERT(varchar(36),value)='058bc56c-9362-4bb0-8881-80063647dc7a')
              OR NOT EXISTS(SELECT 1 FROM sys.databases WHERE database_id=DB_ID() AND compatibility_level=150
                  AND collation_name='SQL_Latin1_General_CP1_CI_AS')
              OR NOT EXISTS(SELECT 1 FROM clauth.SchemaMigration WHERE VersionKey='003-director-management')
                THROW 56421,'Pilot grant database guard refused.',1;
            DECLARE @status int;
            EXEC @status=sys.sp_getapplock @Resource='CounselLink.Director.EffectiveScope',
                @LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=8000;
            IF @status<0 THROW 56421,'Pilot grant lock unavailable.',1;
            """,new { hosted },transaction:tx,commandTimeout:12);
        foreach (var cap in capability switch { "ALL"=>Caps,"OPERATIONS"=>OperationalCaps,_=>[capability] })
        foreach (var dept in department=="ALL" ? Departments : [department])
            await cl.ExecuteAsync("""
                DECLARE @now datetime2(3)=SYSUTCDATETIME();
                IF @operation='director-pilot-issue'
                BEGIN
                    UPDATE g SET RevokedUtc=@now FROM clauth.PermissionGrant g
                    JOIN clauth.DirectorGrantExpiry e ON e.GrantId=g.GrantId
                    WHERE AccountId=@AccountId AND Capability=@cap AND SchoolYearStart=@year AND DepartmentCode=@dept
                      AND RevokedUtc IS NULL AND e.ExpiresUtc<=@now;
                    IF NOT EXISTS(SELECT 1 FROM clauth.PermissionGrant WHERE AccountId=@AccountId AND Capability=@cap
                                  AND SchoolYearStart=@year AND DepartmentCode=@dept AND RevokedUtc IS NULL)
                    BEGIN
                        INSERT clauth.PermissionGrant(AccountId,Capability,SchoolYearStart,DepartmentCode,GrantedUtc)
                            VALUES(@AccountId,@cap,@year,@dept,@now);
                        INSERT clauth.DirectorGrantExpiry VALUES(CONVERT(bigint,SCOPE_IDENTITY()),DATEADD(hour,12,@now));
                    END;
                END
                ELSE IF @operation='director-pilot-revoke'
                    UPDATE g SET RevokedUtc=@now FROM clauth.PermissionGrant g
                    JOIN clauth.DirectorGrantExpiry e ON e.GrantId=g.GrantId
                    WHERE AccountId=@AccountId AND Capability=@cap AND SchoolYearStart=@year AND DepartmentCode=@dept AND RevokedUtc IS NULL;
                ELSE
                    UPDATE e SET ExpiresUtc=@now FROM clauth.PermissionGrant g
                    JOIN clauth.DirectorGrantExpiry e ON e.GrantId=g.GrantId
                    WHERE AccountId=@AccountId AND Capability=@cap AND SchoolYearStart=@year AND DepartmentCode=@dept AND RevokedUtc IS NULL;

                INSERT clauth.SecurityAudit(OccurredUtc,CorrelationID,AccountID,SessionID,Operation,Decision)
                    VALUES(@now,NEWID(),@AccountId,NULL,@operation+':'+@cap+':'+@dept,'operator');
                """,new { actor.AccountId,operation,cap,dept,year },tx,commandTimeout:10);
        await tx.CommitAsync();
    }
}
