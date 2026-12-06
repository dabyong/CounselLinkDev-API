# Local R4B two-identity profile

The opt-in `R4BRestricted` environment serves the existing Counseling and ERP applications as two separate HTTPS loopback processes against one disposable SQL Server catalog. It is a runtime foundation. Receipt 010 remains a guarded SQL-only authority foundation and no confirmed-transfer API or worker is available.

## Provision the disposable catalog and process accounts

1. Use the guarded checkout and the accepted R4B verification clone `CounselLink_PhaseR4B_Verify` on the workstation's `SQLEXPRESS` instance, SQL Server build `15.0.2000.5`, compatibility level 150. The clone must carry the combined synthetic marker, the `9A.1B` boundary marker and the `R4B-REV11-20261206` disposable marker. Verify receipts 008, 009 and 010. Use the copy-only restore and receipt verification procedure in the earlier authority evidence when recreating the clone.
2. From an elevated Windows PowerShell whose integrated SQL identity can provision the disposable fixture, run `Provision-RestrictedRuntime.ps1 -Mode Provision`. Enter distinct passwords using the secure prompts. The script creates the two non-administrative Windows users `cl_r4b_counseling` and `cl_r4b_erp`. It maps each login to its matching user in the disposable database and adds only the corresponding existing runtime role. It refuses existing names and targets outside the guarded profile. The installer has no role in serving.
3. Build `CL-API` and `implementation/CL-ERP-API` with SDK 10.0.403. Use the accepted, isolated 10.0.15 .NET and ASP.NET Core distribution. Pin both frameworks to 10.0.15 in the launch copy of each runtime config and set `DOTNET_ROOT_X64` to that distribution and `DOTNET_ROLL_FORWARD=Disable`.
4. Keep local TLS, authority signing and encryption certificates, data-protection keys, workload secrets and setting files outside source and restrict their Windows ACLs to the accounts that need them. Give the Counseling account only the public issuer signing certificate and TLS pin from the ERP authority. Use distinct loopback HTTPS ports and disable forwarded-header middleware. The advanced standalone ERP authority requires fictional OpenIddict client registrations and usable test credentials for the HTTP authentication phase. The verified clone has zero registered clients. The existing fixture operator uses the CLSTAGING guard. It still needs a separate disposable-profile provisioning entry point before authentication tests. The runtime provisioner creates Windows/SQL identities only.

## Start each process under its own Windows account

Set `DOTNET_ENVIRONMENT=R4BRestricted`, `ASPNETCORE_ENVIRONMENT=R4BRestricted` and `R4BRestricted__Enabled=true` in the environment of each process. Leave `PhaseR4B:Enabled` off and omit the shared hosted profile settings.

| Process and Windows account | Required connection setting | Other startup settings |
| --- | --- | --- |
| `CounselLink.API.dll` as `cl_r4b_counseling` | `ConnectionStrings__R4BCounseling` | Existing `Phase5D` serving settings, including `Enabled=true`, loopback HTTPS endpoint and issuer, certificates, pin and workload secrets. |
| `CounselLink.ERP.API.dll` as `cl_r4b_erp` | `ConnectionStrings__R4BErp` | Existing `Authority` serving settings, including `Enabled=true`, loopback HTTPS issuer, TLS, signing, encryption and key directory settings. |

Each required connection value uses `Server=lpc:<local-computer>\SQLEXPRESS;Database=CounselLink_PhaseR4B_Verify;Integrated Security=true`. Supply no SQL username or password. Launch in a local shell running as the named account. Alternatively use Windows `Start-Process -Credential` with `Get-Credential` and `-LoadUserProfile`; supply its environment through a protected, account-specific local launcher. Use the existing localhost trust requirements and protect launch configuration and credentials from logs. Each process compares `ORIGINAL_LOGIN()`, `SUSER_SNAME()` and its mapped database user with the intended account before starting HTTP.

## Verify and clean up

After both listeners start, verify each SQL session belongs to its intended Windows login, the expected role is present, the opposite role is absent, and forbidden reads fail under actual connections. Exercise HTTP with separate fictional actors and preserve redacted outputs. The new profile fails closed before startup if its own binding is missing or if an application is launched under an administrative or wrong-role identity. SQL impersonation can supplement regression testing of grants but does not establish this runtime boundary.

Stop both runtime processes and check that the disposable SQL sessions are closed. From the elevated provisioning shell, run `Provision-RestrictedRuntime.ps1 -Mode Cleanup`. It validates the account descriptions, SQL mappings, roles and catalog before removing the two named principals. The catalog and migration receipts are retained. Remove only separately created protected local launch artifacts via their owner's recovery or retention procedure.

The existing `Synthetic` CLSTAGING path and the combined SmartASP profile retain their original configuration and guards. This disposable profile requires institutional review before any real-data use.
