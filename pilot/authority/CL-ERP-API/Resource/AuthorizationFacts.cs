using System.Net.Http.Headers;
using System.Text;
using CounselLink.Erp.Auth;
using CounselLink.Erp.Data;
using CounselLink.Erp.DTOs;
using CounselLink.Erp.Repositories;
using OpenIddict.Abstractions;

namespace CounselLink.Erp.Resource;

internal static class AuthorizationFacts
{
    internal sealed record Request(string? ActorAccessToken, string? Purpose, string? IdNumber, string? SchoolYear);
    private sealed record ServiceFact(string Status, string EffectiveFrom, string? EffectiveTo);

    internal static async Task<IResult> Read(Request request, ResourceIdentity identity,
        StudentRepository students, ErpDatabase database, SyntheticFixture fixture, CancellationToken ct)
    {
        var actor = await identity.Authenticate(request.ActorAccessToken, AuthorityHost.CounselingAudience);
        if (actor is null && request.Purpose == "employee_service")
            actor = await identity.Authenticate(request.ActorAccessToken, AuthorityHost.ErpAudience);
        if (actor is null)
            return Failure(401, "invalid_actor");
        if (request.IdNumber is not { } id || !ResourceGate.ValidId(id) ||
            request.Purpose is not ("student_enrollment" or "employee_service" or "booking_target"))
            return Failure(400, "invalid_input");
        if (actor.Student && request.Purpose != "booking_target" && (request.Purpose != "student_enrollment" || id != actor.Id) ||
            request.Purpose == "employee_service" && id != actor.Id || request.Purpose == "booking_target" && !actor.Student)
        {
            var active = await identity.RecordLive(actor, "erp_denied");
            return active ? Failure(404, "resource_not_found") : Failure(401, "invalid_actor");
        }

        AcademicSelector? period = null;
        if (request.SchoolYear is { } year)
        {
            period = AcademicSelector.ParsePortal(year, includeAnnual: true);
            if (period is null || request.Purpose != "student_enrollment")
                return Failure(400, "invalid_input");
        }
        if (!await identity.RecordLive(actor, "erp_authorization_facts"))
            return Failure(401, "invalid_actor");

        if (request.Purpose == "student_enrollment")
        {
            var facts = await students.ScopeFactsAsync(id, period, StudentRepository.AllLevels, fixture.AsOf, ct);
            return Results.Ok(new { asOf = fixture.AsOf, facts });
        }

        var services = await database.QueryAsync<ServiceFact>("""
            SELECT EmploymentStatus AS Status,CONVERT(char(10),EffectiveFrom,23) AS EffectiveFrom,
                   CONVERT(char(10),EffectiveTo,23) AS EffectiveTo
            FROM directory.EmployeeServicePeriod
            WHERE EmployeeID=@Id AND EffectiveFrom<=@AsOf AND (EffectiveTo IS NULL OR @AsOf<EffectiveTo)
            """, new { Id = ErpDatabase.Identifier(id, 7), AsOf = fixture.AsOf.ToDateTime(TimeOnly.MinValue) }, ct);
        return services.Count == 1 ? Results.Ok(new { asOf = fixture.AsOf, service = services[0] }) :
            Failure(services.Count == 0 ? 404 : 503, services.Count == 0 ? "service_not_found" : "authorization_unavailable");
    }

    internal static async Task<bool> AuthenticateWorkload(HttpContext context, AuthorityData data,
        IOpenIddictApplicationManager applications)
    {
        if (context.Request.Headers.Authorization.Count != 1 ||
            !AuthenticationHeaderValue.TryParse(context.Request.Headers.Authorization[0], out var header) ||
            !string.Equals(header.Scheme, "Basic", StringComparison.OrdinalIgnoreCase) ||
            header.Parameter is not { Length: > 0 and <= 1024 } parameter)
            return false;
        string[] pair;
        try { pair = Encoding.UTF8.GetString(Convert.FromBase64String(parameter)).Split(':', 2); }
        catch (FormatException) { return false; }
        if (pair.Length != 2 || pair[0] != AuthorityHost.CounselingAudience)
            return false;
        // Use the exact Phase 5B confidential workload identity, never a user or portal client.
        await using var tx = await data.Begin();
        var application = await applications.FindByClientIdAsync(pair[0], context.RequestAborted);
        var valid = application is not null &&
            await applications.ValidateClientSecretAsync(application, pair[1], context.RequestAborted);
        await tx.CommitAsync();
        return valid;
    }

    private static IResult Failure(int status, string message) =>
        Results.Json(new ResponseResult<object>(message, null), statusCode: status);
}
