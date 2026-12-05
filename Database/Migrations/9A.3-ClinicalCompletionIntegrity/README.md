# 9A.3 Clinical completion integrity

This migration changes `clauth.CompleteClinicalAppointmentForEffectiveScope` in the marked R1A disposable SQL Server 2019 catalog. It records `008-r1a-clinical-completion-integrity` in the counseling migration ledger. The receipt stores the canonical SHA-256 of the reviewed procedure definition.

Run the scripts in this directory with SQLCMD mode enabled and an authorized account connected to the marked disposable database. Use `Apply.sql`, then `Verify.sql` with `ExpectedState=Applied`. For the isolated rollback rehearsal, use `Rollback.sql`, then `Verify.sql` with `ExpectedState=Baseline`. Reapply before normal loopback operation. Run each script in its own connection.

The scripts require the exact predecessor or successor fingerprint, expected receipt, approved fixture markers, shared memory and compatibility level 150. They take the effective-scope lock, alter the existing procedure and change its receipt in the same transaction. Applying or reversing the migration leaves existing clinical rows and receipts intact.

The old API expects seven migration receipts and the R1A API expects eight. Drain the API before a coordinated release. Production use requires separately approved target preparation and catalog parity. The disposable rollback restores the unsafe predecessor and is a verification step only.
