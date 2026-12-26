"""Build isolated host from accepted SA-02 with an explicit integration overlay."""
from install import auth,here,digest
from pathlib import Path
import shutil
local=here.parents[4]
folder=local/'SA-03/build'
def change(s,old,new):
    if s.count(old)!=1:raise ValueError('source drift '+old[:30])
    return s.replace(old,new)
def overlay():
    api=folder/'CL-ERP-API'
    api.mkdir(parents=True,exist_ok=True)
    for name in ['Control.cs','Store.cs']:shutil.copyfile(auth/name,api/name)
    state=(auth/'State.cs').read_text()
    state=state[:state.index('        int number=kind')] + '''        Require(kind=="Portal");
        int number=90;
        var digest=Package;
''' + state[state.index('        string name="CounselLink_SA02_'):]
    (api/'State.cs').write_text(state.replace('SA02','SA03'))
    s=(auth/'Program.cs').read_text()
    s=change(s,'"Mutation" or "Concurrency" or "Acceptance"','"Portal"')
    s=change(s,'var page=File.ReadAllText','var gateway=new Gateway();\nvar page=File.ReadAllText')
    s=change(s,"base-uri 'none';","base-uri 'self'; img-src 'self' data: blob:; font-src 'self' data:;")
    s=change(s,'app.MapGet("/",', '''gateway.Map(app,gate,passwords,sessions);
var erp=Path.GetFullPath("ui");
app.UseStaticFiles(new StaticFileOptions{FileProvider=new Microsoft.Extensions.FileProviders.PhysicalFileProvider(erp),
    OnPrepareResponse=ctx=>ctx.Context.Response.Headers.CacheControl="no-store"});
app.MapGet("/erp",()=>Results.File(Path.Combine(erp,"index.html"),"text/html"));
app.MapGet("/",''')
    s=change(s,'    await gate.WaitAsync();','    Guid? auditActor=null;\n    await gate.WaitAsync();')
    s=change(s,'        using var u=new Unit(args[1]);','''        auditActor=browser.Login?.Actor;
        using var u=new Unit(args[1]);''')
    s=change(s,'            var login=u.Start(person);','''            var login=u.Start(person);
            Guid? link=null;
            if(person.Duty=="ADMIN" && u.Live(person) && u.Quorum("ADMIN") && u.Quorum("CUSTODIAN"))
            {
                var g=gateway.Check(h);
                Require(u.Candidate(g) && g.Account==person.AccountId);
                link=g.Session;
            }''')
    s=change(s,'Rotate(new(Token(),login));','Rotate(new(Token(),login){Parent=link});')
    s=change(s,'            sessions.Remove(handle);\n            h.Response.Cookies.Delete','''            sessions.Remove(handle);
            if(input.Op=="logout" && browser.Parent!=null)gateway.End(h);
            h.Response.Cookies.Delete''')
    s=change(s,'        if(input.Op=="status")','''        if(input.Op=="inventory")
        {
            Require(browser.Parent!=null);
            return u.Read(t,gateway.Check(h,browser.Parent),input);
        }
        if(browser.Parent!=null)
        {
            var linked=gateway.Check(h,browser.Parent);
            Require(linked.Account==t.Actor && linked.Employee==actor.Alias);
        }
        if(input.Op=="status")''')
    s=change(s,'        var user=new PasskeyAccount(t.Actor);','''        if(i.Action=="enter" && actor.Duty=="ADMIN")Require(browser.Parent!=null);
        var user=new PasskeyAccount(t.Actor);''')
    s=change(s,'Rotate(new(Token(),t));','Rotate(new(Token(),t){Parent=browser.Parent});')
    s=change(s,'        if(ex is not Denied)','''        if(input.Op=="inventory")Unit.Refused(auditActor);
        if(ex is not Denied)''')
    s=change(s,'string Credential="");','''string Credential="",
    string View="",string Search="",string State="",string Role="",int Page=0,int Size=20,bool Interaction=false);''')
    s=change(s,'    public Intent? Review;', '    public Guid? Parent;\n    public Intent? Review;')
    (api/'Program.cs').write_text(s)
    if digest.hex() not in (here/'Inventory.cs').read_text():raise ValueError('SQL pin')
def assets(work):
    html=(auth/'entry.html').read_text()
    html=change(html,'<h1>Superadmin sign-in</h1>','''<h1>Superadmin sign-in</h1>
<a href="/erp#/login">ERP sign-in</a> · <a id="inventory" hidden href="/erp#/superadmin">Open Superadmin</a>''')
    script=(auth/'entry.js').read_text()
    script=change(script,"  state=reviewed=null;","  state=reviewed=null; el('inventory').hidden=true;")
    script=change(script,'  if(state.active){',"""  el('inventory').hidden=!state.admin;
  if(state.active){""")
    script=change(script,"  el('message').textContent='Recorded '+result.id;","""  if(state && state.admin)location.assign('/erp#/superadmin');
  el('message').textContent='Recorded '+result.id;""")
    (work/'entry.html').write_text(html,encoding='utf8')
    script=change(script,"await send(id);await refresh();","await send(id);new BroadcastChannel('cl-sa03').postMessage(id);await refresh();")
    script=change(script,"  await send('login',{alias:el('alias').value.trim(),password});","  await send('login',{alias:el('alias').value.trim(),password}); new BroadcastChannel('cl-sa03').postMessage('switch');")
    (work/'entry.js').write_text(script,encoding='utf8')
    shutil.copytree(local/'SA-03/ERP/dist/uslerp',work/'ui',ignore=shutil.ignore_patterns('*.map'))
    index=work/'ui/index.html'
    index.write_text(change(index.read_text(encoding='utf8'),'<base href="./">','<base href="/erp">'),encoding='utf8')
if __name__=='__main__':
    # SA-02's builder re-copies the original Program.cs first, so apply the overlay after staging.
    code=(auth/'build.py').read_text().split("if __name__")[0]
    code=change(code,"    subprocess.run(","    overlay()\n    subprocess.run(")
    ns={'__file__':str(here/'build.py'),'overlay':overlay}
    exec(compile(code,str(auth/'build.py'),'exec'),ns)
    ns['build'](folder)
