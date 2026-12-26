namespace CounselLink.API.Authorization;

// Only for the local combined gateway. Resolve current assignments from the same
// effective periods the Director manages. Keep ERP login and eligibility local.
internal static class DirectorAssignments
{
    internal const string AtDay = """
IF DB_NAME()<>'CounselLink_LegacyERP_Recovery' OR @@SERVICENAME<>'SQLEXPRESS'
 OR CONVERT(varchar(30),CONNECTIONPROPERTY('net_transport'))<>'Shared memory'
 OR NOT EXISTS (SELECT 1 FROM sys.extended_properties WHERE class=0 AND name='CounselLink.SmartAspManifestDisposable' AND CONVERT(nvarchar(64),value)='LEGACY-ERP-RECOVERY-20261218')
 OR NOT EXISTS (SELECT 1 FROM CounselLink_DirectorPhase29G.sys.extended_properties WHERE class=0 AND name='CounselLink.DirectorPhase29GDisposable' AND CONVERT(nvarchar(64),value)='DIRECTOR-PHASE29G-HANDSON')
 OR NOT EXISTS (SELECT 1 FROM CounselLink_DirectorPhase29G.clauth.SchemaMigration WHERE VersionKey='021-director-cross-department' AND ScriptSha256=0x9B225BAE4968086DE1427AAC808A712262FA6997F44ED7EE4AFAC4EA5605562E)
 THROW 57120,'Assignment source unavailable',1;
;WITH LiveAssignments AS (
 SELECT s.Id,s.EmployeeId,s.Department,s.Program,s.Grade,s.SchoolYear,s.CanBook,s.IsReplacement,r.LegacyAssignmentId
 FROM CounselLink_DirectorPhase29G.clauth.EffectiveCounselorScope(@Day) s
 JOIN CounselLink_DirectorPhase29G.clauth.ResponsibilityPeriod r ON r.Id=s.Id
 WHERE EXISTS (SELECT 1 FROM clauth.EligibilityPeriod ep
   WHERE ep.EmployeeId=s.EmployeeId AND ep.State='ACTIVE'
     AND ep.EffectiveFrom<=@Day AND (ep.EffectiveTo IS NULL OR ep.EffectiveTo>@Day))
 AND EXISTS (SELECT 1 FROM auth.Account localUser
   JOIN CounselLink_DirectorPhase29G.auth.Account directorUser ON directorUser.AccountId=localUser.AccountId
     AND directorUser.EmployeeId=localUser.EmployeeId
   WHERE localUser.EmployeeId=s.EmployeeId COLLATE Latin1_General_100_BIN2 AND localUser.State='ACTIVE')
)
""" + "\n";
}
