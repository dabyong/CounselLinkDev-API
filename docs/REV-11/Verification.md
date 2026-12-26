# REV-11 implementation candidate — verification boundaries

Reconciled candidate parent: `6b31e88d534c0e164943a2a022c60112340219bb` (Codex). Independent reviewed candidate: `8c96a70adac0e6d73b85a731a1cec62a84eafc4c`. Both descend directly from `9a0ab2d58129c868a4a7e99c21e1e9d4ca6ebd39`. All three uploaded bundles expose the expected branch heads. ERP `ad301b5c2065e30f29f5655b347376eb436b9712` and Student `f795cbdeb5bdbff03572a5c60ab3d52a67195de6` are preserved for the next frontend patch. No frontend edits.

## Reconciliation decisions

- Select the stored-preview-bound SQL command, live Director session/audience checks, receipt/audit persistence within that command, proof-before-final-authority ordering, explicit legacy evidence digests, full 010/011 definition checks, and rollback guards from the independently reviewed candidate.
- Retain Codex's independent default-off REV-11 flag with explicit rejection of the old consent flag, booked student account snapshot and inbox binding, strict query validation and no-store headers, distinct current and service-date destination employment checks, exact original AppointmentTime consistency, full destination conflict validation with no appointment exclusion.
- Keep the runtime's existing fixed guarded database name, plus an explicit REV-11 disposable marker. No expansion of accepted catalogs. This intentionally excludes the alternate Codex `CounselLink_Rev11_Verify` name from the new migration because it is not the existing runtime binding.
- Preserve the unchanged old 010/011 files and receipts. Both conflicting 012 source packages are superseded only as *unapplied development candidates*. If either 012 has been applied, do not replace its receipt or module definitions. Inspect ledger first; use independent pre-012 restore or reviewed forward strategy.
- Use the same flat committed history and participant v2 shape documented in API.md. Retain exact seconds. The signed authority module remains fictional-pilot scoped, not generalized for institutional deployment.

## Executed here

- 29 static assertions (see `check_source.py`), including 010/011 hashes, 012 package and runtime pins, 15 canonical module fingerprints, exact schedule restoration, legacy evidence guards, role/flag/preview binding, session and grant validation, account-bound notices, and strict query checks.
- Git whitespace check with existing CRLF convention.
- No pinned .NET SDK, SQL Server engine, or authenticated browser runtime available here. No compilation, SQL execution, certificate installation, concurrency, migration application, or live transfer verified.

## Mandatory outstanding acceptance matrix

| Gate | Required result | Status |
|---|---|---|
| Pinned .NET 10.0.403 builds | Counseling API, ERP Authority, combined hosted build; existing dependency locks unchanged | Not run |
| Guarded migration 012 | Inspect legacy rows; no awaiting rows; apply, actual module/signature/44-column grant verification, legacy digests unchanged | Not run |
| Migration reversibility | Empty clone rollback and reapply; refusal after preview or committed evidence; no old receipt edits | Not run |
| Restricted SQL roles | Effective direct entry permissions for Counseling only; no direct signed bridge, ERP table or new data writes; archived consent entry points denied | Not run |
| Direct command | Director only, same ID/Confirmed/Pending attendance/exact interval, one owner event and immutable receipt | Not run |
| Source counselor exceptions | Active, reassigned, deactivated, departed; verify source lineage, no account or grant change; missing evidence denied | Not run |
| Protected authority | Live session and both grants, current/service-date target eligibility, live student facts, exact preview and proof; failure closed | Not run |
| No hold | Preview creates no booking, proposal, owner event or notice; competing destination booking is refused at final confirmation | Not run |
| Timing | Immediately before, at and after start; lock delays crossing start and grant/session deadlines | Not run |
| Concurrency | Competing Director commands, ordinary booking/V2, manual block, publication, attendance, completion and authority writes; lock order/deadlock retry | Not run |
| Fault rollback | Independently fail notice, audit and receipt writes; no partial owner change or evidence | Not run |
| Idempotency | Lost committed response, fresh identical preview/proof, original receipt; changed command same key rejected | Not run |
| Notices | Exactly three, recipient isolation, cursor boundaries, restart durability, no private reason/student or clinical disclosure | Not run |
| Cumulative | R1A, R1B including T03/T19, R2/R4A, ordinary V2, booking, clinical retry/handoff, report/export and dashboard | Not run |
| Protected browser session | FE-09E.3 shells, bootstrap, allowlist, CSRF, WebAuthn, all actor flows; no dual-session workaround | Design/implementation pending |
| Positive two-identity runtime | Existing deferred security gate; do not provision Windows accounts under this phase | Deferred |

The revised SQL authority check additionally requires a current issuer session and issued Counseling audience grant. The functional fixture must demonstrate those facts using the approved runtime or a separately reviewed guarded test harness; do not weaken or bypass them merely to reuse consent-era tests. The existing fictional EMP0307 and UNPROVISIONED restrictions are deliberately retained. The archived workflow's previous test results are not evidence for this new direct implementation.

Run migration tests only on independent guarded disposable restores, with old serving processes stopped, and review the actual predecessor fingerprint and inventory first. REV-11 remains default-off; no live database, hosted setting, account, deployment or grant was changed. Keep frontend recovery, FE-09E.3 and institutional clearance as separate release gates. Full cumulative acceptance remains on hold.
