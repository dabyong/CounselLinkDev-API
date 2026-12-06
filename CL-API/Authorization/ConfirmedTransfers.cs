using System.Data;
using System.Data.Common;
using System.Text.Json;
using System.Text.Json.Serialization;
using CounselLink.API.Data;
using CounselLink.Hosting;
using Dapper;
using Microsoft.Data.SqlClient;

namespace CounselLink.API.Authorization;

internal sealed record ConfirmedTransferDecision(Guid RequestId,string? ExpectedVersion,string? Decision);
internal sealed record ConfirmedTransferResult(Guid ProposalId,string State,string Version,DateTime OccurredUtc);
internal sealed record ConfirmedTransferView(Guid ProposalId,int AppointmentId,string CurrentOwner,string Destination,
    string CurrentCounselorName,string DestinationCounselorName,DateTime AppointmentDate,TimeSpan StartTime,TimeSpan EndTime,
    DateTime CreatedUtc,DateTime ExpiresUtc,string State,string Version,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] string? ReasonCode,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] string? LastReasonCode,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] bool? NeedsBookingReview);
internal sealed record ConfirmedTransferNotice(long NoticeId,Guid ProposalId,int AppointmentId,string Event,
    DateTime AppointmentDate,TimeSpan StartTime,TimeSpan EndTime,string ProposedCounselor,string ProposedCounselorName,DateTime OccurredUtc);
internal sealed record TransferDestination(string EmployeeId,string DisplayName);

internal sealed class ConfirmedTransfers(IDbConnectionFactory connections)
{
    internal const string Capability="director_confirmed_appointment_transfer";
    internal const string SessionOptions="""
        SET ANSI_NULLS ON; SET ANSI_PADDING ON; SET ANSI_WARNINGS ON; SET ARITHABORT ON;
        SET CONCAT_NULL_YIELDS_NULL ON; SET QUOTED_IDENTIFIER ON; SET NUMERIC_ROUNDABORT OFF;
        """;
    private static readonly JsonSerializerOptions Json=new(JsonSerializerDefaults.Web)
    {
        UnmappedMemberHandling=JsonUnmappedMemberHandling.Disallow
    };

    internal static bool Enabled(IConfiguration configuration) => RestrictedRuntime.Enabled(configuration) &&
        configuration["PhaseR4B:ConfirmedTransfersEnabled"]=="true" && configuration["Phase72B:ManagementEnabled"]=="true" &&
        configuration["Phase73A:OperationsEnabled"]=="true" && configuration["PhaseR4A:AppointmentListsEnabled"]=="true";

    internal static void Map(IEndpointRouteBuilder app)
    {
        var group=app.MapGroup("/api/confirmed-transfers/v1")
            .WithMetadata(new CounselingAccessAttribute(CounselingPolicy.StudentOrCounselor));
        group.MapGet("/proposals",(HttpContext http,ConfirmedTransfers service)=>service.Read(http,null));
        group.MapGet("/proposals/{id:guid}",(HttpContext http,Guid id,ConfirmedTransfers service)=>service.Read(http,id));
        group.MapPost("/proposals/{id:guid}/decisions",(HttpContext http,Guid id,ConfirmedTransfers service)=>service.Decide(http,id));
        group.MapGet("/notifications",(HttpContext http,long? after,ConfirmedTransfers service)=>service.Inbox(http,after));
    }

    private async Task<IResult> Read(HttpContext http,Guid? id)
    {
        var actor=PolicyGate.Get(http).Actor;
        using var conn=connections.CreateConnection();
        var items=(await conn.QueryAsync<ConfirmedTransferView>(new CommandDefinition(
            "EXEC clauth.ReadConfirmedTransfers @Actor,@Identity,@Audience,@Proposal;",
            new { Actor=actor.Account,Identity=actor.Id,Audience=actor.Student ? "student" : "counselor",Proposal=id },
            cancellationToken:http.RequestAborted))).ToArray();
        return id.HasValue ? items.Length==0 ? Results.NotFound() : Results.Ok(items[0]) : Results.Ok(new { items });
    }

    private async Task<IResult> Inbox(HttpContext http,long? after)
    {
        if (after<0) return Results.BadRequest();
        var actor=PolicyGate.Get(http).Actor;
        using var conn=connections.CreateConnection();
        var items=(await conn.QueryAsync<ConfirmedTransferNotice>(new CommandDefinition(
            "EXEC clauth.ReadConfirmedTransferNotices @Audience,@Recipient,@After;",
            new { Audience=actor.Student ? "student" : "counselor",Recipient=actor.Id,After=after??0 },
            cancellationToken:http.RequestAborted))).ToArray();
        return Results.Ok(new { items,next=items.Length==100 ? items[^1].NoticeId : (long?)null });
    }

    private async Task<IResult> Decide(HttpContext http,Guid id)
    {
        ConfirmedTransferDecision? input;
        try { input=await http.Request.ReadFromJsonAsync<ConfirmedTransferDecision>(Json,http.RequestAborted); }
        catch (Exception error) when (error is JsonException or InvalidOperationException) { return Results.BadRequest(); }
        var actor=PolicyGate.Get(http).Actor;
        if (id==Guid.Empty || input is null || input.RequestId==Guid.Empty || !ValidVersion(input.ExpectedVersion) ||
            !(input.Decision is "accept" or "decline" || !actor.Student && input.Decision=="withdraw"))
            return Results.BadRequest(new { code="invalid_transfer_request" });
        var action=(actor.Student ? "student_" : "counselor_")+input.Decision;
        try
        {
            var result=await Change(new { Proposal=id,Action=action,Actor=actor.Account,Identity=actor.Id,
                Request=input.RequestId,Version=Convert.FromHexString(input.ExpectedVersion!) },http.RequestAborted);
            return result is null ? Results.NotFound() : Results.Ok(result);
        }
        catch (SqlException error) when (TransferError(error.Number) is { } outcome)
        {
            return Results.Json(new { code=outcome.Code },statusCode:outcome.Status);
        }
    }

    internal static bool ValidVersion(string? version) => version is { Length:16 } && version.All(char.IsAsciiHexDigit);

    internal static ManagementFailure? TransferError(int number) => number switch
    {
        56542 => new(400,"invalid_transfer_request"),
        56543 or 56539 or 56531 or 56420 or 1205 or 1222 => new(503,"authorization_unavailable"),
        56544 => new(409,"appointment_ineligible"),
        56545 => new(409,"transfer_pending"),
        56546 => new(404,"resource_not_found"),
        56547 => new(409,"transfer_version_conflict"),
        56548 => new(409,"transfer_not_actionable"),
        >=51909 and <=51919 or 52021 => new(409,"schedule_conflict"),
        _ => null
    };

    private async Task<ConfirmedTransferResult?> Change(object parameters,CancellationToken ct)
    {
        await using var conn=(DbConnection)connections.CreateConnection();
        await conn.OpenAsync(ct);
        await using var tx=await conn.BeginTransactionAsync(IsolationLevel.Serializable,ct);
        await conn.ExecuteAsync(new CommandDefinition(SessionOptions+ManagementStore.ScopeLockSql,
            new { Mode="Exclusive" },tx,12,cancellationToken:ct));
        var result=await conn.QuerySingleOrDefaultAsync<ConfirmedTransferResult>(new CommandDefinition(
            "clauth.DecideConfirmedTransfer",parameters,tx,20,CommandType.StoredProcedure,cancellationToken:ct));
        await tx.CommitAsync(ct);
        return result;
    }

    internal async Task<Guid[]> ReconcileBatch(Guid? after,CancellationToken ct)
    {
        using var conn=connections.CreateConnection();
        return (await conn.QueryAsync<Guid>(new CommandDefinition("EXEC clauth.ReadConfirmedTransferReconcile @After;",
            new { After=after },cancellationToken:ct))).ToArray();
    }

    internal async Task Reconcile(Guid proposal,CancellationToken ct) =>
        _=await Change(new { Proposal=proposal,Action="reconcile" },ct);
}

internal sealed class ConfirmedTransferReconciler(IServiceScopeFactory scopes,ILogger<ConfirmedTransferReconciler> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer=new PeriodicTimer(TimeSpan.FromSeconds(30));
        Guid? after=null;
        do
        {
            await using var scope=scopes.CreateAsyncScope();
            var service=scope.ServiceProvider.GetRequiredService<ConfirmedTransfers>();
            try
            {
                var ids=await service.ReconcileBatch(after,stoppingToken);
                foreach (var id in ids)
                {
                    try { await service.Reconcile(id,stoppingToken); }
                    catch (SqlException error) { logger.LogWarning("Transfer reconciliation deferred (SQL {Number})",error.Number); }
                }
                after=ids.Length==32 ? ids[^1] : null;
            }
            catch (SqlException error) { logger.LogWarning("Transfer reconciliation batch unavailable (SQL {Number})",error.Number); }
        } while(await timer.WaitForNextTickAsync(stoppingToken));
    }
}
