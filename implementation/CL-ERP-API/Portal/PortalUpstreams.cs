using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using CounselLink.Erp.Auth;
using CounselLink.Erp.Hosting;
using CounselLink.Erp.Resource;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace CounselLink.Erp.Portal;

internal sealed class PortalUpstreams : IDisposable
{
    private readonly AuthoritySettings settings;
    private readonly X509Certificate2 signing;
    private readonly AccessSignature accessSignature;
    private readonly HttpClient erp;
    private readonly HttpClient counseling;
    private readonly string contextSecret;

    internal PortalUpstreams(AuthoritySettings settings, X509Certificate2 signing, X509Certificate2? tls, IConfiguration config)
    {
        this.settings = settings;
        this.signing = signing;
        contextSecret = config["Portal:ContextSecret"] is { Length:>=32 and <=256 } secret ? secret :
            throw new InvalidOperationException("Protected portal context credential required.");
        accessSignature = new AccessSignature(settings,signing);
        if (HostedStage.Enabled(config))
        {
            var hostedOrigin = HostedStage.Endpoint(config, "Portal:CounselingOrigin");
            erp = HostedClient(settings.Issuer, config);
            counseling = HostedClient(hostedOrigin, config);
            return;
        }
        erp = Client(settings.Issuer,tls!.GetCertHash(HashAlgorithmName.SHA256));
        if (!Uri.TryCreate(config["Portal:CounselingOrigin"],UriKind.Absolute,out var origin) ||
            origin.Scheme != "https" || origin.Host != "localhost" || origin.Port <= 1024 || origin == settings.Issuer ||
            origin.AbsolutePath != "/" || origin.UserInfo.Length+origin.Query.Length+origin.Fragment.Length != 0 ||
            config["Portal:CounselingTlsSha256"] is not { Length:64 } pin || !pin.All(char.IsAsciiHexDigit))
            throw new InvalidOperationException("Counseling portal upstream refused.");
        counseling = Client(origin,Convert.FromHexString(pin));
    }

    private static HttpClient HostedClient(Uri origin, IConfiguration config) =>
        new(HostedStage.HttpHandler(config))
        { BaseAddress = origin, Timeout = TimeSpan.FromSeconds(6), MaxResponseContentBufferSize = 1024 * 1024 };

    private static HttpClient Client(Uri origin,byte[] pin) => new(new SocketsHttpHandler
    {
        UseProxy = false, UseCookies = false, AllowAutoRedirect = false,
        ConnectCallback = async (context,ct) =>
        {
            if (context.DnsEndPoint.Host != origin.Host || context.DnsEndPoint.Port != origin.Port)
                throw new HttpRequestException("Portal upstream refused.");
            var socket = new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp);
            try
            {
                await socket.ConnectAsync(IPAddress.Loopback,origin.Port,ct);
                return new NetworkStream(socket,ownsSocket:true);
            }
            catch { socket.Dispose(); throw; }
        },
        SslOptions = new SslClientAuthenticationOptions
        {
            RemoteCertificateValidationCallback = (_,certificate,_,errors) =>
                certificate is X509Certificate2 leaf && (errors & ~SslPolicyErrors.RemoteCertificateChainErrors) == SslPolicyErrors.None &&
                DateTime.UtcNow >= leaf.NotBefore.ToUniversalTime() && DateTime.UtcNow < leaf.NotAfter.ToUniversalTime() &&
                CryptographicOperations.FixedTimeEquals(pin,leaf.GetCertHash(HashAlgorithmName.SHA256))
        }
    }) { BaseAddress=origin,Timeout=TimeSpan.FromSeconds(6),MaxResponseContentBufferSize=1024*1024 };

    internal Task<HttpResponseMessage> SendConfirmation(HttpRequestMessage request, CancellationToken ct) =>
        erp.SendAsync(request, ct);

    internal const string CallbackPath = "guidance/auth/callback";
    internal static string ClientId(bool erp) => erp ? AuthorityHost.ErpClient : AuthorityHost.CounselingClient;
    internal string RedirectUri => new Uri(settings.Issuer,CallbackPath).AbsoluteUri;
    internal string Origin => settings.Issuer.GetLeftPart(UriPartial.Authority);

    internal async Task<PortalGrant?> Exchange(bool isErp, PortalTicket ticket, string credential, bool refresh, CancellationToken ct)
    {
        var client = ClientId(isErp);
        var values = refresh
            ? new Dictionary<string,string> { ["grant_type"]="refresh_token", ["refresh_token"]=credential }
            : new Dictionary<string,string> { ["grant_type"]="authorization_code", ["code"]=credential,
                ["code_verifier"]=ticket.Verifier!, ["redirect_uri"]=RedirectUri };
        using var request = new HttpRequestMessage(HttpMethod.Post,"connect/token") { Content=new FormUrlEncodedContent(values) };
        request.Headers.Authorization=new("Basic",Convert.ToBase64String(Encoding.UTF8.GetBytes(client+":"+settings.Required("ClientSecret_"+client))));
        using var response=await erp.SendAsync(request,ct);
        if (response.StatusCode == HttpStatusCode.BadRequest) return null;
        response.EnsureSuccessStatusCode();
        using var document=JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        var payload=document.RootElement;
        var token=payload.GetProperty("access_token").GetString();
        var renewal=payload.GetProperty("refresh_token").GetString();
        var audience=isErp ? AuthorityHost.ErpAudience : AuthorityHost.CounselingAudience;
        if (token is null || renewal is not { Length: > 0 and <= 8192 } ||
            !"Bearer".Equals(payload.GetProperty("token_type").GetString(),StringComparison.OrdinalIgnoreCase) ||
            await accessSignature.Validate(token,audience) is not { } verified ||
            verified.Identity.FindFirst("sub")?.Value != ticket.Account.ToString("D") ||
            verified.Identity.FindFirst("sid")?.Value != ticket.IssuerSession.ToString("D") || verified.Expiry>ticket.DeadlineUtc ||
            !refresh && !await VerifyIdToken(payload.GetProperty("id_token").GetString(),client,ticket))
            throw new InvalidDataException("Portal token response refused.");
        return new PortalGrant(token,renewal,verified.Expiry);
    }

    private async Task<bool> VerifyIdToken(string? token,string client,PortalTicket ticket)
    {
        var jwt = new JsonWebTokenHandler { MapInboundClaims=false };
        if (token is not { Length: > 0 and <= 8192 } || !jwt.CanReadToken(token)) return false;
        var checkedToken=await jwt.ValidateTokenAsync(token,new TokenValidationParameters
        {
            ValidateIssuer=true,ValidIssuer=settings.Issuer.AbsoluteUri,ValidateAudience=true,ValidAudience=client,
            ValidateIssuerSigningKey=true,IssuerSigningKey=new X509SecurityKey(signing),RequireSignedTokens=true,
            ValidAlgorithms=[SecurityAlgorithms.RsaSha256],ValidateLifetime=true,RequireExpirationTime=true,ClockSkew=TimeSpan.Zero
        });
        return checkedToken.IsValid && checkedToken.SecurityToken is JsonWebToken signed &&
            signed.Audiences.SequenceEqual([client],StringComparer.Ordinal) && signed.Subject==ticket.Account.ToString("D") &&
            signed.TryGetClaim("nonce",out var nonce) && nonce.Value==ticket.Nonce;
    }

    internal async Task<HttpResponseMessage> Forward(bool toErp,string path,HttpMethod method,string token,
        byte[]? body,CancellationToken ct)
    {
        using var request=new HttpRequestMessage(method,path) { Content=body is null ? null : new ByteArrayContent(body) };
        if (request.Content is not null) request.Content.Headers.ContentType=new MediaTypeHeaderValue("application/json");
        request.Headers.Authorization=new("Bearer",token);
        return await (toErp ? erp : counseling).SendAsync(request,ct);
    }

    internal async Task<HttpResponseMessage> Context(string token,CancellationToken ct)
    {
        using var request=new HttpRequestMessage(HttpMethod.Get,"internal/counseling/portal-context");
        request.Headers.Authorization=new("Bearer",token);
        request.Headers.Add("X-CL-Portal-Workload",contextSecret);
        return await counseling.SendAsync(request,ct);
    }

    internal async Task<(PrivilegedPasskeys.CommandBinding? Binding,string? Conflict)> DirectorPreview(
        string token,Guid previewId,bool describeAssignmentConflicts,CancellationToken ct)
    {
        using var request=new HttpRequestMessage(HttpMethod.Get,$"internal/counseling/director-preview/{previewId:D}");
        request.Headers.Authorization=new("Bearer",token);
        request.Headers.Add("X-CL-Portal-Workload",contextSecret);
        using var response=await counseling.SendAsync(request,ct);
        if (response.StatusCode==HttpStatusCode.Conflict)
            return (null,describeAssignmentConflicts ? await DirectorPhase26Conflicts.Read(response.Content,ct) : null);
        if (response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.NotFound or HttpStatusCode.Unauthorized)
            return (null,null);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<PrivilegedPasskeys.CommandBinding>(ct),null);
    }

    public void Dispose() { erp.Dispose(); counseling.Dispose(); }
}
