# R4B confirmed transfer verification

Parent `76784aa034c5da7d7c88b583750f2373ce6bf061`. The R4B workflow remains disabled by default. Functional verification used a separate HTTPS loopback host derived from the accepted test harness and a checksum-restored synthetic SQL catalog, `CounselLink_PhaseR4B_Workflow`. Its fixture-only binding and privileged SQL identity are outside the committed serving path. This evidence demonstrates behavior and SQL transaction effects. Positive two-identity runtime security verification is deferred.

## Verification matrix

| Area | Result |
| --- | --- |
| Build | CL-API, ERP authority and the combined API host built with .NET SDK 10.0.403. The full and functional builds recorded the inherited `AD0001` analyzer warning and zero errors. |
| SQL migrations | Verified receipts 008, 009, 010 and 011. Applied 011 on guarded SQL, verified eleven canonical module hashes, rolled back an empty install, reapplied and restored the empty provisioning fixture to 010. A separate populated clone refused rollback and kept the consent and audit evidence. |
| Director, counselor and student authorization | Passed in the functional fixture for anonymous denial, the dedicated Director capability, wrong department, fresh password proof, unrelated student denial, receiving-counselor isolation and Director logout before student acceptance. |
| Workflow and disposition | Passed proposal creation, receiving acceptance and decline, student action ordering and decline, receiving withdrawal, password-confirmed Director withdrawal, revoked initiating grant invalidation, unattended expiry, old-proposal rejection, fresh same-counselor proposal and fresh consent. |
| Reservation and scheduling | Passed source booking retention, one effective proposal per appointment, destination hold in the shared booking validator, blocked counselor availability, refusal of a schedule publication closure and an HTTP 409 from the counselor manual-block route. |
| Atomic commitment and delivery evidence | Passed. Injected durable notification write failure returned 503 and preserved the original owner and hold. The identical valid retry committed the new owner with the same appointment ID, date, interval and Confirmed status. Exact decision replay preserved the result and notification counts were 3, 2 and 3 for creation, counselor acceptance and commitment. |
| Cumulative R1A | 17 targeted checks passed, including completion replay, late fault, live grants and retained historical digests. |
| Cumulative R1B | Four targeted checks passed, including ownership capture rollback, unallocated evidence, competing allocation and ordinary-edit preservation. T03 and T19 remain unresolved. |
| Cumulative R2 and R4A | Nine targeted checks passed. R2 verified four workload reconciliations and independently scoped aggregates. R4A verified separate Requested and Confirmed classification and continued identity restrictions. |
| Restricted SQL ownership-chain probe | A temporary Counseling database-role principal executed both consent stages through the signed bridge in a rollback-only transaction. It retained denials for direct ERP enrollment reads and direct signed-procedure execution. This is SQL permission evidence. |
| Deferred actual-runtime security | Positive two-identity startup, real runtime negative privilege checks, password-plus-WebAuthn through the restricted adapter, actual restricted-role acceptance and unattended worker startup await the manually provisioned Windows identities and the guarded fictional authentication fixture. Receipt 010 SQL role evidence remains separate. |
| Additional functional coverage pending | Near-start deadline and exact-start boundary, resending to a different counselor, multiple successive expiries, cross-writer races with the final command, and all inactive, clinical-linked, and terminal variations were not exhausted in the loopback suite. |

The core functional suite recorded 31 passing assertions and zero failures. The fixture captures all examples with fictional records and no clinical text, tokens or passwords. Institutionally approved consent, reason visibility, audited disclosure, runtime identity, notification operations and worker availability remain activation prerequisites.
