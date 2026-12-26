using System.Text.Json;
using System.Transactions;
using CounselLink.API.Authorization;
using CounselLink.Erp.Auth;
using CounselLink.Erp.Data;
using CounselLink.Erp.Repositories;
using CounselLink.Erp.Resource;
using ErpScopeRequest = CounselLink.Erp.Resource.ScopeRequest;

internal sealed class SimpleBridge(IServiceScopeFactory scopes) : ILocalAuthority, ILocalCounselingScope
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task<CounselingActor?> Authenticate(string? raw, string audience, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        await using var scope = scopes.CreateAsyncScope();
        var actor = await scope.ServiceProvider.GetRequiredService<ResourceIdentity>().Authenticate(raw, audience);
        return actor is null ? null : new(actor.Subject, actor.SessionId, actor.Id, actor.Student);
    }

    public async Task<ErpFacts?> Facts(string token, string purpose, string id, CancellationToken ct, string? schoolYear)
    {
        // The split-host implementation makes this lookup over HTTP. Preserve that
        // transaction boundary while the caller holds its counseling write locks.
        using var outsideCounseling = new TransactionScope(TransactionScopeOption.Suppress,
            TransactionScopeAsyncFlowOption.Enabled);
        await using var scope = scopes.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var result = await AuthorizationFacts.Read(new(token, purpose, id, schoolYear),
            services.GetRequiredService<ResourceIdentity>(), services.GetRequiredService<StudentRepository>(),
            services.GetRequiredService<ErpDatabase>(), services.GetRequiredService<SyntheticFixture>(), ct);
        return Unwrap<ErpFacts>(result);
    }

    public async Task<DirectorFact?> DirectorFacts(string token, string? employee, string department, int year,
        string? program, int? grade, string capability, CancellationToken ct) =>
        await DirectorFactsForCalendar(token, employee, department, year, program, grade, capability, ct);

    internal async Task<DirectorFact?> DirectorFactsForCalendar(string token, string? employee, string department, int year,
        string? program, int? grade, string capability, CancellationToken ct, bool useBridgeCalendar = false)
    {
        var correlation = Guid.NewGuid();
        await using var scope = scopes.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var result = await DirectorEligibility.Read(new(token, employee, department, year, program, grade, capability, correlation),
            services.GetRequiredService<ResourceIdentity>(), services.GetRequiredService<ErpDatabase>(),
            services.GetRequiredService<SyntheticFixture>(), ct, useBridgeCalendar);
        var value = Unwrap<DirectorFact>(result);
        return value is not null && value.CorrelationId == correlation && value.EmployeeId == employee ? value : null;
    }

    public async Task<int> ConsumeDirectorProof(string token, string operation, string target, byte[] digest, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        await using var scope = scopes.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var actor = await services.GetRequiredService<ResourceIdentity>().Authenticate(token, AuthorityHost.CounselingAudience);
        if (actor is null) return StatusCodes.Status401Unauthorized;
        return services.GetRequiredService<SimpleSessions>().Consume(actor, operation, target, digest)
            ? StatusCodes.Status204NoContent : StatusCodes.Status403Forbidden;
    }

    public async Task<ScopeReply?> Decide(ErpScopeRequest request, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var context = new DefaultHttpContext { RequestServices = services, RequestAborted = ct };
        var candidates = request.Candidates.Select(fact => new CounselLink.API.Authorization.EnrollmentFact(fact.EnrollmentId,
            fact.IdNumber, fact.StartYear, fact.PeriodKind, fact.Level, fact.DepartmentCode, fact.ProgramCode,
            fact.Grade, fact.Section, fact.Status)).ToArray();
        var input = new ErpScopeEndpoint.ScopeRequest(request.RequestId, request.Subject, request.SessionId,
            request.EmployeeId, request.Purpose, request.AsOf, request.StudentId, candidates, request.ActorAccessToken);
        var result = await ErpScopeEndpoint.Read(context, input, services.GetRequiredService<AuthorityClient>(),
            services.GetRequiredService<CounselingScope>(), services.GetRequiredService<RequestAudit>(), ct);
        var value = Unwrap<ScopeReply>(result);
        return value is { Allowed: not null, EnrollmentIds: not null } && value.RequestId == request.RequestId ? value : null;
    }

    private static T? Unwrap<T>(IResult result) where T : class =>
        result is IStatusCodeHttpResult { StatusCode: 200 } && result is IValueHttpResult { Value: not null } body
            ? JsonSerializer.SerializeToElement(body.Value, Json).Deserialize<T>(Json)
            : null;
}
