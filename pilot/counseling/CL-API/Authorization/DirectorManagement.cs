using System.Data;
using System.Data.Common;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using CounselLink.API.Data;
using CounselLink.Hosting;

namespace CounselLink.API.Authorization;

internal sealed partial class DirectorManagement(IDbConnectionFactory connections,AuthorityClient authority,DirectorCalendar calendar)
{
    private const string Eligibility="director_eligibility_write";
    private const string Assignments="director_assignment_write";
    private const string Coverage="director_coverage_write";
    private static readonly JsonSerializerOptions Json=new(JsonSerializerDefaults.Web)
    {
        UnmappedMemberHandling=JsonUnmappedMemberHandling.Disallow
    };
    private static readonly IReadOnlyDictionary<string,string> Operations=new Dictionary<string,string>(StringComparer.Ordinal)
    {
        ["appoint"]=Eligibility,["activate"]=Eligibility,["deactivate"]=Eligibility,
        [OnboardCounselor]=Assignments,[MoveCounselor]=Assignments,[RemoveCounselor]=Assignments,
        ["assign"]=Assignments,["amend"]=Assignments,["transfer"]=Assignments,["end_assignment"]=Assignments,
        ["replace"]=Coverage,["amend_coverage"]=Coverage,["end_coverage"]=Coverage,
        ["allocate_intake"]=Allocate,["transfer_requested"]=TransferRequested,
        ["transfer_case"]=CaseTransfer,["approve_handoff"]=HandoffApprove,["accept_handoff"]=HandoffAccept,["revoke_handoff"]=HandoffApprove,
        ["publish_schedule"]=ScheduleWrite,["withdraw_schedule"]=ScheduleWrite,
        [TransferConfirmed]=ConfirmedTransfers.Capability
    };

    internal static void Map(IEndpointRouteBuilder app, IConfiguration configuration, bool combinedCatalog)
    {
        var group=app.MapGroup("/api/director/v1").WithMetadata(new CounselingAccessAttribute(CounselingPolicy.Director));
        if (ConfirmedTransfers.Enabled(configuration)) MapConfirmedTransfers(group);
        if (configuration["Phase72B:ManagementEnabled"]=="true")
        {
            if (RestrictedRuntime.DirectorRevision(configuration)) group.MapGet("/employee-search",(HttpContext http,int year,string department,string q,DirectorManagement service)
                => service.SearchPersonnel(http,year,department,q));
            group.MapPost("/previews",(HttpContext http,DirectorManagement service) => service.CreatePreview(http,clinical:false));
            group.MapPost("/commands/{previewId:guid}",(HttpContext http,Guid previewId,DirectorManagement service) =>
                service.UsePreview(http,previewId,commit:true,clinical:false));
            group.MapGet("/counselors/{employeeId}/schedule",(HttpContext http,string employeeId,
                int year,string department,DateOnly from,DateOnly to,DirectorManagement service) =>
                    service.ReadSchedule(http,employeeId,year,department,from,to));
            app.MapGet("/internal/counseling/director-preview/{previewId:guid}",
                (HttpContext http,Guid previewId,DirectorManagement service) => service.UsePreview(http,previewId,commit:false,
                    clinical:PolicyGate.Get(http).Actor.Id!="EMP0307"))
                .WithMetadata(new EndpointRule(EndpointAccess.PortalContext),new CounselingAccessAttribute(CounselingPolicy.Director));
            if (configuration["Phase73B:CaseTransfersEnabled"]=="true")
            {
                var care=app.MapGroup("/api/clinical/v1").WithMetadata(new CounselingAccessAttribute(CounselingPolicy.Clinical));
                care.MapPost("/previews",(HttpContext http,DirectorManagement service) => service.CreatePreview(http,clinical:true));
                care.MapPost("/commands/{previewId:guid}",(HttpContext http,Guid previewId,DirectorManagement service) =>
                    service.UsePreview(http,previewId,commit:true,clinical:true));
                care.MapGet("/cases/{id:int}/items/{type}/{item:int}", (HttpContext http,int id,string type,int item,
                    DirectorManagement service) => service.DisclosedItem(http,id,type,item));
                group.MapGet("/cases/{id:int}", (HttpContext http,int id,int year,string department,DirectorManagement service) =>
                    service.CaseWork(http,id,year,department));
                care.MapGet("/cases/{id:int}", (HttpContext http,int id,int year,string department,DirectorManagement service) =>
                    service.ClinicalCase(http,id,year,department));
            }
        }
        group.MapGet("/eligibility-candidates",(HttpContext http,string employeeId,int year,string department,DirectorManagement service) =>
            service.EligibilityRead(http,employeeId,year,department,history:false));
        group.MapGet("/counselors/{employeeId}/eligibility",(HttpContext http,string employeeId,int year,string department,DirectorManagement service) =>
            service.EligibilityRead(http,employeeId,year,department,history:true));
        group.MapGet("/coverage",(HttpContext http,int year,string department,DateOnly? date,string? program,int? grade,DirectorManagement service) =>
            service.ReadCoverage(http,year,department,date,program,grade));
        group.MapGet("/responsibilities",(HttpContext http,int year,string department,DirectorManagement service) =>
            service.ReadResponsibilities(http,year,department));
        if (configuration["Phase73A:OperationsEnabled"]=="true")
        {
            if (combinedCatalog) MapDashboard(group);
            if (RestrictedRuntime.DirectorRevision(configuration)) MapDirectorRevisionReads(group);
            if (configuration["PhaseR4A:AppointmentListsEnabled"]=="true") MapAppointmentLists(group,combinedCatalog);
            else group.MapGet("/work-items",(HttpContext http,int year,string department,long? after,int? limit,DirectorManagement service) =>
                http.Request.Query.ContainsKey("studentId") ? Task.FromResult<IResult>(Results.NotFound()) :
                    service.ReadOperations(http,"work-items",year,department,after,limit));
            group.MapGet("/workload",(HttpContext http,int year,string department,DirectorManagement service) =>
                service.ReadOperations(http,"workload",year,department,null,null));
            group.MapGet("/reports/aggregate",(HttpContext http,int year,string department,DirectorManagement service) =>
                service.ReadOperations(http,"aggregate",year,department,null,null));
            group.MapGet("/audit-events",(HttpContext http,int year,string department,long? after,int? limit,DirectorManagement service) =>
                service.ReadOperations(http,"audit-events",year,department,after,limit));
        }
    }

    private async Task<IResult> Within(HttpContext http,bool exclusive,
        Func<ManagementStore,VerifiedRequest,CancellationToken,Task<IResult>> action,bool clinical=false,IsolationLevel isolation=IsolationLevel.ReadCommitted)
    {
        var request=PolicyGate.Get(http);
        if (request.Actor.Student || (clinical ? request.Actor.Id is not ("EMP0303" or "EMP0304" or "EMP0305" or "EMP0306") :
            request.Actor.Id!="EMP0307")) return Results.StatusCode(403);
        var ct=http.RequestAborted;
        try
        {
            await using var connection=(DbConnection)connections.CreateConnection();
            await connection.OpenAsync(ct);
            await using var tx=await connection.BeginTransactionAsync(isolation,ct);
            var store=new ManagementStore(connection,tx,ct,calendar) {
                IsDirectorRevision=RestrictedRuntime.DirectorRevision(http.RequestServices.GetRequiredService<IConfiguration>())
            };
            await store.Execute("""
                SET ANSI_NULLS ON; SET ANSI_PADDING ON; SET ANSI_WARNINGS ON; SET ARITHABORT ON;
                SET CONCAT_NULL_YIELDS_NULL ON; SET QUOTED_IDENTIFIER ON; SET NUMERIC_ROUNDABORT OFF;
                """+ManagementStore.ScopeLockSql,new { Mode=exclusive ? "Exclusive" : "Shared" });
            var result=await action(store,request,ct);
            await tx.CommitAsync(ct);
            return result;
        }
        catch (ManagementFailure error) { return Results.Json(new { code=error.Code },statusCode:error.Status); }
        catch (Microsoft.Data.SqlClient.SqlException error) when ((PersonnelError(error.Number) ?? ScheduleError(error.Number) ?? (ConfirmedTransfers.Enabled(http.RequestServices.GetRequiredService<IConfiguration>()) ? ConfirmedTransfers.TransferError(error.Number) : null)) is { } outcome)
        {
            return Results.Json(new { code=outcome.Code },statusCode:outcome.Status);
        }
    }

    private async Task<IResult> CreatePreview(HttpContext http,bool clinical)
    {
        DirectorCommand? command;
        try { command=await http.Request.ReadFromJsonAsync<DirectorCommand>(Json,http.RequestAborted); }
        catch (Exception e) when (e is JsonException or InvalidOperationException) { return Results.BadRequest(); }
        if (command is null || !Valid(command) || ClinicalCommand(command.Operation)!=clinical) return Results.BadRequest();
        if (PersonnelCommand(command) && !RestrictedRuntime.DirectorRevision(http.RequestServices.GetRequiredService<IConfiguration>()))
            return Results.NotFound();
        if (Operations[command.Operation]==ScheduleWrite || ConfirmedOperation(command))
            command=command with { ExpectedVersion=command.ExpectedVersion!.ToUpperInvariant() };
        if (command.Schedule is { } change)
            command=command with { Schedule=change with
            {
                Windows=change.Windows.OrderBy(w=>w.Weekday).ThenBy(w=>w.StartTime).ToArray()
            }};
        if (CaseCommand(command.Operation) && !CareEnabled(http)) return Results.NotFound();
        if (Operational(command) && http.RequestServices.GetRequiredService<IConfiguration>()["Phase73A:OperationsEnabled"]!="true")
            return Results.NotFound();
        var transfer=ConfirmedOperation(command);
        if (transfer && !ConfirmedTransfers.Enabled(http.RequestServices.GetRequiredService<IConfiguration>())) return Results.NotFound();
        var id=Guid.NewGuid();
        var target=command.RequestId.ToString("D");
        return await Within(http,transfer || CaseCommand(command.Operation),async (store,request,ct) =>
        {
            var bound=command.Operation=="allocate_intake" ? await BindAllocation(store,request,command,ct) : command;
            var payload=JsonSerializer.Serialize(bound,Json);
            var digest=SHA256.HashData(Encoding.UTF8.GetBytes(payload));
            var care=CaseCommand(bound.Operation);
            if (care) await store.Grants(request.Actor.Account,Operations[bound.Operation],bound.Year,[bound.Department]);
            else await Authorize(store,request,bound,ct);
            if (await Existing(store,request,bound,digest) is null)
                await Transition(store,request,bound,apply:false,ct);
            else if (care) await Authorize(store,request,bound,ct);
            await store.Execute("EXEC clauth.SaveDirectorPreview @id=@id,@Account=@Account,@Session=@Session,@RequestId=@RequestId,@Operation=@Operation,@target=@target,@digest=@digest,@payload=@payload;",new { id,request.Actor.Account,request.Actor.Session,command.RequestId,command.Operation,target,digest,payload });
            return Results.Ok(new { previewId=id,bound.RequestId,bound.Operation,bound.EmployeeId,bound.Department,bound.Year,bound.Destination,bound.TargetDepartment });
        },clinical,transfer ? IsolationLevel.Serializable : IsolationLevel.ReadCommitted);
    }

    private async Task<IResult> UsePreview(HttpContext http,Guid previewId,bool commit,bool clinical)
    {
        if (previewId==Guid.Empty || http.Request.QueryString.HasValue || commit &&
            (http.Request.ContentLength is >0 || http.Request.Headers.ContainsKey("Transfer-Encoding")))
            return Results.BadRequest();
        var transferEnabled=ConfirmedTransfers.Enabled(http.RequestServices.GetRequiredService<IConfiguration>());
        return await Within(http,commit || transferEnabled,async (store,request,ct) =>
        {
            var preview=await store.Preview(previewId,request.Actor.Account,request.Actor.Session);
            if (preview is null) return Results.NotFound();
            var command=JsonSerializer.Deserialize<DirectorCommand>(preview.CommandJson,Json);
            if (command is null || !Valid(command,stored:true) || command.Operation!=preview.Operation ||
                command.RequestId!=preview.RequestId || command.RequestId.ToString("D")!=preview.Target ||
                !CryptographicOperations.FixedTimeEquals(preview.Digest,SHA256.HashData(Encoding.UTF8.GetBytes(preview.CommandJson))))
                throw new InvalidDataException("Stored director preview differs.");
            if (ClinicalCommand(command.Operation)!=clinical || CaseCommand(command.Operation) && !CareEnabled(http)) return Results.NotFound();
            if (Operational(command) && http.RequestServices.GetRequiredService<IConfiguration>()["Phase73A:OperationsEnabled"]!="true")
                return Results.NotFound();
            if (ConfirmedOperation(command) && !transferEnabled) return Results.NotFound();
            if (PersonnelCommand(command) && !RestrictedRuntime.DirectorRevision(http.RequestServices.GetRequiredService<IConfiguration>()))
                return Results.NotFound();
            var care=CaseCommand(command.Operation);
            if (care) await store.Grants(request.Actor.Account,Operations[command.Operation],command.Year,[command.Department]);
            else await Authorize(store,request,command,ct);
            var existing=await Existing(store,request,command,preview.Digest);
            // A direct final command consumes its proof before acquiring the signed ERP authority locks.
            // Do not hold those locks across the separate ERP proof-consumption transaction.
            if (existing is null && (!commit || !ConfirmedOperation(command))) await Transition(store,request,command,apply:false,ct);
            else if (care) await Authorize(store,request,command,ct);
            if (!commit) return Results.Ok(new
            {
                preview.Operation,preview.Target,digest=Convert.ToHexString(preview.Digest)
            });
            var assurance=await authority.ConsumeDirectorProof(request.Token,preview.Operation,preview.Target,preview.Digest,ct);
            if (assurance==401) return Results.Unauthorized();
            if (assurance!=204) return Results.Json(new { code="step_up_required" },statusCode:403);
            if (!care || existing is not null) await Authorize(store,request,command,ct);
            if (existing is not null) return Results.Content(existing.ResultJson,"application/json");
            if (ConfirmedOperation(command))
                return Results.Content(await CommitConfirmed(store,request,command,preview),"application/json");
            // Locks remain held through the CL commit. The ERP proof has already been consumed.
            var affected=await Transition(store,request,command,apply:true,ct);
            var result=JsonSerializer.Serialize(new DirectorResult(command.RequestId,affected),Json);
            if (clinical)
            {
                await store.Execute("EXEC clauth.SaveClinicalDirectorReceipt @Account=@Account,@RequestId=@RequestId,@Digest=@Digest,@result=@result,@HandoffId=@HandoffId,@Session=@Session,@Operation=@Operation;",new { request.Actor.Account,request.Actor.Session,command.RequestId,preview.Digest,result,
                        command.HandoffId,command.Operation });
                return Results.Content(result,"application/json");
            }
            await store.Execute("EXEC clauth.SaveDirectorReceipt @Account=@Account,@RequestId=@RequestId,@Digest=@Digest,@result=@result,@Session=@Session,@Operation=@Operation,@Department=@Department,@schoolYear=@schoolYear,@Reason=@Reason,@Target=@Target,@change=@change;",new { request.Actor.Account,request.Actor.Session,command.RequestId,command.Operation,command.Department,
                    schoolYear=store.Start,command.Reason,preview.Target,preview.Digest,result,
                    change=JsonSerializer.Serialize(new
                    {
                        affected,command.EmployeeId,command.Destination,command.TargetDepartment,command.From,command.To,command.Program,command.Grade,
                        predecessor=command.Id,previousVersion=command.ExpectedVersion
                    },Json) });
            return Results.Content(result,"application/json");
        },clinical,transferEnabled ? IsolationLevel.Serializable : IsolationLevel.ReadCommitted);
    }

    private static bool CareEnabled(HttpContext http) =>
        http.RequestServices.GetRequiredService<IConfiguration>()["Phase73B:CaseTransfersEnabled"]=="true";

    private async Task<IResult> EligibilityRead(HttpContext http,string employee,int year,string department,bool history)
    {
        if (!AuthorityClient.ValidId(employee) || !ManagementStore.Departments.Contains(department)) return Results.BadRequest();
        return await Within(http,false,async (store,request,ct) =>
        {
            var capability=history ? "director_roster" : Eligibility;
            await store.Grants(request.Actor.Account,capability,year,[department]);
            var fact=await authority.DirectorFacts(request.Token,employee,department,year,null,null,capability,ct);
            if (fact is null || !fact.Eligible) return Results.NotFound();
            await EmployeeGrants(store,request,capability,year,employee,fact.AsOf,department,true);
            if (!history) return Results.Ok(new { fact.EmployeeId,fact.FirstName,fact.LastName,fact.Office,fact.Eligible,fact.AsOf });
            var rows=await store.Many<EligibilityRow>("""
                SELECT Id,EmployeeId,State,EffectiveFrom,EffectiveTo,Version,Provenance FROM clauth.EligibilityPeriod
                WHERE EmployeeId=@employee AND EffectiveFrom<@End AND (EffectiveTo IS NULL OR EffectiveTo>=@Start) ORDER BY Id;
                """,new { employee,store.Start,store.End });
            return Results.Ok(rows.Select(row=>new { row.Id,row.State,row.EffectiveFrom,row.EffectiveTo,row.Provenance,version=Convert.ToHexString(row.Version) }));
        });
    }

    private async Task<IResult> ReadCoverage(HttpContext http,int year,string department,DateOnly? date,string? program,int? grade)
    {
        if (!ManagementStore.Departments.Contains(department) || !ValidProgram(program) || grade is <1 or >12)
            return Results.BadRequest();
        return await Within(http,false,async (store,request,ct) =>
        {
            const string capability="director_coverage_read";
            await store.Grants(request.Actor.Account,capability,year,[department]);
            var fact=await authority.DirectorFacts(request.Token,null,department,year,program,grade,capability,ct);
            if (fact is null) return Results.NotFound();
            var day=ManagementStore.Day(date ?? fact.AsOf);
            if (day<store.Start || day>=store.End) return Results.NotFound();
            var rows=(await store.CoverageAt(department,program,grade,day)).ToArray();
            var rule=rows.FirstOrDefault();
            var providers=new Dictionary<string,bool>(StringComparer.Ordinal);
            foreach (var employee in rows.Where(row=>row.Provider is not null).Select(row=>row.Provider!).Distinct(StringComparer.Ordinal))
                providers.Add(employee,(await authority.DirectorFacts(request.Token,employee,department,year,program,grade,capability,ct))?.Eligible==true);
            return Results.Ok(new
            {
                year,department,asOf=DateOnly.FromDateTime(day),rule?.Id,
                employeeId=rule?.Provider is { } who && providers[who] ? who : null,
                replacement=rule?.Provider is { } replacee && providers[replacee] && rule.IsReplacement,
                available=rule?.Provider is { } candidate && providers[candidate],
                periods=(await store.Many<CoverageRow>("""
                    SELECT c.Id,c.ResponsibilityId,c.SubstituteId,c.EffectiveFrom,c.EffectiveTo,c.Version
                     FROM clauth.CoveragePeriod c JOIN clauth.ResponsibilityPeriod r ON r.Id=c.ResponsibilityId
                     WHERE r.Department=@department AND r.SchoolYear=@Start
                     ORDER BY c.EffectiveFrom,c.Id;
                    """,new { department,store.Start })).Select(row=>new
                    {
                        row.Id,row.ResponsibilityId,row.SubstituteId,row.EffectiveFrom,row.EffectiveTo,
                        version=Convert.ToHexString(row.Version)
                    })
            });
        });
    }

    private async Task<IResult> ReadResponsibilities(HttpContext http,int year,string department)
    {
        if (!ManagementStore.Departments.Contains(department)) return Results.BadRequest();
        return await Within(http,false,async (store,request,ct) =>
        {
            store.Schoolwide=store.IsDirectorRevision;
            const string capability="director_assignments";
            await store.Grants(request.Actor.Account,capability,year,[department]);
            if (await authority.DirectorFacts(request.Token,null,department,year,null,null,capability,ct) is null)
                return Results.NotFound();
            var rows=await store.Many<ResponsibilityRow>("""
                SELECT Id,EmployeeId,Department,Program,Grade,SchoolYear,EffectiveFrom,EffectiveTo,Version
                  FROM clauth.ResponsibilityPeriod WHERE Department=@department AND SchoolYear=@Start ORDER BY Id;
                """,new { department,store.Start });
            return Results.Ok(rows.Select(row=>new { row.Id,row.EmployeeId,row.Department,row.Program,row.Grade,
                row.SchoolYear,row.EffectiveFrom,row.EffectiveTo,version=Convert.ToHexString(row.Version) }));
        });
    }

    private async Task Authorize(ManagementStore store,VerifiedRequest request,DirectorCommand c,CancellationToken ct)
    {
        if (CaseCommand(c.Operation))
        {
            await AuthorizeCare(store,request,c,ct);
            return;
        }
        if (ConfirmedOperation(c))
        {
            await AuthorizeConfirmed(store,request,c.Year,c.Department,ct);
            return;
        }
        if (Operational(c))
        {
            var appointment=await ScopedAppointment(store,request,c,ct);
            if (await authority.DirectorFacts(request.Token,c.Destination!,appointment.Department,c.Year,appointment.Program,
                appointment.Grade,Operations[c.Operation],ct) is not { Eligible:true })
                throw new ManagementFailure(409,c.Operation=="allocate_intake" ? "coverage_unavailable" : "destination_ineligible");
            return;
        }
        if (PersonnelCommand(c))
        {
            await AuthorizePersonnel(store,request,c,ct);
            return;
        }
        var capability=Operations[c.Operation];
        await store.Grants(request.Actor.Account,capability,c.Year,[c.Department]);
        var source=await authority.DirectorFacts(request.Token,c.EmployeeId,c.Department,c.Year,c.Program,c.Grade,capability,ct);
        if (source is not { Eligible:true }) throw new ManagementFailure(404,"resource_not_found");
        if (capability==ScheduleWrite)
        {
            await ScheduleScope(store,request,c.EmployeeId,c.Year,c.Department,c.From,c.To!.Value,source,capability);
            return;
        }
        await EmployeeGrants(store,request,capability,c.Year,c.EmployeeId,source.AsOf,c.Department,capability==Eligibility);
        var destination=c.Destination;
        if (c.Operation is "amend_coverage" or "end_coverage")
            destination=(await store.Coverage(c.Id!.Value))?.SubstituteId ??
                throw new ManagementFailure(404,"resource_not_found");
        if (destination is not null)
        {
            if (c.Operation!="end_coverage")
            {
                var target=await authority.DirectorFacts(request.Token,destination,c.Department,c.Year,c.Program,c.Grade,capability,ct);
                if (target is not { Eligible:true } || target.AsOf!=source.AsOf ||
                    target.EffectiveTo.HasValue && ManagementStore.Day(c.To!.Value)>target.EffectiveTo.Value)
                    throw new ManagementFailure(404,"resource_not_found");
            }
            await EmployeeGrants(store,request,capability,c.Year,destination,source.AsOf,c.Department,false);
        }
        if (c.Year!=store.Year || c.From<source.AsOf || ManagementStore.Day(c.From)>=store.End ||
            c.To.HasValue && ManagementStore.Day(c.To.Value)>store.End ||
            source.EffectiveTo.HasValue && (ManagementStore.Day(c.From)>=source.EffectiveTo.Value ||
                c.To.HasValue && ManagementStore.Day(c.To.Value)>source.EffectiveTo.Value))
            throw new ManagementFailure(409,"effective_period_invalid");
    }

    private static async Task EmployeeGrants(ManagementStore store,VerifiedRequest request,string capability,int year,
        string employee,DateOnly day,string department,bool requireAnchorOrAssignment)
    {
        var needed=await store.EmployeeScopes(employee,ManagementStore.Day(day));
        if (requireAnchorOrAssignment && (needed.Length==0 || !needed.Contains(department,StringComparer.Ordinal)))
            throw new ManagementFailure(404,"resource_not_found");
        await store.Grants(request.Actor.Account,capability,year,needed.Append(department));
    }

    private static async Task<DirectorReceipt?> Existing(ManagementStore store,VerifiedRequest request,DirectorCommand command,byte[] digest)
    {
        var receipt=await store.Receipt(request.Actor.Account,command.RequestId);
        if (receipt is not null && !CryptographicOperations.FixedTimeEquals(receipt.Digest,digest))
            throw new ManagementFailure(409,"request_id_conflict");
        return receipt;
    }

    private static bool Valid(DirectorCommand c,bool stored=false) =>
        c.RequestId!=Guid.Empty && c.Operation is not null && Operations.TryGetValue(c.Operation,out var capability) &&
        ManagementStore.Departments.Contains(c.Department) && c.Year is >=2000 and <=2197 &&
        c.Reason is { Length:>0 and <=32 } && c.Reason.All(ch=>ch=='_' || char.IsAsciiLetterUpper(ch) || char.IsAsciiDigit(ch)) &&
        ValidProgram(c.Program) && c.Grade is null or >=1 and <=12 &&
        (c.TargetDepartment is null || PersonnelCommand(c)) &&
        (ConfirmedOperation(c) ? c.Schedule is null && c.HandoffId is null && c.HandoffExpiresUtc is null &&
            c.HandoffItems is null && ValidConfirmed(c) : c.TransferProposalId is null &&
        (capability==ScheduleWrite ? ValidSchedule(c) : c.Schedule is null &&
        (CaseCommand(c.Operation) ? ValidCaseCommand(c) : c.HandoffId is null && c.HandoffExpiresUtc is null && c.HandoffItems is null &&
        (PersonnelCommand(c) ? ValidPersonnelCommand(c) : c.TargetDepartment is null &&
        (Operational(c) ? ValidOperational(c,stored) : AuthorityClient.ValidId(c.EmployeeId) && c.EmployeeId!="EMP0307" &&
        (c.Operation is "transfer" or "replace" ? AuthorityClient.ValidId(c.Destination) && c.Destination!=c.EmployeeId && c.Destination!="EMP0307" :
            c.Destination is null) &&
        (c.Operation is "assign" or "amend" or "transfer" or "replace" or "amend_coverage" ? c.To>c.From : c.To is null) &&
        (c.Operation=="assign" ? c.Id is null && c.ExpectedVersion is null :
            c.ExpectedVersion is { Length:16 } && c.ExpectedVersion.All(char.IsAsciiHexDigit) &&
            (capability==Eligibility ? c.Id is null : c.Id>0)) &&
        (capability==Eligibility ? c.Program is null && c.Grade is null : true))))));

    private static bool ValidOperational(DirectorCommand c,bool stored) =>
        c.Id is >0 and <=int.MaxValue && c.ExpectedVersion is { Length:64 } && c.ExpectedVersion.All(char.IsAsciiHexDigit) &&
        c.To is null && c.Program is null && c.Grade is null && c.From!=default &&
        (c.Operation=="allocate_intake" ? c.EmployeeId is null &&
            (stored ? AuthorityClient.ValidId(c.Destination) && c.Destination!="EMP0307" : c.Destination is null) :
            AuthorityClient.ValidId(c.EmployeeId) && AuthorityClient.ValidId(c.Destination) &&
            c.EmployeeId!="EMP0307" && c.Destination!="EMP0307" && c.EmployeeId!=c.Destination);

    private static bool ValidProgram(string? value) => value is null ||
        value.Length is >0 and <=10 && value.All(ch=>char.IsAsciiLetterUpper(ch) || char.IsAsciiDigit(ch) || ch=='-');

    private Task<long?> Transition(ManagementStore store,VerifiedRequest request,DirectorCommand c,bool apply,CancellationToken ct) =>
        Operations[c.Operation] switch
        {
            CaseTransfer or HandoffApprove or HandoffAccept => ChangeCase(store,request,c,apply,ct),
            Eligibility => ChangeEligibility(store,c,apply),
            Assignments => PersonnelCommand(c) ? ChangePersonnel(store,request,c,apply,ct) : ChangeResponsibility(store,c,apply),
            Coverage => ChangeCoverage(store,c,apply),
            ScheduleWrite => ChangeCalendar(store,c,apply),
            ConfirmedTransfers.Capability => ChangeConfirmed(store,request,c,apply),
            _ => ChangeOwner(store,request,c,apply,ct)
        };

    private static async Task<long?> ChangeEligibility(ManagementStore store,DirectorCommand c,bool apply)
    {
        var from=ManagementStore.Day(c.From);
        var old=await store.Eligibility(c.EmployeeId,from);
        if (old is null || old.EffectiveTo is not null) throw new ManagementFailure(409,"eligibility_transition_invalid");
        ManagementStore.Expect(old.Version,c.ExpectedVersion);
        var state=c.Operation switch
        {
            "appoint" when old.Provenance.StartsWith("Accepted Phase 3B",StringComparison.Ordinal) &&
                c.EmployeeId=="EMP0306" => "APPOINTED",
            "activate" when old.State is "APPOINTED" or "INACTIVE" => "ACTIVE",
            "deactivate" when old.State=="ACTIVE" => "INACTIVE",
            _ => throw new ManagementFailure(409,"eligibility_transition_invalid")
        };
        if (state!="ACTIVE")
        {
            await store.EnsureClear(c.EmployeeId,from);
            if (await store.One<int>("""
                SELECT COUNT(*) FROM clauth.CoveragePeriod c
                WHERE c.SubstituteId=@EmployeeId AND c.EffectiveTo>@from AND c.EffectiveFrom<c.EffectiveTo;
                """,new { c.EmployeeId,from })!=0)
                throw new ManagementFailure(409,"coverage_active");
        }
        if (!apply) return null;
        return await store.One<long>("EXEC clauth.SetDirectorEligibility @Id=@Id,@EmployeeId=@EmployeeId,@from=@from,@state=@state;",new { old.Id,c.EmployeeId,from,state });
    }

    private static async Task<long?> ChangeResponsibility(ManagementStore store,DirectorCommand c,bool apply)
    {
        var from=ManagementStore.Day(c.From);
        var old=c.Id.HasValue ? await store.Responsibility(c.Id.Value) : null;
        if (c.Id.HasValue)
        {
            if (old is null || old.EmployeeId!=c.EmployeeId || old.Department!=c.Department || old.SchoolYear!=store.Start)
                throw new ManagementFailure(404,"resource_not_found");
            ManagementStore.Expect(old.Version,c.ExpectedVersion);
            if (old.EffectiveTo<=from || from<old.EffectiveFrom) throw new ManagementFailure(409,"effective_period_invalid");
            await store.EnsureClear(c.EmployeeId,from);
            await store.NoDependentCoverage(old.Id,from);
        }
        if (c.Operation=="end_assignment")
        {
            if (apply) await store.Execute("EXEC clauth.EndDirectorResponsibility @Id=@Id,@from=@from;",new { c.Id,from });
            return c.Id;
        }
        var employee=c.Destination ?? c.EmployeeId;
        var until=ManagementStore.Day(c.To!.Value);
        if (c.Operation=="transfer" && (old!.Program!=c.Program || old.Grade!=c.Grade || old.EffectiveTo!=until))
            throw new ManagementFailure(409,"transfer_scope_changed");
        var eligibility=await store.Eligibility(employee,from);
        if (eligibility is not { State:"ACTIVE" } || eligibility.EffectiveTo<until)
            throw new ManagementFailure(409,"counselor_ineligible");
        await store.NoPrimaryOverlap(c,c.Id);
        if (!apply) return null;
        return await store.One<long>("EXEC clauth.SetDirectorResponsibility @Id=@Id,@employee=@employee,@Department=@Department,@Program=@Program,@Grade=@Grade,@Start=@Start,@from=@from,@until=@until;",new { employee,c.Department,c.Program,c.Grade,store.Start,from,until,c.Id });
    }

    private static async Task<long?> ChangeCoverage(ManagementStore store,DirectorCommand c,bool apply)
    {
        var from=ManagementStore.Day(c.From);
        var old=c.Operation=="replace" ? null : await store.Coverage(c.Id!.Value);
        if (c.Operation!="replace" && old is null) throw new ManagementFailure(404,"resource_not_found");
        var source=await store.Responsibility(old?.ResponsibilityId ?? c.Id!.Value);
        if (source is null || source.EmployeeId!=c.EmployeeId || source.Department!=c.Department ||
            source.Program!=c.Program || source.Grade!=c.Grade)
            throw new ManagementFailure(404,"resource_not_found");
        ManagementStore.Expect(old?.Version ?? source.Version,c.ExpectedVersion);
        if (from<source.EffectiveFrom || from>=source.EffectiveTo || old is not null && (from<old.EffectiveFrom || from>=old.EffectiveTo))
            throw new ManagementFailure(409,"effective_period_invalid");
        var substitute=old?.SubstituteId ?? c.Destination!;
        if (old is not null) await store.EnsureClear(substitute,from);
        if (c.Operation=="end_coverage")
        {
            if (apply) await store.Execute("EXEC clauth.EndDirectorCoverage @Id=@Id,@from=@from;",new { c.Id,from });
            return c.Id;
        }
        var until=ManagementStore.Day(c.To!.Value);
        var eligibility=await store.Eligibility(substitute,from);
        if (until>source.EffectiveTo || eligibility is not { State:"ACTIVE" } || eligibility.EffectiveTo<until)
            throw new ManagementFailure(409,"coverage_ineligible");
        await store.NoCoverageOverlap(source.Id,from,until,source.EmployeeId,substitute,old?.Id);
        if (!apply) return null;
        return await store.One<long>("EXEC clauth.SetDirectorCoverage @oldId=@oldId,@sourceId=@sourceId,@substitute=@substitute,@from=@from,@until=@until;",new { oldId=old?.Id,sourceId=source.Id,substitute,from,until });
    }
}
