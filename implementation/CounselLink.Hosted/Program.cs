using CounselLink.API.Authorization;
using CounselLink.Erp.Auth;
using CounselLink.Erp.Data;
using CounselLink.Erp.Repositories;
using CounselLink.Erp.Resource;
using CounselLink.Hosting;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.Server.IIS;
using Microsoft.EntityFrameworkCore;
using Microsoft.OpenApi;
using System.Threading.RateLimiting;

var builder = WebApplication.CreateBuilder(new WebApplicationOptions { Args = [] });
if (!string.Equals(builder.Environment.EnvironmentName, HostedStage.Profile, StringComparison.Ordinal))
    throw new InvalidOperationException("The combined host is restricted to SmartASP synthetic staging.");
HostedHttp.LoadProtectedSettings(builder);
builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
{
    ["HostedSynthetic:Profile"] = HostedStage.Profile,
    ["HostedSynthetic:AcceptSharedPrivilegedSql"] = "true",
    ["HostedSynthetic:SimpleLogin"] = "true",
    ["Portal:Enabled"] = "false",
    ["Authority:Issuer"] = HostedStage.Origin + "/"
});
foreach (var feature in new[] { "Phase72B:ManagementEnabled", "Phase73A:OperationsEnabled", "Phase73B:CaseTransfersEnabled" })
    builder.Configuration[feature] ??= "true";
foreach (var feature in new[] { "Phase72B:ManagementEnabled", "Phase73A:OperationsEnabled", "Phase73B:CaseTransfersEnabled" })
    builder.Configuration[feature] ??= "true";
foreach (var feature in new[] { "Phase72B:ManagementEnabled", "Phase73A:OperationsEnabled", "Phase73B:CaseTransfersEnabled" })
    builder.Configuration[feature] ??= "true";
HostedStage.Admit(builder);
var passwordPepper = new byte[32];
var configuredPepper = builder.Configuration["HostedSynthetic:PasswordPepper"];
if (configuredPepper is not { Length: 44 } ||
    !Convert.TryFromBase64String(configuredPepper, passwordPepper, out var pepperLength) ||
    pepperLength != passwordPepper.Length)
    throw new InvalidOperationException("HostedSynthetic:PasswordPepper requires a protected 32-byte base64 key.");
var runOperator = args is ["--authority-operator"];
if (args.Length != 0 && !runOperator || runOperator && !Console.IsInputRedirected)
    throw new InvalidOperationException("Only serving startup or redirected operator input is supported.");

builder.Logging.ClearProviders();
builder.Logging.AddSimpleConsole();
builder.Logging.SetMinimumLevel(LogLevel.Warning);
builder.Logging.AddFilter("Microsoft.AspNetCore", LogLevel.None);
builder.Logging.AddFilter("Microsoft.EntityFrameworkCore", LogLevel.None);
builder.Services.Configure<IISServerOptions>(options => options.MaxRequestBodySize = 1024 * 1024);
builder.WebHost.ConfigureKestrel(options => options.AddServerHeader = false);

var config = builder.Configuration;
builder.Services.AddDbContext<ProtocolStore>(options =>
    options.UseSqlServer(HostedStage.Connection(config, enlist: false), sql => sql.UseCompatibilityLevel(150)));
builder.Services.AddSingleton(new AuthoritySettings(config));
var fixture = new SyntheticFixture(HostedStage.Database, "CounselLinkERP.SyntheticStaging",
    "f9d8f52b-11a6-4afc-94f8-930e79d03119",
    "CC143A6FD8A730EAEDAC80DFA037618E2C6A51AA9817C9600829176B510931F5",
    new DateOnly(2031, 2, 15), 443);
fixture = config["HostedSynthetic:CalendarProfile"] switch
{
    null or "Fixture2031" => fixture,
    "Academic2026" => fixture with
    {
        Digest = "95EB2B2A261CCD9A2CD50884929DD532AA2FB6EC9E42A26040801EA3D70CE927",
        PilotYear = 2026, ManifestVersion = 2, FixtureRows = 647, UsePhilippineDate = true
    },
    _ => throw new InvalidOperationException("Select an approved hosted synthetic calendar profile.")
};
builder.Services.AddSingleton(fixture);
builder.Services.AddSingleton(new DirectorCalendar(fixture.PilotYear));
builder.Services.AddScoped<AuthorityData>();
builder.Services.AddSingleton(new Passwords(passwordPepper));
builder.Services.AddMemoryCache();
builder.Services.AddSingleton<SimpleSessions>();
builder.Services.AddScoped<ResourceIdentity>();
builder.Services.AddSingleton<ErpDatabase>();
builder.Services.AddScoped<StudentRepository>();
builder.Services.AddScoped<CalendarRepository>();
builder.Services.AddScoped<DirectoryRepository>();
builder.Services.AddScoped<StudentAccess>();
builder.Services.AddSingleton<CounselorScope>();
builder.Services.AddSingleton<SimpleBridge>();
if (config["DirectorIntegration:Enabled"] == "true")
{
    builder.Services.AddSingleton(new LegacyDirectorPortal(config));
    builder.Services.AddScoped<LegacyDirectorBridgeIssuer>();
}
builder.Services.AddSingleton<ILocalAuthority>(services => services.GetRequiredService<SimpleBridge>());
builder.Services.AddSingleton<ILocalCounselingScope>(services => services.GetRequiredService<SimpleBridge>());
builder.Services.AddControllers(options => options.OutputFormatters
    .OfType<Microsoft.AspNetCore.Mvc.Formatters.SystemTextJsonOutputFormatter>().Single().SupportedMediaTypes.Add("text/plain"));
CounselingModule.Add(builder);

builder.Services.AddSingleton<IDataProtectionProvider, EphemeralDataProtectionProvider>();
builder.Services.AddAntiforgery(options =>
{
    options.Cookie.Name = "__Host-CLSyntheticCsrf";
    options.Cookie.Path = "/";
    options.Cookie.HttpOnly = true;
    options.Cookie.SameSite = SameSiteMode.Strict;
    options.Cookie.SecurePolicy = CookieSecurePolicy.Always;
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
        context.Connection.RemoteIpAddress?.ToString() ?? "unknown", _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = 15, Window = TimeSpan.FromSeconds(60), QueueLimit = 0
        }));
});
var allowed = config.GetSection("SimpleAuth:AllowedOrigins").Get<string[]>() ?? [];
if (allowed.Any(origin => !Uri.TryCreate(origin, UriKind.Absolute, out var uri) ||
        uri.Scheme != "https" || origin != uri.GetLeftPart(UriPartial.Authority) || uri.UserInfo.Length != 0))
    throw new InvalidOperationException("Allowed Angular origins must be exact HTTPS origins.");
if (allowed.Length != 0)
    builder.Services.AddCors(options => options.AddDefaultPolicy(policy =>
        policy.WithOrigins(allowed).AllowAnyMethod().AllowAnyHeader()));

builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(options =>
{
    options.SwaggerDoc("v1", new OpenApiInfo { Title = "CounselLink synthetic API", Version = "v1" });
    options.AddSecurityDefinition("Bearer", new OpenApiSecurityScheme
    {
        Type = SecuritySchemeType.Http, Scheme = "bearer", BearerFormat = "JWT"
    });
    options.AddSecurityRequirement(document => new OpenApiSecurityRequirement
    {
        [new OpenApiSecuritySchemeReference("Bearer", document)] = []
    });
});

await using var app = builder.Build();
HostedHttp.Compose(app);
HostedHttp.CheckRoutes(app);
await AuthorityHost.Verify(app, runOperator);
if (runOperator)
{
    await AuthorityHost.RunOperator(app);
    return;
}
await CounselingModule.Verify(app);
await app.RunAsync();
