using Microsoft.AspNetCore.Identity;
using Microsoft.Data.SqlClient;
using Dapper;
using System.Text.Json;
using CounselLink.Erp.Auth;

namespace Pilot;

sealed class Person
{
    public Guid AccountId {get;set;}
    public string Alias {get;set;} = "";
    public string Duty {get;set;} = "";
    public string PasswordHash {get;set;} = "";
    public long Revision {get;set;}
    public int Generation {get;set;}
    public DateTime? EndsUtc {get;set;}
    public bool Appointed {get;set;}
    public bool RecoveryReady {get;set;}
}
sealed class Parent
{
    public Guid SessionId {get;set;}
    public Guid AccountId {get;set;}
    public int Generation {get;set;}
    public DateTime DeadlineUtc {get;set;}
}
sealed class Profile
{
    public string Mode {get;set;}="New";
    public List<UserPasskeyInfo> Keys {get;set;}=[];
    public UserPasskeyInfo? Pending {get;set;}
    public Guid Window {get;set;}
    public DateTime Until {get;set;}
    public Guid Active {get;set;}
    public DateTime Idle {get;set;}
    public DateTime Limit {get;set;}
    public Guid Case {get;set;}
    public bool Ready => Mode=="Ready" && Keys.Count==2;
}
sealed class Attempts
{
    public List<DateTime> Failures {get;set;}=[];
    public DateTime After {get;set;}
    public int Locks {get;set;}
}
sealed record Decision(Guid Id,Guid Actor,long Revision,int Generation,Guid Target,long Version,int TargetGeneration,
    string Action,DateTime Until,Guid Case,Guid Session);
sealed class Book
{
    public Dictionary<Guid,Profile> Profiles {get;set;}=[];
    public Dictionary<string,Attempts> Throttle {get;set;}=[];
    public List<Decision> Decisions {get;set;}=[];
    public HashSet<string> Used {get;set;}=[];
    public Guid First {get;set;}
}

// One serialized transaction per short request. Browser interaction never holds a database lock.
sealed partial class Unit : IDisposable
{
    readonly SqlConnection db;
    public readonly DateTime Now;
    public readonly Book Data;
    public readonly Dictionary<Guid,Person> People;
    readonly Dictionary<Guid,Parent> parents;
    public static void Require(bool ok) { if(!ok) throw new Denied(); }
    public Unit(string kind,bool local=false)
    {
        int number=kind switch {"Mutation"=>81,"Concurrency"=>82,"Acceptance"=>83,_=>throw new Denied()};
        var digest=Convert.FromHexString(kind=="Acceptance"
            ?"458b386d9cf6debcc73dbf633ea45cca16edf72c7f2f7339aab8c9208449b181"
            :"66cd1baf62af3df7ca500ba689d82ade3ce4eeb0f60ce915a7fc1f3514434085");
        string name="CounselLink_SA02_"+kind;
        db=new($@"Server=lpc:{Environment.MachineName}\SQLEXPRESS;Initial Catalog={name};Integrated Security=True;Encrypt=False;Pooling=False;Connect Timeout=4");
        try
        {
            db.Open();
            Require(db.ExecuteScalar<int>("""
                SELECT COUNT(*) FROM sys.extended_properties WHERE class=0 AND name='CounselLink.SA02Disposable'
                AND CONVERT(varchar(64),value)=@marker AND DB_ID()=@number AND DB_NAME()=@name
                AND CONNECTIONPROPERTY('net_transport')='Shared memory' AND @@SERVICENAME='SQLEXPRESS'
                AND SERVERPROPERTY('MachineName')=@machine AND EXISTS(SELECT 1 FROM sys.databases
                  WHERE database_id=DB_ID() AND compatibility_level=150 AND is_trustworthy_on=0 AND is_db_chaining_on=0)
                """,new{marker="SA02-"+kind+"-ISOLATED",number,name,machine=Environment.MachineName})==1);
            db.Execute(local?"EXECUTE AS USER='sa02_operator' WITH NO REVERT":"EXECUTE AS USER='sa02_host' WITH NO REVERT");
            db.Execute("""
                SET XACT_ABORT ON; SET TRANSACTION ISOLATION LEVEL SERIALIZABLE; BEGIN TRANSACTION;
                DECLARE @result int;
                EXEC @result=sys.sp_getapplock @Resource='CounselLink.SA01.Authority',@LockMode='Exclusive',
                @LockOwner='Transaction',@LockTimeout=5000,@DbPrincipal='public';
                IF @result<0 THROW 58210,'Busy',1;
                """);
            Require(db.ExecuteScalar<bool>("SELECT Enabled FROM sa02.Switch"));
            Data=JsonSerializer.Deserialize<Book>(db.QuerySingle<string>("""
                SELECT Body FROM sa02.Registry WITH(UPDLOCK) WHERE Id=1
                AND Digest=@digest
                """,new{digest}))!;
            Now=db.ExecuteScalar<DateTime>("SELECT SYSUTCDATETIME()");
            using var rows=db.QueryMultiple("EXEC sa02.ReadPilot");
            People=rows.Read<Person>().ToDictionary(p=>p.AccountId);
            parents=rows.Read<Parent>().ToDictionary(p=>p.SessionId);
            foreach(var id in People.Keys) Data.Profiles.TryAdd(id,new());
        }
        catch {db.Dispose();throw;}
    }
    public void Dispose()=>db.Dispose();
    public void Save()
    {
        Require(db.Execute("UPDATE sa02.Registry SET Body=@body WHERE Id=1",new{body=JsonSerializer.Serialize(Data)})==1);
        db.Execute("COMMIT");
    }
    public bool HasReceipt(Guid actor,Guid id)=>db.ExecuteScalar<int>("SELECT COUNT(*) FROM sa02.Alert WHERE Actor=@actor AND RequestId=@id",new{actor,id})==1;
    public void Log(string code,Guid actor,Guid target,Guid request,Guid session=default)
    {
        Require(db.Execute("""
            INSERT sa02.Alert(Actor,Subject,EventCode,RequestId,Revision,SessionId)
            VALUES(@actor,@target,@code,@request,@revision,@session)
            """,new{actor,target,code,request,revision=People.GetValueOrDefault(target)?.Revision,session})==1);
    }
    public Profile P(Guid id)=>Data.Profiles[id];
    public Person Find(string alias)=>People.Values.Single(p=>p.Alias==alias);
    public bool Live(Person p)=>p.Appointed && p.RecoveryReady && P(p.AccountId).Ready;
    public bool Quorum(string duty)=>People.Values.Count(p=>p.Duty==duty && Live(p))>=2;
    public void Sync(Person p,bool appoint=false)
    {
        db.Execute("EXEC sa02.SyncAuthority @account,@ready,@appoint,1",new{account=p.AccountId,ready=P(p.AccountId).Ready,appoint});
    }
    public void Drop(Guid account)
    {
        var profile=P(account);
        if(profile.Active!=Guid.Empty)
            db.Execute("EXEC sa02.SessionState @id,@account,0",new{id=profile.Active,account});
        profile.Active=Guid.Empty;
        profile.Window=Guid.Empty;
        profile.Pending=null;
        Data.Decisions.RemoveAll(x=>x.Actor==account);
    }
    public void Check(Ticket t,bool privileged=false)
    {
        var p=People[t.Actor];
        var parent=parents[t.Id];
        Require(parent.AccountId==t.Actor && parent.Generation==p.Generation && t.Generation==p.Generation &&
            t.Revision==p.Revision && parent.DeadlineUtc>Now);
        if(privileged)
        {
            var f=P(t.Actor);
            Require(Live(p) && f.Active==t.Id && f.Idle>Now && f.Limit>Now);
        }
        else Require(t.Start.AddMinutes(10)>Now);
    }
    public void Touch(Ticket t,bool login=false)
    {
        var p=People[t.Actor];
        var f=P(t.Actor);
        if(login)
        {
            Require(Live(p));
            Drop(t.Actor);
            f.Active=t.Id;
            f.Limit=new[]{Now.AddHours(4),parents[t.Id].DeadlineUtc,p.EndsUtc??DateTime.MaxValue}.Min();
        }
        f.Idle=new[]{Now.AddMinutes(15),f.Limit}.Min();
        db.Execute("EXEC sa02.SessionState @id,@account,@revision,@expires",
            new{id=t.Id,account=t.Actor,revision=t.Revision,expires=f.Idle});
    }
    public bool WasPrivileged(Guid id)=>db.ExecuteScalar<int>(
        "SELECT COUNT(*) FROM sa02.Alert WHERE SessionId=@id AND EventCode='ENTER'",new{id})!=0;
    public void Logout(Ticket t,bool full)
    {
        if(P(t.Actor).Active==t.Id || P(t.Actor).Window==t.Id)Drop(t.Actor);
        if(full)db.Execute("EXEC sa02.CloseParent @id",new{id=t.Id});
        Log(full?"ERP_LOGOUT":"EXIT",t.Actor,t.Actor,Guid.NewGuid(),t.Id);
    }
    public Ticket Start(Person p)
    {
        Require(P(p.AccountId).Mode!="New" && (p.Appointed || P(p.AccountId).Mode=="Setup"));
        var id=Guid.NewGuid();
        db.Execute("EXEC sa02.OpenParent @id,@account,@generation",new{id,account=p.AccountId,generation=p.Generation});
        Log("PRIMARY",p.AccountId,p.AccountId,id,id);
        return new(id,p.AccountId,p.Revision,p.Generation,Now);
    }
}
sealed class Denied:Exception;
sealed record Ticket(Guid Id,Guid Actor,long Revision,int Generation,DateTime Start);
