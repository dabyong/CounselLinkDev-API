using System.Net;
using CounselLink.Hosting;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace CounselLink.API.Authorization;

internal sealed record CounselingActor(Guid Account, Guid Session, string Id, bool Student);
internal sealed record EnrollmentFact(int EnrollmentId, string IdNumber, int StartYear, string PeriodKind,
    string Level, string DepartmentCode, string ProgramCode, int Grade, string? Section, string Status);
internal sealed record ServiceFact(string Status, DateOnly EffectiveFrom, DateOnly? EffectiveTo);
internal sealed record ErpFacts(DateOnly AsOf, EnrollmentFact[]? Facts, ServiceFact? Service);
internal sealed record DirectorFact(Guid CorrelationId,DateOnly AsOf,bool Eligible,string? EmployeeId,
    string? FirstName,string? LastName,string? MiddleName,string? Office,string? Status,
    DateTime? EffectiveFrom,DateTime? EffectiveTo,string? Designation,Guid? AccountId);

internal interface ILocalAuthority
{
    Task<CounselingActor?> Authenticate(string? raw, string audience, CancellationToken ct);
    Task<ErpFacts?> Facts(string token, string purpose, string id, CancellationToken ct, string? schoolYear);
    Task<DirectorFact?> DirectorFacts(string token, string? employee, string department, int year,
        string? program, int? grade, string capability, CancellationToken ct);
    Task<int> ConsumeDirectorProof(string token, string operation, string target, byte[] digest, CancellationToken ct);
}

internal sealed class AuthorityClient : IDisposable
{
    internal const string CounselingAudience = "counsellink-api";
    internal const string ErpAudience = "counsellink-erp-api";
    private static readonly JsonWebTokenHandler Jwt = new() { MapInboundClaims = false };
    private readonly ILocalAuthority? local;
    private readonly HttpClient http = null!;
    private readonly AuthenticationHeaderValue counselingCredential = null!;
    private readonly AuthenticationHeaderValue erpCredential = null!;
    private readonly X509Certificate2 signing = null!;
    private readonly string issuer = null!;

    public AuthorityClient(IConfiguration configuration, ILocalAuthority? local = null)
    {
        this.local = local;
        if (local is not null) return;
        var hosted = HostedStage.Enabled(configuration);
        if (!Uri.TryCreate(configuration["Phase5D:Issuer"], UriKind.Absolute, out var uri) ||
            uri.Scheme != "https" ||
            (hosted ? uri.AbsoluteUri != HostedStage.Origin + "/" :
                uri.Host != "localhost" || uri.Port <= 1024 || uri.AbsolutePath != "/" ||
                uri.UserInfo.Length + uri.Query.Length + uri.Fragment.Length != 0 ||
                configuration["Phase5D:IssuerTlsSha256"] is not { Length: 64 } tlsPin || !tlsPin.All(char.IsAsciiHexDigit)) ||
            configuration["Phase5D:IssuerSigningPublicCertificate"] is not { Length: > 0 } certificatePath)
            throw new InvalidOperationException("Counseling authority configuration refused.");

        signing = X509CertificateLoader.LoadCertificateFromFile(certificatePath);
        if (signing.HasPrivateKey)
            throw new InvalidOperationException("A public issuer signing certificate is required.");

        issuer = uri.AbsoluteUri;
        counselingCredential = Credential(CounselingAudience, configuration["Phase5D:CounselingWorkloadSecret"]);
        erpCredential = Credential(ErpAudience, configuration["Phase5D:ErpProofWorkloadSecret"]);
        if (hosted)
        {
            http = new HttpClient(HostedStage.HttpHandler(configuration))
            { BaseAddress = uri, Timeout = TimeSpan.FromSeconds(3), MaxResponseContentBufferSize = 64 * 1024 };
            return;
        }
        var pinBytes = Convert.FromHexString(configuration["Phase5D:IssuerTlsSha256"]!);
        http = new HttpClient(new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            UseProxy = false,
            SslOptions = new SslClientAuthenticationOptions
            {
                RemoteCertificateValidationCallback = (_, leaf, _, errors) =>
                    leaf is X509Certificate2 cert &&
                    (errors & ~SslPolicyErrors.RemoteCertificateChainErrors) == SslPolicyErrors.None &&
                    DateTime.UtcNow >= cert.NotBefore.ToUniversalTime() && DateTime.UtcNow < cert.NotAfter.ToUniversalTime() &&
                    CryptographicOperations.FixedTimeEquals(cert.GetCertHash(HashAlgorithmName.SHA256), pinBytes)
            },
            ConnectCallback = async (context, ct) =>
            {
                if (context.DnsEndPoint.Host != "localhost" || context.DnsEndPoint.Port != uri.Port)
                    throw new HttpRequestException("Counseling authority endpoint refused.");
                var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
                try
                {
                    await socket.ConnectAsync(IPAddress.Loopback, uri.Port, ct);
                    return new NetworkStream(socket, ownsSocket: true);
                }
                catch
                {
                    socket.Dispose();
                    throw;
                }
            }
        }) { BaseAddress = uri, Timeout = TimeSpan.FromSeconds(3), MaxResponseContentBufferSize = 64 * 1024 };
    }

    internal static bool ValidId(string? value) =>
        value is { Length: 7 } && value.All(c => char.IsAsciiLetterUpper(c) || char.IsAsciiDigit(c));

    internal static string? Bearer(HttpRequest request) => request.Headers.Authorization.Count == 1 &&
        AuthenticationHeaderValue.TryParse(request.Headers.Authorization[0], out var header) &&
        header.Scheme.Equals("Bearer", StringComparison.OrdinalIgnoreCase) ? header.Parameter : null;

    internal async Task<CounselingActor?> Authenticate(string? raw, string audience, CancellationToken ct)
    {
        if (local is not null) return await local.Authenticate(raw, audience, ct);
        if (raw is null or { Length: > 8192 } || raw.Count(c => c == '.') != 2 || !Jwt.CanReadToken(raw))
            return null;

        var signed = await Jwt.ValidateTokenAsync(raw, new TokenValidationParameters
        {
            RequireSignedTokens = true,
            RequireExpirationTime = true,
            ValidateIssuer = true,
            ValidIssuer = issuer,
            ValidateAudience = true,
            ValidAudience = audience,
            IgnoreTrailingSlashWhenValidatingAudience = false,
            ValidateLifetime = true,
            ClockSkew = TimeSpan.Zero,
            ValidateIssuerSigningKey = true,
            IssuerSigningKey = new X509SecurityKey(signing),
            TryAllIssuerSigningKeys = false,
            ValidAlgorithms = [SecurityAlgorithms.RsaSha256],
            ValidTypes = ["at+jwt"]
        });
        if (!signed.IsValid || signed.SecurityToken is not JsonWebToken jwt ||
            !jwt.Audiences.SequenceEqual([audience], StringComparer.Ordinal) || string.IsNullOrEmpty(jwt.Kid) ||
            string.IsNullOrEmpty(jwt.Id) || jwt.IssuedAt == DateTime.MinValue || jwt.IssuedAt > DateTime.UtcNow ||
            jwt.ValidTo <= jwt.IssuedAt || jwt.ValidTo - jwt.IssuedAt > TimeSpan.FromMinutes(15) ||
            !Guid.TryParseExact(jwt.Subject, "D", out var account) ||
            !jwt.TryGetClaim("sid", out var sid) || !Guid.TryParseExact(sid.Value, "D", out var session))
            return null;

        using var request = new HttpRequestMessage(HttpMethod.Post, "connect/introspect")
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string> { ["token"] = raw })
        };
        request.Headers.Authorization = audience == CounselingAudience ? counselingCredential : erpCredential;
        using var response = await http.SendAsync(request, ct);
        response.EnsureSuccessStatusCode();
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        var result = document.RootElement;
        if (result.GetProperty("active").ValueKind == JsonValueKind.False)
            return null;
        if (result.GetProperty("active").ValueKind != JsonValueKind.True ||
            result.GetProperty("sub").GetString() != account.ToString("D") ||
            result.GetProperty("sid").GetString() != session.ToString("D") ||
            result.GetProperty("iss").GetString() != issuer ||
            result.GetProperty("exp").GetInt64() != new DateTimeOffset(jwt.ValidTo).ToUnixTimeSeconds() ||
            !MatchesAudience(result.GetProperty("aud"), audience))
            throw new InvalidDataException("Inconsistent authority response.");

        var id = result.GetProperty("identity_id").GetString();
        var kind = result.GetProperty("identity_kind").GetString();
        if (!ValidId(id) || kind is not ("student" or "employee"))
            throw new InvalidDataException("Incomplete authority binding.");
        return jwt.ValidTo > DateTime.UtcNow ? new(account, session, id!, kind == "student") : null;
    }

    private static bool MatchesAudience(JsonElement value, string audience) => value.ValueKind switch
    {
        JsonValueKind.String => value.GetString() == audience,
        JsonValueKind.Array => value.GetArrayLength() == 1 && value[0].GetString() == audience,
        _ => false
    };

    private static AuthenticationHeaderValue Credential(string id, string? secret) => secret is { Length: >= 32 and <= 256 }
        ? new("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes(id + ":" + secret)))
        : throw new InvalidOperationException("Counseling workload configuration refused.");

    internal async Task<ErpFacts?> Facts(string token, string purpose, string id, CancellationToken ct, string? schoolYear = null)
    {
        if (local is not null) return await local.Facts(token, purpose, id, ct, schoolYear);
        using var request = new HttpRequestMessage(HttpMethod.Post, "internal/erp/authorization-facts")
        {
            Content = JsonContent.Create(new { ActorAccessToken = token, Purpose = purpose, IdNumber = id, SchoolYear = schoolYear })
        };
        request.Headers.Authorization = counselingCredential;
        using var response = await http.SendAsync(request, ct);
        if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Unauthorized)
            return null;
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<ErpFacts>(cancellationToken: ct)
            ?? throw new InvalidDataException("Missing authority facts response.");
    }

    internal async Task<DirectorFact?> DirectorFacts(string token,string? employee,string department,int year,
        string? program,int? grade,string capability,CancellationToken ct)
    {
        if (local is not null) return await local.DirectorFacts(token, employee, department, year, program, grade, capability, ct);
        var correlation=Guid.NewGuid();
        using var request=new HttpRequestMessage(HttpMethod.Post,"internal/erp/director-eligibility")
        {
            Content=JsonContent.Create(new { ActorAccessToken=token,EmployeeId=employee,Department=department,
                Year=year,Program=program,Grade=grade,Capability=capability,CorrelationId=correlation })
        };
        request.Headers.Authorization=counselingCredential;
        using var response=await http.SendAsync(request,ct);
        if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized) return null;
        response.EnsureSuccessStatusCode();
        var result=await response.Content.ReadFromJsonAsync<DirectorFact>(cancellationToken:ct);
        if (result is null || result.CorrelationId!=correlation || result.EmployeeId!=employee ||
            employee is not null && result.Office!="GUIDANCE")
            throw new InvalidDataException("Director facts response refused.");
        return result;
    }

    internal async Task<int> ConsumeDirectorProof(string token,string operation,string target,byte[] digest,CancellationToken ct)
    {
        if (local is not null) return await local.ConsumeDirectorProof(token, operation, target, digest, ct);
        using var request=new HttpRequestMessage(HttpMethod.Post,"internal/erp/step-up/consume")
        {
            Content=JsonContent.Create(new { ActorAccessToken=token,Operation=operation,Target=target,CommandDigest=Convert.ToHexString(digest) })
        };
        request.Headers.Authorization=counselingCredential;
        using var response=await http.SendAsync(request,ct);
        if (response.StatusCode is HttpStatusCode.NoContent or HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized)
            return (int)response.StatusCode;
        throw new HttpRequestException("Director assurance outcome unavailable.");
    }

    public void Dispose()
    {
        http?.Dispose();
        signing?.Dispose();
    }
}
