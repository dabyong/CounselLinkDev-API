# Phase R4A implementation and verification

Parent API revision `c7cb43841414ccdd7da5e9e56b7f5f8ec899f357`.

REV-09 adds optional exact Student ID search to the Requested queue and the new Confirmed list. Each read checks the live list capability and conditionally checks a second live identity capability within the same account, academic year and concrete department. The approved identity projection includes only the Student ID. The scope, consistency, classification and identity predicates precede the SQL page limit. A `varchar(7)` parameter and exact binary comparison preserve leading zeros and case. The `canReadStudentId` response field lets callers update the column and search control on each page.

REV-10 adds the separate `/api/director/v1/confirmed-work-items` route. It uses the existing recorded appointment evidence and latest ownership event, filters to Student Initiated, Confirmed and Pending attendance, requires a valid interval and a recorded owner, and excludes unaccepted legacy replacements and effective V2 replacement proposals. Effective V2 evaluation reuses the accepted `dbo.fnCL_ActiveV2Reservations` definition and Philippine SQL clock. A closed negotiation can leave an eligible confirmed booking. The listing carries no student consent assertion. [API contract](R4A-API-Contract.md) · [Permission matrix](R4A-Permission-Matrix.md)

The authoritative ERP capability validation recognizes the two new read names. SQL already stores scoped named capabilities and their expiry. There is no DDL, migration or receipt 010. The package contains no grants for existing accounts. Roll back activation by disabling `PhaseR4A:AppointmentListsEnabled`, which restores the baseline Requested response and removes the Confirmed route.

For any later approved deployment, deploy compatible counseling and ERP authority code together with the flag disabled. Verify receipts 008 and 009 and the environment-specific authority profile before enabling the flag. Issue only individually authorized year-and-department grants after institutional clearance. Every enabled read depends on the matching authority implementation recognizing its capability name.

## Build results

The .NET SDK `10.0.403` built CL-API, the ERP authority project and the combined API host together. The full candidate and loopback builds completed with zero errors and emitted the inherited ASP.NET route analyzer warning `AD0001`. The ERP forwarding allowlist passed nine offline checks with the candidate source. The fixture exercises the ERP Director facts implementation through the combined host. The same-origin portal login and proxy transport are outside this combined fixture. [Verification matrix](R4A-Verification-Matrix.md)

## Verified migration inventory

| Receipt | Retained evidence |
| --- | --- |
| 008 · R1A clinical completion integrity | `APPLIED`. Verified clinical completion definition SHA-256 `6C64297522F41F564CABEDAD37A0B1AC781E77F2671B4E13FCA0AF95E438D30D`. |
| 009 · R1B historical department ownership | `APPLIED`. Verified package SHA-256 `5F3D5FC08F48753D02E0C065827D7AE54F8E130D372FE90092E179CFC951DFB5`, five named module hashes and trusted ownership constraints. |

## Isolation and institutional clearance

The disposable `CounselLink_PhaseR4A_Verify` and `CounselLink_PhaseR4A_Retest` databases were restored using copy-only backup and checksum verification from the guarded synthetic R1B fixture. The catalog guard checks SQL Server Express 2019 `15.0.2000.5`, compatibility level 150, Windows-authenticated local shared memory, fixture provenance and the R4A marker. API tests use an HTTPS loopback host derived from the accepted R2 harness. The approved hosted configuration remains off by default. Obtain Guidance Office, IT and data-governance clearance and approval of logging and grant procedures before using real student identifiers or individual Confirmed rows. No hosted account, institutional deployment or remote publication was part of R4A.
