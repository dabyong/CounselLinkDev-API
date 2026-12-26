# R4B authority foundation

Migration `010-r4b-confirmed-transfer-authority` adds the proposal snapshot table and an internal, signed procedure to evaluate exact persisted proposal authority. It is guarded to the local fictional R4B verification catalog. It provides no new serving-role `EXECUTE` grant, callable API route, appointment writer, reservation hold or reconciliation worker. The proposal state names in the table are groundwork for the approved workflow. No feature can be activated by applying this migration alone.

## Privileges and transaction contract

The operation accepts a proposal UUID and returns only `Valid`, `Invalid` or `Unavailable`. It derives both identities and all dimensions from the locked proposal and appointment evidence. It requires a serializable transaction with the existing effective scope lock, the exact appointment lock and both exact counselor/day locks. The caller must roll back on `Unavailable` or a SQL failure. `Valid` establishes authority only. The later finalization command must still enforce both consent decisions, the booking version, the deadline at commit, schedule and reservation conditions, conflict checks, and atomic notification and audit writes.

Certificate signing grants an otherwise non-login principal 34 named column reads on ten existing ERP tables. This grant surface is visible in `Sign.sql`. The migration removes the signer's default `CONNECT` permission and removes the certificate's private key after signing. The only dynamic SQL creates the certificate and signs the fixed module because those two SQL statements require a literal private-key password. The password is generated locally by SQL Server for that install. The module runs as caller and serving identities retain their existing ownership boundaries. A later workflow module may call it through the Counseling ownership chain while exposing a role- and proposal-bound business operation.

## Apply and rollback

Use SQLCMD in this directory on the guarded, Windows-authenticated disposable clone. `Apply.sql` verifies both prerequisite receipts and applies the new objects transactionally. `Verify.sql` checks receipt 010, the canonical SQL module, its signature with no private key, and the certificate's scoped permissions. `Rollback.sql` checks the applied objects and receipt and refuses rollback if the proposal table has any data. Its approved recovery for a used store is a forward fix that preserves proposal and consent evidence. No data seeding or runtime grant issuance happens in the migration.

`PackageHash` in `Variables.sql` is SHA-256 over the LF-normalized files `Guard.sql`, `Proposal.sql`, `Authority.sql`, `Sign.sql`, `VerifyObjects.sql`, `Apply.sql` and `Rollback.sql` in that order. Each file's bytes are preceded by its ASCII filename and a NUL byte. `AuthorityHash` is SQL Server's SHA-256 of the LF-normalized module text from `OBJECT_DEFINITION`. The certificate thumbprint is installation-specific.
