# Simplified synthetic API

Use HTTPS. `GET /health` and `GET /swagger/v1/swagger.json` are available directly. Send JSON with `username` and `password` to `POST /api/Auth/UserLogin` or `POST /api/Auth/Login`. An active account in the guarded synthetic environment uses its username as its password. Inactive accounts and incorrect credentials receive HTTP 401. A successful response returns the JWT in `data.accessToken`. Send `Authorization: Bearer <token>` on protected requests. Use `GET /api/Auth/UserInfo` for server-resolved identity and `POST /api/Auth/Logout` to revoke the current session. Logout returns HTTP 204 and token reuse returns HTTP 401.

| Surface | Authorization |
| --- | --- |
| Student enrollment and guidance | Ownership is resolved by the server from the authenticated account. |
| Counselor ERP and counseling operations | Access follows assigned department and counseling resource scope. |
| Director work review and scheduling | Access follows explicit permissions for the selected department and operation. Protected Director commands use password confirmation through `POST /api/Auth/ConfirmDirector`. |
| Administrative and internal operations | Administrative endpoints enforce their role policies. The internal Director preview requires a workload credential. |

Use the approved staging host's `/swagger/v1/swagger.json` for the full operation and schema inventory. For cross-origin Angular access, configure the exact authorized HTTPS origin or use an approved development proxy.
