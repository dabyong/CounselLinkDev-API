using System.Security.Claims;
using System.Text.Json;
using CounselLink.API.Data;
using Dapper;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.Data.SqlClient;

namespace CounselLink.API.Authorization;

public enum CounselingPolicy
{
    Student, StudentBooking, StudentOrCounselor, AppointmentRead, StudentCancelOrMaintenance,
    Counselor, CounselorSelf, Clinical, Historical, StudentOrHistorical, Director, Maintenance,
    Reference, InternalNotification, Operations, Report, Availability, Directory, AssignmentRead
}

[AttributeUsage(AttributeTargets.Method)]
public sealed class CounselingAccessAttribute(CounselingPolicy policy) : Attribute
{
    public CounselingPolicy Policy { get; } = policy;
}

internal enum EndpointAccess { Health, ErpScope, PortalContext }

internal sealed record VerifiedRequest(CounselingActor Actor, string Token);

internal sealed class RequestAudit(IDbConnectionFactory connections)
{
    internal async Task Write(HttpContext context, string operation, string decision, CounselingActor? actor)
    {
        using var connection = connections.CreateConnection();
        await connection.ExecuteAsync(new CommandDefinition("EXEC clauth.AppendCounselingRequestAudit @Correlation=@Correlation,@Account=@Account,@Session=@Session,@Operation=@Operation,@Decision=@Decision;", new { Correlation = Guid.NewGuid(), Account = actor?.Account, Session = actor?.Session, Operation = operation, Decision = decision },
            cancellationToken: context.RequestAborted));
    }
}

internal static class PolicyGate
{
    private static readonly object Principal = new();
    internal static VerifiedRequest Get(HttpContext context) => (VerifiedRequest)context.Items[Principal]!;

    internal static async Task Invoke(HttpContext context, RequestDelegate next)
    {
        if (!DisposableHost.TrustedRequest(context, context.RequestServices.GetRequiredService<IConfiguration>()))
        {
            await Failure(context, 400, "untrusted_request");
            return;
        }
        var endpoint = context.GetEndpoint();
        if (endpoint is null || endpoint.Metadata.GetMetadata<ControllerActionDescriptor>() is null &&
            endpoint.Metadata.GetMetadata<EndpointRule>()?.Value is EndpointAccess.Health or EndpointAccess.ErpScope)
        {
            await next(context);
            return;
        }

        context.Response.Headers.CacheControl = "no-store";
        try
        {
            if (endpoint.Metadata.GetMetadata<EndpointRule>()?.Value == EndpointAccess.PortalContext &&
                !PortalContext.Workload(context.Request,context.RequestServices.GetRequiredService<IConfiguration>()))
            {
                await Failure(context,401,"invalid_workload");
                return;
            }
            if (endpoint.Metadata.GetMetadata<CounselingAccessAttribute>() is null)
            {
                await Failure(context, 503, "authorization_unavailable");
                return;
            }

            var authority = context.RequestServices.GetRequiredService<AuthorityClient>();
            var token = AuthorityClient.Bearer(context.Request);
            var actor = await authority.Authenticate(token, AuthorityClient.CounselingAudience, context.RequestAborted);
            if (actor is null)
            {
                context.Response.Headers.WWWAuthenticate = "Bearer";
                await Failure(context, 401, "invalid_token");
                return;
            }
            context.Items[Principal] = new VerifiedRequest(actor, token!);
            context.User = new ClaimsPrincipal(new ClaimsIdentity([
                new Claim("sub", actor.Account.ToString("D")),
                new Claim("sid", actor.Session.ToString("D")),
                new Claim("identity_id", actor.Id),
                new Claim("identity_kind", actor.Student ? "student" : "employee")
            ], "CounselLink"));
            await next(context);
        }
        catch (Exception error) when (!context.Response.HasStarted && IsDependencyError(error, context.RequestAborted))
        {
            await Failure(context, 503, "authorization_unavailable");
        }
    }

    internal static bool IsDependencyError(Exception error, CancellationToken aborted) =>
        error is HttpRequestException or JsonException or SqlException or InvalidDataException or KeyNotFoundException
            or System.Transactions.TransactionException || error is OperationCanceledException && !aborted.IsCancellationRequested;

    private static Task Failure(HttpContext context, int status, string code)
    {
        context.Response.StatusCode = status;
        return context.Response.WriteAsJsonAsync(new { code }, context.RequestAborted);
    }
}

internal sealed record EndpointRule(EndpointAccess Value);
