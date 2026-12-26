"""Guarded paired verification. Chrome and SQL checks use only fictional identities."""
from install import auth,p,verify
from build import change,assets
import sys
smoke='smoke' in sys.argv
sys.argv[1:]=['Portal']
legacy=p.connection('Login')
verify(legacy,True)
assert not p.val(legacy,'select Enabled from sa03.Switch')
def seed(a,account,hashed):
    p.run(legacy,"""
    DECLARE @a varchar(7)=?,@id uniqueidentifier=?,@hash nvarchar(max)=?,@person int;
    IF NOT EXISTS(SELECT 1 FROM sa03.Roster WHERE EmployeeId=@a AND AccountId=@id)
    BEGIN
        INSERT directory.Person(FirstName,LastName) VALUES('Fictional',@a);
        SET @person=SCOPE_IDENTITY();
        INSERT directory.Employee(EmployeeID,PersonID) VALUES(@a,@person);
        INSERT [identity].UserAccount(AccountID,PersonID,AccountStatus,CreatedAtUtc)
        VALUES(@id,@person,'UNPROVISIONED',SYSUTCDATETIME());
        INSERT [identity].AccountRole(AccountID,RoleCode) VALUES(@id,'EMPLOYEE');
        INSERT auth.Account(AccountId,Alias,EmployeeId,State,Generation) VALUES(@id,@a,@a,'ACTIVE',1);
        INSERT auth.Credential(AccountId,PasswordHash,ChangedUtc) VALUES(@id,@hash,SYSUTCDATETIME());
        INSERT sa03.Roster VALUES(@id,@a);
    END
    ELSE UPDATE auth.Credential SET PasswordHash=@hash,ChangedUtc=SYSUTCDATETIME() WHERE AccountId=@id;
    """,a,account,hashed)
# Reuse the exact accepted virtual-device and supervisor helper. Preserve the new SQL guards.
src=(auth/'verify.py').read_text().split('def acceptance():')[0]
src=src.replace('SA-02/build','SA-04/build').replace('len(aliases)==5','len(aliases)==7')
src=change(src,"        for file in ['entry.js','entry.html']:shutil.copyfile(here/file,folder/file)","        assets(folder)")
src=change(src,"        run('BEGIN TRANSACTION')","        p.run(legacy,'BEGIN TRANSACTION')\n        run('BEGIN TRANSACTION')")
src=change(src,'        for a,h in zip(aliases,hashed):','        for a,h in zip(aliases,hashed):\n            seed(a,accounts[a],h)')
src=change(src,"        run('COMMIT')","""        seed('SA00005',val("select AccountId from auth.Account where Alias='SA00005'"),
             subprocess.run(exe+['hash-fixture'],input=ordinary+'\\n',capture_output=True,text=True,check=True).stdout.strip())
        p.run(legacy,'COMMIT')
        run('COMMIT')""")
src=change(src,'            host=subprocess.Popen',"""            p.run(legacy,'update sa03.Switch set Enabled=1')
            host=subprocess.Popen""")
src=change(src,"            run('IF @@TRANCOUNT>0 ROLLBACK')","""            p.run(legacy,'UPDATE sa03.Switch SET Enabled=0')
            run('IF @@TRANCOUNT>0 ROLLBACK')""")
extra=['clauth.CaseTransferEvent','clauth.ScheduleTemplate','clauth.ScheduleTemplateRange','clauth.ScheduleOfficeHours',
       'clauth.ScheduleRevision','clauth.SchedulePublication','clauth.SchedulePublicationRange','dbo.AppointmentRescheduleHistory',
       'dbo.AppointmentSchedule','clauth.SchedulePredecessor','dbo.CounselorAssignment','dbo.CounselorSchedule',
       'dbo.FollowUpRescheduleRequest','clauth.ConfirmedTransferProposal','clauth.ConfirmedTransferEvent']
src=change(src,'    return {t:val(', '    tables.extend(extra)\n    return {t:val(').replace('11 protected','26 protected')
exec(compile(src,str(auth/'verify.py'),'exec'),globals())
ordinary=secrets.token_urlsafe(32)

def nav(user,path):
    user.c('Page.navigate',{'url':origin+path})
    if path=='/':b.wait(user.tab,"typeof csrf==='string' && !!csrf")
def wait(user,expr):
    b.wait(user.tab,expr)
def check_text(user,word):
    wait(user,'document.body && document.body.innerText.includes('+json.dumps(word)+')')
def erp(user):
    nav(user,'/erp#/login')
    wait(user,"!!document.querySelector('input[type=password]')")
    user.js("""(()=>{let checkbox=document.querySelector('mat-checkbox label');if(document.querySelector('button[type=submit]').disabled)checkbox.click();})()""")
    user.js("""((a,p)=>{
        for(let [selector,v] of [['input[placeholder="ID Number"]',a],['input[type=password]',p]]){
          let el=document.querySelector(selector);el.value=v;el.dispatchEvent(new Event('input',{bubbles:true}));
        }
    })("""+json.dumps(user.alias)+','+json.dumps(user.pw)+')')
    wait(user,"!document.querySelector('button[type=submit]').disabled")
    user.js("document.querySelector('button[type=submit]').click()")
    check_text(user,'Sign Out')
    log('ERP Angular login and employee bootstrap')
def gateway(user,n):
    code=user.js("""((username,password)=>fetch('/api/Auth/UserLogin',{method:'POST',headers:{'Content-Type':'application/json'},
      body:JSON.stringify({username,password})}).then(r=>r.status))("""+json.dumps(aliases[n])+','+json.dumps(passwords[aliases[n]])+")")
    assert code==200
def read(user,view,ok=True,**kw):
    return user.send('inventory',ok,view=view,**kw)
def ui(user):
    user.c('Page.bringToFront')
    nav(user,'/erp#/superadmin')
    check_text(user,'Employee accounts')
    for i,word in [(1,'Search'),(2,'Capability'),(3,'My receipts')]:
        user.js("document.querySelectorAll('cl-inventory nav button')["+str(i)+"].click()")
        check_text(user,word)
        wait(user,"!!document.querySelector('cl-inventory tbody tr')")
        if i==1:
            user.js("""(()=>{const x=document.querySelector('input[name=search]');x.value='SA00005';
             x.dispatchEvent(new Event('input',{bubbles:true}));document.querySelector('cl-inventory button[type=submit]').click()})()""")
            wait(user,"document.querySelectorAll('cl-inventory tbody tr').length===1 && document.querySelector('cl-inventory tbody').innerText.includes('SA00005')")
            user.js("document.querySelector('cl-inventory tbody button').click()")
            check_text(user,'Back to accounts')
            user.js("Array.from(document.querySelectorAll('cl-inventory button')).find(x=>x.textContent.includes('Sessions and access')).click()")
            check_text(user,'Identity matched')
            user.js("Array.from(document.querySelectorAll('cl-inventory button')).find(x=>x.textContent.includes('Refer to ERP support')).click()")
            check_text(user,'Affected logins')
            log('employee details, verified access controls and referral preview')
    assert user.js("location.pathname==='/erp' && location.hash==='#/superadmin'")
    user.c('Page.reload')
    check_text(user,'Employee accounts')
    log('Angular overview, employee details, Director, own receipts and refresh')
employee='SA00005'
def inspect(user,alias=employee):
    return user.send('manage',view='inspect',alias=alias)
def preview(user,action,alias=employee,ok=True,**extra):
    return user.send('manage',ok,view='prepare',alias=alias,id=uid(),action=action,reason='Security',**extra)
def payload(r,step):
    kw=dict(alias=r['employee'],id=r['id'],action=r['operation'],reason=r['reason'],step=step)
    if r['selected']:kw.update(selection=r['selected'])
    return kw
def approve(user,r,step='commit',ok=True):
    kw=payload(r,step)
    user.c('Page.bringToFront')
    if not ok:return user.send('manage',False,view='challenge',password=user.pw,**kw)
    for _ in range(3):
        result=user.js("""(async(d,password)=>{
          const raw=await send('manage',{...d,password,view:'challenge'});
          const key=await navigator.credentials.get({publicKey:PublicKeyCredential.parseRequestOptionsFromJSON(raw)});
          return send('manage',{...d,view:'execute',credential:JSON.stringify(key.toJSON())});
        })("""+json.dumps(kw)+','+json.dumps(user.pw)+").catch(e=>e.name)")
        if result!='NotAllowedError':break
    assert isinstance(result,dict),(step,result)
    return result
def login(u,ok=True):
    status=u.js("""((username,password)=>fetch('/api/Auth/UserLogin',{method:'POST',headers:{'Content-Type':'application/json'},
      body:JSON.stringify({username,password})}).then(async r=>{if(r.ok)window.fixtureAccess=(await r.json()).data.accessToken;return r.status;}))("""+json.dumps(employee)+','+json.dumps(ordinary)+")")
    assert status==(200 if ok else 403),status
def live(u):
    u.c("Page.bringToFront")
    return u.js("fetch('/api/Auth/UserInfo',{headers:{Authorization:'Bearer '+window.fixtureAccess}}).then(r=>r.status)")
def acceptance():
    first,second,off,c1,c2,guide,third=[User(i) for i in range(7)]
    for person in [off,c1,c2,guide]:
        assert command('trust',person.n,uid())
        person.setup()
        person.enter()
        person.send('manage',False,view='inspect',alias=employee)
    for person,op in [(first,'bootstrap'),(second,'successor'),(third,'successor')]:
        assert command(op,person.n,off.act(op,person.n))
        person.setup()
    for person in [first,second,third]:
        gateway(person,person.n)
        person.enter()
    log('three administrators, independent official, Guidance and two custodians')
    first.send('manage',False,view='inspect',alias=first.alias)
    for alias in [off.alias,c1.alias,guide.alias,second.alias,'STUDENT']:
        preview(first,'emergency',alias,False)
    for row in p.query(db,"select EmployeeId from auth.Account where EmployeeId is not null and state in ('PENDING','DISABLED')"):
        preview(first,'suspend',row[0],False)
    student=val("select top 1 StudentId from auth.Account where StudentId is not null")
    preview(first,'suspend',str(student),False)
    a,b2=User(0),User(0)
    login(a);login(b2)
    items=inspect(first)['logins']
    assert len(items)==2 and live(a)==live(b2)==200
    run('DENY INSERT ON sa02.AccessEvent TO sa02_host')
    try:
        preview(first,'all',ok=False)
        assert live(a)==live(b2)==200
    finally:run('GRANT INSERT ON sa02.AccessEvent TO sa02_host')
    log('audit outage blocks preview with both sessions intact')
    single=preview(first,'one',selection=items[0]['reference'])
    assert approve(first,single)['status']=='Completed'
    assert sorted([live(a),live(b2)])==[200,403]
    assert first.send('manage',view='execute',**payload(single,'commit'))['status']=='Completed'
    bad=payload(single,'commit');bad.update(reason='Device')
    first.send('manage',False,view='execute',**bad)
    second.send('manage',False,view='receipt',id=single['id'])
    approve(off,single,'review')
    log('selected cutoff, sibling preserved, receipt replay, conflict, privacy and review')
    stale=preview(first,'all')
    a,b2=(a,b2) if live(a)==200 else (b2,a)
    login(b2)
    approve(first,stale,ok=False)
    r=preview(first,'all')
    assert approve(first,r)['status']=='Completed'
    assert live(a)==live(b2)==403
    login(a)
    assert approve(first,preview(first,'refer'))['status']=='Referred' and live(a)==200
    log('new session invalidates preview, revoke all, fresh access and referral')
    def routine(action,alias=employee):
        r=preview(first,action,alias)
        assert approve(first,r,'submit')['status']=='Pending'
        approve(first,r,'approve',False)
        if r['care']:
            approve(off,r,'approve',False)
            guide.js('refresh()')
            check_text(guide,'I verified continuity')
            approve(guide,r,'ack')
        off.js('refresh()')
        check_text(off,'Access reviews')
        assert approve(off,r,'approve')['status']=='Approved'
        assert approve(first,r)['status']=='Completed'
        return r
    r=preview(first,'suspend')
    approve(first,r,'submit')
    approve(off,r,'reject')
    approve(first,r,ok=False)
    assert live(a)==200
    routine('suspend')
    assert live(a)==403
    login(b2,False)
    routine('reinstate')
    assert live(a)==403
    login(a)
    log('rejection, separate approval, suspension, denied login, reinstatement and fresh login')
    director=val("""select top 1 a.EmployeeId from auth.Account a join clauth.DirectorDesignation d
        on d.AccountId=a.AccountId where d.RevokedUtc is null and a.State='ACTIVE'""")
    assert routine('suspend',director)['director']
    routine('reinstate',director)
    log('Director plan requires independent Guidance acknowledgement')
    counselor=val("""select top 1 a.EmployeeId from auth.Account a join clauth.ResponsibilityPeriod r
        on r.EmployeeId=a.EmployeeId collate Latin1_General_100_BIN2 where a.State='ACTIVE' and a.EmployeeId<>?
        order by r.EffectiveTo desc""",director)
    assert routine('suspend',counselor)['care']
    routine('reinstate',counselor)
    log('Counselor continuity verified')
    r=preview(first,'emergency')
    p.run(legacy,'DENY EXECUTE ON sa04.Cutoff TO sa03_gateway')
    try:
        assert approve(first,r)['status']=='Reconciling'
        assert live(a)==403
        for _ in range(3):
            assert retry(r)=='Reconciling'
        assert val("select count(*) from sa02.AccessEvent where RequestId=? and Outcome='Escalated'",r['id'])==1
    finally:p.run(legacy,'GRANT EXECUTE ON sa04.Cutoff TO sa03_gateway')
    assert retry(r)=='Completed'
    approve(off,r,'review')
    routine('reinstate')
    log('secondary cutoff unavailable, immediate denial, escalation, safe retry and emergency review')
    blocked=preview(third,'suspend')
    approve(third,blocked,'submit')
    approve(off,blocked,'approve')
    r=preview(first,'contain',third.alias)
    assert approve(first,r)['status']=='Completed'
    third.send('manage',False,view='inbox')
    approve(third,blocked,ok=False)
    preview(first,'contain',second.alias,False)
    approve(off,r,'review')
    routine('reinstate',third.alias)
    log('privileged containment, quorum floor and independently approved release')
    ui(first)
def retry(r):
    return subprocess.run(exe+['reconcile','Portal',r['id']],capture_output=True,text=True,check=True,timeout=30).stdout.strip()

if __name__=='__main__':
    with environment() as b:
        b.socket.settimeout(75)
        if smoke:
            u=User(0)
            erp(u)
            nav(u,'/erp#/superadmin')
            check_text(u,'Sign In')
            assert u.js("location.pathname==='/erp'")
            u.c('Page.reload')
            wait(u,"!!document.querySelector('input[type=password]')")
            assert u.js("location.pathname==='/erp'")
            log('direct guarded route denied before MFA and ERP refresh preserved')
        else:acceptance()
