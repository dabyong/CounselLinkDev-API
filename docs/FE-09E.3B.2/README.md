# FE-09E.3B.2 — API

Parent: `1bea67adcd38e30143b3ee3d4cb4727b104e5eab`.

Adds GET /api/director/v1/appointment-list-years?view=requested|confirmed only when existing operations and R4A flags are enabled in combined catalog. Uses distinct existing read grants, their expiry and live DirectorFacts checks for each department/year under the existing shared scope lock; any failed authority check refuses the entire result. Returns calendar-shaped scope with empty periods; never returns student identity or appointment data. The legacy list endpoints still check authority independently. Adapter mapping is protected-only. No schema or activation change. Verify that list-only Director grants are admitted by upstream role/session gates and exercise actual restricted SQL permissions and API in the guarded environment. Existing pilot actor restriction retained. No positive authenticated tests performed.

Remaining: full clinical assessments, monitoring, follow-up detail/reschedule-request UI, scoped student lookup/info for counselors, legacy history reconciliation, Director eligibility/coverage, complete dashboard/export parity, and scope-preserving session revalidation. The protected shells are not full replacements. No feature activation, SQL migration, dependency upgrades or live deployment. Preserve existing acceptance gates and inherited test failures.
