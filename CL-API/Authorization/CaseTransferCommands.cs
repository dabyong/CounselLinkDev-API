namespace CounselLink.API.Authorization;

internal sealed partial class DirectorManagement
{
    private const string CaseTransfer="director_case_transfer";
    private const string HandoffApprove="clinical_handoff_authorize";
    private const string HandoffAccept="clinical_handoff_accept";

    private static bool ClinicalCommand(string operation) => operation is "approve_handoff" or "accept_handoff" or "revoke_handoff";
    private static bool CaseCommand(string operation) => operation=="transfer_case" || ClinicalCommand(operation);

    private async Task<IResult> CaseWork(HttpContext http,int id,int year,string department) =>
        await Within(http,false,async (store,request,ct) =>
        {
            if (!ManagementStore.Departments.Contains(department) || year!=store.Year || id<=0) return Results.BadRequest();
            await store.Grants(request.Actor.Account,CaseTransfer,year,[department]);
            if (await authority.DirectorFacts(request.Token,null,department,year,null,null,CaseTransfer,ct) is null)
                return Results.NotFound();
            var snapshot=await store.Case(id);
            if (snapshot is null || snapshot.Department!=department) return Results.NotFound();
            await VerifyCaseEnrollment(request,snapshot,year,ct);
            return Results.Ok(new {caseId=id,employeeId=snapshot.Owner,version=snapshot.Version,
                restricted=snapshot.OwnerAccount.HasValue && await store.ContinuityRestricted(id,snapshot.OwnerAccount.Value),
                dependentCareBlocked=await store.TransferBlockers(snapshot)!=0,
                acceptedHandoffs=await store.AcceptedHandoffs(snapshot)});
        });

    private async Task<IResult> ClinicalCase(HttpContext http,int id,int year,string department) =>
        await Within(http,false,async (store,request,ct) =>
        {
            if (!ManagementStore.Departments.Contains(department) || year!=store.Year || id<=0) return Results.BadRequest();
            await store.Grants(request.Actor.Account,"clinical_read",year,[department]);
            var snapshot=await store.Case(id);
            if (snapshot is null || snapshot.Department!=department) return Results.NotFound();
            var own=snapshot.Author==request.Actor.Id && (snapshot.OwnerAccount is null || snapshot.OwnerAccount==request.Actor.Account ||
                await store.IsPreviousClinician(id,request.Actor.Account));
            if (own && snapshot.OwnerAccount.HasValue && snapshot.OwnerAccount!=request.Actor.Account)
                await store.Grants(request.Actor.Account,"history_read",year,[department]);
            var invited=await store.Invited(id,request.Actor.Account);
            if (!own && !invited && snapshot.OwnerAccount!=request.Actor.Account) return Results.NotFound();
            await VerifyCaseEnrollment(request,snapshot,year,ct);
            var live=await authority.DirectorFacts(request.Token,request.Actor.Id,department,year,snapshot.Program,snapshot.Grade,
                own ? HandoffApprove : HandoffAccept,ct);
            if (live is not {Eligible:true} || !await store.CareScope(snapshot,request.Actor.Id,ManagementStore.Day(live.AsOf)))
                return Results.NotFound();
            return Results.Ok(new {caseId=id,version=snapshot.Version,sourceEmployee=snapshot.Author,asOf=live.AsOf,
                sessionId=own ? (int?)snapshot.SessionId : null,assessmentId=own ? (int?)snapshot.AssessmentId : null,
                handoffs=await store.ClinicalHandoffs(id,request.Actor.Account)});
        },clinical:true);

    private async Task<IResult> DisclosedItem(HttpContext http,int id,string type,int item) =>
        await Within(http,false,async (store,request,ct) =>
        {
            if (id<=0 || item<=0 || type is not ("session" or "assessment")) return Results.BadRequest();
            var snapshot=await store.Case(id);
            if (snapshot is null || snapshot.OwnerAccount!=request.Actor.Account || snapshot.Owner!=request.Actor.Id) return Results.NotFound();
            await store.Grants(request.Actor.Account,"clinical_read",store.Year,[snapshot.Department]);
            await store.Grants(request.Actor.Account,HandoffAccept,store.Year,[snapshot.Department]);
            await VerifyCaseEnrollment(request,snapshot,store.Year,ct);
            var live=await authority.DirectorFacts(request.Token,request.Actor.Id,snapshot.Department,store.Year,
                snapshot.Program,snapshot.Grade,HandoffAccept,ct);
            if (live is not {Eligible:true} || !await store.CareScope(snapshot,request.Actor.Id,ManagementStore.Day(live.AsOf)))
                return Results.NotFound();
            var disclosed=await store.ReadExactHandoffItem(id,request.Actor.Account,type,item);
            return disclosed is null ? Results.NotFound() : Results.Ok(disclosed);
        },clinical:true);

    private static bool ValidCaseCommand(DirectorCommand c) => c.Id is >0 and <=int.MaxValue && c.HandoffId is { } id && id!=Guid.Empty &&
        c.ExpectedVersion is { Length:64 } && c.ExpectedVersion.All(char.IsAsciiHexDigit) && c.To is null &&
        c.Program is null && c.Grade is null && c.From!=default && AuthorityClient.ValidId(c.EmployeeId) &&
        AuthorityClient.ValidId(c.Destination) && c.EmployeeId!="EMP0307" && c.Destination!="EMP0307" &&
        (c.Operation=="approve_handoff" ? c.HandoffExpiresUtc.HasValue && c.HandoffItems is { Length:>0 and <=2 } &&
            c.HandoffItems.All(i=>i is { Id:>0,Type:"session" or "assessment" }) &&
            c.HandoffItems.SequenceEqual(c.HandoffItems.Distinct().OrderBy(i=>i.Type,StringComparer.Ordinal).ThenBy(i=>i.Id)) :
            c.HandoffExpiresUtc is null && c.HandoffItems is null);

    private async Task<(CaseSnapshot Case, DirectorFact Source, DirectorFact Recipient)> AuthorizeCare(
        ManagementStore store,VerifiedRequest request,DirectorCommand c,CancellationToken ct)
    {
        var capability=Operations[c.Operation];
        if (c.Year!=store.Year) throw new ManagementFailure(404,"resource_not_found");
        await store.Grants(request.Actor.Account,capability,c.Year,[c.Department]);
        var snapshot=await store.Case((int)c.Id!.Value);
        if (snapshot is null || snapshot.Department!=c.Department) throw new ManagementFailure(404,"resource_not_found");
        await VerifyCaseEnrollment(request,snapshot,c.Year,ct);

        var source=await authority.DirectorFacts(request.Token,c.EmployeeId,c.Department,c.Year,snapshot.Program,snapshot.Grade,capability,ct);
        DirectorFact? recipient;
        if (c.Operation=="revoke_handoff")
        {
            var handoff=await store.Handoff(c.HandoffId!.Value);
            if (source is null || handoff is null || handoff.CaseId!=snapshot.CaseId || handoff.RecipientEmployee!=c.Destination ||
                handoff.AuthorAccount!=request.Actor.Account || handoff.SourceAccount!=source.AccountId)
                throw new ManagementFailure(404,"resource_not_found");
            recipient=source with { EmployeeId=handoff.RecipientEmployee, AccountId=handoff.RecipientAccount };
        }
        else
            recipient=await authority.DirectorFacts(request.Token,c.Destination,c.Department,c.Year,snapshot.Program,snapshot.Grade,capability,ct);
        if (source is not {Eligible:true,AccountId:not null} || recipient is not {Eligible:true,AccountId:not null} ||
            source.AsOf!=recipient.AsOf || c.From!=source.AsOf)
            throw new ManagementFailure(404,"resource_not_found");
        await store.Grants(source.AccountId.Value,HandoffApprove,c.Year,[c.Department]);
        await store.Grants(source.AccountId.Value,"clinical_read",c.Year,[c.Department]);
        if (c.Operation!="revoke_handoff")
        {
            await store.Grants(recipient.AccountId.Value,HandoffAccept,c.Year,[c.Department]);
            await store.Grants(recipient.AccountId.Value,"clinical_read",c.Year,[c.Department]);
        }
        var day=ManagementStore.Day(recipient.AsOf);
        if (!await store.CareScope(snapshot,c.EmployeeId,day) || c.Operation!="revoke_handoff" &&
            !await store.CareScope(snapshot,c.Destination!,day))
            throw new ManagementFailure(404,"resource_not_found");
        if (ClinicalCommand(c.Operation) && (c.Operation=="accept_handoff" ? request.Actor.Account!=recipient.AccountId :
            request.Actor.Account!=source.AccountId))
            throw new ManagementFailure(404,"resource_not_found");
        return (snapshot,source,recipient);
    }

    private async Task VerifyCaseEnrollment(VerifiedRequest request,CaseSnapshot snapshot,int year,CancellationToken ct)
    {
        var enrollment=await authority.Facts(request.Token,"student_enrollment",snapshot.StudentId,ct);
        if (enrollment?.Facts is null) throw new ManagementFailure(503,"authorization_unavailable");
        if (enrollment.Facts.Count(e=>e.EnrollmentId==snapshot.EnrollmentId && e.IdNumber==snapshot.StudentId &&
            e.DepartmentCode==snapshot.Department && e.ProgramCode==snapshot.Program && e.Grade==snapshot.Grade &&
            e.StartYear==year && e.Status=="ENROLLED")!=1)
            throw new ManagementFailure(404,"resource_not_found");
    }

    private async Task<long?> ChangeCase(ManagementStore store,VerifiedRequest request,DirectorCommand c,bool apply,CancellationToken ct)
    {
        await store.LockClinicalCase((int)c.Id!.Value);
        var (snapshot,source,recipient)=await AuthorizeCare(store,request,c,ct);
        if (snapshot.Version!=c.ExpectedVersion) throw new ManagementFailure(409,"version_conflict");
        var handoff=await store.Handoff(c.HandoffId!.Value);
        var now=DateTime.UtcNow;
        var from=source.AccountId!.Value;
        var to=recipient.AccountId!.Value;
        var renewal=snapshot.OwnerAccount==to && await store.IsPreviousClinician(snapshot.CaseId,from);
        if (c.Operation=="approve_handoff")
        {
            var expires=c.HandoffExpiresUtc!.Value.UtcDateTime;
            if (handoff is not null || expires<=now || c.EmployeeId==c.Destination ||
                (!renewal && (snapshot.Owner!=c.EmployeeId || snapshot.OwnerAccount.HasValue && snapshot.OwnerAccount!=from)) ||
                c.HandoffItems!.Any(item=>item.Type=="session" ? item.Id!=snapshot.SessionId : item.Id!=snapshot.AssessmentId))
                throw new ManagementFailure(409,"handoff_scope_invalid");
            if (snapshot.Author!=request.Actor.Id)
            {
                foreach (var item in c.HandoffItems!)
                    if (!await store.CanUsePriorItem(snapshot.CaseId,request.Actor.Account,item.Type,item.Id))
                        throw new ManagementFailure(404,"resource_not_found");
            }
            if (renewal) await store.Grants(request.Actor.Account,"history_read",c.Year,[c.Department]);
            if (apply)
            {
                await store.Establish(snapshot,from);
                var established=await store.Case(snapshot.CaseId) ?? throw new InvalidDataException("Verified case disappeared.");
                await store.Approve(established,c,request.Actor.Account,from,to);
                foreach (var item in c.HandoffItems!) await store.ApproveItem(c.HandoffId.Value,snapshot.SessionId,item);
            }
            return snapshot.CaseId;
        }
        if (handoff is null || handoff.CaseId!=snapshot.CaseId || handoff.SourceAccount!=from || handoff.RecipientAccount!=to ||
            handoff.RecipientEmployee!=c.Destination) throw new ManagementFailure(404,"resource_not_found");
        if (c.Operation=="revoke_handoff")
        {
            if (handoff.RevokedUtc.HasValue) throw new ManagementFailure(409,"handoff_unavailable");
            if (apply) await store.Revoke(handoff);
            return snapshot.CaseId;
        }
        if (handoff.RevokedUtc.HasValue || handoff.ExpiresUtc<=now || handoff.ActivatedUtc.HasValue ||
            !System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(handoff.CaseDigest,Convert.FromHexString(snapshot.Version)))
            throw new ManagementFailure(409,"handoff_unavailable");
        if (c.Operation=="accept_handoff")
        {
            if (handoff.AcceptedUtc.HasValue) throw new ManagementFailure(409,"handoff_unavailable");
            if (apply) await store.Accept(handoff,renewal);
            return snapshot.CaseId;
        }
        if (handoff.AcceptedUtc is null || snapshot.OwnerAccount!=from || snapshot.Owner!=c.EmployeeId || !snapshot.Active)
            throw new ManagementFailure(409,"handoff_required");
        if (await store.TransferBlockers(snapshot)!=0) throw new ManagementFailure(409,"dependent_care_blocked");
        if (apply) await store.TransferCase(snapshot,handoff,request.Actor.Account,c.RequestId);
        return snapshot.CaseId;
    }
}
