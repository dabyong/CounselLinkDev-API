[CmdletBinding(SupportsShouldProcess, ConfirmImpact='High')]
param([ValidateSet('Provision','Cleanup')][string]$Mode='Provision')

$ErrorActionPreference = 'Stop'
$principal = [Security.Principal.WindowsPrincipal]::new([Security.Principal.WindowsIdentity]::GetCurrent())
if (!$principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    throw 'Use an elevated Windows PowerShell to provision the two disposable local process accounts.'
}
$machine = [Environment]::MachineName
if ($machine -notmatch '^[A-Za-z0-9-]+$') { throw 'Unsupported local computer name.' }
$server = "lpc:$machine\SQLEXPRESS"
$database = 'CounselLink_PhaseR4B_Verify'
$description = 'CounselLink R4B disposable restricted verification account'
$roles = [ordered]@{ cl_r4b_counseling='cl9a_counseling_runtime'; cl_r4b_erp='cl9a_erp_runtime' }
$guard = @'
SET NOCOUNT ON;
SET XACT_ABORT ON;
IF DB_NAME()<>'CounselLink_PhaseR4B_Verify'
 OR ISNULL(CONVERT(sysname,SERVERPROPERTY('InstanceName')),'')<>'SQLEXPRESS'
 OR ISNULL(CONVERT(varchar(32),SERVERPROPERTY('ProductVersion')),'')<>'15.0.2000.5'
 OR CONNECTIONPROPERTY('net_transport')<>'Shared memory'
 OR ISNULL(IS_SRVROLEMEMBER('sysadmin'),0)<>1
 OR NOT EXISTS(SELECT 1 FROM sys.databases WHERE database_id=DB_ID() AND compatibility_level=150
    AND is_trustworthy_on=0 AND is_db_chaining_on=0)
 OR NOT EXISTS(SELECT 1 FROM sys.extended_properties WHERE class=0 AND name='CounselLink.R4BDisposable'
    AND CONVERT(varchar(64),value)='R4B-REV11-20261206')
 OR NOT EXISTS(SELECT 1 FROM sys.extended_properties WHERE class=0 AND name='CounselLink.CombinedSynthetic'
    AND CONVERT(varchar(36),value)='e4475aa9-0ccc-42e4-b319-960cf3ee86fd')
 OR NOT EXISTS(SELECT 1 FROM clauth.SchemaMigration WHERE VersionKey='010-r4b-confirmed-transfer-authority'
    AND ScriptSha256=0xB380865871DD4729088DD035182C09B8BBF3F45871F876FCA48EE267D3E4CAEF)
 THROW 56540,'R4B provisioning target refused.',1;
'@

function Invoke-R4BSql([string]$Body) {
    & sqlcmd -S $server -E -d $database -l 5 -b -Q ($guard + "`n" + $Body)
    if ($LASTEXITCODE -ne 0) { throw 'The guarded R4B SQL operation failed.' }
}

if (!$PSCmdlet.ShouldProcess("$machine and $database", "$Mode the two named R4B process accounts and SQL mappings")) { return }
if ($Mode -eq 'Provision') {
    foreach ($alias in $roles.Keys) {
        if (Get-LocalUser -Name $alias -ErrorAction SilentlyContinue) { throw "Existing account $alias must be reviewed separately." }
    }
    Invoke-R4BSql @"
IF SUSER_ID('$machine\cl_r4b_counseling') IS NOT NULL OR SUSER_ID('$machine\cl_r4b_erp') IS NOT NULL
 OR USER_ID('cl_r4b_counseling') IS NOT NULL OR USER_ID('cl_r4b_erp') IS NOT NULL
 THROW 56540,'Existing runtime principal requires separate review.',1;
"@
    $created = [Collections.Generic.List[string]]::new()
    try {
        foreach ($alias in $roles.Keys) {
            $password = Read-Host "Set a distinct strong local password for $alias" -AsSecureString
            try { New-LocalUser -Name $alias -Password $password -Description $description | Out-Null }
            finally { $password.Dispose() }
            $created.Add($alias)
        }
        $batch = @('BEGIN TRANSACTION;')
        foreach ($alias in $roles.Keys) {
            $login = "$machine\$alias"
            $role = $roles[$alias]
            $batch += "CREATE LOGIN [$login] FROM WINDOWS WITH DEFAULT_DATABASE=[$database];"
            $batch += "CREATE USER [$alias] FOR LOGIN [$login];"
            $batch += "ALTER ROLE [$role] ADD MEMBER [$alias];"
        }
        Invoke-R4BSql (($batch + 'COMMIT TRANSACTION;') -join "`n")
    }
    catch {
        foreach ($alias in $created) { Remove-LocalUser -Name $alias }
        throw
    }
    Write-Output 'Two local Windows accounts and their individual restricted SQL runtime mappings were created.'
    return
}

foreach ($alias in $roles.Keys) {
    $account = Get-LocalUser -Name $alias -ErrorAction SilentlyContinue
    if (!$account -or $account.Description -ne $description) { throw "Account $alias does not match the disposable provisioning marker." }
}
$batch = @('BEGIN TRANSACTION;')
foreach ($alias in $roles.Keys) {
    $login = "$machine\$alias"
    $role = $roles[$alias]
    $batch += @"
IF EXISTS(SELECT 1 FROM sys.dm_exec_sessions WHERE is_user_process=1 AND original_login_name='$login')
 OR NOT EXISTS(SELECT 1 FROM sys.database_principals u JOIN sys.database_role_members m ON m.member_principal_id=u.principal_id
    WHERE u.name='$alias' AND u.sid=SUSER_SID('$login') AND m.role_principal_id=DATABASE_PRINCIPAL_ID('$role'))
 THROW 56540,'Stop both processes and verify the original runtime mappings before cleanup.',1;
DROP USER [$alias];
DROP LOGIN [$login];
"@
}
Invoke-R4BSql (($batch + 'COMMIT TRANSACTION;') -join "`n")
foreach ($alias in $roles.Keys) { Remove-LocalUser -Name $alias }
Write-Output 'The two disposable process accounts and SQL mappings were removed. The database and receipts were retained.'
