using System.Security.Cryptography;
using System.Text.Json;
using Dapper;
using Microsoft.Data.SqlClient;
using static Pilot.Unit;
namespace Pilot;

sealed class Employee
{
    public Guid AccountId {get;set;}
    public string EmployeeId {get;set;}="";
    public int Generation {get;set;}
    public string State {get;set;}="";
    public bool Linked {get;set;}
    public bool Serving {get;set;}
}
sealed class LoginInfo
{
    public Guid SessionId {get;set;}
    public DateTime Started {get;set;}
    public DateTime Activity {get;set;}
    public DateTime Deadline {get;set;}
}
sealed class Rule
{
    public long Revision {get;set;}
    public bool Held {get;set;}
    public string? Duty {get;set;}
    public bool Director {get;set;}
    public string Work {get;set;}="Unknown";
}
sealed class Pair
{
    public Guid Portal {get;set;}
    public Guid Legacy {get;set;}
    public Guid Reference {get;set;}
}
sealed record Snapshot(Employee? Person,LoginInfo[] Logins)
{
    public static Snapshot Load(SqlConnection conn,string employee)
    {
        using var rows=conn.QueryMultiple("EXEC sa04.Snapshot @employee",new{employee});
        return new(rows.Read<Employee>().SingleOrDefault(),rows.Read<LoginInfo>().ToArray());
    }
}
sealed record Target(Employee Local,Rule Status,LoginInfo[] Portal,Snapshot Remote,Pair[] Pairs)
{
    public Guid Id=>Local.AccountId;
    public bool Matched=>Local.Linked && Remote.Person is Employee r && r.Linked && r.EmployeeId==Local.EmployeeId && r.AccountId==Id;
    public bool Eligible=>Matched && Local.Serving && Local.State=="ACTIVE" && Remote.Person!.State=="ACTIVE";
    public bool NeedsCare=>Status.Director || Status.Work!="No";
    public bool IsAdmin=>Status.Duty=="ADMIN";
    public bool Ordinary=>Status.Duty==null;
    public int Count=>Portal.Length+Remote.Logins.Length-Pairs.Length;
    public string Stamp=>Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new{
        Local,Status,Remote.Person,localIds=Portal.Select(r=>r.SessionId),remoteIds=Remote.Logins.Select(r=>r.SessionId),Pairs})));
}
sealed class Change
{
    public Guid Id {get;set;}
    public Guid Subject {get;set;}
    public string Employee {get;set;}="";
    public Ticket Owner {get;set;}=null!;
    public string Operation {get;set;}="";
    public string Reason {get;set;}="";
    public long Revision {get;set;}
    public string Stamp {get;set;}="";
    public string Work {get;set;}="";
    public bool Director {get;set;}
    public bool Protected {get;set;}
    public bool Unmatched {get;set;}
    public int Count {get;set;}
    public Pair? Selected {get;set;}
    public Ticket? Approval {get;set;}
    public Ticket? Guidance {get;set;}
    public Guid? Reviewer {get;set;}
    public string Status {get;set;}="Preview";
    public DateTime Until {get;set;}
    public DateTime? Applied {get;set;}
    public DateTime? Next {get;set;}
    public int Attempts {get;set;}
    public bool Escalated {get;set;}
    public bool HoldAlerted {get;set;}
    public bool Urgent=>Operation is "emergency" or "contain";
    public bool Routine=>Operation is "suspend" or "reinstate";
    public bool Care=>Operation=="suspend" && (Director || Work!="No");
    public bool ReviewDue=>Applied!=null && (Urgent || Operation is "one" or "all") && Reviewer==null;
    public object Summary()=>new{Id,Employee,Operation,Reason,Revision,Work,Director,Protected,Unmatched,Count,
        Status,Until,Applied,Next,ReviewDue,Care,acknowledged=Guidance!=null,approved=Approval!=null,
        selected=Selected?.Reference};
}
sealed partial class Book
{
    public Dictionary<Guid,Change> Changes {get;set;}=[];
}
sealed partial class Unit
{
    public Rule Policy(Guid subject)=>db.QuerySingle<Rule>("EXEC sa02.Policy @subject",new{subject});
    public Target Lookup(string employee)
    {
        Require(employee.Length==7 && employee.All(char.IsAsciiLetterOrDigit));
        var local=Snapshot.Load(db,employee);
        var e=local.Person??throw new Denied();
        Require(e.EmployeeId==employee && e.Linked);
        var state=Policy(e.AccountId);
        using var remote=Gateway.Open();
        var other=Snapshot.Load(remote,employee);
        var pairs=db.Query<Pair>("SELECT Portal,Legacy,Reference FROM sa02.LoginLink WHERE AccountId=@id ORDER BY Portal",
            new{id=e.AccountId}).Where(p=>local.Logins.Any(l=>l.SessionId==p.Portal) && other.Logins.Any(l=>l.SessionId==p.Legacy)).ToArray();
        return new(e,state,local.Logins,other,pairs);
    }
    bool Waiting(Guid id,Guid? selected=null)=>Data.Changes.Values.Any(c=>c.Subject==id && c.Status=="Reconciling" &&
        (c.Selected==null || selected==null || c.Selected.Legacy==selected));
    public void Link(Gateway.Login login)
    {
        var id=Guid.NewGuid();
        var target=Lookup(login.Employee);
        Require(target.Id==login.Account && target.Eligible && !target.Status.Held && !Waiting(login.Account,login.Session));
        Require(target.Remote.Logins.Any(l=>l.SessionId==login.Session));
        db.Execute("EXEC sa04.Mirror @subject,@id,@generation",new{subject=login.Account,id,generation=target.Local.Generation});
        db.Execute("INSERT sa02.LoginLink(Portal,Legacy,AccountId) VALUES(@id,@session,@account)",new{id,login.Session,login.Account});
        db.Execute("COMMIT");
    }
    public void EnsureLinked(Gateway.Login login)
    {
        var s=Snapshot.Load(db,login.Employee);
        Require(s.Person is Employee e && e.AccountId==login.Account && e.State=="ACTIVE" && e.Linked && e.Serving);
        Require(!Policy(login.Account).Held && !Waiting(login.Account,login.Session));
        var id=db.QuerySingle<Guid>("SELECT Portal FROM sa02.LoginLink WHERE Legacy=@session AND AccountId=@account",login);
        Require(s.Logins.Any(l=>l.SessionId==id));
    }
    public void EndMirror(Gateway.Login login)
    {
        var id=db.QuerySingleOrDefault<Guid?>("SELECT Portal FROM sa02.LoginLink WHERE Legacy=@session AND AccountId=@account",login);
        if(id!=null)Cut(db,Guid.NewGuid(),login.Account,login.Employee,id);
    }
    static void Cut(SqlConnection conn,Guid request,Guid actor,string employee,Guid? selected)=>
        conn.Execute("EXEC sa04.Cutoff @request,@actor,@employee,@selected",new{request,actor,employee,selected});
    public void Event(Change c,string outcome,Guid? actor=null,string? recipient=null,DateTime? due=null)
    {
        Require(db.Execute("""
            INSERT sa02.AccessEvent(RequestId,Actor,Subject,ActionCode,ReasonCode,Outcome,BeforeRevision,AfterRevision,Recipient,DueUtc)
            VALUES(@id,@actor,@subject,@operation,@reason,@outcome,@revision,@after,@recipient,@due)
            """,new{c.Id,actor,c.Subject,c.Operation,c.Reason,outcome,c.Revision,
                after=c.Revision+(c.Applied!=null && c.Operation!="refer"?1:0)+(c.Operation=="reinstate" && c.Status=="Completed"?1:0),recipient,due})==1);
    }
    public void Reconcile(Guid? only=null,bool manual=false)
    {
        bool changed=false;
        foreach(var c in Data.Changes.Values.Where(c=>c.Applied!=null && (only==null || only==c.Id)))
        {
            if(c.Applied!.Value.AddHours(24)<=Now)
            {
                if(c.ReviewDue && !c.Escalated){Event(c,"Overdue review",null,"Security");c.Escalated=changed=true;}
                if((c.Operation is "suspend" or "emergency" or "contain") && !c.HoldAlerted && Policy(c.Subject).Held)
                {Event(c,"Review hold",null,"Official");c.HoldAlerted=changed=true;}
            }
            if(c.Status!="Reconciling" || (!manual && !(c.Next<=Now)))continue;
            changed=true;
            if(c.Operation=="reinstate" && Now>=c.Until)
            {
                c.Status="Expired";c.Next=null;
                Event(c,"Release expired",null,"Official");
                continue;
            }
            try
            {
                using var other=Gateway.Open();
                other.Execute("SET XACT_ABORT ON; SET TRANSACTION ISOLATION LEVEL SERIALIZABLE; BEGIN TRANSACTION");
                var peer=Snapshot.Load(other,c.Employee).Person;
                Require(peer!=null && peer.Linked && peer.AccountId==c.Subject && peer.EmployeeId==c.Employee);
                if(c.Operation=="reinstate")
                {
                    var rule=Policy(c.Subject);
                    Require(rule.Held && rule.Revision==c.Revision+1 &&
                        (c.Protected ? rule.Duty=="ADMIN" && P(c.Subject).Ready : rule.Duty==null));
                    Require(Current(c.Approval,"OFFICIAL") && Now<c.Until);
                    CheckOperator(c.Owner,c.Operation);
                    var local=Snapshot.Load(db,c.Employee).Person;
                    Require(local!=null && local.AccountId==c.Subject && local.Linked && local.Serving &&
                        local.State=="ACTIVE" && peer!.State=="ACTIVE");
                }
                Cut(other,c.Id,c.Subject,c.Employee,c.Selected?.Legacy);
                other.Execute("COMMIT");
            }
            catch
            {
                c.Attempts++;
                c.Next=c.Attempts switch{1=>Now.AddMinutes(1),2=>Now.AddMinutes(5),3=>Now.AddMinutes(15),_=>null};
                Event(c,c.Next==null?"Escalated":"Retry scheduled",null,"IT",c.Next);
                continue;
            }
            if(c.Operation=="reinstate")
            {
                db.Execute("EXEC sa02.Advance @subject,@revision,0",new{subject=c.Subject,revision=c.Revision+1});
                if(c.Protected)
                {
                    using var rows=db.QueryMultiple("EXEC sa02.ReadPilot");
                    Require(rows.Read<Person>().Any(p=>p.AccountId==c.Subject && p.Duty=="ADMIN" && Live(p)));
                }
            }
            c.Status="Completed";c.Next=null;
            Event(c,"Completed",null,"Account");
            Log("SA04_"+c.Operation,c.Owner.Actor,c.Subject,c.Id,c.Owner.Id);
        }
        if(changed)Save();
    }
}
