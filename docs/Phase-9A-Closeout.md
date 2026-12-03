# Phase 9A synthetic staging closeout

Hosted verification closed on 4 December 2026 Manila time. The accepted simplified backend is `a1db70a654275ee0dfa0a00d7b4c59cbeec04de9`. The archived IIS deployment ZIP has SHA-256 `B5F1A22D663102799548F2C195B6AC8C337E99F2EE24AC13B3CC240A87578DEC`.

The accepted and hosted OpenAPI documents matched across 120 paths, 137 operations and 86 schemas. Their canonical SHA-256 is `22735BA7BCAFF724D12B92AB7C706C2099B3864046901C0D6F2F10F6EE261888`. Health returned HTTP 200. The synthetic database reported SQL Server build 15.0.4430.1 and compatibility level 150.

The 39 authenticated verification checks passed. They covered fictional login, student ownership, counselor department scope, Director grants, administrative and internal route denials, clinical readiness, revocation and logout. The counselor case check covered collection scope and denials because hosted verification had no existing fictional appointments or case scope rows. Both temporary verification grants were revoked. The separate anonymous run recorded 16 matching probes.
