"""Read-only aggregate checks. Never emit subject or session identifiers."""
from install import p,verify,digest,old,bind
import json
def evidence():
    db=p.connection('Portal')
    legacy=p.connection('Login')
    try:
        verify(db)
        verify(legacy,True)
        p.check(not p.val(db,'select Enabled from sa01.Installation'),'protected switch')
        p.check(not p.val(legacy,'select Enabled from sa03.Switch'),'gateway switch')
        audit=dict(p.query(db,'select ViewCode,count(*) from sa02.ReadAudit group by ViewCode'))
        p.check(all(audit.get(v,0)>0 for v in ['session','overview','accounts','detail','student','directors','receipts','denied']),'coverage')
        p.check(not p.val(db,"""select count(*) from sa02.ReadAudit r left join sa02.Binding b on r.Actor=b.AccountId
            where r.Allowed=1 and (b.AccountId is null or b.Duty<>'ADMIN')"""),'other duty read')
        p.check(p.val(db,"select count(distinct Actor) from sa02.ReadAudit where Allowed=1")==2,'both administrators')
        p.check(p.val(db,"select count(*) from sa02.Alert where EventCode='TEST'")==10,'tested factors')
        p.check(p.val(db,"select count(*) from sa01.Attestation")==0,'injected proof')
        p.check(not p.val(db,"""select count(*) from sys.database_permissions where grantee_principal_id=user_id('sa02_host')
            and major_id=object_id('sa02.ReadAudit') and permission_name<>'INSERT'"""),'audit grant')
        try:
            p.run(db,'BEGIN TRANSACTION')
            p.run(db,bind((old/'rollback.sql').read_text()))
        except p.pyodbc.Error as ex:
            if '58013' not in str(ex):raise
        else:raise RuntimeError('missing rollback refusal')
        finally:p.run(db,'IF @@TRANCOUNT>0 ROLLBACK')
        return dict(package=digest.hex(),protectedEnabled=False,gatewayEnabled=False,rollbackRefusal=58013,
                    audit=audit,admins=2,testedFactors=10,
                    protectedRevocations=p.val(db,"select count(*) from auth.Session s join sa02.Parent p on p.SessionId=s.SessionId where s.RevokedUtc is not null"),
                    legacyRevocations=p.val(legacy,"select count(*) from auth.Session s join sa03.Parent p on p.SessionId=s.SessionId where s.RevokedUtc is not null"))
    finally:db.close();legacy.close()
if __name__=='__main__':print(json.dumps(evidence(),indent=2))
