$ErrorActionPreference='Stop'
Set-Location $PSScriptRoot
$target='CounselLink_DirectorPhase29G'
function Invoke-LocalScope([ValidateSet('Rollback','Commit')][string]$Mode){
 $cn=[Data.SqlClient.SqlConnection]::new("Server=.\SQLEXPRESS;Database=$target;Integrated Security=true")
 $cn.Open()
 try {
 $q=$cn.CreateCommand()
 $q.CommandTimeout=90
 $q.CommandText="SELECT IIF(DB_NAME()='$target' AND @@SERVICENAME='SQLEXPRESS' AND SERVERPROPERTY('MachineName')='$env:COMPUTERNAME',1,0)"
 if($q.ExecuteScalar() -ne 1){throw 'Wrong server'}
 $q.CommandText="SELECT COUNT(*) FROM sys.extended_properties WHERE class=0 AND name='CounselLink.DirectorPhase29GDisposable' AND CONVERT(varchar(64),value)='DIRECTOR-PHASE29G-HANDSON'"
 if($q.ExecuteScalar() -ne 1){throw 'Disposable marker missing'}
 if($Mode -eq 'Commit'){
 $q.CommandText="SELECT CAST(SERVERPROPERTY('InstanceDefaultBackupPath') AS nvarchar(500))"
 $path=Join-Path $q.ExecuteScalar() ("CL-before-017-"+[guid]::NewGuid().ToString('N')+'.bak')
 $q.CommandText="BACKUP DATABASE [$target] TO DISK=@path WITH COPY_ONLY,CHECKSUM; RESTORE VERIFYONLY FROM DISK=@path WITH CHECKSUM;"
 [void]$q.Parameters.AddWithValue('@path',$path)
 [void]$q.ExecuteNonQuery()
 $path | Set-Content backup-location.txt
 $q.Parameters.Clear()
 }
 $script=[IO.File]::ReadAllText("$PSScriptRoot\Apply.sql")
 $digest=[Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes($script.Substring(0,$script.LastIndexOf('INSERT clauth.SchemaMigration')))))
 if($digest -ne 'DB2B599D26282E2CD313184681EF3E570D9AB7D81CB373572D6353B6CA611735' -or !$script.EndsWith("0x$digest,SYSUTCDATETIME());`n")){throw 'package mismatch'}
 foreach($batch in ($script -split '(?m)^GO\r?$')){
 $q.CommandText=$batch
 [void]$q.ExecuteNonQuery()
 }
 if($Mode -eq 'Rollback'){ $q.CommandText=Get-Content negative.sql -Raw; [void]$q.ExecuteNonQuery() }
 $q.CommandText="IF @@TRANCOUNT<>1 THROW 56710,'transaction',1; DECLARE @id uniqueidentifier=(SELECT AccountId FROM clauth.DirectorDesignation); EXECUTE AS USER='cl_r4b_counseling'; SELECT COUNT(*) FROM clauth.DirectorScope(@id); REVERT;"
 if($q.ExecuteScalar() -ne 45){throw 'restricted user scope mismatch'}
 $q.CommandText=if($Mode -eq 'Commit'){'COMMIT'}else{'ROLLBACK'}
 [void]$q.ExecuteNonQuery()
 "PASS $Mode $digest, service, non-Director and runtime checks"
 } finally {$cn.Dispose()}
}


