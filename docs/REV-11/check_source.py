"""Static review checks only. No SQL, C# compilation, host or network execution."""
from pathlib import Path
import hashlib
import json
import re
import subprocess

ROOT = Path(__file__).resolve().parents[2]
MIG = ROOT / 'Database/Migrations'
A = MIG / '9A.5-ConfirmedTransferAuthority'
W = MIG / '9A.6-ConfirmedTransferWorkflow'
D = MIG / '9A.7-DirectConfirmedTransfer'
BASE = '9a0ab2d58129c868a4a7e99c21e1e9d4ca6ebd39'
checks = []


def check(name, value):
    if not value:
        raise AssertionError(name)
    checks.append(name)
    print('PASS (source only):', name)


def package(directory, files):
    return hashlib.sha256(b''.join(n.encode('ascii') + b'\0' + (directory/n).read_bytes().replace(b'\r\n', b'\n')
                                  for n in files.split())).hexdigest().upper()


def modules(path):
    result = {}
    for chunk in re.split(r'^GO\s*$', path.read_text(), flags=re.M):
        chunk = re.sub(r'^ALTER ', 'CREATE ', chunk.strip('\n'))
        match = re.match(r'CREATE (?:FUNCTION|PROCEDURE) ([\w.]+)', chunk)
        if match:
            result[match[1]] = hashlib.sha256(chunk.encode('utf-16le')).hexdigest().upper()
    return result


check('010 package hash unchanged', package(A, 'Guard.sql Proposal.sql Authority.sql Sign.sql VerifyObjects.sql Apply.sql Rollback.sql') ==
      'B380865871DD4729088DD035182C09B8BBF3F45871F876FCA48EE267D3E4CAEF')
check('011 package hash unchanged', package(W, 'Guard.sql Schema.sql Schedule.sql Commands.sql Reads.sql Apply.sql') ==
      'DE39D6AECDD4252D9EA2C49776B94E57C5ACD36DD7906988957069B2271B20FE')
check('all committed 010/011 files byte-for-byte unchanged', all(
    subprocess.check_output(['git','show',f'HEAD:{f.relative_to(ROOT).as_posix()}'], cwd=ROOT) ==
    subprocess.check_output(['git','show',f'{BASE}:{f.relative_to(ROOT).as_posix()}'], cwd=ROOT)
    for directory in (A,W) for f in directory.iterdir() if f.is_file()))
new_hash = package(D, 'Guard.sql VerifyLegacyAuthority.sql Predecessor.sql Schema.sql Authority.sql Sign.sql Commands.sql Reads.sql Schedule.sql Retire.sql PreserveLegacyBefore.sql PreserveLegacyAfter.sql Apply.sql VerifyState.sql Verify.sql InspectLegacy.sql RestoreConsentSchedule.sql Rollback.sql')
check('012 package matches variables and both runtime pins', new_hash in (D/'Variables.sql').read_text() and
      (ROOT/'CL-API/Authorization/DisposableHost.cs').read_text().count(new_hash) == 2)
expected = dict(re.findall(r"\('([\w.]+)',0x([A-F0-9]{64})\)", (D/'VerifyState.sql').read_text()))
actual = {}
for directory, names in [(W,'Schema.sql Commands.sql Reads.sql'),(D,'Authority.sql Commands.sql Reads.sql Schedule.sql')]:
    for n in names.split(): actual.update(modules(directory/n))
check('all 15 canonical module hashes reproduced', expected == actual and len(actual) == 15)
restored = [x.replace("''", "'").strip('\n') for x in re.findall(r"EXEC sys\.sp_executesql N'((?:[^']|'')*)';", (W/'RestoreSchedule.sql').read_text(), re.S)]
new_schedule = [re.sub(r'^ALTER ','CREATE ',x.strip('\n')) for x in re.split(r'^GO\s*$',(D/'Schedule.sql').read_text(),flags=re.M)]
check('three scheduling definitions exactly match pre-consent logic', restored == new_schedule and len(restored)==3)
check('reversible predecessor schedule exact', (D/'RestoreConsentSchedule.sql').read_text() == (W/'Schedule.sql').read_text())
apply = (D/'Apply.sql').read_text(); rollback=(D/'Rollback.sql').read_text(); commands=(D/'Commands.sql').read_text(); authority=(D/'Authority.sql').read_text()
check('guard rejects all awaiting legacy rows before DDL', apply.index("State IN ('AwaitingCounselor','AwaitingStudent')") < apply.index('Schema.sql'))
check('apply and rollback compare legacy evidence', all('PreserveLegacyBefore.sql' in s and 'PreserveLegacyAfter.sql' in s for s in (apply,rollback)))
check('no consent-era data mutation statements in migration', all(not re.search(r'(?:UPDATE|DELETE(?: FROM)?|INSERT(?: INTO)?)\s+clauth\.ConfirmedTransfer(?:Proposal|Event|Notice)\b',p.read_text(),re.I) for p in D.glob('*.sql')))
check('rollback refuses direct evidence', all(x in rollback for x in ['DirectConfirmedTransfer WITH(UPDLOCK,HOLDLOCK)','DirectConfirmedTransferNotice WITH(UPDLOCK,HOLDLOCK)','DirectorPreview WITH(UPDLOCK,HOLDLOCK)','DirectorAuditEvent WITH(UPDLOCK,HOLDLOCK)']))
check('preview branch returns before any booking/notice mutation', commands.index('IF @Apply=0 RETURN;') < commands.index('UPDATE dbo.Appointment') < commands.index('INSERT clauth.DirectConfirmedTransferNotice'))
check('final mutation uses XACT_ABORT and exact owner-only update', 'IF @Apply=1 SET XACT_ABORT ON;' in commands and 'UPDATE dbo.Appointment SET EmployeeID=@Destination\n' in commands and '@startAt>DATEADD(hour,8,SYSUTCDATETIME())' in commands)
check('source eligibility removed without losing verified owner lineage', '(@DirectorEmployee,@Today),(@Target,@Today),(@Target,@ServiceDay)' in authority and '(@Target,@Today),(@Target,@ServiceDay)' in authority and 'a.EmployeeID=COALESCE(h.NewOwner,e.OriginalEmployeeId)' in authority and '(@Source,@Today)' not in authority)
check('signed bridge locks live Director session and both capabilities', 'auth.Session s WITH(HOLDLOCK)' in authority and 's.Generation=a.Generation' in authority and 's.RevokedUtc IS NULL' in authority and 'director_confirmed_work_read' in authority and 'director_confirmed_appointment_transfer' in authority)
check('direct command persists exactly three scoped notices and existing receipt/audit', "VALUES(@transfer,'student',@student,@studentAccount),(@transfer,'counselor',@Source,NULL),(@transfer,'counselor',@Destination,NULL)" in commands and 'IF @@ROWCOUNT<>3' in commands and 'EXEC clauth.SaveDirectorReceipt' in commands)
check('new signature inventory is 44 named SELECT grants and private key removed', sum(len(cols.split(',')) for _,cols in re.findall(r'GRANT SELECT ON OBJECT::([\w.\[\]]+) \(([^)]+)\)\s+TO CL_REV11_DirectAuthoritySigner;', (D/'Sign.sql').read_text()))==44 and 'REMOVE PRIVATE KEY' in (D/'Sign.sql').read_text())
csfiles=list((ROOT/'CL-API').rglob('*.cs'))+list((ROOT/'implementation').rglob('*.cs'))
check('old consent command/participant routes/worker removed from C# serving code', all(not any(t in f.read_text(encoding='utf-8-sig') for t in ('propose_confirmed_transfer','withdraw_confirmed_transfer','confirmed-transfers/v1','ConfirmedTransferReconciler')) for f in csfiles))
management=(ROOT/'CL-API/Authorization/DirectorManagement.cs').read_text(); port=(ROOT/'implementation/CL-ERP-API/Portal/PortalRoutes.cs').read_text(); participants=(ROOT/'CL-API/Authorization/ConfirmedTransfers.cs').read_text()
check('protected proof consumed before final direct command', management.index('authority.ConsumeDirectorProof') < management.index('await CommitConfirmed') and '(!commit || !ConfirmedOperation(command))' in management)
check('immutable replay recovered before stale preview validation', management.index('var existing=await Existing') < management.index('if (existing is null &&') and management.index('if (existing is not null) return Results.Content') < management.index('await CommitConfirmed'))
check('read-only v2 inbox and same-origin allowlist', 'api/confirmed-transfers/v2/notifications' in port and '/api/confirmed-transfers/v2' in participants and 'group.MapPost' not in participants)
check('actor-derived inbox and no participant reason/student identifier projection', 'Actor=actor.Account' in participants and 'Recipient=actor.Id' in participants and 't.NewOwner AS ProposedCounselor' in (D/'Reads.sql').read_text() and 'ReasonCode' not in (D/'Reads.sql').read_text().split('CREATE PROCEDURE clauth.ReadDirectConfirmedTransferNotices')[1])
check('new feature flag stays opt-in and restricted', 'RestrictedRuntime.Enabled(configuration)' in participants and 'PhaseRev11:DirectorTransfersEnabled' in participants and 'configuration[DirectFlag]=="true"' in participants)
examples={f.name:json.loads(f.read_text()) for f in (ROOT/'docs/REV-11/examples').glob('*.json')}
check('fictional examples maintain exact seconds and committed-only notice', examples['director-committed.json']['startTime']=='09:30:15' and examples['participant-notifications.json']['items'][0]['event']=='Committed' and examples['director-committed.json']['transferId']==examples['participant-notifications.json']['items'][0]['transferId'])
check('old opt-in refused and new flag explicit', 'Consent-based confirmed transfer is retired.' in (ROOT/'CL-API/Authorization/CounselingModule.cs').read_text() and 'configuration[DirectFlag]=="true"' in participants)
check('notice bound to original student account', 'n.StudentAccount=@Actor' in (D/'Reads.sql').read_text() and 'e.StudentAccount=@Actor' in (D/'Reads.sql').read_text() and 'StudentAccount uniqueidentifier NULL' in (D/'Schema.sql').read_text())
check('exact booked AppointmentTime and full destination validation', 'a.AppointmentTime=@Start' in authority and 'AppointmentTime=@start' in commands and 'spCL_ValidateBooking NULL,@Destination' in commands)
check('direct read responses are no-store and strict query shape', 'CacheControl="no-store"' in participants and 'cursors.Count!=1' in participants and 'http.Request.Query.Count!=3' in (ROOT/'CL-API/Authorization/DirectorConfirmedTransfers.cs').read_text())
check('fixed runtime catalog and additional marker retained', "DB_NAME()<>N'CounselLink_PhaseR4B_Verify'" in (D/'Guard.sql').read_text() and 'REV11-DIRECT-012' in (D/'Guard.sql').read_text())
print(f'{len(checks)} static source/integrity checks passed. No .NET build, SQL execution, browser or authenticated workflow verified.')
