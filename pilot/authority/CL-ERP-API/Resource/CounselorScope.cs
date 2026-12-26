using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Net.Security;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using CounselLink.Erp.Data;
using CounselLink.Erp.Hosting;
using CounselLink.Erp.Repositories;

namespace CounselLink.Erp.Resource;

internal sealed record EnrollmentFact(int EnrollmentId, string IdNumber, int StartYear, string PeriodKind,
    string Level, string DepartmentCode, string ProgramCode, int Grade, string? Section, string Status);

internal sealed record ScopeRequest(Guid RequestId, Guid Subject, Guid SessionId, string EmployeeId,
    string Purpose, DateOnly AsOf, string? StudentId, EnrollmentFact[] Candidates, string ActorAccessToken);
internal sealed record ScopeReply(Guid RequestId, bool? Allowed, int[]? EnrollmentIds);

internal interface ILocalCounselingScope
{
    Task<ScopeReply?> Decide(ScopeRequest request, CancellationToken ct);
}

internal sealed class CounselorScope : IDisposable
{
    private readonly ILocalCounselingScope? local;
    private readonly Uri? endpoint;
    private readonly HttpClient? http;

    public CounselorScope(IConfiguration configuration, ILocalCounselingScope? local = null)
    {
        this.local = local;
        if (local is not null) return;
        if (HostedStage.Enabled(configuration))
        {
            endpoint = HostedStage.Endpoint(configuration, "CounselorScope:Endpoint", "/internal/counseling/erp-scope");
            var hostedSecret = configuration["CounselorScope:WorkloadSecret"];
            if (hostedSecret is not { Length: >= 32 })
                throw new InvalidOperationException("A protected scope workload credential is required.");
            http = new HttpClient(HostedStage.HttpHandler(configuration))
                { Timeout = TimeSpan.FromSeconds(3), MaxResponseContentBufferSize = 32 * 1024 };
            http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic",
                Convert.ToBase64String(Encoding.UTF8.GetBytes("counsellink-erp-api:" + hostedSecret)));
            return;
        }
        var address = configuration["CounselorScope:Endpoint"];
        if (string.IsNullOrEmpty(address))
            return;
        var fingerprint = configuration["CounselorScope:CertificateSha256"];
        var secret = configuration["CounselorScope:WorkloadSecret"];
        if (!Uri.TryCreate(address, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps ||
            uri.Host != "localhost" || uri.Port <= 1024 || uri.AbsolutePath != "/internal/counseling/erp-scope" ||
            !string.IsNullOrEmpty(uri.UserInfo + uri.Query + uri.Fragment) ||
            fingerprint is not { Length: 64 } || !fingerprint.All(char.IsAsciiHexDigit) || secret is not { Length: >= 32 })
            throw new InvalidOperationException("Counselor scope configuration refused.");

        endpoint = uri;
        var pin = Convert.FromHexString(fingerprint);
        http = new HttpClient(new SocketsHttpHandler
        {
            UseProxy = false,
            AllowAutoRedirect = false,
            UseCookies = false,
            ConnectCallback = async (context, cancellationToken) =>
            {
                if (context.DnsEndPoint.Host != uri.Host || context.DnsEndPoint.Port != uri.Port)
                    throw new HttpRequestException("Scope endpoint refused.");
                var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
                try
                {
                    await socket.ConnectAsync(IPAddress.Loopback, uri.Port, cancellationToken);
                    return new NetworkStream(socket, ownsSocket: true);
                }
                catch
                {
                    socket.Dispose();
                    throw;
                }
            },
            SslOptions = new SslClientAuthenticationOptions
            {
                RemoteCertificateValidationCallback = (_, certificate, _, errors) =>
                    certificate is X509Certificate2 leaf &&
                    (errors & ~SslPolicyErrors.RemoteCertificateChainErrors) == SslPolicyErrors.None &&
                    DateTime.UtcNow >= leaf.NotBefore.ToUniversalTime() &&
                    DateTime.UtcNow < leaf.NotAfter.ToUniversalTime() &&
                    CryptographicOperations.FixedTimeEquals(leaf.GetCertHash(HashAlgorithmName.SHA256), pin)
            }
        }) { Timeout = TimeSpan.FromSeconds(3), MaxResponseContentBufferSize = 32 * 1024 };
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic",
            Convert.ToBase64String(Encoding.UTF8.GetBytes("counsellink-erp-api:" + secret)));
    }

    internal bool Configured => local is not null || http is not null;

    internal async Task<ScopeReply?> Decide(ScopeRequest request, CancellationToken ct)
    {
        if (local is not null) return await local.Decide(request, ct);
        if (http is null || request.Candidates.Length > 100)
            return null;
        try
        {
            using var response = await http.PostAsJsonAsync(endpoint, request, ct);
            if (!response.IsSuccessStatusCode)
                return null;
            var decision = await response.Content.ReadFromJsonAsync<ScopeReply>(cancellationToken: ct);
            if (decision is not { Allowed: not null, EnrollmentIds: { Length: <= 100 } ids } ||
                decision.RequestId != request.RequestId || ids.Distinct().Count() != ids.Length ||
                ids.Except(request.Candidates.Select(c => c.EnrollmentId)).Any() ||
                decision.Allowed == false && ids.Length != 0)
                return null;
            return decision;
        }
        catch (Exception ex) when (ex is HttpRequestException or System.Text.Json.JsonException or NotSupportedException
            || ex is OperationCanceledException && !ct.IsCancellationRequested)
        {
            return null;
        }
    }

    public void Dispose() => http?.Dispose();
}

internal sealed record StudentPermit(int Status, string? Reason, int[]? EnrollmentIds);

internal sealed class StudentAccess(CounselorScope scope, StudentRepository repository,
    SyntheticFixture fixture, ResourceIdentity identity)
{
    internal async Task<StudentPermit> Check(ErpActor actor, string purpose, string? id,
        AcademicSelector? period, string[] levels, bool confidential, CancellationToken ct)
    {
        if (actor.Student)
            return new StudentPermit(200, null, null);

        var candidates = await repository.ScopeFactsAsync(id, period, levels, fixture.AsOf, ct);
        var decision = await scope.Decide(new ScopeRequest(Guid.NewGuid(), actor.Subject, actor.SessionId,
            actor.Id, purpose, fixture.AsOf, id, candidates.ToArray(), actor.AccessToken), ct);
        var deny = decision is { Allowed: false } || id is not null && decision?.EnrollmentIds?.Length == 0;
        var code = decision is null ? "erp_scope_unavailable" : deny ? "erp_denied" :
            confidential ? "erp_confidential_read" : "erp_read";

        if (!await identity.RecordLive(actor, code))
            return new StudentPermit(401, "invalid_token", null);
        if (decision is null)
            return new StudentPermit(503, "scope_unavailable", null);
        if (deny)
            return new StudentPermit(id is null ? 403 : 404, id is null ? "operation_forbidden" : "resource_not_found", null);
        return new StudentPermit(200, null, decision.EnrollmentIds);
    }
}
