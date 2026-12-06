# Phase R2 Director dashboard API

R2 starts from API commit 3963583831c7dcee52b4e9f09bf12332d3d3e481 and implements REV-01, REV-02, REV-03, REV-04 and REV-08 under BR-04 through BR-07. The three read routes run on the combined SQL Server catalog when the Director operations module is enabled. They use the same Director identity admission as the existing routes and require the corresponding live department grants. The existing single-department workload, aggregate, and management contracts retain their existing behavior.

## Requests

All three routes require a live Authorization Bearer token for the Counseling API. The actor must be the verified pilot Director with active Guidance employment. Each grant must match the account, capability and requested school-year start key, have taken effect, be unrevoked and have a live expiry. A year or department appears only if it also exists in the configured academic catalog. The server resolves the grant set on every request. Responses use Cache-Control no-store.

| Request | Parameters | Required grant |
|---|---|---|
| GET /api/director/v1/academic-years | Optional view. Use workload (default) or aggregate. | director_workload_read or director_aggregate according to view |
| GET /api/director/v1/dashboard | Required year (integer school-year start key), department (All or exact department code), optional asOfDate (YYYY-MM-DD). | director_workload_read |
| GET /api/director/v1/reports/aggregate-scope | Required year and department, as above. | director_aggregate |

All is a case-sensitive read selector that applies the union of the independently granted departments for the route and year. A concrete department narrows that set to one. Scope.departments returns the actual applied set. AuthorizedDepartments returns every eligible choice for that request's capability and year. The selector carries no administrative write authority.

Roster eligibility uses the applicable ERP authority day. For a current year the default is that day. For an ended year the default is the configured last civil day. An explicit date must fall within the selected year and be on or before the authority day. The dashboard reports current operational records in the selected academic year's half-open appointment-date window. RosterAsOfDate selects the effective roster only. The API provides no historical reconstruction of past status, reschedule, monitoring or follow-up state. AsOf records the read time at +08:00.

## Dashboard response

Example request GET /api/director/v1/dashboard?year=2026&department=All

~~~json
{
  "academicYear": 2026,
  "academicYearLabel": "SY 2026–2027",
  "scope": {"type":"all","departments":["SACE","SHAS"]},
  "authorizedDepartments": ["SACE","SHAS"],
  "asOf": "2026-12-06T14:30:00+08:00",
  "rosterAsOfDate": "2026-12-06",
  "activeCounselorCount": 1,
  "appointments": {"requested":2,"confirmed":1,"unresolvedRescheduled":1,"totalActive":4},
  "unallocatedAppointments": 1,
  "unallocatedAppointmentCounts": {"requested":1,"confirmed":0,"unresolvedRescheduled":0,"totalActive":1},
  "activeMonitoringCases": 1,
  "pendingFollowUps": 1,
  "outsideActiveRoster": {
    "appointments": {"requested":0,"confirmed":0,"unresolvedRescheduled":0,"totalActive":0},
    "activeMonitoringCases": 0,
    "pendingFollowUps": 1
  },
  "counselors": [
    {
      "employeeId": "EMP0304",
      "displayName": "Fictional Counselor",
      "departments": ["SACE","SHAS"],
      "appointments": {"requested":1,"confirmed":1,"unresolvedRescheduled":1,"totalActive":3},
      "activeMonitoringCases": 1,
      "pendingFollowUps": 0
    }
  ]
}
~~~

Arrays may be empty and counts are nonnegative JSON integers. All values are non-null except the monitoring and follow-up counts, which are null at every level when clinical responsibility support is disabled. Zero means the projection was available and counted no qualifying work. Scope.type is all or department.

- Roster rows use effective counselor eligibility and assignments or replacement coverage, the counselor register, and a unique active Guidance employment period. One row is returned per employee ID with the authorized department codes in the applied scope. Zero work still yields a row.
- Each appointment is counted once by AppointmentID using its verified enrollment-scope evidence, matching booking identity and dimensions, and consistent recorded ownership. Historical counseling department is independent of this authorization and workload attribution. Records lacking defensible scope evidence are omitted. Pending-attendance Requested and Confirmed are independent buckets. A pending-attendance Rescheduled row qualifies if an unaccepted legacy schedule or currently active V2 reservation remains. Terminal, draft, cancelled, attended, and No-Show states are excluded. A Confirmed appointment holding a V2 reservation counts once as Confirmed.
- Counts retain authorized work held by an employee outside the selected effective roster in outsideActiveRoster. This category discloses no employee identity. Each appointment bucket equals the sum of counselor rows, unallocatedAppointmentCounts, and outsideActiveRoster. UnallocatedAppointments is the total within the unallocated bucket and is already included in totalActive.
- Monitoring counts distinct completed and attended case roots with an explicit monitoring flag. The dashboard attributes a case to its current verified responsibility or the matching session author for original responsibility. Pending follow-ups are counted independently by FollowUpID under the matching original case and assessment. Ownership comes from managed follow-up responsibility or the session owner for unmanaged records. Neither workload count discloses clinical content, demographics, notes, student IDs, or case identifiers. Director workload permission supplies only the aggregate projection.

## Academic calendar response

Example request GET /api/director/v1/academic-years?view=workload

~~~json
{
  "view": "workload",
  "years": [{
    "academicYear": 2026,
    "academicYearLabel": "SY 2026–2027",
    "startDate": "2026-08-01",
    "endDateExclusive": "2027-08-01",
    "authorizedDepartments": ["SACE","SHAS"],
    "periods": [
      {"programLevel":"COLLEGE","periodKind":"SEM1","startDate":"2026-08-01","endDateExclusive":"2027-01-01"},
      {"programLevel":"COLLEGE","periodKind":"SEM2","startDate":"2027-01-01","endDateExclusive":"2027-06-01"},
      {"programLevel":"COLLEGE","periodKind":"SUMMER","startDate":"2027-06-01","endDateExclusive":"2027-08-01"},
      {"programLevel":"ELEM","periodKind":"ANNUAL","startDate":"2026-08-01","endDateExclusive":"2027-08-01"}
    ]
  }]
}
~~~

The example abbreviates the periods array. Actual values come from academic.SchoolYear and academic.AcademicPeriod. Years are ordered by descending year and periods preserve their program-level distinction. Dates are civil dates with inclusive starts and exclusive ends. Period arrays can be empty if a configured year has no periods. Use academicYear for requests and academicYearLabel for display.

## Aggregate response

Example request GET /api/director/v1/reports/aggregate-scope?year=2026&department=SACE

~~~json
{
  "academicYear": 2026,
  "academicYearLabel": "SY 2026–2027",
  "scope": {"type":"department","departments":["SACE"]},
  "authorizedDepartments": ["SACE"],
  "asOf": "2026-12-06T14:30:00+08:00",
  "appointments": {"requested":2,"confirmed":1,"unresolvedRescheduled":0,"totalActive":3},
  "unallocatedAppointments": 1
}
~~~

This route returns office-safe appointment totals by the same rules as the dashboard. All fields are non-null. It uses its own capability and contains no roster or clinical workload.

## Errors

| HTTP | Meaning |
|---|---|
| 400 | Missing or malformed required query values may produce the framework's empty bad-request response. Valid binding with an unsupported view or malformed selector yields invalid_input. A roster date outside the configured, elapsed date range yields as_of_out_of_range. |
| 401 | Missing, expired or revoked API authentication yields invalid_token. |
| 403 | Ineligible Director or absent, expired, revoked, mismatched, or unusable grant. A selected year or department outside the resolved set returns 403 without exposing whether it exists. The application's denial may be a bare 403 or operation_forbidden. |
| 404 | Route is unavailable when Director operations are disabled or on a split-catalog host. |
| 503 | The authority or SQL dependency could not provide a usable result. The response carries authorization_unavailable. |

Application errors with a body use {"code":"…"}. Clients should handle status-only transport or framework errors. No partial counts are returned on dependency failure.

## Database inventory

R2 introduces no SQL migration, receipt, grant type, table, or writer. The combined host already uses the ERP and Counseling schemas in the same catalog. R2 uses a short serializable read transaction with the Director scope lock for a consistent projection across the approved scopes. Existing receipts 008 and 009 continue to gate the accepted build. A split-catalog deployment would need an authorized cross-host calendar and roster data contract before exposing these routes there.
