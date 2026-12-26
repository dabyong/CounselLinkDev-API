using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.DataProtection;
using CounselLink.Erp.Auth;
using Pilot;
using static Pilot.Unit;

const string origin="https://localhost:56914", cookie="__Host-CounselLinkSA02";
var passwords=new Passwords();
if(args is ["hash-fixture"])
{
    // Private pipe to the disposable fixture loader only.
    while(Console.ReadLine() is string line)Console.WriteLine(passwords.Hash(line));
    return;
}
if(args is [string kind,string action,string account,string reference,"TECHNICAL","WITNESSED"])
{
    try
    {
        using var unit=new Unit(kind,true);
        unit.Local(action,Guid.Parse(account),Guid.Parse(reference));
        unit.Save();
        Console.WriteLine("Recorded");
    }
    catch(Exception e){Console.Error.WriteLine(e.GetType().Name);Environment.ExitCode=1;}
    return;
}
if(args is not ["serve","Mutation" or "Concurrency" or "Acceptance"])return;
var builder=WebApplication.CreateBuilder();
builder.Logging.ClearProviders();
builder.Configuration.Sources.Clear();
using var rsa=RSA.Create(2048);
var certificate=new CertificateRequest("CN=localhost",rsa,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1);
var san=new SubjectAlternativeNameBuilder();
san.AddDnsName("localhost");
certificate.CertificateExtensions.Add(san.Build());
using var temporary=certificate.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1),DateTimeOffset.UtcNow.AddHours(5));
// Windows Schannel requires an imported private key handle. Do not persist a PFX.
using var tls=X509CertificateLoader.LoadPkcs12(temporary.Export(X509ContentType.Pfx),(string?)null);
File.WriteAllText("loopback.pem",tls.ExportCertificatePem());
builder.WebHost.ConfigureKestrel(server=>{
    server.Limits.MaxRequestBodySize=32768;
    server.Listen(System.Net.IPAddress.Loopback,56914,b=>b.UseHttps(tls));
});
builder.Services.AddDataProtection().UseEphemeralDataProtectionProvider().SetApplicationName("CounselLink.SA02");
builder.Services.AddScoped<Store>();
builder.Services.AddScoped<IUserStore<PasskeyAccount>>(s=>s.GetRequiredService<Store>());
builder.Services.AddIdentityCore<PasskeyAccount>().AddSignInManager();
builder.Services.Configure<IdentityPasskeyOptions>(o=>{
    o.ServerDomain="localhost";
    o.UserVerificationRequirement="required";
    o.AuthenticatorTimeout=TimeSpan.FromMinutes(2);
    o.ValidateOrigin=r=>ValueTask.FromResult(r.Origin==origin);
});
var app=builder.Build();
var gate=new SemaphoreSlim(1);
var sessions=new Dictionary<string,Browser>();
string Token()=>Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
var page=File.ReadAllText("entry.html");
var script=File.ReadAllText("entry.js");
app.Use(async (h,next)=>{
    h.Response.Headers.CacheControl="no-store";
    h.Response.Headers.ContentSecurityPolicy="default-src 'self'; frame-ancestors 'none'; base-uri 'none'; form-action 'none'; style-src 'self' 'unsafe-inline'";
    h.Response.Headers["Referrer-Policy"]="no-referrer";
    if(!h.Request.IsHttps || h.Request.Host.Value!="localhost:56914" || h.Request.QueryString.HasValue)
    {h.Response.StatusCode=403;return;}
    await next();
});
app.MapGet("/",()=>Results.Content(page,"text/html"));
app.MapGet("/entry.js",()=>Results.Content(script,"text/javascript"));
app.MapPost("/pilot",async Task<IResult> (HttpContext h,Store store,IPasskeyHandler<PasskeyAccount> handler)=>{
    if(h.Request.Headers.Origin!=origin || !h.Request.HasJsonContentType())return Results.StatusCode(403);
    Input? input;
    try{input=await h.Request.ReadFromJsonAsync<Input>();}
    catch{return Results.StatusCode(400);}
    if(input==null)return Results.StatusCode(400);
    await gate.WaitAsync();
    try
    {
        foreach(var old in sessions.Where(x=>x.Value.End<=DateTime.UtcNow).ToArray())sessions.Remove(old.Key);
        var handle=h.Request.Cookies[cookie]??"";
        var browser=sessions.GetValueOrDefault(handle);
        void Rotate(Browser next)
        {
            sessions.Remove(handle);
            handle=Token();
            sessions.Add(handle,next);
            h.Response.Cookies.Append(cookie,handle,new(){HttpOnly=true,Secure=true,SameSite=SameSiteMode.Strict,Path="/"});
        }
        if(input.Op=="init")
        {
            if(browser==null)
            {
                Require(sessions.Count<256);
                Rotate(browser=new(Token(),null));
            }
            return Results.Json(new{browser.Csrf});
        }
        if(browser==null || h.Request.Headers["X-SA02"]!=browser.Csrf)throw new Denied();
        using var u=new Unit(args[1]);
        if(input.Op=="login")
        {
            var person=u.Password(input.Alias,input.Password,passwords);
            if(browser.Login!=null)u.Logout(browser.Login,true);
            var login=u.Start(person);
            u.Save();
            Rotate(new(Token(),login));
            return Results.Json(new{session=login.Id});
        }
        var t=browser.Login??throw new Denied();
        if(input.Op is "logout" or "exit")
        {
            u.Logout(t,input.Op=="logout");
            u.Save();
            sessions.Remove(handle);
            h.Response.Cookies.Delete(cookie,new(){Secure=true,Path="/"});
            return Results.Json(new{ok=true});
        }
        var actor=u.People[t.Actor];
        var profile=u.P(t.Actor);
        if(input.Op=="status")
        {
            bool active=profile.Active==t.Id;
            u.Check(t,active);
            if(!active)Require(!u.WasPrivileged(t.Id));
            var admin=active && actor.Duty=="ADMIN" && u.Quorum("ADMIN") && u.Quorum("CUSTODIAN");
            return Results.Json(new{active,admin,duty=active?actor.Duty:null,profile.Mode,
                seconds=active?(int)(profile.Idle-u.Now).TotalSeconds:0,session=t.Id,alias=actor.Alias});
        }
        if(input.Op=="receipt")
        {
            u.Check(t,true);
            return Results.Json(new{recorded=u.HasReceipt(t.Actor,input.Id)});
        }
        u.Allowed(actor.Alias);
        if(input.Op=="review")
        {
            browser.Pending=null;
            var intent=u.Review(t,input.Action,input.Alias,input.Id);
            browser.Review=intent;
            return Results.Json(new{intent.Id,intent.Action,intent.Version,intent.Case,target=input.Alias,scope="TECHNICAL"});
        }
        var i=browser.Review??throw new Denied();
        Require(i.Id==input.Id && i.Ticket==t);
        var user=new PasskeyAccount(t.Actor);
        store.Actor=t.Actor;
        store.Allowed=i.Action=="test"?[profile.Pending!]:profile.Keys;
        if(input.Op=="begin")
        {
            u.Validate(i);
            browser.Pending=null;
            if(i.Action is not ("enter" or "register" or "test"))u.Password(actor.Alias,input.Password,passwords);
            if(i.Action=="register")
            {
                var opt=await handler.MakeCreationOptionsAsync(new(){Id=t.Actor.ToString("D"),Name=actor.Alias,DisplayName=actor.Alias},h);
                browser.Pending=new(opt.AttestationState??throw new Denied(),u.Now.AddMinutes(2));
                return Results.Content(opt.CreationOptionsJson,"application/json");
            }
            var request=await handler.MakeRequestOptionsAsync(user,h);
            browser.Pending=new(request.AssertionState??throw new Denied(),u.Now.AddMinutes(2));
            return Results.Content(request.RequestOptionsJson,"application/json");
        }
        Require(input.Op=="finish");
        var challenge=browser.Pending??throw new Denied();
        browser.Review=null;
        browser.Pending=null;
        Require(challenge.End>u.Now);
        u.Validate(i);
        UserPasskeyInfo? key=null;
        if(i.Action=="register")
        {
            var r=await handler.PerformAttestationAsync(new(){HttpContext=h,AttestationState=challenge.State,CredentialJson=input.Credential});
            if(r.Succeeded && r.UserEntity.Id==t.Actor.ToString("D"))key=r.Passkey;
        }
        else
        {
            var r=await handler.PerformAssertionAsync(new(){HttpContext=h,AssertionState=challenge.State,CredentialJson=input.Credential});
            if(r.Succeeded && r.User.Id==t.Actor)key=r.Passkey;
        }
        if(key==null || !key.IsUserVerified)u.Fail(actor.Alias);
        u.Apply(i,key!);
        u.Save();
        if(i.Action=="enter")Rotate(new(Token(),t));
        return Results.Json(new{ok=true,i.Id});
    }
    catch(Exception ex)
    {
        if(ex is not Denied)Console.Error.WriteLine(ex is Microsoft.Data.SqlClient.SqlException sql?"SQL "+sql.Number:ex.GetType().Name);
        return Results.StatusCode(403);
    }
    finally {gate.Release();}
});
app.Run();

sealed record Input(string Op,string Alias="",string Password="",string Action="",Guid Id=default,string Credential="");
sealed record Challenge(string State,DateTime End);
sealed record Browser(string Csrf,Ticket? Login)
{
    public DateTime End {get;}=DateTime.UtcNow.AddHours(4);
    public Intent? Review;
    public Challenge? Pending;
}
