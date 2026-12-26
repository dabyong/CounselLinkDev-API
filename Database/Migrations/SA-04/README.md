# SA-04 employee access pilot

This is a local development overlay on SA-03 commit `5e37dba07750650c9775756183226f945b0ac264`. It runs on loopback with fictional passkeys and employee identities. Use the existing local tree layout. Keep the two switches off outside the supervised verification window. Do not point this package at Dev or an existing institutional system.

## Installation and verification

The scripts are bound to one pair of disposable SQL Server 2019 catalogs at compatibility level 150. Names, numeric IDs, markers, signatures and package digests are checked. Installation is one-use. Preserve used copies and their evidence. A new run requires independently checked unused pair bindings and a matching compiled package pin. Never reset the trust registry or overwrite the previous pair.

1. On a fresh, approved fixture only, prepare the two marked clones with `prepare.ps1 Portal` and `legacy.ps1 Login`. Check the returned IDs against the installer. Run `python -B install.py install` for transactional rehearsals and installation. A failure leaves the pilot disabled. Use `python -B install.py verify` to check an existing installation.
2. Use `python -B build.py` for the API. The builder reconciles the accepted authority source and integrates the login adapter, account policies, session pairing, review and audit paths.
3. Use `erp-copy.ps1` only for an empty isolated ERP directory. Use `erp.ps1` for TypeScript and Angular AOT with the original local modules, Node 14.20.0 and npm 6.14.17. The Student client is unchanged.
4. Run `python -B race.py` before enrollment. It commits one synthetic revision and refuses a competing stale write. Run `python -B browser.py` once for the supervised two-store test. It temporarily denies specific permissions for outage checks. It closes the pilot switches even after failed browser assertions. An interrupted process requires independent verification of both switches and permission restoration.
5. Run `python -B evidence.py` to check disabled switches, retained ledger totals and duplicate completions. This is a non-destructive rollback gate. After use, recovery means withdrawing the candidate, retaining both copies and returning to the prior isolated build. Never remove a used access ledger or restore a pre-cutoff snapshot to resume service.

## Operation

Open employee details, choose Sessions and access, verify the identity and reason, then review consequences. Selected revocation is available only for linked active sessions. An administrator can return to My access requests to confirm an approved action. The independent official and Guidance use Access reviews in the privileged sign-in page. Guidance attests to the continuity plan. No ownership transfer occurs. Student searches remain read-only.

A local cutoff and its receipt commit before the second store is contacted. During reconciliation the affected access stays blocked. The worker polls every 30 seconds during host operation and schedules retries after 1, 5 and 15 minutes. It routes unresolved work to the local queue. For a supervised retry while the pair is enabled, run the generated host with arguments `reconcile Portal <request-guid>` and verify the returned receipt status. An expired release leaves the hold intact and requires a fresh request. Alerts are local audit destinations. No mail, ERP support integration or live deployment is included.

The mounted ERP routes cover fictional sign-in, session checks and bootstrap data. Any separate service consuming an independent token needs equivalent enforcement and testing before integration. The pilot supplies no production deployment or general-purpose database downgrade.
