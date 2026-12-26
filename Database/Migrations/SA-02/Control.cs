using Microsoft.AspNetCore.Identity;
using CounselLink.Erp.Auth;
using Dapper;

namespace Pilot;

sealed record Intent(Guid Id,Ticket Ticket,string Action,Guid Target,long Version,int Generation,Guid Case,DateTime Until);

sealed partial class Unit
{
    bool Valid(Decision d)
    {
        return d.Until>Now && People.TryGetValue(d.Actor,out var a) && Live(a) &&
            a.Revision==d.Revision && a.Generation==d.Generation && P(d.Actor).Active==d.Session &&
            P(d.Actor).Idle>Now && parents.TryGetValue(d.Session,out var parent) && parent.Generation==a.Generation &&
            People.TryGetValue(d.Target,out var p) && p.Revision==d.Version && p.Generation==d.TargetGeneration;
    }
    // Local console only. The operator witnesses a separate device for each session.
    public void Local(string action,Guid target,Guid reference)
    {
        var p=People[target];
        var f=P(target);
        if(action=="supervise")
        {
            var parent=parents[reference];
            Require(parent.AccountId==target && parent.Generation==p.Generation && f.Mode is "Setup" or "Replace" or "Recover"
                && f.Keys.Count<2 && db.ExecuteScalar<int>("SELECT COUNT(*) FROM sa02.Alert WHERE SessionId=@reference AND EventCode='SUPERVISE'",new{reference})==0);
            f.Pending=null;
            f.Window=reference;
            f.Until=Now.AddMinutes(10);
        }
        else
        {
            Require(f.Mode=="New" && !p.Appointed);
            if(action=="trust")
            {
                Require(p.Duty is "OFFICIAL" or "CUSTODIAN" && Data.First==Guid.Empty && reference!=Guid.Empty &&
                    db.ExecuteScalar<int>("SELECT COUNT(*) FROM sa02.Alert WHERE RequestId=@reference",new{reference})==0);
            }
            else
            {
                Require(p.Duty=="ADMIN" && Quorum("CUSTODIAN"));
                var d=Data.Decisions.Single(x=>x.Id==reference && x.Target==target && x.Action==action && Valid(x));
                Require(People[d.Actor].Duty=="OFFICIAL" && d.Actor!=target);
                if(action=="bootstrap")
                {
                    Require(Data.First==Guid.Empty);
                    Data.First=target;
                }
                else Require(action=="successor" && Data.First!=Guid.Empty && Live(People[Data.First]));
                Data.Decisions.Remove(d);
            }
            f.Mode="Setup";
            Sync(p);
        }
        Log(action.ToUpperInvariant(),Guid.Empty,target,reference,action=="supervise"?reference:default);
    }
    public Intent Review(Ticket t,string action,string alias,Guid request)
    {
        var actor=People[t.Actor];
        var target=Find(alias);
        var f=P(target.AccountId);
        bool own=t.Actor==target.AccountId;
        Require(request!=Guid.Empty && db.ExecuteScalar<int>("SELECT COUNT(*) FROM sa02.Alert WHERE RequestId=@request",new{request})==0);
        if(action is "register" or "test")
        {
            Check(t);
            Require(own && f.Window==t.Id && f.Until>Now && (action=="test")== (f.Pending!=null));
        }
        else if(action=="confirm")
        {
            Check(t);
            Require(own && f.Mode=="Confirm" && f.Keys.Count==2 && target.Appointed);
        }
        else if(action=="enter")
        {
            Check(t);
            Require(own && Live(actor) && (actor.Duty!="ADMIN" || Quorum("ADMIN") && Quorum("CUSTODIAN")));
            Require(!WasPrivileged(t.Id));
        }
        else if(action=="replace")
        {
            Check(t);
            Require(own && Live(actor) && Data.Decisions.Any(x=>x.Action=="permit" && x.Target==t.Actor && Valid(x)));
        }
        else
        {
            Check(t,true);
            Require(!own && target.Duty=="ADMIN");
            if(action=="recover")
                Require(actor.Duty=="CUSTODIAN" && target.Appointed && f.Mode is "Ready" or "Waiting" or "Replace"
                    && !Data.Decisions.Any(x=>x.Action=="recover" && x.Actor==t.Actor && x.Target==target.AccountId && Valid(x)));
            else
            {
                Require(actor.Duty=="OFFICIAL");
                Require(action switch {
                    "bootstrap"=>Data.First==Guid.Empty && f.Mode=="New" && Quorum("CUSTODIAN"),
                    "successor"=>Data.First!=Guid.Empty && f.Mode=="New" && Live(People[Data.First]),
                    "permit"=>Live(target),
                    "restore"=>f.Mode=="Verified" && target.Appointed && f.Keys.Count==2,
                    _=>false});
            }
        }
        return new(request,t,action,target.AccountId,target.Revision,target.Generation,f.Case,Now.AddMinutes(5));
    }
    public void Validate(Intent i)
    {
        var again=Review(i.Ticket,i.Action,People[i.Target].Alias,i.Id);
        Require(i.Until>Now && again with {Until=i.Until}==i);
    }
    public void Apply(Intent i,UserPasskeyInfo key)
    {
        Validate(i);
        var t=i.Ticket;
        var a=P(t.Actor);
        var f=P(i.Target);
        var p=People[i.Target];
        var id=Convert.ToBase64String(key.CredentialId);
        Require(key.IsUserVerified && !key.IsBackedUp && !key.IsBackupEligible);
        if(i.Action=="register")
        {
            Require(key.CredentialId.Length is >0 and <=1024 && Data.Used.Add(id));
            f.Pending=key;
        }
        else if(i.Action=="test")
        {
            Require(f.Pending!.CredentialId.SequenceEqual(key.CredentialId));
            f.Keys.Add(key);
            f.Pending=null;
            f.Window=Guid.Empty;
            if(f.Keys.Count==2)
            {
                f.Mode=f.Mode=="Recover"?"Confirm":"Ready";
                Sync(p,!p.Appointed);
            }
        }
        else
        {
            int index=a.Keys.FindIndex(k=>k.CredentialId.SequenceEqual(key.CredentialId));
            Require(index>=0);
            a.Keys[index]=key;
            Data.Decisions.RemoveAll(x=>!Valid(x));
            var d=new Decision(i.Id,t.Actor,t.Revision,t.Generation,i.Target,i.Version,i.Generation,i.Action,i.Until,i.Case,t.Id);
            switch(i.Action)
            {
                case "enter": Touch(t,true);break;
                case "confirm":
                    f.Mode="Verified";
                    Sync(p);
                    break;
                case "replace":
                    Drop(t.Actor);
                    f.Keys=[key];
                    f.Mode="Replace";
                    Sync(p);
                    break;
                case "recover":
                    Require(!Data.Decisions.Any(x=>x.Target==i.Target && x.Action=="recover" && x.Actor==t.Actor));
                    if(f.Mode!="Waiting")
                    {
                        Drop(i.Target);
                        f.Mode="Waiting";
                        f.Case=i.Id;
                        Sync(p);
                        Data.Decisions.Add(d with {Case=i.Id,Version=i.Version+1});
                    }
                    else
                    {
                        var other=Data.Decisions.SingleOrDefault(x=>x.Action=="recover" && x.Case==f.Case && x.Target==i.Target);
                        if(other is null) Data.Decisions.Add(d);
                        else
                        {
                            Require(other.Actor!=t.Actor && People[other.Actor].Duty=="CUSTODIAN");
                            f.Keys.Clear();
                            f.Mode="Recover";
                            Sync(p);
                            Data.Decisions.Remove(other);
                        }
                    }
                    Touch(t);
                    break;
                case "restore":
                    f.Mode="Ready";
                    Sync(p);
                    Touch(t);
                    break;
                default:
                    Data.Decisions.Add(d);
                    Touch(t);
                    break;
            }
        }
        Log(i.Action.ToUpperInvariant(),t.Actor,i.Target,i.Id,t.Id);
    }
    Attempts Counter(string key)
    {
        Data.Throttle.TryAdd(key,new());
        return Data.Throttle[key];
    }
    public void Allowed(string alias)
    {
        Require(Counter("loopback").After<=Now);
        if(People.Values.Any(p=>p.Alias==alias))Require(Counter(alias).After<=Now);
    }
    public void Fail(string alias)
    {
        var who=People.Values.SingleOrDefault(p=>p.Alias==alias)?.AccountId??Guid.Empty;
        foreach(string k in who==Guid.Empty?new[]{"loopback"}:new[]{"loopback",alias})
        {
            var c=Counter(k);
            c.Failures.RemoveAll(x=>x.AddMinutes(15)<=Now);
            c.Failures.Add(Now);
            if(c.Failures.Count>=(k=="loopback"?25:5))
            {
                c.After=Now.AddMinutes(15);
                c.Failures.Clear();
                Log(++c.Locks>1?"REPEATED_COOLDOWN":"COOLDOWN",who,who,Guid.NewGuid());
            }
            else c.After=Now.AddMilliseconds(250*(1<<Math.Min(c.Failures.Count-1,4)));
        }
        Save();
        throw new Denied();
    }
    public Person Password(string alias,string supplied,Passwords verifier)
    {
        Allowed(alias);
        var p=People.Values.SingleOrDefault(x=>x.Alias==alias);
        if(verifier.Verify(p?.PasswordHash,supplied)==PasswordVerificationResult.Failed || p==null)Fail(alias);
        return p!;
    }
}
