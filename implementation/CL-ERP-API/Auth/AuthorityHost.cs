using System.Text.Json;
using System.Text.Json.Serialization;
using CounselLink.Erp.Data;
using CounselLink.Erp.Hosting;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using CounselLink.Erp.DTOs;
using CounselLink.Erp.Repositories;
using CounselLink.Erp.Resource;
using CounselLink.Erp.Portal;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Formatters;
using Microsoft.AspNetCore.RateLimiting;
using System.Net;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.Data.SqlClient;
using OpenIddict.Abstractions;
using OpenIddict.Server;
using OpenIddict.Server.AspNetCore;
using static OpenIddict.Abstractions.OpenIddictConstants;
using static OpenIddict.Server.OpenIddictServerEvents;

namespace CounselLink.Erp.Auth;

internal static class AuthorityHost
{
    internal const string Cookie = "authority";
    internal const string SessionClaim = "sid";
    internal const string ErpAudience = "counsellink-erp-api";
    internal const string CounselingAudience = "counsellink-api";
    internal const string ErpClient = "phase5b-erp";
    internal const string CounselingClient = "phase5b-counseling";
    internal static string? Audience(string? client) => client switch
    {
        ErpClient => ErpAudience, CounselingClient => CounselingAudience, _ => null
    };
    internal static string? Alias(string input) => input.Length == 7 &&
        input.All(c => c is >= 'A' and <= 'Z' or >= 'a' and <= 'z' or >= '0' and <= '9')
        ? input.ToUpperInvariant() : null;

    internal static async Task Run(WebApplicationBuilder builder, string[] args)
    {
        AuthorityData.RequireRuntime();
        if (string.Equals(Environment.GetEnvironmentVariable("ASPNETCORE_FORWARDEDHEADERS_ENABLED"),
            "true", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Forwarded headers are disabled for Phase 5B.");
        if (args is ["--emit-openiddict-ddl"])
        {
            AddProtocolStore(builder, hosted: false);
            await using var scope = builder.Services.BuildServiceProvider().CreateAsyncScope();
            Console.Write(scope.ServiceProvider.GetRequiredService<ProtocolStore>().Database.GenerateCreateScript());
            return;
        }

        var settings = new AuthoritySettings(builder.Configuration);
        using var signing = settings.Certificate("Signing");
        using var encryption = settings.Certificate("Encryption");
        using var tls = settings.Certificate("Tls");
        builder.Logging.ClearProviders();
        builder.WebHost.PreferHostingUrls(false);
        builder.WebHost.ConfigureKestrel(options =>
        {
            options.Configure(new ConfigurationBuilder().Build(), reloadOnChange: false);
            options.Listen(IPAddress.Loopback, settings.Issuer.Port, endpoint => endpoint.UseHttps(tls));
            options.AddServerHeader = false;
            options.Limits.MaxRequestBodySize = 12 * 1024;
        });
        Add(builder, settings, signing, encryption, tls);
        await using var app = builder.Build();
        var operatorMode = args is ["--authority-operator"];
        await Verify(app, operatorMode);
        if (operatorMode)
        {
            await RunOperator(app);
            return;
        }

        var portal = PortalEnabled(app.Configuration);
        app.Use(Transport);
        app.UseRouting();
        app.UseRateLimiter();
        app.Use(Transaction);
        app.UseAuthentication();
        app.Use(ResourceBoundary);
        if (portal) app.Use(PortalEndpoints.Boundary);
        app.MapControllers();
        Map(app, portal);
        if (portal && app.Configuration["DirectorIntegration:Enabled"] == "true")
            new DirectorBridgeReceiver(app.Configuration).Map(app);
        Console.WriteLine("Phase 5C issuer and ERP resource guard passed with Microsoft.NETCore.App and Microsoft.AspNetCore.App 10.0.15.");
        await app.RunAsync();
    }

    private static void AddProtocolStore(WebApplicationBuilder builder, bool hosted)
    {
        var connection = RestrictedRuntime.Enabled(builder.Configuration)
            ? RestrictedRuntime.Connection(builder.Configuration, erp: true, enlist: false)
            : hosted ? HostedStage.Connection(builder.Configuration, enlist: false) : AuthorityData.Connection;
        builder.Services.AddDbContext<ProtocolStore>(options =>
            options.UseSqlServer(connection, sql => sql.UseCompatibilityLevel(150)).UseOpenIddict());
    }

    internal static bool PortalEnabled(IConfiguration config) => config["Portal:Enabled"] == "true";

    internal static void Add(WebApplicationBuilder builder, AuthoritySettings settings,
        X509Certificate2 signing, X509Certificate2 encryption, X509Certificate2? localTls)
    {
        var hosted = HostedStage.Enabled(builder.Configuration);
        AddProtocolStore(builder, hosted);
        if (localTls is not null && new[] { signing.Thumbprint, encryption.Thumbprint, localTls.Thumbprint }.Distinct().Count() != 3 ||
            signing.Thumbprint == encryption.Thumbprint)
            throw new InvalidOperationException("Distinct certificate purposes are required.");
        builder.Services.AddSingleton(settings);
        var fixture = new SyntheticFixture(hosted ? HostedStage.Database : AuthorityData.Target, "CounselLinkERP.SyntheticStaging",
            "f9d8f52b-11a6-4afc-94f8-930e79d03119",
            "CC143A6FD8A730EAEDAC80DFA037618E2C6A51AA9817C9600829176B510931F5",
            new DateOnly(2031, 2, 15), settings.Issuer.Port);
        if (RestrictedRuntime.Enabled(builder.Configuration))
            fixture = fixture with
            {
                Database = RestrictedRuntime.Database,
                Digest = "95EB2B2A261CCD9A2CD50884929DD532AA2FB6EC9E42A26040801EA3D70CE927",
                PilotYear = 2026, ManifestVersion = 2, FixtureRows = 647, UsePhilippineDate = true
            };
        builder.Services.AddSingleton(fixture);
        builder.Services.AddSingleton<ErpDatabase>();
        builder.Services.AddScoped<StudentRepository>();
        builder.Services.AddScoped<CalendarRepository>();
        builder.Services.AddScoped<DirectoryRepository>();
        builder.Services.AddSingleton(new AccessSignature(settings, signing));
        builder.Services.AddScoped<ResourceIdentity>();
        builder.Services.AddSingleton<CounselorScope>();
        builder.Services.AddScoped<StudentAccess>();
        builder.Services.AddControllers(options =>
        {
            options.OutputFormatters.OfType<SystemTextJsonOutputFormatter>().Single().SupportedMediaTypes.Add("text/plain");
        }).AddJsonOptions(options =>
        {
            options.JsonSerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
            options.JsonSerializerOptions.DefaultIgnoreCondition = JsonIgnoreCondition.Never;
        }).ConfigureApiBehaviorOptions(options =>
        {
            options.InvalidModelStateResponseFactory = _ => new BadRequestObjectResult(
                new ResponseResult<object>("invalid_input", null));
        });
        builder.Services.AddSingleton<Passwords>();
        builder.Services.AddScoped<AuthorityData>();
        builder.Services.AddDataProtection().SetApplicationName(hosted ? "CounselLink.SmartAspSynthetic.Authority" : "CounselLink.Phase5B.Authority")
            .PersistKeysToFileSystem(new DirectoryInfo(settings.Required("KeyDirectory")))
            .ProtectKeysWithCertificate(encryption);
        var portal=builder.Configuration["Portal:Enabled"]=="true";
        var authentication=builder.Services.AddAuthentication().AddCookie(Cookie, options =>
        {
            options.Cookie.Name = "__Host-CLAuthority";
            options.Cookie.SecurePolicy = CookieSecurePolicy.Always;
            options.Cookie.HttpOnly = true;
            options.Cookie.Path = "/";
            options.Cookie.SameSite = SameSiteMode.Lax;
            options.SlidingExpiration = false;
        });
        if (portal)
        {
            if (!hosted && settings.Issuer.AbsoluteUri != PrivilegedPasskeys.Origin + "/")
                throw new InvalidOperationException("Phase 7A.2A local RP origin refused.");
            authentication.AddCookie(PortalEndpoints.Scheme,options=>
            {
                options.Cookie.Name="__Host-CLPortal";
                options.Cookie.Path="/";
                options.Cookie.HttpOnly=true;
                options.Cookie.SecurePolicy=CookieSecurePolicy.Always;
                options.Cookie.SameSite=SameSiteMode.Lax;
                options.SlidingExpiration=false;
            });
            builder.Services.AddSingleton<PortalStore>();
            builder.Services.AddSingleton(_=>new PortalUpstreams(settings,signing,localTls,builder.Configuration));
            builder.Services.AddHostedService<PortalRecovery>();
            builder.Services.AddScoped<AuthorityPasskeyStore>();
            builder.Services.AddScoped<IUserStore<PasskeyAccount>>(services => services.GetRequiredService<AuthorityPasskeyStore>());
            builder.Services.AddIdentityCore<PasskeyAccount>().AddSignInManager();
            builder.Services.AddScoped<PrivilegedPasskeys>();
            builder.Services.Configure<IdentityPasskeyOptions>(options =>
            {
                options.ServerDomain = hosted ? HostedStage.Host : PrivilegedPasskeys.RpId;
                options.UserVerificationRequirement = "required";
                options.AuthenticatorTimeout = TimeSpan.FromMinutes(2);
                options.ValidateOrigin = request => ValueTask.FromResult(
                    string.Equals(request.Origin, hosted ? HostedStage.Origin : PrivilegedPasskeys.Origin, StringComparison.Ordinal));
            });
        }
        builder.Services.AddAntiforgery(options =>
        {
            options.Cookie.Name = "__Host-CLAuthorityCsrf";
            options.Cookie.SecurePolicy = CookieSecurePolicy.Always;
            options.Cookie.HttpOnly = true;
            options.Cookie.Path = "/";
            options.Cookie.SameSite = SameSiteMode.Strict;
            options.HeaderName = "X-CSRF-Token";
        });
        builder.Services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = 429;
            options.AddFixedWindowLimiter("scope_lookup", limiter =>
            {
                limiter.PermitLimit = 30;
                limiter.Window = TimeSpan.FromSeconds(30);
                limiter.QueueLimit = 0;
            });
            options.AddPolicy("credentials", context => RateLimitPartition.GetFixedWindowLimiter(
                context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = 30, Window = TimeSpan.FromSeconds(30), QueueLimit = 0
                }));
        });
        builder.Services.AddOpenIddict()
            .AddCore(options => options.DisableEntityCaching().UseEntityFrameworkCore().UseDbContext<ProtocolStore>())
            .AddServer(options =>
            {
                options.SetIssuer(settings.Issuer)
                    .SetAuthorizationEndpointUris("connect/authorize")
                    .SetTokenEndpointUris("connect/token")
                    .SetIntrospectionEndpointUris("connect/introspect")
                    .SetJsonWebKeySetEndpointUris(".well-known/jwks")
                    .AllowAuthorizationCodeFlow().AllowRefreshTokenFlow().RequireProofKeyForCodeExchange()
                    .RegisterScopes(ErpAudience, CounselingAudience)
                    .SetAccessTokenLifetime(TimeSpan.FromMinutes(15))
                    .SetAuthorizationCodeLifetime(TimeSpan.FromMinutes(2))
                    .SetRefreshTokenLifetime(TimeSpan.FromDays(7))
                    .SetRefreshTokenReuseLeeway(TimeSpan.Zero)
                    .AddSigningCertificate(signing).AddEncryptionCertificate(encryption)
                    .DisableAccessTokenEncryption()
                    .UseAspNetCore().EnableAuthorizationEndpointPassthrough().EnableTokenEndpointPassthrough();

                options.Configure(server =>
                {
                    server.CodeChallengeMethods.Remove(CodeChallengeMethods.Plain);
                    server.ResponseModes.IntersectWith([ResponseModes.FormPost]);
                });
                options.AddEventHandler<ValidateTokenContext>(handler => handler
                    .UseInlineHandler(context =>
                    {
                        // A different registered client must not be able to trigger refresh reuse revocation.
                        if (context.Transaction.Request is { } request && request.IsRefreshTokenGrantType() &&
                            context.Principal is { } principal && !principal.GetPresenters().Contains(request.ClientId!))
                            context.Reject(Errors.InvalidGrant);
                        return default;
                    })
                    .SetOrder(OpenIddictServerHandlers.Protection.ValidateTokenEntry.Descriptor.Order - 500));
                options.AddEventHandler<HandleIntrospectionRequestContext>(handler => handler
                    .UseScopedHandler<LiveIntrospection>().SetOrder(int.MaxValue - 100_000));
            });

    }

    internal static async Task Verify(WebApplication app, bool operatorMode)
    {
        await using var scope = app.Services.CreateAsyncScope();
        var passwords = scope.ServiceProvider.GetRequiredService<Passwords>();
        await scope.ServiceProvider.GetRequiredService<AuthorityData>()
            .VerifyStartup(operatorMode, passwords.UsesSyntheticPasswords,
                scope.ServiceProvider.GetRequiredService<SyntheticFixture>());
        if (operatorMode) return;
        PortalShells.Verify(app.Configuration);
        _ = app.Services.GetRequiredService<CounselorScope>();
        if (PortalEnabled(app.Configuration))
        {
            _ = app.Services.GetRequiredService<PortalStore>();
            _ = app.Services.GetRequiredService<PortalUpstreams>();
        }
    }

    internal static async Task RunOperator(WebApplication app)
    {
        await using var scope = app.Services.CreateAsyncScope();
        await AuthorityOperator.Run(scope.ServiceProvider);
    }

    internal static void Map(IEndpointRouteBuilder app, bool portal)
    {
        app.MapPost("/internal/erp/authorization-facts", AuthorizationFacts.Read)
            .WithMetadata(new ErpFactsPolicy());
        app.MapPost("/internal/erp/director-eligibility", DirectorEligibility.Read)
            .WithMetadata(new ErpFactsPolicy());
        app.MapGet("/connect/authorize", AuthorityEndpoints.Authorize);
        app.MapPost("/connect/token", AuthorityEndpoints.Token);
        app.MapPost("/guidance/sign-in", AuthorityEndpoints.SignIn).RequireRateLimiting("credentials");
        app.MapGet("/guidance/credential", AuthorityEndpoints.CredentialForm);
        app.MapPost("/guidance/credential/complete", AuthorityEndpoints.Complete).RequireRateLimiting("credentials");
        app.MapPost("/internal/auth/session/revoke", AuthorityEndpoints.Revoke);
        app.MapPost("/guidance/sign-out", AuthorityEndpoints.SignOut);
        if (portal)
        {
            PortalEndpoints.Map(app);
            app.MapPost("/internal/erp/step-up/consume", PrivilegedPasskeys.Consume).WithMetadata(new ErpFactsPolicy());
        }
    }

    private sealed class ErpTextPlainFormatter(SystemTextJsonInputFormatter formatter) : IInputFormatter
    {
        public bool CanRead(InputFormatterContext context) =>
            (!string.Equals(context.HttpContext.Request.ContentType?.Split(';', 2)[0].Trim(), "text/plain", StringComparison.OrdinalIgnoreCase) ||
             context.HttpContext.GetEndpoint()?.Metadata.GetMetadata<ControllerActionDescriptor>()?.ControllerTypeInfo.Assembly == typeof(AuthorityHost).Assembly)
            && formatter.CanRead(context);

        public Task<InputFormatterResult> ReadAsync(InputFormatterContext context) => formatter.ReadAsync(context);
    }

    internal static async Task Transport(HttpContext context, RequestDelegate next)
    {
        var issuer = context.RequestServices.GetRequiredService<AuthoritySettings>().Issuer;
        context.Response.Headers.CacheControl = "no-store";
        context.Response.Headers.ContentSecurityPolicy = "default-src 'none'; base-uri 'none'; frame-ancestors 'none'";
        // Form navigation must preserve the same-origin Origin header. Send only the origin as referrer.
        context.Response.Headers["Referrer-Policy"] = context.Request.Path.Value is "/connect/authorize" or
            "/guidance/credential" or "/guidance/" or "/guidance" ? "strict-origin" : "no-referrer";
        context.Response.Headers.XContentTypeOptions = "nosniff";
        var hosted = HostedStage.Enabled(context.RequestServices.GetRequiredService<IConfiguration>());
        if (hosted ? !HostedStage.Trusted(context) :
            !context.Request.IsHttps || context.Connection.RemoteIpAddress is not { } remote ||
            !IPAddress.IsLoopback(remote) || !string.Equals(context.Request.Host.Value, issuer.Authority, StringComparison.OrdinalIgnoreCase) ||
            context.Request.Headers.Keys.Any(static h => h.Equals("Forwarded", StringComparison.OrdinalIgnoreCase) ||
                h.StartsWith("X-Forwarded-", StringComparison.OrdinalIgnoreCase) ||
                h.StartsWith("X-Original-", StringComparison.OrdinalIgnoreCase)))
        {
            context.Response.StatusCode = 400;
            return;
        }
        await next(context);
    }

    internal static async Task ResourceBoundary(HttpContext context, RequestDelegate next)
    {
        try { await ResourceGate.Apply(context, next); }
        catch (SqlException ex) when (!context.Response.HasStarted)
        {
            Console.Error.WriteLine($"ERP resource unavailable (SQL {ex.Number}).");
            await ResourceGate.Error(context, 503, "authorization_unavailable");
        }
    }

    internal static async Task Transaction(HttpContext context, RequestDelegate next)
    {
        if (context.GetEndpoint()?.Metadata.GetMetadata<ErpFactsPolicy>() is not null ||
            context.GetEndpoint()?.Metadata.GetMetadata<PortalRoute>() is not null ||
            (!context.Request.Path.StartsWithSegments("/connect") &&
             !context.Request.Path.StartsWithSegments("/guidance") &&
             !context.Request.Path.StartsWithSegments("/internal")))
        {
            await next(context);
            return;
        }
        var data = context.RequestServices.GetRequiredService<AuthorityData>();
        var response = context.Response.Body;
        await using var buffer = new MemoryStream();
        context.Response.Body = buffer;
        try
        {
            await using var tx = await data.Begin();
            await next(context);
            if (context.Request.Path == "/connect/token")
                await data.PropagateReuse(Guid.NewGuid());
            await tx.CommitAsync();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Console.Error.WriteLine(ex is SqlException sql
                ? $"Authority operation unavailable (SQL {sql.Number})."
                : $"Authority operation unavailable ({ex.GetType().Name}).");
            context.Response.Body = response;
            context.Response.Clear();
            context.Response.Headers.CacheControl = "no-store";
            context.Response.StatusCode = 503;
            await context.Response.WriteAsJsonAsync(new { code = "authorization_unavailable" });
            return;
        }
        finally
        {
            context.Response.Body = response;
        }
        buffer.Position = 0;
        await buffer.CopyToAsync(response, context.RequestAborted);
    }
}

internal sealed class AuthoritySettings(IConfiguration configuration)
{
    internal Uri Issuer { get; } = GetUri(configuration);
    private static Uri GetUri(IConfiguration configuration)
    {
        if (HostedStage.Enabled(configuration))
            return HostedStage.Endpoint(configuration, "Authority:Issuer");
        var value = configuration["Authority:Issuer"];
        return Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps &&
            uri.Host == "localhost" && uri.Port > 1024 && uri.AbsolutePath == "/" &&
            string.IsNullOrEmpty(uri.UserInfo + uri.Query + uri.Fragment) ? uri :
            throw new InvalidOperationException("An explicit loopback HTTPS issuer is required.");
    }

    internal string Required(string key) => configuration[$"Authority:{key}"] is { Length: > 0 } value
        ? value : throw new InvalidOperationException("Required protected authority configuration is missing.");

    internal X509Certificate2 Certificate(string key)
    {
        var path = Required(key + "Certificate");
        var password = Required(key + "Password");
        // Only the standalone Kestrel TLS listener uses a Windows key container for Schannel.
        var storage = key == "Tls" ? X509KeyStorageFlags.UserKeySet : X509KeyStorageFlags.EphemeralKeySet;
        byte[] pfx;
        try
        {
            pfx = File.ReadAllBytes(path);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            throw new InvalidOperationException(
                $"The authority {key} PFX could not be read ({error.GetType().Name}).");
        }

        try
        {
            return X509CertificateLoader.LoadPkcs12(pfx, password, storage);
        }
        catch (CryptographicException error)
        {
            throw new CryptographicException(
                $"The authority {key} PFX import failed using {storage} (HRESULT 0x{error.HResult:X8}).");
        }
        finally
        {
            CryptographicOperations.ZeroMemory(pfx);
        }
    }
}

internal sealed class Passwords
{
    private readonly PasswordHasher<object> hasher = new();
    private readonly object user = new();
    private readonly string dummy;
    private readonly byte[]? syntheticPepper;

    public Passwords() : this(null) { }

    internal Passwords(byte[]? syntheticPepper)
    {
        this.syntheticPepper = syntheticPepper;
        dummy = Hash(Convert.ToHexString(RandomNumberGenerator.GetBytes(32)));
    }

    internal bool UsesSyntheticPasswords => syntheticPepper is not null;
    internal bool AllowsLength(string password) =>
        password.Length is >= 15 and <= 256 || UsesSyntheticPasswords && password.Length == 7;
    internal bool AllowsCredential(string alias, string password) =>
        AllowsLength(password) && (!UsesSyntheticPasswords || string.Equals(alias, password, StringComparison.Ordinal));

    internal string Hash(string password) => hasher.HashPassword(user, HashInput(password));
    internal PasswordVerificationResult Verify(string? hash, string password) =>
        hasher.VerifyHashedPassword(user, hash ?? dummy, HashInput(password));

    private string HashInput(string password) => syntheticPepper is null ? password :
        Convert.ToBase64String(HMACSHA256.HashData(syntheticPepper, System.Text.Encoding.UTF8.GetBytes(password)));
}

internal sealed class LiveIntrospection(AuthorityData data, AuthoritySettings settings) : IOpenIddictServerHandler<HandleIntrospectionRequestContext>
{
    private static readonly JsonWebTokenHandler Jwt = new();

    public async ValueTask HandleAsync(HandleIntrospectionRequestContext context)
    {
        // OpenIddict has authenticated the token at this point. Check the signed JWT times
        // and audience independently because the framework may restore timestamps from storage.
        var raw = context.Request.Token;
        if (string.IsNullOrEmpty(raw) || !Jwt.CanReadToken(raw))
        {
            context.Reject(Errors.InvalidToken);
            return;
        }
        var signed = Jwt.ReadJsonWebToken(raw);
        var now = DateTime.UtcNow;
        if (signed.Typ != "at+jwt" || signed.Alg != "RS256" || string.IsNullOrEmpty(signed.Kid) ||
            signed.Issuer != settings.Issuer.AbsoluteUri || signed.ValidTo <= now || signed.ValidFrom > now ||
            signed.IssuedAt == DateTime.MinValue || signed.IssuedAt > now || signed.ValidTo <= signed.IssuedAt ||
            signed.ValidTo - signed.IssuedAt > TimeSpan.FromMinutes(15) ||
            !signed.Audiences.SequenceEqual([context.Request.ClientId!], StringComparer.Ordinal))
        {
            context.Reject(Errors.InvalidToken);
            return;
        }
        var tokenId = context.GenericTokenPrincipal?.GetTokenId();
        var session = string.IsNullOrEmpty(tokenId) ? null : await data.GetLiveAccess(tokenId, context.Request.ClientId ?? "");
        if (session is null || context.Subject != session.AccountId.ToString("D") ||
            context.GenericTokenPrincipal?.GetClaim(AuthorityHost.SessionClaim) != session.SessionId.ToString("D") ||
            context.Audiences.Count != 1 || !context.Audiences.Contains(context.Request.ClientId!))
        {
            context.Reject(Errors.InvalidToken);
            return;
        }

        context.Claims["sid"] = session.SessionId.ToString("D");
        context.Claims["identity_kind"] = session.StudentId is null ? "employee" : "student";
        context.Claims["identity_id"] = session.Alias;
    }
}



