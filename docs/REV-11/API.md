# REV-11 direct confirmed transfer — candidate contract

Supersedes the consent-era serving contracts in `docs/Phase-R4B/API.md`; those files and their old evidence remain archival. This is a source-level implementation candidate, not an executed or accepted contract. Activation still requires the existing R4BRestricted profile, receipts 008–012 and three existing Director flags plus the new `PhaseRev11:DirectorTransfersEnabled` flag. The consent-era `PhaseR4B:ConfirmedTransfersEnabled=true` is explicitly refused at startup. Leave the new transfer flag off until approved guarded verification. The fictional pilot Director remains EMP0307; institutional role generalization is outside this patch.

All Director transfer operations require `director_confirmed_work_read` and `director_confirmed_appointment_transfer` for the concrete year and department. The original owner need not have current active employment, eligibility or account status; verified booking ownership and scope still apply. The destination needs current and service-date eligibility, unchanged interval availability and an active account. Existing live student enrollment and account predicates are retained; no consent or participant login is necessary for the transfer.

## Director operations

| Method and upstream path | Input | Success |
|---|---|---|
| GET `/api/director/v1/confirmed-transfer-destinations` | `appointmentId`, `year`, `department` | `{appointmentId, version, items:[{employeeId,displayName}]}`. Advisory; no hold. |
| POST `/api/director/v1/previews` | Exact `execute_confirmed_transfer` payload below | Existing preview fields `{previewId,requestId,operation,employeeId,department,year,destination}`. No booking or hold mutation. |
| POST `/guidance/auth/step-up/options` and `/verify` | `{previewId,password}` then `{ceremonyId,credentialJson}` with existing CSRF and WebAuthn ceremony | Existing command-bound proof. |
| POST `/api/director/v1/commands/{previewId}` | Empty body, CSRF-protected through the adapter | Immutable committed receipt below. |
| GET `/api/director/v1/confirmed-transfers` | `appointmentId`, `year`, `department` | `{items: DirectTransferHistory[]}` bounded at 100, newest first. |

Browser business requests use `/guidance/api/counseling` before the upstream path. No arbitrary actor IDs, consent endpoints or password-only fallback. The operation uses the same protected preview/command subsystem as other Director operations. The final command consumes the live ERP proof before the signed, locked authority check; proof consumption is not rolled back if the business transaction fails. Re-preview the *identical* request and use fresh proof when recovering an uncertain result. Same actor and canonical request returns the original receipt after authorization; mutated command under the same key conflicts. SQL uses authoritative PH time, both counselor/day locks and the exact appointment lock, checks current authority and the future-start boundary, then changes only operational owner. Event, notices, receipt and audit persist in the same transaction. The transfer has no pending workflow. A later reassignment is a fresh authorized command, not a consent withdrawal.

```ts
type TransferReason = 'COUNSELOR_UNAVAILABLE' | 'WORKLOAD_BALANCING' | 'STAFF_REASSIGNMENT' |
  'COUNSELOR_DEPARTURE' | 'COVERAGE_CHANGE' | 'ADMINISTRATIVE_CORRECTION';
interface ExecuteConfirmedTransferPreview {
  operation: 'execute_confirmed_transfer'; requestId: string; id: number;
  year: number; department: 'SHAS' | 'SACE' | 'SECAP' | 'SABH' | 'BES';
  employeeId: string; destination: string; from: string; // reviewed YYYY-MM-DD
  expectedVersion: string; // exact 64-hex R4A version, canonicalized to uppercase
  reason: TransferReason;
}
interface DirectTransferReceipt {
  requestId: string; affectedId: number; transferId: string; outcome: 'Committed';
  previousOwner: string; newOwner: string; appointmentDate: string;
  startTime: string; endTime: string; appointmentStatus: 'Confirmed';
  version: string; occurredUtc: string;
}
interface DirectTransferHistory {
  transferId: string; appointmentId: number; requestId: string;
  previousOwner: string; newOwner: string; previousCounselorName: string; newCounselorName: string;
  appointmentDate: string; startTime: string; endTime: string;
  outcome: 'Committed'; appointmentStatus: 'Confirmed'; version: string; reasonCode: TransferReason; occurredUtc: string;
}
```

Appointment date is a local civil date serialized as midnight `YYYY-MM-DDT00:00:00`; start/end include exact seconds `HH:mm:ss`. UTC occurrence timestamps have `Z`. Names and reason stay within Director history. The participant inbox only carries the new counselor name/ID (wire fields `proposedCounselor` and `proposedCounselorName` retained for the reviewed v2 shape) and appointment schedule, not source employment status, student identity, clinical data or administrative reason.

## Student and Counselor: read-only notices

`GET /api/confirmed-transfers/v2/notifications?after=0` (optional nonnegative cursor). Actor/audience/recipient come exclusively from verified server identity. At most 100 events, ascending notice IDs; a full page returns last ID as `next`, otherwise null. This is a fresh v2 cursor namespace. Old v1 proposal/read/decision/notice routes are no longer in the serving allowlist or endpoint map. No read receipts, consent, withdrawals, resend, or expiry worker.

```ts
interface DirectTransferNotice {
  noticeId: number; transferId: string; appointmentId: number; event: 'Committed';
  appointmentDate: string; startTime: string; endTime: string;
  proposedCounselor: string; proposedCounselorName: string; occurredUtc: string;
}
interface DirectTransferNoticePage { items: DirectTransferNotice[]; next: number | null; }
```

Refresh authoritative appointments after a notice; an old notice is historical evidence, not a current owner assertion. Never enable a former counselor account or permissions to deliver its durable notice. The UI must not expose acceptance/decline actions for these transfers, while ordinary V2 rescheduling and follow-up decisions remain separate.

Errors: malformed input 400; invalid session 401; missing scope/proof 403 or existing nondisclosing 404; stale/ineligible/version/schedule conflict 409; authority/transaction dependency failure 503. The browser adapter retains its safe error envelope. A timeout or uncertain outcome is not a failed or completed transfer until exact receipt recovery/current read confirms it.

## FE-09E.3 follow-on

Use the previously reviewed secure same-origin Guidance session plan, replacing all consent-era proposal-state language with direct Director availability and committed read-only participant notices. No browser authentication architecture or frontend repository was modified here. The three missing Director reads (academic-years, dashboard, reports/aggregate-scope), exact Guidance route inventory, shell routing and session lifecycle remain for the separate integration phase. Do not widen the allowlist broadly or use dual-session/password-only fallback.
