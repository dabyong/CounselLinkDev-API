using System.Security.Cryptography;
using System.Text.Json;
using Dapper;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.SqlClient;
using CounselLink.Erp.Auth;
using static Pilot.Unit;

namespace Pilot;

// Same-origin fictional ERP adapter. The ordinary bearer alone never creates privileged authority.
sealed class Gateway
{
    const string Cookie="__Host-CounselLinkERP03";
    readonly Dictionary<string,Login> current=[];
    readonly Queue<DateTime> attempts=[];
    public sealed record Login(Guid Session,Guid Account,string Employee,int Generation,string Bearer,DateTime End);
    sealed class Row
    {
        public Guid AccountId {get;set;}
        public int Generation {get;set;}
        public string EmployeeId {get;set;}="";
        public string PasswordHash {get;set;}="";
    }
    sealed record Input(string Username,string Password);
    static string RandomId()=>Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
    internal static SqlConnection Open()
    {
        var db=new SqlConnection($@"Server=lpc:{Environment.MachineName}\SQLEXPRESS;Initial Catalog=CounselLink_SA04C_Login;Integrated Security=True;Encrypt=False;Pooling=False;Connect Timeout=4");
        try
        {
            db.Open();
            Require(db.ExecuteScalar<int>("""
                SELECT COUNT(*) FROM sys.extended_properties WHERE class=0 AND name='CounselLink.SA04CDisposable'
                AND CONVERT(varchar(64),value)='SA04C-Login-ISOLATED' AND DB_ID()=97 AND DB_NAME()='CounselLink_SA04C_Login'
                AND CONNECTIONPROPERTY('net_transport')='Shared memory' AND @@SERVICENAME='SQLEXPRESS'
                AND SERVERPROPERTY('MachineName')=@machine AND EXISTS(SELECT 1 FROM sys.databases WHERE database_id=DB_ID()
                AND compatibility_level=150 AND is_trustworthy_on=0 AND is_db_chaining_on=0)
                """,new{machine=Environment.MachineName})==1);
            db.Execute("EXECUTE AS USER='sa03_gateway' WITH NO REVERT");
            Require(db.ExecuteScalar<bool>("SELECT Enabled FROM sa03.Switch WHERE Package=@digest",new{digest=Unit.Package}));
            return db;
        }
        catch {db.Dispose();throw;}
    }
    public Login Check(HttpContext h,Guid? parent=null)
    {
        var login=current[h.Request.Cookies[Cookie]??""];
        Require(login.End>DateTime.UtcNow && (parent==null || parent==login.Session));
        using var db=Open();
        var r=db.QuerySingle<Row>("EXEC sa03.Live @id",new{id=login.Session});
        Require(r.AccountId==login.Account && r.EmployeeId==login.Employee && r.Generation==login.Generation);
        return login;
    }
    public void End(HttpContext h)
    {
        var handle=h.Request.Cookies[Cookie]??"";
        if(!current.Remove(handle,out var old))return;
        h.Response.Cookies.Delete(Cookie,new(){Secure=true,Path="/"});
        using var db=Open();
        db.Execute("EXEC sa03.CloseParent @id",new{id=old.Session});
    }
    public void Map(WebApplication app,SemaphoreSlim gate,Passwords verifier,Dictionary<string,Browser> sessions)
    {
        app.MapMethods("/api/{**path}",["GET","POST"],async Task<IResult> (HttpContext h,string path)=>{
            if(h.Request.Method=="POST" && h.Request.Headers.Origin!="https://localhost:56914")return Results.StatusCode(403);
            Input? input=null;
            if(path=="Auth/UserLogin" && h.Request.Method=="POST")
            {
                try{input=await h.Request.ReadFromJsonAsync<Input>();}catch{return Results.BadRequest();}
            }
            await gate.WaitAsync();
            try
            {
                void EndLinked()
                {
                    if(current.TryGetValue(h.Request.Cookies[Cookie]??"",out var old))
                    {
                        var peers=sessions.Where(x=>x.Value.Parent==old.Session).ToArray();
                        foreach(var peer in peers)sessions.Remove(peer.Key);
                        try
                        {
                            {
                                using var u=new Unit("Portal");
                                u.EndMirror(old);
                                foreach(var peer in peers)if(peer.Value.Login is Ticket t)u.Logout(t,true);
                                u.Save();
                            }
                        }
                        finally{End(h);}
                    }
                }
                if(input!=null)
                {
                    while(attempts.TryPeek(out var first) && first<DateTime.UtcNow.AddMinutes(-1))attempts.Dequeue();
                    if(attempts.Count>=10)return Results.StatusCode(429);
                    attempts.Enqueue(DateTime.UtcNow);
                    Require(input.Username is {Length:7} && input.Password is {Length:>0 and <=256});
                    using var db=Open();
                    var r=db.QuerySingleOrDefault<Row>("EXEC sa03.Credentials @alias",new{alias=input.Username});
                    Require(verifier.Verify(r?.PasswordHash,input.Password)!=PasswordVerificationResult.Failed &&
                        r!=null && r.EmployeeId==input.Username);
                    EndLinked();
                    var id=Guid.NewGuid();
                    db.Execute("EXEC sa03.OpenParent @id,@actor,@generation",new{id,actor=r!.AccountId,generation=r.Generation});
                    var end=DateTimeOffset.UtcNow.AddHours(8);
                    var key=RandomId();
                    // The existing ERP reads only the middle expiry hint. Match the complete random value server-side.
                    var bearer=RandomId()+"."+Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(new{exp=end.ToUnixTimeSeconds()}))+"."+RandomId();
                    var fresh=new Login(id,r.AccountId,r.EmployeeId,r.Generation,bearer,end.UtcDateTime);
                    try { using var u=new Unit("Portal");u.Link(fresh); }
                    catch {db.Execute("EXEC sa03.CloseParent @id",new{id});throw;}
                    current[key]=fresh;
                    h.Response.Cookies.Append(Cookie,key,new(){Secure=true,HttpOnly=true,SameSite=SameSiteMode.Strict,Path="/"});
                    return Results.Json(new{data=new{isSuccess=true,accessToken=bearer,tokenType="Bearer",expiresAt=end,employeeId=r.EmployeeId}});
                }
                var login=Check(h);
                Require(h.Request.Headers.Authorization=="Bearer "+login.Bearer);
                if(path=="Auth/Logout" && h.Request.Method=="POST"){EndLinked();return Results.NoContent();}
                using(var unit=new Unit("Portal"))unit.EnsureLinked(login);
                Require(h.Request.Method=="GET");
                var alias=login.Employee;
                if(path=="superadmin/v1/discovery")
                {
                    using var u=new Unit("Portal");
                    return Results.Json(new{candidate=u.Candidate(login)});
                }
                // Only bootstrap routes for the isolated employee fixture are mounted.
                object data=path switch {
                    "Auth/UserInfo"=>new{identityKind="employee",employeeId=alias},
                    "PublicAPI/ActiveSchoolYear"=>new{schoolYear="202627"},
                    "PublicAPI/Departments" or "PublicAPI/ProgramLevels" or "PublicAPI/SYOptionsList" or "counselor-assignments"=>Array.Empty<object>(),
                    _ when path=="EmployeePortal/"+alias=>new[]{new{fullname="Fictional "+alias}},
                    _ when path=="EmployeePortal/BasicInfo/"+alias=>new{firstName="Fictional",lastName=alias},
                    _=>throw new Denied()
                };
                return Results.Json(new{data});
            }
            catch{return Results.StatusCode(403);}
            finally{gate.Release();}
        });
    }
}
