"""Read-only acceptance and in-use rollback refusal. Emit only counts and software fingerprints."""
from install import p,verify,digest,bind,old,acceptance
import json
def evidence(kind):
    db=p.connection(kind)
    try:
        verify(db)
        assert not p.val(db,'select Enabled from sa01.Installation')
        events=dict(p.query(db,'select EventCode,count(*) from sa02.Alert group by EventCode'))
        assert events['TRUST']==3
        for action in ('BOOTSTRAP','SUCCESSOR'):
            assert p.val(db,"""select count(*) from sa02.Alert op join sa02.Alert approval
                on op.RequestId=approval.RequestId and op.Subject=approval.Subject and op.EventCode=approval.EventCode
                where op.EventCode=? and op.SessionId='00000000-0000-0000-0000-000000000000'
                and approval.SessionId<>op.SessionId and approval.Actor<>op.Subject""",action)==1
        assert events['REPLACE']==1
        if kind!='Mutation':
            assert events['RECOVER']==2 and events['RESTORE']==1
            assert events['REGISTER']==events['TEST']==13
            assert p.val(db,"select count(distinct Actor) from sa02.Alert where EventCode='RECOVER'")==2
        if kind=='Acceptance':
            assert events['CONFIRM']==1 and events['COOLDOWN']==1
            assert p.val(db,"select count(*) from sa01.Event where Outcome='allowed'")==1
        assert p.val(db,"select count(*) from sa01.Attestation")==0
        assert p.val(db,"select count(*) from sa01.Appointment")==5
        assert p.val(db,"select count(*) from sa02.Alert where EventCode='ENTER'")==p.val(db,"select count(*) from sa01.PrivilegedSession")
        assert not p.val(db,"""select count(*) from sys.database_permissions
             where grantee_principal_id in (user_id('sa02_host'),user_id('sa02_operator'))
             and (object_schema_name(major_id)<>'sa02' or permission_name='DELETE'
             or (object_name(major_id)='Alert' and permission_name not in ('SELECT','INSERT')))""")
        try:
            p.run(db,'BEGIN TRANSACTION')
            p.run(db,bind((old/'rollback.sql').read_text()))
        except p.pyodbc.Error as ex:
            if '58013' not in str(ex):raise
        else:raise RuntimeError('rollback should refuse')
        finally:p.run(db,'IF @@TRANCOUNT>0 ROLLBACK')
        verify(db)
        return dict(database=kind,enabled=False,rollbackRefusal=58013,events=events,
                    browserSessions=p.val(db,'select count(*) from sa01.PrivilegedSession'),
                    authorityOutcomes=dict(p.query(db,'select Outcome,count(*) from sa01.Event group by Outcome')))
    finally:db.close()
if __name__=='__main__':
    kinds=('Acceptance',) if acceptance else ('Concurrency','Mutation')
    print(json.dumps(dict(package=digest.hex(),copies=[evidence(k) for k in kinds]),indent=2))
