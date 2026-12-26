# Phase R4A Director appointment lists

Both routes are GET and use the verified Director session. They require `Phase73A:OperationsEnabled=true` and the opt-in `PhaseR4A:AppointmentListsEnabled=true`. With R4A disabled, the Requested route retains its original response and a Student ID search returns 404. The Confirmed route is unavailable. The current ERP authority profile continues to admit its configured pilot year only.

| Route | Required live scope grant |
| --- | --- |
| `/api/director/v1/work-items` | `director_work_review` |
| `/api/director/v1/confirmed-work-items` | `director_confirmed_work_read` |

The same-origin guidance adapter uses `/guidance/api/counseling` before either route and requires its existing live browser session. Use the `studentId` query parameter only when `canReadStudentId` is true for the selected year and department. That value is recalculated on every request. A grant for another list or another scope cannot carry over.

```ts
type R4ADepartment = 'SHAS' | 'SACE' | 'SECAP' | 'SABH' | 'BES';

interface R4AAppointmentQuery {
  year: number;
  department: R4ADepartment;
  studentId?: string;
  after?: number;
  limit?: number;
}

interface R4AAppointmentRow {
  appointmentId: number;
  employeeId: string | null;
  date: string;
  start: string;
  end: string;
  allocated: boolean;
  version: string;
}

interface R4ARestrictedPage {
  canReadStudentId: false;
  items: R4AAppointmentRow[];
  next: number | null;
}

interface R4AIdentityPage {
  canReadStudentId: true;
  items: Array<R4AAppointmentRow & { studentId: string }>;
  next: number | null;
}

type R4AAppointmentPage = R4ARestrictedPage | R4AIdentityPage;
```

- `year` and `department` select the academic year start and one concrete scope. `All` is invalid for both routes.
- `studentId` is optional and must be exactly seven uppercase ASCII letters or digits. Send the full identifier as a string, including leading zeros. Omit it for an unfiltered request. The server checks the applicable list grant and `director_student_id_read` before evaluating an identity filter. Only authorized responses include `studentId`. Missing records and hidden matches return the same empty page.
- `after` is an exclusive nonnegative appointment ID cursor, default `0`, with an Int32 maximum. `limit` is an integer from `1` to `100`, default `25`. Results ascend by appointment ID. A full page returns its final appointment ID in `next`, even when a following request is empty. A shorter page returns `next: null`. Start again without a cursor after changing the route, year, department or search value.
- `date` is an offset-free ISO local datetime representing midnight on the Philippine service date. `start` and `end` are .NET time strings such as `09:00:00`. `version` is a 64-character uppercase hexadecimal token. `employeeId` is explicitly `null` when an eligible Requested intake is unallocated. A Confirmed booking has a recorded owner. Both success routes remain read-only. The Requested `version` and command preconditions are unchanged.
- An empty success has `items: []`, `next: null` and the same `canReadStudentId` discriminator. Protected responses use `Cache-Control: no-store`. Avoid retaining identity-enabled payloads after a scope or session change.

## Errors

| HTTP | Direct counseling API response |
| --- | --- |
| 400 | Empty body for invalid route query bounds or unsupported department. After both grants and authority checks, an invalid, empty or repeated Student ID has `{"code":"invalid_student_id"}`. |
| 401 | `{"code":"invalid_token"}` when the counseling session cannot be admitted. |
| 403 | `{"code":"operation_forbidden"}` when a needed scoped grant is absent, expired or revoked. A signed-in non-Director may get an empty 403 at Director admission. |
| 404 | Empty body when the authority cannot verify the requested Director scope or a required feature is disabled. An authorized personal search for a missing or hidden row returns an empty **200** page. |
| 503 | `{"code":"authorization_unavailable"}` when an underlying authorization or SQL dependency fails. The existing shared Director scope lock can return `{"code":"schedule_temporarily_busy"}` when access cannot be completed within the lock deadline. |

The guidance adapter retains its existing error envelope. It returns `request_refused` for forwarded validation, authorization and upstream dependency errors. A malformed query rejected by the adapter allowlist returns an empty 404. Session rejection and local dependency errors retain the existing adapter behavior.

## Fictional response examples

- Requested with identity [JSON](requested-identity-enabled.json)
- Requested with restricted identity [JSON](requested-identity-restricted.json)
- Confirmed with identity [JSON](confirmed-identity-enabled.json)
- Confirmed with restricted identity [JSON](confirmed-identity-restricted.json)
- Direct API authorization error [JSON](authorization-error.json)
- Direct API Student ID validation error [JSON](validation-error.json)

## Classification

Requested rows retain the existing type-1, Requested and Pending-attendance classification. Confirmed rows require type 1, status 2, attendance 1, a valid service interval, verified enrollment-scope evidence, and a consistent participant and recorded owner. A pending legacy schedule or effective V2 proposal excludes the current booking. A resolved reschedule may qualify with the same checks. A Confirmed row conveys booking status. It carries no assertion of student consent and confers no mutation authority.
