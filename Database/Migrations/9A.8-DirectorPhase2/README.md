# 013 · Director Phase 2 disposable verification

This forward-only package is bound to the approved consolidated receipt 012
`4AE642266FA46D1A2949CD55887D5E7082372F7818E1932EE9CCAA74C8C28531`
and the separately restored `CounselLink_DirectorPhase2_Verify` catalog at
SQL Server 2019 compatibility 150. Run `Apply.sql` and then `Verify.sql` in
SQLCMD mode on the marked local clone. The hash uses LF-normalized script bytes
preceded by ASCII filename and NUL in this order:
`Preflight.sql`, `Personnel.sql`, `Reporting.sql`, `ActiveCases.sql`,
`Apply.sql`, `VerifyState.sql`, `Verify.sql`.

The migration leaves historical ownership and shared booking, attendance,
clinical, and transfer object definitions intact. The Director report filters
by stamped ownership and preserves unknown ownership within separately verified
scope. Appointment figures and chart series use the appointment service day.
Documented, follow-up, and monitoring figures count sessions by their recorded
session day. Follow-up wins when both assessment flags are set. No report rows
contain student identifiers or raw reasons.

If application rollout fails, disable access to the revised Director routes
and preserve the catalog. Restore an independently verified receipt-012 clone
only for disposable testing. Never remove a recorded assignment snapshot,
eligibility transition, receipt, or audit row to force a downgrade. A used
database requires a reviewed forward repair.
