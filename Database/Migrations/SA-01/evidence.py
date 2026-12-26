"""Read-only acceptance summary plus a rollback refusal rehearsal. No application data output."""
from pilot import *
from checks import denied
summary={}
for kind in ('Mutation','Concurrency'):
    db=connection(kind)
    try:
        installed(db)
        check(not val(db,'select Enabled from sa01.Installation'),'feature still enabled')
        for user in ('cl_r4b_erp','cl_r4b_counseling'):
            denied(db,'update sa01.Event set Outcome=Outcome where 1=0',user)
            denied(db,'insert sa01.Appointment(AccountId,Duty,StartsUtc) select newid(),\'ADMIN\',sysutcdatetime() where 1=0',user)
        try:
            rollback(db,'rehearse-rollback')
        except pyodbc.Error as e:
            if '58013' not in str(e):raise
        else:raise RuntimeError('missing refusal')
        check(val(db,"select count(*) from sys.triggers where object_id=object_id('sa01.ImmutableEvents') and is_disabled=0")==1,'missing history trigger')
        summary[kind]=dict(package=digest.hex(),enabled=False,rollbackRefused=58013,
            outcomes=dict(query(db,'select Outcome,count(*) from sa01.Event group by Outcome order by Outcome')),
            commits=query(db,"""select e.ActionCode,convert(varchar(36),r.RequestId),convert(varchar(33),r.CommittedUtc,126)
            from sa01.Receipt r join sa01.Event e on r.EventId=e.EventId and e.RequestId=r.RequestId
            where e.Outcome='committed' and r.Revision=e.NewRevision order by e.EventId"""),
            subjects=val(db,'select count(*) from sa01.AccessState'),
            durable=val(db,"select count(*) from sa01.ActiveDuty(sysutcdatetime()) where Duty='ADMIN' and EndsUtc is null and EffectiveTo is null"))
        check(len(summary[kind]['commits'])==(4 if kind=='Mutation' else 1),'commit evidence')
        print('PASS',kind,summary[kind]['outcomes'],'durable',summary[kind]['durable'],flush=True)
    finally:db.close()
(base.parents[3]/'evidence.json').write_text(json.dumps(summary,indent=2))
