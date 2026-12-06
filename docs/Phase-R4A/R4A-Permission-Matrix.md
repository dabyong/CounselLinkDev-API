# Phase R4A Director read permissions

Every allowed cell requires server-side Director admission and independent live grants tied to the account, academic year and concrete department. Eligibility facts are checked through the existing ERP authority boundary. Grants outside their effective period or revoked grants confer no access.

| Grants in selected scope | Requested metadata | Requested identity and exact search | Confirmed metadata | Confirmed identity and exact search |
| --- | --- | --- | --- | --- |
| `director_work_review` | Yes | No | No | No |
| `director_confirmed_work_read` | No | No | Yes | No |
| `director_student_id_read` | No | No | No | No |
| `director_work_review` + `director_student_id_read` | Yes | Yes | No | No |
| `director_confirmed_work_read` + `director_student_id_read` | No | No | Yes | Yes |
| Both list grants | Yes | No | Yes | No |
| Both list grants + `director_student_id_read` | Yes | Yes | Yes | Yes |
| Dashboard workload and aggregate grants alone | No | No | No | No |

The identity grant permits one student attribute, the institutional Student ID. No role or grant is automatically expanded. These reads supply no permissions for clinical records, appointment allocation, transfer, reassignment, cancellation or consent. Requested allocation and transfer retain their independent grants, reviewed version and scheduling checks.

The fictional verification grants apply only to the guarded disposable database. Production activation requires Guidance Office, IT and data-governance clearance covering intended recipients, the permitted disclosure, grant issuance and revocation, and controls on request-query logging. Keep R4A disabled until those approvals are in place. Configure any future proxy, transport and access logging to exclude or redact the Student ID query value before activation.
