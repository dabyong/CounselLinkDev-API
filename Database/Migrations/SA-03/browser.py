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
src=src.replace('SA-02/build','SA-03/build')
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
    nav(user,'/erp#/superadmin')
    check_text(user,'Employee accounts')
    for i,word in [(1,'Search'),(2,'Capability'),(3,'My receipts')]:
        user.js("document.querySelectorAll('cl-inventory nav button')["+str(i)+"].click()")
        check_text(user,word)
        wait(user,"!!document.querySelector('cl-inventory tbody tr')")
        if i==1:
            user.js("document.querySelector('cl-inventory tbody button').click()")
            check_text(user,'Back to accounts')
    assert user.js("location.pathname==='/erp' && location.hash==='#/superadmin'")
    user.c('Page.reload')
    check_text(user,'Employee accounts')
    log('Angular overview, employee details, Director, own receipts and refresh')
def acceptance():
    employee=User(0)
    employee.alias,employee.pw='SA00005',ordinary
    erp(employee)
    assert employee.js("fetch('/api/superadmin/v1/discovery',{headers:{Authorization:'Bearer '+JSON.parse(sessionStorage.getItem('clSyntheticErpToken'))}}).then(r=>r.json()).then(r=>r.candidate)") is False
    nav(employee,'/erp#/superadmin')
    check_text(employee,'Sign In')
    log('ordinary employee discovery and direct route denied')
    first,second,off,c1,c2=[User(i) for i in range(5)]
    read(first,'accounts',False)
    for user in [off,c1,c2]:
        assert command('trust',user.n,uid())
        user.setup()
        user.enter()
        read(user,'overview',False)
    assert command('bootstrap',0,off.act('bootstrap',0))
    first.setup()
    assert command('successor',1,off.act('successor',1))
    second.setup()
    gateway(first,1)
    first.send('login',False,alias=first.alias,password=first.pw)
    log('mismatched immutable identity and non-admin duties denied')
    erp(first)
    wait(first,"!!document.querySelector('a[href=\"/\"]')")
    first.js("document.querySelector('a[href=\"/\"]').click()")
    wait(first,"typeof csrf==='string' && !!csrf")
    first.enter()
    result=read(first,'overview')
    assert result['rows'][0]['Employees']==14 and result['rows'][0]['Departments']==5
    assert result['rows'][0]['Administrators']==2 and result['rows'][0]['Custodians']==2
    staff=read(first,'accounts')['rows']
    assert len(staff)==14 and all('AccountId' not in row for row in staff)
    assert len(read(first,'accounts',size=5,page=2)['rows'])==4
    assert not read(first,'accounts',search='ZZZZZZZ')['rows']
    assert len(read(first,'accounts',state='PENDING')['rows'])==3
    assert len(read(first,'accounts',role='ADMIN')['rows'])==2
    assert len(read(first,'accounts',search='Fic')['rows'])>=5
    for kw in [dict(search='ab'),dict(size=51),dict(page=-1),dict(role='unknown')]:
        read(first,'accounts',False,**kw)
    director=read(first,'directors')['rows']
    assert len(director)==45
    details=read(first,'detail',search=director[0]['EmployeeId'])['terms']
    assert any(x['Status']=='Revoked' for x in details) and any(x['Kind']=='Effective' for x in details)
    s=val('select top 1 StudentId from auth.Account where StudentId is not null')
    assert len(s)==7
    read(first,'student',False,search=s[:3])
    student=read(first,'student',search=s)['rows']
    assert len(student)==1 and set(student[0])=={'Masked','Eligibility','State'} and s not in str(student)
    assert not read(first,'accounts',search=s)['rows']
    read(first,'audit',False)
    own=read(first,'receipts')['rows']
    assert own and all(val('select count(*) from sa02.Alert where Actor=? and RequestId=?',accounts[first.alias],r['Reference'])==1 for r in own)
    log('four projections, masked student, pagination, filters, history, own receipt boundary')
    ui(first)
    peer=User.__new__(User)
    peer.tab=b.tab(first.ctx)
    nav(peer,'/')
    assert read(peer,'session')['permission']=='admin.portal'
    first.c('Page.bringToFront')
    wait(first,"!!document.querySelector('cl-inventory header button')")
    first.js("document.querySelector('cl-inventory header button').click()")
    check_text(first,'Sign Out')
    wait(first,"!!document.querySelector('app-main')")
    read(peer,'overview',False)
    assert first.js("fetch('/api/Auth/UserInfo',{headers:{Authorization:'Bearer '+JSON.parse(sessionStorage.getItem('clSyntheticErpToken'))}}).then(r=>r.status)") == 200
    log('exit removed privileged access in another tab, ERP retained')
    log('stale tab rejected')
    nav(first,'/')
    first.enter()
    p.run(legacy,'update sa03.Switch set Enabled=0')
    try:read(first,'accounts',False)
    finally:p.run(legacy,'update sa03.Switch set Enabled=1')
    assert read(first,'session')
    first.send('logout')
    read(peer,'session',False)
    assert val('select count(*) from auth.Session where SessionId=? and RevokedUtc is not null',first.session)==1
    assert p.val(legacy,'select count(*) from sa03.Parent p join auth.Session s on s.SessionId=p.SessionId where p.AccountId=? and s.RevokedUtc is null',accounts[first.alias])==old_sessions
    log('legacy outage denied, privileged logout revoked both parents')
    erp(second)
    nav(second,'/')
    second.enter()
    assert read(second,'overview')
    assert second.js("fetch('/api/Auth/Logout',{method:'POST',headers:{Authorization:'Bearer '+JSON.parse(sessionStorage.getItem('clSyntheticErpToken'))}}).then(r=>r.status)")==204
    read(second,'accounts',False)
    assert val('select count(*) from auth.Session where SessionId=? and RevokedUtc is not null',second.session)==1
    log('ordinary ERP logout revoked privileged parent')
    # Fresh session, actual MFA and a history traversal, followed by shortening only an existing idle limit.
    gateway(second,1)
    second.js('init()')
    second.enter()
    nav(second,'/erp#/superadmin')
    check_text(second,'Employee accounts')
    second.js("location.hash='#/login'")
    check_text(second,'Sign In')
    second.js('history.back()')
    check_text(second,'Employee accounts')
    log('browser Back rechecked the protected route')
    path='$.Profiles."'+accounts[second.alias].lower()+'".Idle'
    assert val("select json_value(Body,?) from sa02.Registry",path)
    run("update sa02.Registry set Body=json_modify(Body,?,convert(varchar(33),dateadd(second,-1,sysutcdatetime()),126))",path)
    second.js("document.querySelectorAll('cl-inventory nav button')[1].click()")
    wait(second,"location.pathname==='/' && !document.querySelector('cl-inventory')")
    wait(second,"typeof csrf==='string' && !!csrf")
    read(second,'session',False)
    log('expired session cleared protected view and denied fresh reads')
    assert val('select count(*) from sa02.ReadAudit where Allowed=0')>=8
    log('second administrator and redacted read audit')
if __name__=='__main__':
    old_sessions=p.val(legacy,'select count(*) from sa03.Parent p join auth.Session s on s.SessionId=p.SessionId where p.AccountId=? and s.RevokedUtc is null',accounts[aliases[0]])
    with environment() as b:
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
