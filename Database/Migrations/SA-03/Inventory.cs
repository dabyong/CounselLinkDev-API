using Dapper;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
namespace Pilot;

sealed partial class Unit
{
    internal static readonly byte[] Package=Convert.FromHexString("bcd9f689877bf0cfee4da2a08ccdd3ed44d9de5ced4c818c90d6191606dd7f30");
    static readonly byte[] ReferenceKey=RandomNumberGenerator.GetBytes(32);
    public bool Candidate(Gateway.Login g)=>People.TryGetValue(g.Account,out var p) &&
        p.Alias==g.Employee && p.Duty=="ADMIN" && Live(p) && Quorum("ADMIN") && Quorum("CUSTODIAN");
    public void Match(Ticket t,Gateway.Login g)
    {
        Require(g.Account==t.Actor && Candidate(g));
        Check(t,true);
    }
    void Audit(Guid? actor,Guid? subject,string code,bool allowed)
    {
        Require(db.Execute("""
            INSERT sa02.ReadAudit(Actor,Subject,ViewCode,RequestId,Allowed)
            VALUES(@actor,@subject,@code,NEWID(),@allowed)
            """,new{actor,subject,code,allowed})==1);
    }
    public static void Refused(Guid? actor)
    {
        try
        {
            using var denied=new Unit("Portal");
            denied.Audit(actor,null,"denied",false);
            denied.db.Execute("COMMIT");
        }
        catch {Console.Error.WriteLine("Inventory unavailable");}
    }
    public IResult Read(Ticket t,Gateway.Login g,Input input)
    {
        Match(t,g);
        var view=input.View;
        var search=input.Search.Trim();
        Require(input.Page is >=0 and <=10000 && input.Size is >=1 and <=50 && search.Length<=80 &&
            input.Role is "" or "Director" or "Counselor" or "ADMIN" or "OFFICIAL" or "CUSTODIAN" &&
            input.State is "" or "PENDING" or "ACTIVE" or "DISABLED");
        string permission=view switch {
            "session" or "overview"=>"admin.portal",
            "accounts" or "detail" or "student"=>"admin.accounts.read",
            "directors"=>"admin.directors.read",
            "receipts"=>"admin.receipts.own",
            _=>throw new Denied()
        };
        Require(db.ExecuteScalar<int>("SELECT COUNT(*) FROM sa02.ReadPermission WHERE Duty=@duty AND Capability=@permission",
            new{duty=People[t.Actor].Duty,permission})==1);
        if(permission=="admin.accounts.read")
            Require(view=="accounts"?search.Length==0 || search.Length>=3:
                search.Length==7 && search.All(char.IsAsciiLetterOrDigit));
        List<IDictionary<string,object>> rows=[],terms=[];
        Guid? subject=null;
        if(view!="session")
        {
            using var results=db.QueryMultiple("""
                EXEC sa02.Inventory @actor,@session,@view,@search,@state,@role,@page,@size
                """,new{actor=t.Actor,session=t.Id,view,search,input.State,input.Role,input.Page,input.Size});
            rows=results.Read().Cast<IDictionary<string,object>>().ToList();
            if(view=="detail")
            {
                terms=results.Read().Cast<IDictionary<string,object>>().ToList();
                if(rows.Count==1)subject=(Guid)rows[0]["AccountId"];
            }
            if(view=="student")
            {
                Require(rows.Count<=1);
                if(rows.Count==1)
                {
                    // Link repeated lookups within this process without retaining the ID or the ephemeral key.
                    subject=new Guid(HMACSHA256.HashData(ReferenceKey,Encoding.UTF8.GetBytes(search)).AsSpan(0,16));
                }
            }
            foreach(var row in rows)row.Remove("AccountId");
        }
        if(view!="session" && input.Interaction)Touch(t);
        Audit(t.Actor,subject,view,true);
        var seconds=(int)(P(t.Actor).Idle-Now).TotalSeconds;
        Require(seconds>0);
        // Preserve SQL field names and commit audit before any result reaches the network.
        var result=Results.Json(new{version=1,revision=t.Revision,rows,terms,asOf=Now,seconds,permission},new JsonSerializerOptions());
        Save();
        return result;
    }
}
