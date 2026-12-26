"""Isolated SA-01 acceptance. Attestations model the future trusted SA-02 issuer."""
from pilot import *
from uuid import uuid4
from concurrent.futures import ThreadPoolExecutor
from threading import Barrier
from contextlib import contextmanager

def uid():return str(uuid4())
def expect(v,want):
    check(v==want,'expected '+str(want)+' got '+str(v))
def before(db):
    tables=['auth.Account','auth.Session','directory.Employee','directory.EmployeeServicePeriod','directory.Person',
     'directory.Office','identity.UserAccount','identity.AccountRole','clauth.DirectorDesignation',
     'clauth.PermissionGrant','clauth.ResponsibilityPeriod','dbo.Appointment','dbo.CounselingSession',
     'dbo.SessionFollowUp','dbo.StudentAssessment','clauth.DirectConfirmedTransfer','clauth.DirectConfirmedTransferNotice']
    return {t:set(v[0] for v in query(db,"select hashbytes('SHA2_256',(select t.* for json path,include_null_values,without_array_wrapper)) from "+t.replace("identity.","[identity].")+" t")) for t in tables}

@contextmanager
def runtime(db,user='cl_r4b_erp'):
    run(db,"EXECUTE AS USER='"+user+"'")
    try:yield
    finally:run(db,'REVERT')
def denied(db,statement,user='cl_r4b_erp'):
    try:
        with runtime(db,user):run(db,statement)
    except pyodbc.Error as e:
        if '(229)' in str(e) or '(230)' in str(e):return
        raise
    raise RuntimeError('unexpected SQL privilege')

def call(db,n,stage='ENTER',r=None,t=None,op=None,proof=None,rev=0,targetrev=0):
    account,session=actors[n]
    with runtime(db):
        return query(db,"EXEC sa01.Command ?,?,?,?,?,?,?,?,?,?",session,account,rev,stage,r or uid(),
            actors[t][0] if t is not None else None,targetrev,op,'SECURITY',proof)[0][0]
def prepare(db,n,t,op,targetrev=0):
    r=uid()
    expect(call(db,n,'PREPARE',r,t,op,targetrev=targetrev),'prepared')
    return r
def attest(db,n,r,stage):
    proof=uid()
    run(db,"""declare @now datetime2=sysutcdatetime();
     insert sa01.Attestation values(?,?,?,?,@now,dateadd(minute,2,@now),null)""",proof,r,actors[n][1],stage)
    return proof
def decide(db,n,r,stage='APPROVE'):
    return call(db,n,stage,r,proof=attest(db,n,r,stage))
def count(db,r):
    return val(db,'select count(*) from sa01.Receipt where RequestId=?',r)
def mutation(db):
    for n in (0,1):expect(call(db,n),'allowed')
    for n in (2,3,4,5,6,7,8,9,10,11,12):expect(call(db,n),'denied')
    expect(call(db,0,rev=1),'denied')
    expect(call(db,0,'PREPARE',uid(),0,'GRANT_ADMIN'),'denied')
    print('PASS active, wrong duty, non-IT, missing, expired, revoked, future, stale session, self-target')
    r=prepare(db,0,7,'GRANT_ADMIN')
    expect(call(db,0,'PREPARE',r,11,'GRANT_ADMIN'),'request_conflict')
    expect(decide(db,0,r),'denied')
    expect(decide(db,7,r),'denied')
    first=attest(db,0,r,'COMMIT')
    expect(call(db,0,'COMMIT',r,proof=first),'approval_required')
    expect(decide(db,2,r),'approved')
    expect(decide(db,2,r),'already_decided')
    expect(call(db,0,'COMMIT',r,proof=first),'proof_required')
    expect(decide(db,0,r,'COMMIT'),'committed')
    expect(call(db,0,'COMMIT',r),'replayed')
    expect(call(db,0,'RECEIPT',r),'replayed')
    expect(call(db,1,'RECEIPT',r),'denied')
    expect(count(db,r),1)
    expect(val(db,"select count(*) from sa01.Appointment where AccountId=?",actors[7][0]),1)
    expect(call(db,7),'denied')
    print('PASS independent approval, request immutability, consumed proof, receipt ownership, exact replay and grant count')
    for target in (11,12):
        bad=prepare(db,0,target,'GRANT_ADMIN')
        expect(decide(db,2,bad),'approved')
        expect(decide(db,0,bad,'COMMIT'),'denied')
    bad=prepare(db,0,1,'END_ADMIN')
    expect(decide(db,2,bad,'REJECT'),'rejected')
    expect(decide(db,0,bad,'COMMIT'),'approval_required')
    print('PASS unrecoverable and non-IT candidates refused, rejected request remains closed')
    a=prepare(db,0,1,'HOLD')
    b=prepare(db,0,1,'REVOKE_SESSIONS')
    p=attest(db,0,a,'COMMIT')
    expect(call(db,0,'COMMIT',b,proof=p),'proof_required')
    expect(call(db,1,'COMMIT',a,proof=p),'denied')
    run(db,"""CREATE TRIGGER sa01.TestAuditFault ON sa01.Event AFTER INSERT AS
    IF EXISTS(SELECT 1 FROM inserted WHERE Outcome='committed') THROW 58090,'Synthetic audit fault',1;""")
    try:
        try:call(db,0,'COMMIT',a,proof=p)
        except pyodbc.Error as e:
            if '58090' not in str(e):raise
        else:raise RuntimeError('audit failure was not propagated')
    finally:run(db,'DROP TRIGGER sa01.TestAuditFault')
    expect(count(db,a),0)
    expect(query(db,'select Revision,Held from sa01.AccessState where AccountId=?',actors[1][0]),[[0,False]])
    expect(val(db,'select count(*) from sa01.Attestation where ProofId=? and UsedUtc is null',p),1)
    print('PASS failed audit rolled back change, revision, proof consumption and receipt')
    expect(call(db,0,'COMMIT',a,proof=p),'committed')
    expect(decide(db,0,b,'COMMIT'),'stale')
    expect(call(db,1),'denied')
    release=prepare(db,0,1,'RELEASE',1)
    expect(decide(db,2,release),'approved')
    expect(decide(db,0,release,'COMMIT'),'committed')
    expect(call(db,1),'denied')
    expect(val(db,'select Revision from sa01.AccessState where AccountId=?',actors[1][0]),2)
    print('PASS hold and reinstatement, stale target and old session denied')
    r=prepare(db,3,7,'RECOVERY_HOLD',1)
    expect(decide(db,3,r),'denied')
    expect(decide(db,2,r),'denied')
    expect(decide(db,3,r,'COMMIT'),'approval_required')
    expect(decide(db,4,r),'approved')
    expect(decide(db,3,r,'COMMIT'),'committed')
    expect(val(db,"select count(*) from sa01.Event where RequestId=? and ActionCode='RECOVERY_HOLD' and Outcome='committed' and Reviewer<>Actor",r),1)
    print('PASS dual-custodian containment and recovery audit')
def concurrent(db):
    commands=[]
    for i in (0,1):
        r=prepare(db,i,1-i,'END_ADMIN')
        expect(decide(db,2,r),'approved')
        commands.append((i,r,attest(db,i,r,'COMMIT')))
    gate=Barrier(2,timeout=30)
    def attempt(item):
        i,r,p=item
        d=connection('Concurrency')
        try:
            gate.wait()
            return call(d,i,'COMMIT',r,proof=p)
        finally:d.close()
    with ThreadPoolExecutor(2) as pool:outcomes=list(pool.map(attempt,commands))
    expect(sorted(outcomes),['committed','denied'])
    expect(sum(count(db,r) for i,r,p in commands),1)
    expect(val(db,"select count(*) from sa01.ActiveDuty(sysutcdatetime()) where Duty='ADMIN'"),1)
    print('PASS simultaneous cross-revocations, one receipt and one recoverable administrator')
    # An expiring administrator cannot remove the only durable administrator.
    survivor=outcomes.index('committed')
    run(db,"insert sa01.Appointment(AccountId,Duty,StartsUtc,EndsUtc) values(?,'ADMIN',sysutcdatetime(),dateadd(hour,1,sysutcdatetime()))",actors[7][0])
    r=prepare(db,7,survivor,'HOLD')
    expect(decide(db,7,r,'COMMIT'),'last_admin')
    expect(count(db,r),0)
    print('PASS expiring replacement cannot remove last durable administrator')

if __name__=='__main__':
    kind=sys.argv[1]
    db=connection(kind)
    installed(db)
    snapshot=before(db)
    expect(val(db,'select Enabled from sa01.Installation'),False)
    resume=sys.argv[2:]==['resume-refused-setup']
    if resume:
        expect(kind,'Concurrency')
        expect(query(db,'select Outcome,ActionCode from sa01.Event'),[['denied','ACCESS']])
        expect(val(db,'select count(*) from sa01.Intent'),0)
        expect(val(db,'select count(*) from sa01.Receipt'),0)
        expect(val(db,'select count(*) from sa01.AccessState where Revision=0'),13)
    else:expect(val(db,'select count(*) from sa01.AccessState'),0)
    actors={0:(uid(),uid())}
    expect(call(db,0),'disabled')
    for name in ['cl_r4b_erp','cl_r4b_counseling']:
        for table in ['AccessState','Appointment','Intent','Attestation','Decision','Event','Receipt','PrivilegedSession','Installation']:
            denied(db,'delete from sa01.'+table+' where 1=0',name)
        denied(db,'update sa01.Installation set Enabled=1 where 1=0',name)
        denied(db,'select * from sa01.Event where 1=0',name)
    denied(db,'exec sa01.Command null,null,null,null,null','cl_r4b_counseling')
    print('PASS disabled default, ERP direct writes and audit reads denied, Counseling execution denied')
    run(db,'begin transaction')
    try:
        if resume:
            # Retain the original refused attempt and its attestations. Mint fresh fictional sessions.
            run(db,"""DECLARE @now datetime2(3)=DATEADD(second,-1,SYSUTCDATETIME());
            DECLARE @new TABLE(Sid uniqueidentifier, Aid uniqueidentifier);
            INSERT auth.Session(SessionId,AccountId,Generation,AuthenticatedUtc,LastActiveUtc,DeadlineUtc)
            OUTPUT inserted.SessionId,inserted.AccountId INTO @new
            SELECT NEWID(),s.AccountId,a.Generation,@now,@now,DATEADD(hour,1,@now)
            FROM sa01.AccessState s JOIN auth.Account a ON s.AccountId=a.AccountId
            WHERE a.Alias LIKE 'SA000[01][0-9]' AND s.Revision=0;
            IF @@ROWCOUNT<>13 THROW 58040,'Unknown fixture',1;
            INSERT sa01.PrivilegedSession SELECT Sid,Aid,0,@now,DATEADD(hour,1,@now) FROM @new;
            UPDATE sa01.Installation SET Enabled=1 WHERE Id=1;""")
        else:run(db,(base/'fixture.sql').read_text())
        actors={int(alias[2:]):(str(a),str(s)) for alias,a,s in query(db,"select a.Alias,a.AccountId,p.SessionId from auth.Account a join sa01.PrivilegedSession p on a.AccountId=p.AccountId order by p.MfaUtc")}
        expect(len(actors),13)
        run(db,'commit')
        if kind=='Mutation':mutation(db)
        else:concurrent(db)
        check(val(db,"select count(*) from sa01.Event e full join sa01.Receipt r on r.EventId=e.EventId and e.RequestId=r.RequestId where (e.Outcome='committed' and r.EventId is null) or (r.EventId is not null and (e.EventId is null or e.Outcome<>'committed'))")==0,'receipt mismatch')
        print('PASS matched receipts and audits',query(db,"select (select count(*) from sa01.Receipt),(select count(*) from sa01.Event)")[0])
    finally:
        run(db,"if @@trancount>0 rollback; update sa01.Installation set Enabled=0;")
        expect(call(db,0),'disabled')
        end=before(db)
        for table,data in snapshot.items():
            check(data<=end[table] if table.split('.')[0] in ('auth','directory','identity') else data==end[table],table+' changed')
        installed(db)
        print('PASS disabled after test and retained preexisting data')
        db.close()
