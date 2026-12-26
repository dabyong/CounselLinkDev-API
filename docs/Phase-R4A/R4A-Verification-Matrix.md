# Phase R4A verification matrix

| Check group | Final result | Verified behavior |
| --- | --- | --- |
| Exact Student ID and confidentiality | Passed | Case-sensitive seven-character validation, leading zeros, pre-page exact matching, malformed and repeated values, identical empty pages for missing and hidden associations, and no identifiers on restricted pages. |
| Appointment classification | Passed | Ordinary confirmation and resolved legacy and V2 bookings qualify. A confirmed original with an effective V2 replacement or unresolved legacy schedule is excluded. Old V2 acceptance does not supersede an active replacement. Requested, completed, attended, No-Show, cancelled, draft, types 2–4, and rows with missing or inconsistent evidence or owner are excluded. |
| Keyset pagination | Passed | Both lists use the existing exclusive ascending cursor without duplicates. A full page may be followed by an empty page. |
| Authority and separation | Passed | Anonymous, dashboard-only, aggregate-only, identity-only, work-review-only and Confirmed-only boundary cases. Wrong-year, cross-department, expired and revoked grants. Read permission cannot perform transfer or open clinical detail. Requested transfer capability still refuses a Confirmed booking. |
| Dependency failure | Passed | A second SQL session held the guarded shared-scope dependency unavailable. The API returned a safe 503 and no appointment data. |
| ERP portal routing | 9 passed | Verified exact query forwarding, leading zeros, rejection of repeated values and wildcards, no mutation forwarding for both lists, and unchanged audit query limits. The combined host exercised ERP Director facts. Browser cookie and proxy transport were outside the test fixture. |
| Requested commands and R1B inheritance | 4 integrity checks and 4 transfer checks passed | Captured booking fault rollback, unallocated state, concurrent first allocation with one winner, ordinary edit protection, stale-version denial, reserved destination denial, unchanged state after refusal, and live Requested transfer with original evidence intact. |
| Live confirmation and V2 regression | 3 passed | Existing ordinary confirmation enters the list, active V2 hides the original while it remains booked, and accepted replacement appears with historical ownership intact. |
| R1A cumulative regression | 17 passed | Scheduled and actual timing, early completion, walk-ins, No-Show, replay, concurrency, late failure rollback, grant withdrawal and protected historical digests. |
| R2 cumulative regression | 16 passed | Independent calendar and aggregate scopes, concrete and All reconciliation, roster and outside-roster reconciliation, care workload totals, and expiry and revocation. |
| Catalog and build | Passed | Protected catalog definitions and receipts 008 and 009 verified. API, ERP authority and loopback host built. Inherited route analyzer warning `AD0001` occurred with zero build errors. |
| R1B T03 | Blocked | Establishing authority for differing historical counseling and enrollment departments remains open. |
| R1B T19 | Blocked | The accepted bounded-eligibility deactivation scenario remains open. |
| Real-data activation | Blocked | Requires institutional disclosure, operational access and logging clearance. |

The final appointment-list suite recorded 32 passes and zero failures. Early fixture setup attempts were corrected to use the existing account binding and cancellation safeguards. The dependency retest established the lock with a second SQL session before sending the HTTP request. The test cases used Windows-authenticated local shared memory and HTTPS loopback with fictional records.
