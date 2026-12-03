# CounselLink single-database migration

The owner approved one physical SQL Server database for the existing hosting plan. The local synthetic package targets `CounselLinkDev` on SQL Server 2019 at compatibility 150. The future hosted destination is `db_ad0f7f_counsellinkdev` on `sql5080.site4now.net`. Hosted restoration and startup require separate approval and provider verification.

## Consolidation mapping

| Source | Combined mapping |
| --- | --- |
| Counseling `dbo` and `clauth` | Names, `dbo` ownership, column IDs, definitions, permissions and rows retained by native restore. The reconstructed column IDs for the two named V2 proposal columns remain those in the finalized staging catalog. |
| ERP `academic`, `auth`, `directory`, `identity` and `ops` | Qualified object names and column collations match the source, including the binary columns. The loginless `cl_erp_schema_owner` owns these five schemas and forms a separate ownership chain. The fixture digest uses static, qualified references to the 26 ERP fixture tables through the existing ownership chain. The procedure runs as caller and returns the accepted row count and digest. The mapped catalog pins the revised definition and all 26 named dependencies. |
| Database default | Counseling's `SQL_Latin1_General_CP1_CI_AS` remains the database default. ERP column collations inherited from `Latin1_General_100_CI_AS` are explicit in the replay. |
| Migration ledgers | `ops.SchemaMigration` and `clauth.SchemaMigration` retain the accepted versions, hashes and timestamps. |
| Duplicate role names | Counseling retains `cl9a_security_operator` and `cl9a_migration`. ERP uses `cl9a_erp_security_operator` and `cl9a_erp_migration`. One unmapped `cl9a_maintenance` role owns the database-wide backup grants. |
| Serving roles | `cl9a_erp_runtime` and `cl9a_counseling_runtime` retain independent object grants. The ERP startup guard reads module dependencies through entity-scoped metadata and checks named check-constraint and filtered-index dependencies through their catalog entries. The package verifier compares the full dependency catalog for both sides. |
| Runtime boundary | The package carries both staging markers, the accepted boundary marker and a new combined marker. The routines retain their qualified object references. The ERP catalog guard filters its own schemas and the Director operator accesses both logical domains through explicitly granted operator memberships. |

## Local execution

Use the guarded packager from `LocalVerification/SingleDatabase` in the CounselLink workspace. It requires the accepted checkpoint, the two finalized staging databases, their original backups and Windows-integrated Shared Memory access on the approved offline instance. `preflight` verifies inputs. `create` admits an unused local `CounselLinkDev`. `resume` requires the pristine, data-matched counseling restore after an interrupted build. `verify` repeats read-only checks. `package` writes a new checksum backup and restores it into the separately guarded `CounselLinkDev_ConsolidationRestore`. The companion verifier runs transactional SQL workflow probes on that restore. Source databases and backups are retained for recovery. A failed validation holds the candidate for review.

Prior migration scripts in this checkpoint remain historical inputs with their original guards. The consolidation builds a fresh physical database from the finalized staging state. Discarding any candidate after it has received writes requires a separately reviewed data-preserving recovery decision.

## Runtime and hosted review

Both API guards admit only the combined catalog on the accepted serviced loopback SQL instance, with separate, restricted process accounts. Configure the counseling API's `ConnectionStrings__DefaultConnection` with `Server=lpc:.\CLSTAGING;Database=CounselLinkDev;Integrated Security=True;ConnectRetryCount=0;Enlist=True;TrustServerCertificate=False`. The ERP authority and ERP data readers use their existing integrated connection policy with the combined catalog. The SQL Server Express offline packaging profile does not qualify for API startup.

Before any hosted restore, review provider support for a checksum backup and two independent least-privilege SQL runtime identities in the existing destination. Hosted admission also requires a reviewed encrypted SQL connection profile with certificate validation, version and owner checks, exact permissions after principal mapping, the approved servicing and HTTP deployment profile, protected credential and fingerprint-key recovery, and positive and negative hosted smoke checks under separate authorization. Keep procedure elevation, database-wide backup rights and operator credentials out of serving identities.
