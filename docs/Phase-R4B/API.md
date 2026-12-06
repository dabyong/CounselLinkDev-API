# R4B confirmed transfer API

R4B is opt-in. The serving path requires the `R4BRestricted` profile, receipts 008–011, `Phase72B:ManagementEnabled=true`, `Phase73A:OperationsEnabled=true`, `PhaseR4A:AppointmentListsEnabled=true`, and `PhaseR4B:ConfirmedTransfersEnabled=true`. Use the existing protected Director and portal sessions. Portal clients prefix counseling routes with `/guidance/api/counseling`. R4B uses the existing same-origin and CSRF requirements. The real-data activation and successful two-identity verification gates remain separate.

## Director

Every operation requires `director_confirmed_work_read` and `director_confirmed_appointment_transfer` for the selected year and concrete department. This capability never authorizes student identity disclosure. Source and destination identifiers are seven-character counselor employee IDs.

| Method and path | Query or body | Success |
| --- | --- | --- |
| `GET /api/director/v1/confirmed-transfer-destinations` | Required integer `appointmentId`, integer `year` and string `department` | `{ appointmentId, version, items }`. `version` is the current appointment's 64-hex R4A version. Each item is `{ employeeId, displayName }`. |
| `GET /api/director/v1/confirmed-transfers` | Required integer `appointmentId`, integer `year` and string `department` | `{ items: TransferProposal[] }`, at most 100 recent rows for the appointment. |
| `POST /api/director/v1/previews` | Use one of the operation-specific payloads below. | Existing preview receipt with `previewId`, `requestId`, `operation`, `employeeId`, `department`, `year`, `destination`. Employee ID and destination may be null for withdrawal. |
| `POST /guidance/auth/step-up/options` | `{ previewId, password }` for these operations. Use the existing mutation CSRF header. | Existing passkey options. The live ERP session verifies the password before offering command-bound WebAuthn options. |
| `POST /guidance/auth/step-up/verify` | Existing `{ ceremonyId, credentialJson }` passkey flow. | Existing one-use step-up proof. |
| `POST /api/director/v1/commands/{previewId}` | Empty body, through the existing assessed command path. | `{ requestId, affectedId }`, where `affectedId` is the appointment ID. Reload `/confirmed-transfers` for the resulting proposal. A command replay reuses the identical request, a fresh preview and a fresh proof. |

The functional loopback fixture uses the existing combined password proof at `POST /api/Auth/ConfirmDirector` with `{ previewId, password }`. It is separate from the restricted same-origin WebAuthn workflow above.

```ts
type ConcreteDepartment = 'SHAS' | 'SACE' | 'SECAP' | 'SABH' | 'BES';
type TransferProposalReason = 'COUNSELOR_UNAVAILABLE' | 'WORKLOAD_BALANCING' |
  'STAFF_REASSIGNMENT' | 'COUNSELOR_DEPARTURE' | 'COVERAGE_CHANGE' | 'ADMINISTRATIVE_CORRECTION';
type TransferWithdrawalReason = 'ADMINISTRATIVE_WITHDRAWAL' | 'PROPOSAL_CORRECTION';

interface CreateTransferPreview {
  operation: 'propose_confirmed_transfer';
  requestId: string;                 // New UUID
  id: number;                        // Appointment ID
  year: number;
  department: ConcreteDepartment;
  employeeId: string;                // Current counselor
  destination: string;               // Reviewed eligible counselor
  from: string;                      // Exact service date, YYYY-MM-DD
  expectedVersion: string;           // Appointment version, 64 hex
  reason: TransferProposalReason;
}

interface WithdrawTransferPreview {
  operation: 'withdraw_confirmed_transfer';
  requestId: string;                 // New UUID
  id: number;
  year: number;
  department: ConcreteDepartment;
  employeeId: null;
  transferProposalId: string;
  expectedVersion: string;           // Proposal version, 16 hex
  reason: TransferWithdrawalReason;
}
```

## Counselor and student

| Method and path | Query or body | Success |
| --- | --- | --- |
| `GET /api/confirmed-transfers/v1/proposals` | No required parameters. | `{ items: TransferProposal[] }`, newest 100 associated proposals. |
| `GET /api/confirmed-transfers/v1/proposals/{id}` | Proposal UUID in the path. | `TransferProposal`. A different recipient cannot view it. |
| `POST /api/confirmed-transfers/v1/proposals/{id}/decisions` | `{ requestId, expectedVersion, decision }`. UUID, 16-hex proposal version, and the applicable decision. | `TransferDecisionResult`. Identical replays receive the original decision result. |
| `GET /api/confirmed-transfers/v1/notifications` | Optional nonnegative `after` notice ID. | `{ items: TransferNotice[], next: number \| null }`, at most 100 notices ascending. A full page returns the last notice ID as `next`. |

The receiving counselor can `accept` or `decline` during `AwaitingCounselor`, then `withdraw` during `AwaitingStudent`. The original counselor can view the proposal and notices. The authenticated student on the appointment can `accept` or `decline` during `AwaitingStudent`. Requests carry no client-supplied student or counselor identity. A decision that encounters established expiry or invalidation can return 200 with the corresponding terminal state. The frontend should check `state` before reporting a transfer as complete.

```ts
type TransferState = 'AwaitingCounselor' | 'AwaitingStudent' | 'Committed' |
  'Declined' | 'Expired' | 'Withdrawn' | 'Invalidated';

interface TransferProposal {
  proposalId: string;
  appointmentId: number;
  currentOwner: string;
  destination: string;
  currentCounselorName: string;
  destinationCounselorName: string;
  appointmentDate: string;
  startTime: string;
  endTime: string;
  createdUtc: string;
  expiresUtc: string;
  state: TransferState;
  version: string;
  reasonCode?: string;
  lastReasonCode?: string;
  needsBookingReview?: boolean;
}

interface TransferDecisionResult {
  proposalId: string;
  state: TransferState;
  version: string;
  occurredUtc: string;
}

interface TransferNotice {
  noticeId: number;
  proposalId: string;
  appointmentId: number;
  event: TransferState;
  appointmentDate: string;
  startTime: string;
  endTime: string;
  proposedCounselor: string;
  proposedCounselorName: string;
  occurredUtc: string;
}
```

`appointmentDate` is an ISO local midnight datetime and `startTime` and `endTime` are Philippine local time strings. `*Utc` values are UTC and SQL datetime serialization currently omits the offset suffix. Optional reason and review fields are omitted from all participant payloads. The Director review flag includes invalidated proposals whose original booking remains in place. Notification rows are durable in-app records. They do not record delivery or acknowledgment. Use generic administrative wording per `event` and expose no clinical content. Refresh proposals after notifications to obtain the current actionable state.

## Errors and expiry

| Status | Direct API examples |
| --- | --- |
| 400 | `invalid_transfer_request` or an empty validation response. |
| 401 | `invalid_token` for an unauthenticated or revoked session. |
| 403 | `operation_forbidden` for missing scoped authority, `step_up_required` for a Director command without fresh assurance. |
| 404 | `resource_not_found` or an empty response for an unrelated proposal or disabled route. |
| 409 | `appointment_ineligible`, `transfer_pending`, `schedule_conflict`, `transfer_version_conflict`, or `transfer_not_actionable`. |
| 503 | `authorization_unavailable` for unavailable authority, SQL dependency failure or rolled-back notification persistence. |

The guidance adapter preserves the existing safe forwarded error envelope. The proposal expires at the earlier of successful creation plus 24 hours and the original appointment start. Expired holds are ineffective immediately on the SQL clock. A bounded worker persists terminal states and notices. A later Director request may create a fresh uniquely identified proposal, including to the same counselor, if the appointment is still eligible and has not started. Prior consent never carries forward.

```mermaid
flowchart TD
    C[AwaitingCounselor: source booking and destination hold] -->|Receiving counselor accepts| S[AwaitingStudent: both reservations retained]
    S -->|Student accepts and SQL revalidates| B[Committed: same booking moves to destination]
    C -->|Counselor declines| D[Declined: release destination hold]
    S -->|Student declines| D
    C -->|Director withdraws| W[Withdrawn: release destination hold]
    S -->|Director or receiving counselor withdraws| W
    C -->|Deadline or invalidation| E[Expired or Invalidated: release destination hold]
    S -->|Deadline or invalidation| E
```

The `examples` directory contains individual fictional responses captured from the guarded loopback suite, including the Director destination and pending views, the receiving counselor pending and decline views, student actionable, committed, declined, expired and invalidated states, notices and a restricted decision error.
