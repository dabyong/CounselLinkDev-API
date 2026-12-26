using CounselLink.Erp.Auth;
using Microsoft.AspNetCore.Identity;
using Dapper;

namespace Pilot;

sealed record Proof(Guid Request,Guid Session,string Step,string Stage,DateTime End,string State);
sealed partial class Unit
{
    static string Permission(string op)=>op switch{
        "one" or "all"=>"admin.sessions.revoke",
        "suspend" or "emergency" or "contain"=>"admin.accounts.suspend",
        "reinstate"=>"admin.accounts.reinstate",
        "refer"=>"admin.recovery.refer",
        _=>throw new Denied()
    };
    bool AllowedAction(Target target,string op)
    {
        if(Waiting(target.Id))return false;
        if(op=="emergency")return target.Ordinary && !target.Status.Held && target.Local.State=="ACTIVE";
        if(!target.Matched)return false;
        if(op=="reinstate")return target.Status.Held && target.Eligible && (target.Ordinary || target.IsAdmin && P(target.Id).Ready);
        if(target.Status.Held)return false;
        if(op=="contain")return target.IsAdmin && Live(People[target.Id]) &&
            People.Values.Count(p=>p.Duty=="ADMIN" && Live(p))>=3;
        if(!target.Ordinary || !target.Eligible)return false;
        return op switch {
            "one"=>target.Pairs.Length>0,
            "all"=>target.Count>0,
            "suspend" or "refer"=>true,
            _=>false
        };
    }
    void CheckOperator(Ticket actor,string op)
    {
        Check(actor,true);
        Require(People[actor.Actor].Duty=="ADMIN" && Quorum("ADMIN") && Quorum("CUSTODIAN"));
        Require(db.ExecuteScalar<int>("SELECT COUNT(*) FROM sa02.ReadPermission WHERE Duty='ADMIN' AND Capability=@permission",
            new{permission=Permission(op)})==1);
    }
    bool Current(Ticket? ticket,string role)
    {
        if(ticket==null || !People.TryGetValue(ticket.Actor,out var p) || p.Duty!=role)return false;
        try{Check(ticket,true);return true;}catch{return false;}
    }
    void Authorize(Ticket t,Change c,string step)
    {
        Check(t,true);
        Require(t.Actor!=c.Subject);
        if(step=="review")
        {
            Require(c.ReviewDue && t.Actor!=c.Owner.Actor && Current(t,"OFFICIAL"));
            return;
        }
        Require(Now<c.Until && c.Applied==null && c.Status!="Rejected");
        CheckOperator(c.Owner,c.Operation);
        var target=Lookup(c.Employee);
        Require(c.Subject==target.Id && c.Stamp==target.Stamp && AllowedAction(target,c.Operation));
        if(step is "submit" or "commit")
        {
            Require(c.Owner==t);
            if(step=="submit")Require(c.Routine && c.Status=="Preview");
            else if(c.Routine)
                Require(c.Status=="Approved" && Current(c.Approval,"OFFICIAL") && (!c.Care || Current(c.Guidance,"GUIDANCE")));
            else Require(c.Status=="Preview");
        }
        else
        {
            Require(c.Routine && c.Status=="Pending" && t.Actor!=c.Owner.Actor);
            if(step=="ack")Require(c.Care && c.Guidance==null && Current(t,"GUIDANCE"));
            else Require((step=="reject" || step=="approve" && (!c.Care || Current(c.Guidance,"GUIDANCE"))) && Current(t,"OFFICIAL"));
        }
    }
    void Execute(Ticket t,Change c,string step)
    {
        Authorize(t,c,step);
        switch(step)
        {
            case "submit":
                c.Status="Pending"; Event(c,"Requested",t.Actor,"Official",c.Until);
                if(c.Care)Event(c,"Continuity needed",t.Actor,"Guidance",c.Until);
                break;
            case "ack":c.Guidance=t;Event(c,"Continuity verified",t.Actor);break;
            case "approve":c.Approval=t;c.Status="Approved";Event(c,"Approved",t.Actor);break;
            case "reject":c.Status="Rejected";Event(c,"Rejected",t.Actor);break;
            case "review":c.Reviewer=t.Actor;Event(c,"Reviewed",t.Actor);break;
            case "commit":
                c.Applied=Now;
                if(c.Operation=="refer")
                {
                    c.Status="Referred";Event(c,"Referred",t.Actor,"ERP support");break;
                }
                bool hold=c.Operation is "suspend" or "emergency" or "contain" or "reinstate";
                Cut(db,c.Id,c.Subject,c.Employee,c.Selected?.Portal);
                db.Execute("EXEC sa02.Advance @subject,@prior,@hold",new{subject=c.Subject,prior=c.Revision,hold});
                if(c.Protected)Drop(c.Subject);
                c.Status="Reconciling";c.Next=Now;
                Event(c,"Local cutoff",t.Actor,"IT");
                if(c.ReviewDue)Event(c,"Review requested",t.Actor,"Official",Now.AddHours(24));
                if(hold)
                {
                    Event(c,"Continuity alert",t.Actor,"Guidance");
                    Event(c,"Status change",t.Actor,"Official");
                    if(c.Urgent)Event(c,"Urgent",t.Actor,"Security");
                }
                break;
            default:throw new Denied();
        }
        Log("SA04_"+step,t.Actor,c.Subject,c.Id,t.Id);
        Touch(t);
    }
    public async Task<IResult> Manage(HttpContext h,Input input,Ticket t,Browser browser,Store store,
        IPasskeyHandler<PasskeyAccount> handler,Passwords passwords)
    {
        Check(t,true);
        var actor=People[t.Actor];
        if(input.View=="inbox")
        {
            Require(actor.Duty is "ADMIN" or "OFFICIAL" or "GUIDANCE");
            var rows=Data.Changes.Values.Where(c=>c.Subject!=t.Actor && (c.Owner.Actor==t.Actor ||
                actor.Duty=="OFFICIAL" && (c.ReviewDue || c.Status=="Pending" && c.Until>Now) ||
                actor.Duty=="GUIDANCE" && c.Status=="Pending" && c.Until>Now && c.Care && c.Guidance==null))
                .OrderByDescending(c=>c.Until).Select(c=>c.Summary()).ToArray();
            Audit(t.Actor,null,"queue",true);Save();
            return Results.Json(new{rows});
        }
        if(input.View is "inspect" or "prepare")
        {
            CheckOperator(t,input.View=="inspect"?"one":input.Action);
            var target=Lookup(input.Alias);
            Require(target.Id!=t.Actor);
            if(input.View=="inspect")
            {
                var options=new[]{"one","all","suspend","emergency","contain","reinstate","refer"}.Where(op=>AllowedAction(target,op)).ToArray();
                var logins=target.Matched && target.Ordinary?target.Pairs.Select((x,i)=>{
                    var l=target.Remote.Logins.Single(s=>s.SessionId==x.Legacy);
                    return new{x.Reference,label="Login "+(i+1),source="ERP and protected portal",l.Started,l.Activity,l.Deadline};
                }).ToArray():null;
                Audit(t.Actor,target.Id,"sessions",true);
                Touch(t);Save();
                return Results.Json(new{target.Matched,target.Eligible,target.Status,count=target.Matched && target.Ordinary?(int?)target.Count:null,logins,options,pending=Waiting(target.Id)});
            }
            if(Data.Changes.TryGetValue(input.Id,out var prior))
            {
                Require(prior.Owner.Actor==t.Actor && prior.Subject==target.Id && prior.Employee==input.Alias &&
                    prior.Operation==input.Action && prior.Reason==input.Reason && (prior.Selected?.Reference??Guid.Empty)==input.Selection);
                Event(prior,"Receipt replay",t.Actor);Save();
                return Results.Json(prior.Summary());
            }
            Require(input.Id!=Guid.Empty &&
                AllowedAction(target,input.Action) && input.Reason is "Security" or "Device" or "Compromise" or "Employment" or "Review" or "Recovery");
            Require(input.Action is not ("emergency" or "contain") || input.Reason is "Security" or "Compromise");
            Require((input.Action=="one")==(input.Selection!=Guid.Empty));
            var selected=input.Action=="one"?target.Pairs.Single(p=>p.Reference==input.Selection):null;
            var change=new Change{Id=input.Id,Owner=t,Subject=target.Id,Employee=input.Alias,
                Revision=target.Status.Revision,Stamp=target.Stamp,Reason=input.Reason,Operation=input.Action,
                Work=target.Status.Work,Director=target.Status.Director,Protected=target.IsAdmin,Selected=selected,
                Count=input.Action=="refer" || !target.Matched?0:selected!=null?1:target.Count,Unmatched=!target.Matched,Until=Now.AddMinutes(5)};
            Data.Changes.Add(change.Id,change);
            Event(change,"Preview",t.Actor);Touch(t);Save();
            return Results.Json(change.Summary());
        }
        var c=Data.Changes[input.Id];
        if(input.View=="receipt")
        {
            Require(c.Owner.Actor==t.Actor);
            Audit(t.Actor,c.Subject,"own receipt",true);Save();
            return Results.Json(c.Summary());
        }
        if(input.View=="execute" && c.Owner.Actor==t.Actor && input.Step=="commit" && c.Applied!=null)
        {
            Require(input.Action==c.Operation && input.Alias==c.Employee && input.Reason==c.Reason && input.Selection==(c.Selected?.Reference??Guid.Empty));
            Event(c,"Receipt replay",t.Actor);Save();
            return Results.Json(c.Summary());
        }
        Allowed(actor.Alias);
        Require(input.Action==c.Operation && input.Alias==c.Employee && input.Reason==c.Reason && input.Selection==(c.Selected?.Reference??Guid.Empty));
        Authorize(t,c,input.Step);
        store.Actor=t.Actor;store.Allowed=P(t.Actor).Keys;
        if(input.View=="challenge")
        {
            browser.Access=null;
            Password(actor.Alias,input.Password,passwords);
            var req=await handler.MakeRequestOptionsAsync(new PasskeyAccount(t.Actor),h);
            browser.Access=new(c.Id,t.Id,input.Step,c.Status,Now.AddMinutes(2),req.AssertionState??throw new Denied());
            Event(c,"Confirmation attempt",t.Actor);Save();
            return Results.Content(req.RequestOptionsJson,"application/json");
        }
        Require(input.View=="execute");
        var proof=browser.Access??throw new Denied();
        browser.Access=null;
        Require(proof.Request==c.Id && proof.Session==t.Id && proof.Step==input.Step && proof.Stage==c.Status && proof.End>Now);
        var result=await handler.PerformAssertionAsync(new(){HttpContext=h,AssertionState=proof.State,CredentialJson=input.Credential});
        if(!result.Succeeded || result.User.Id!=t.Actor || !result.Passkey.IsUserVerified)Fail(actor.Alias);
        var list=P(t.Actor).Keys;
        var index=list.FindIndex(k=>k.CredentialId.SequenceEqual(result.Passkey!.CredentialId));
        Require(index>=0);
        list[index]=result.Passkey!;
        Execute(t,c,input.Step);
        Save();
        if(c.Status=="Reconciling" && input.Step=="commit")
        {
            using var follow=new Unit("Portal");
            follow.Reconcile(c.Id);
            return Results.Json(follow.Data.Changes[c.Id].Summary());
        }
        return Results.Json(c.Summary());
    }
}
