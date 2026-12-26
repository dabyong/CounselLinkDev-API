"""Guarded one-run browser acceptance. Never write secrets or browser profiles to the worktree."""
from install import p,here,verify
from pathlib import Path
import json,sys,tempfile,subprocess,shutil,secrets,time,runpy,uuid,hashlib
from concurrent.futures import ThreadPoolExecutor
from contextlib import contextmanager
import ssl,socket
local=here.parents[4]
Browser=runpy.run_path(str(local/'Phase-5E/Browser-Control.py'))['Browser']
origin='https://localhost:56914'
exe=['dotnet',str(local/'SA-02/build/CL-ERP-API/bin/Release/net10.0/CounselLink.ERP.API.dll')]
kind=sys.argv[1]
db=p.connection(kind)
verify(db)
def uid():return str(uuid.uuid4())
def log(msg):print('PASS',msg,flush=True)
def val(q,*args):return p.val(db,q,*args)
def run(q,*args):p.run(db,q,*args)
def protected():
    tables=['dbo.Appointment','dbo.CounselingSession','dbo.SessionFollowUp','dbo.StudentAssessment',
        'clauth.DirectorDesignation','clauth.PermissionGrant','clauth.ResponsibilityPeriod',
        'auth.Passkey','auth.Account','directory.EmployeeServicePeriod','clauth.DirectConfirmedTransfer']
    return {t:val("""select hashbytes('SHA2_256',string_agg(convert(varchar(max),h,2),'') within group(order by h))
              from (select hashbytes('SHA2_256',(select t.* for json path,include_null_values,without_array_wrapper)) h from """+t+" t) as fingerprints") for t in tables}
accounts=dict(p.query(db,'select Alias,convert(varchar(36),AccountId) from sa02.Binding'))
aliases=sorted(accounts)
passwords={a:secrets.token_urlsafe(32) for a in aliases}
def command(action,n,ref):
    r=subprocess.run(exe+[kind,action,accounts[aliases[n]],ref,'TECHNICAL','WITNESSED'],capture_output=True,timeout=25)
    if r.returncode and r.stderr.strip() not in (b'Denied',b'InvalidOperationException'):
        raise AssertionError('operator refused '+str(r.stderr[:40] if len(r.stderr)<45 else b'host failure'))
    return r.returncode==0
@contextmanager
def environment():
    assert not val('select Enabled from sa01.Installation')
    assert not val('select count(*) from sa02.Alert')
    before=protected()
    with tempfile.TemporaryDirectory(prefix='SA02-',ignore_cleanup_errors=True) as work:
        folder=Path(work)
        for file in ['entry.js','entry.html']:shutil.copyfile(here/file,folder/file)
        hashed=subprocess.run(exe+['hash-fixture'],input='\n'.join(passwords.values())+'\n',capture_output=True,text=True,check=True).stdout.splitlines()
        assert len(hashed)==len(aliases)==5
        run('BEGIN TRANSACTION')
        for a,h in zip(aliases,hashed):
            run("""IF EXISTS(SELECT 1 FROM auth.Credential WHERE AccountId=?)
                UPDATE auth.Credential SET PasswordHash=?,ChangedUtc=SYSUTCDATETIME() WHERE AccountId=?
                ELSE INSERT auth.Credential(AccountId,PasswordHash,ChangedUtc) VALUES(?,?,SYSUTCDATETIME())""",accounts[a],h,accounts[a],accounts[a],h)
        run('UPDATE sa01.Installation SET Enabled=1 WHERE Id=1')
        run('COMMIT')
        host=browser=None
        try:
            host=subprocess.Popen(exe+['serve',kind],cwd=folder,creationflags=subprocess.CREATE_NO_WINDOW,stdout=subprocess.DEVNULL)
            for _ in range(80):
                if (folder/'loopback.pem').exists():break
                time.sleep(.1)
            ctx=ssl.SSLContext(ssl.PROTOCOL_TLS_CLIENT)
            ctx.load_verify_locations(str(folder/'loopback.pem'))
            for _ in range(120):
                assert host.poll() is None
                try:
                    with socket.create_connection(('127.0.0.1',56914),timeout=4) as raw:
                        with ctx.wrap_socket(raw,server_hostname='localhost') as tls:
                            tls.sendall(b'GET / HTTP/1.1\r\nHost: localhost:56914\r\nConnection: close\r\n\r\n')
                            assert b'200 OK' in tls.recv(256)
                    break
                except ConnectionRefusedError:time.sleep(.2)
            else:raise AssertionError('listener')
            log('exact origin and pinned ephemeral certificate')
            browser=Browser(folder,origin)
            yield browser
        finally:
            run('IF @@TRANCOUNT>0 ROLLBACK')
            run('UPDATE sa01.Installation SET Enabled=0 WHERE Id=1')
            if host:host.terminate();host.wait(8)
            if browser:browser.close()
            verify(db)
            assert not val('select Enabled from sa01.Installation')
            assert before==protected()
            log('switch off, pinned SQL, 11 protected tables unchanged')
class User:
    def __init__(self,n):
        self.n=n
        self.alias=aliases[n]
        self.pw=passwords[self.alias]
        self.ctx=b.call('Target.createBrowserContext')['browserContextId']
        self.tab=b.tab(self.ctx)
        self.c('WebAuthn.enable')
        nav=self.c('Page.navigate',{'url':origin+'/'})
        assert 'errorText' not in nav,nav.get('errorText')
        b.wait(self.tab,"typeof csrf==='string' && !!csrf")
        self.keys=[]
        self.current=None
    def c(self,method,args=None):return b.call(method,args,self.tab)
    def js(self,js):return b.evaluate(self.tab,js)
    def send(self,op,ok=True,**kw):
        v=self.js('send('+json.dumps(op)+','+json.dumps(kw)+').catch(()=>false)')
        assert (bool(v) if ok else v is False), 'unexpected '+op+' outcome, user '+str(self.n)
        if ok and op in ('login','logout','exit','finish'):self.js('init()')
        return v
    def login(self):
        self.session=self.send('login',alias=self.alias,password=self.pw)['session']
        assert not self.send('status')['active']
    def choose(self,index):
        for i,k in enumerate(self.keys):
            self.c('WebAuthn.setAutomaticPresenceSimulation',{'authenticatorId':k,'enabled':i==index})
        self.current=index
    def device(self):
        self.keys.append(self.c('WebAuthn.addVirtualAuthenticator',{'options':{'protocol':'ctap2','transport':'usb',
            'hasResidentKey':True,'hasUserVerification':True,'isUserVerified':True,'automaticPresenceSimulation':True}})['authenticatorId'])
        self.choose(len(self.keys)-1)
    def review(self,action,target=None,ok=True):
        return self.send('review',ok,action=action,alias=aliases[target] if target!=None else self.alias,id=uid())
    def act(self,action,target=None):
        intent=self.review(action,target)
        for _ in range(3):
            result=self.js('perform('+json.dumps(intent)+','+json.dumps(self.pw)+').then(v=>v.ok).catch(e=>e.name)')
            if result!='NotAllowedError':break
            time.sleep(.5)
        assert result is True, (action,self.n,result)
        self.js('init()')
        self.send('finish',False,id=intent['id'])
        return intent['id']
    def enroll(self):
        self.login()
        self.review('register',ok=False)
        assert command('supervise',self.n,self.session)
        self.device()
        self.act('register')
        self.act('test')
        self.review('register',ok=False)
    def setup(self):
        self.enroll()
        self.review('enter',ok=False)
        self.spare=User(self.n)
        self.spare.enroll()
        log('two supervised devices tested for subject '+str(self.n))
    def enter(self,index=0):
        self.login()
        self.choose(index)
        self.act('enter')
        assert self.send('status')['active']
def acceptance():
    global users
    users=[User(i) for i in range(5)]
    first,second,official,c1,c2=users
    first.send('status',False)
    first.send('review',False,action='enter',alias=first.alias,id=uid())
    assert not val("""select count(*) from sa02.Binding b join auth.Account a on a.AccountId=b.AccountId
        where a.StudentId is not null or exists(select 1 from clauth.DirectorDesignation d
        where d.EmployeeID=a.EmployeeId collate Latin1_General_100_BIN2) or exists(select 1 from clauth.ResponsibilityPeriod r
        where r.EmployeeID=a.EmployeeId collate Latin1_General_100_BIN2)""")
    log('anonymous direct access denied, role and account separation')
    for u in [official,c1,c2]:
        assert command('trust',u.n,uid())
        u.setup()
        u.enter()
    log('independent official and custodians')
    assert not command('bootstrap',0,uid())
    premature=official.act('bootstrap',0)
    official.send('exit')
    assert not command('bootstrap',0,premature)
    official.enter()
    ref=official.act('bootstrap',0)
    assert not command('bootstrap',1,ref)
    with ThreadPoolExecutor(2) as pool:
        assert sorted(pool.map(lambda _:command('bootstrap',0,ref),[1,2]))==[False,True]
    assert official.send('receipt',id=ref)['recorded']
    first.setup()
    first.login()
    first.review('enter',ok=False)
    official.review('bootstrap',1,False)
    assert command('successor',1,official.act('successor',1))
    second.enroll()
    parallel=User(1)
    parallel.enroll()
    first.enter()
    second.enter()
    assert first.send('status')['admin']
    parallel.enter()
    second.send('status',False)
    second.review('enter',ok=False)
    second.enter()
    parallel.send('status',False)
    assert second.js("document.cookie==='' && !sessionStorage.length && !localStorage.length")
    assert second.js("fetch('/pilot',{method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify({op:'status'})}).then(r=>r.status)") == 403
    log('independent browser replacement, stale sessions denied, CSRF and storage checks')
    assert val("""declare @v bigint=(select Revision from sa01.AccessState where AccountId=?),@r uniqueidentifier=newid();
        exec sa01.Command ?,?,@v,'ENTER',@r""",accounts[first.alias],first.session,accounts[first.alias])=='allowed'
    log('SA-01 authority accepted browser-issued session')
    log('single bootstrap winner, stale decision refused, second appointment and admin entry')
    first.review('recover',1,False)
    first.review('assign',1,False)
    first.review('restore',0,False)
    first.send('exit')
    first.send('status',False)
    original=first
    first=original.spare
    first.enter()
    first.send('logout')
    assert val('select count(*) from auth.Session where SessionId=? and RevokedUtc is not null',first.session)==1
    first.enter()
    official.act('permit',0)
    first.login()
    first.choose(0)
    first.act('replace')
    first.send('status',False)
    first=User(0)
    first.enroll()
    first.enter()
    log('exit, ERP logout, verified spare and approved selective replacement')
    c1.act('recover',0)
    first.send('status',False)
    c1.review('recover',0,False)
    first.login()
    assert not command('supervise',0,first.session)
    c2.act('recover',0)
    first=User(0)
    first.setup()
    first.login()
    first.review('enter',ok=False)
    official.review('restore',0,False)
    first.choose(0)
    first.act('confirm')
    official.act('restore',0)
    first.enter()
    assert first.send('status')['admin']
    log('two-custodian containment, re-enrollment and independent restoration')
    run('update sa01.Installation set Enabled=0')
    first.send('status',False)
    run('update sa01.Installation set Enabled=1')
    # Simulate a departure by ending only the synthetic technical appointment.
    run("UPDATE sa01.Appointment SET RevokedUtc=SYSUTCDATETIME() WHERE AccountId=?",accounts[second.alias])
    second.send('status',False)
    assert not first.send('status')['admin']
    second.send('logout')
    log('departed administrator denied and routine quorum closed')
    for pause in [.4,.65,1.1,2.1,0]:
        second.send('login',False,alias=second.alias,password=secrets.token_urlsafe(20))
        time.sleep(pause)
    second.send('login',False,alias=second.alias,password=second.pw)
    assert val("select count(*) from sa02.Alert where EventCode='COOLDOWN'")==1
    log('switch outage, progressive failure and cooldown')
    # Shorten existing server-side limits only. Never mint or extend a login in SQL.
    for user,field in [(c1,'Idle'),(c2,'Limit')]:
        assert user.send('status')['active']
        path='$.Profiles."'+accounts[user.alias].lower()+'".'+field
        assert val("select json_value(Body,?) from sa02.Registry",path)
        run("update sa02.Registry set Body=json_modify(Body,?,convert(varchar(33),dateadd(second,-1,sysutcdatetime()),126))",path)
        user.send('status',False)
    log('server-side idle and absolute expiry refusals')
    time.sleep(4.2)
    official.login()
    review=official.review('enter')
    official.send('begin',id=review['id'])
    time.sleep(122)
    official.send('finish',False,id=review['id'])
    assert not val("select count(*) from sa02.Alert where RequestId=?",review['id'])
    log('elapsed challenge rejected without receipt')
if __name__=='__main__':
    with environment() as b:acceptance()
