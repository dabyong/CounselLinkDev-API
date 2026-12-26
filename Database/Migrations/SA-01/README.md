# SA-01 · Fictional Superadmin authorization foundation

Scope is limited to the two marked copies from the SA-00 review. Owner approval A1–A9 covers local pilot testing only. The original integrated ERP, gateway, service configuration, academic and guidance rules, Dev, production and remote repositories remain outside this package.

## Contract and authority

[SuperadminFoundation.cs](../../../implementation/CL-ERP-API/Auth/SuperadminFoundation.cs) is an internal ERP authority adapter. It is not registered and there are no HTTP endpoints. Its local connection selection requires the restricted profile flags, a separate opt-in and a shared-memory integrated binding for one of the two pilot names. The SQL installation has its own off switch. Before any later host integration independently verify local identity, database ID, service binding and markers. Do not enable a general host using this test adapter.

[foundation.sql](foundation.sql) reuses auth.Account, auth.Session and employee directory evidence. Academic-year PermissionGrant and DirectorScope are deliberately excluded from technical authority. A missing department or technical appointment gives no technical rights. The signed procedure reads only selected identity, employee, designation and responsibility columns. The non-login schema owner owns the new tables. Only the ERP service user has direct execute on the new procedure. [permissions.sql](permissions.sql) removes the signing certificate private key. Existing grants and prior migration receipts are unchanged.

| Storage | Purpose |
|---|---|
| Installation | Separate local package fingerprint, enable flag and install time. No new numbered entry in the shared 001–021 ledger. |
| AccessState | Per-account technical hold, recovery eligibility and increasing authorization revision. |
| Appointment | Effective and revocation dates for technical duties. Administrative grants begin at commit. Operations can end a term, never rewrite the prior identity. This is not a Director appointment table. |
| PrivilegedSession | Binding to an existing subject and session generation, revision, MFA time and deadline. |
| Intent | Immutable request ID, actor, target, revisions, action and enumerated reason. The ID points to fixed fields rather than a mutable browser payload. |
| Attestation | Fresh, request-, session- and purpose-specific one-use evidence. Only the isolated harness simulates issuance. No runtime table-write access. |
| Decision | One independent decision for a request, including reviewer revision and proof reference. |
| Event and Receipt | Redacted outcome and linked success receipt in the same transaction. A trigger rejects edits or deletion of the event history. |

An administrator can prepare a grant, end of term, hold, release or session-revision change. The requesting actor cannot target themselves. Official approval is required for grant, end and privileged release. Two distinct custodians can apply emergency containment. They cannot grant themselves authority. Only the same currently authorized requester can recover a receipt. A successful replay returns the existing result and records the read. Resubmitting a proposal under an existing ID returns a conflict. The server accepts no alternative payload at confirmation.

A transaction-owned application lock serializes these low-volume changes. The final check counts another eligible, recovery-ready administrator with both an open-ended term and open-ended service. A temporary replacement cannot satisfy that test. The pilot has no public term scheduler. Any later offboarding or scheduling service must also enforce continuity before independent directory or employment changes. Emergency containment is distinct from ordinary suspension. Real custody verification and restoring access after a loss belong to SA-02.

**Boundary for follow-on work.** A revision change invalidates old privileged sessions inside this foundation. SA-04 must propagate revocation to the existing gateway and protected application paths. Existing ERP sessions outside the new contract are not terminated by this package. SA-05 owns actual Director handover and schoolwide uniqueness. SA-06 owns the independent event viewer and review workflow. The pilot uses IT, EXEC, AUDIT and RECOVERY fictional office codes and the existing UNPROVISIONED synthetic mapping. The five-minute intent/proof window and one-hour synthetic test sessions are verification parameters only. Institutional authentication settings have not been approved.

## Verification and recovery

Use the original local layout under LocalVerification/SA-01/API and sibling SA-00 manifest. [build.py](build.py) checks the 52 local ERP authority inputs against the reconciled manifest, copies them to a temporary folder, adds the new contract and builds with the existing package cache. No dependency installation or manifest change is needed. The candidate worktree carries the delta over the earlier API base. A bare checkout of the base cannot reproduce the accepted integration.

- [pilot.py](pilot.py) accepts Mutation or Concurrency and an explicit mode. It checks the exact local SQL instance, shared memory, marker, DB name and ID, pinned ledger, prior auth and clauth definitions, certificate signatures and role members. The package digest covers the two normalized SQL bodies separated by a zero byte. Deployment runs in one transaction. An installation cannot replace an existing schema. Never apply individual SQL files manually.
- On a fresh authorized, matched copy, dry rehearses the install and fictional setup with rollback. install creates the disabled package. verify compares the digest, definitions, signature and exact signer and service grants. For a new restore, reconcile new IDs explicitly before use. Never weaken or bypass these guards.
- [checks.py](checks.py) is a one-time integration test on a freshly installed copy. It seeds 13 synthetic identities from [fixture.sql](fixture.sql), simulates attestations, impersonates the appropriate restricted database users, compares data and disables the package at exit. It does not create real login credentials. The resume mode is restricted to the recorded pre-command refusal. Neither used copy can be seeded again. If a run is interrupted, contain the isolated copy, confirm the feature is disabled and preserve all evidence.
- [rollback.sql](rollback.sql) is called by the guarded installer. rehearse-rollback reverses the DDL inside a transaction and then undoes that rehearsal. rollback-unused is reserved for a verified empty, disabled installation. A used or altered installation must stay intact. Stop and retain evidence on refusal, then plan a reviewed forward correction.
- [evidence.py](evidence.py) checks used installations, runtime denials, the append-only trigger, refusal code 58013 and receipt joins. It emits only administrative IDs, timestamps and counts to the local review area.

The SQL tests use database user contexts, not an end-to-end browser or live Windows service login. The C# adapter received a clean build. SA-02 must supply authenticated session binding and independently verifiable confirmation issuance before a real sign-in can invoke it. Keep both switches off until then.
