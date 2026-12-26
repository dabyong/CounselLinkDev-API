using CounselLink.API.Authorization;
using CounselLink.Erp.Auth;
using CounselLink.Erp.Portal;
using CounselLink.Hosting;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc.Controllers;

internal enum Module { Authority, Counseling }
internal sealed record ModuleOwner(Module Value);

internal static class HostedHttp
{
    internal static void Compose(WebApplication app)
    {
        app.Use(async (context, next) =>
        {
            if (!HostedStage.Trusted(context))
            {
                context.Response.StatusCode = StatusCodes.Status400BadRequest;
                return;
            }
            await next(context);
        });
        app.UseSwagger();
        app.UseSwaggerUI();
        app.Use(async (context, next) =>
        {
            if (context.Request.Path.StartsWithSegments("/guidance/api"))
            {
                var route = PortalRoutes.Select(context.Request);
                if (route is null)
                {
                    context.Response.StatusCode = StatusCodes.Status404NotFound;
                    return;
                }
                if (!context.Request.Headers.ContainsKey("Authorization") &&
                    context.Request.Cookies[SimpleLogin.BrowserSession] is { } token)
                {
                    if (!HttpMethods.IsGet(context.Request.Method) &&
                        (context.Request.Headers.Origin.Count != 1 ||
                        context.Request.Headers.Origin[0] != HostedStage.Origin))
                    {
                        context.Response.StatusCode = StatusCodes.Status403Forbidden;
                        return;
                    }
                    context.Request.Headers.Authorization = "Bearer " + token;
                }
                var target = route.Path.Split('?', 2);
                context.Request.Path = PathString.FromUriComponent("/" + target[0]);
                context.Request.QueryString = target.Length == 2 ? new QueryString("?" + target[1]) : QueryString.Empty;
            }
            await next(context);
        });
        app.UseRouting();
        if (app.Configuration.GetSection("SimpleAuth:AllowedOrigins").Exists()) app.UseCors();
        app.Use(async (context, next) =>
        {
            var module = GetModule(context.GetEndpoint(), context.Request.Path);
            if (module is null)
            {
                // Keep framework responses such as 405 for a path with the wrong verb.
                if (context.GetEndpoint() is not RouteEndpoint &&
                    context.GetEndpoint()?.DisplayName == "405 HTTP Method Not Supported")
                    await next(context);
                else
                    context.Response.StatusCode = StatusCodes.Status404NotFound;
                return;
            }
            if (context.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } size)
                size.MaxRequestBodySize = module == Module.Authority ? 12 * 1024 : 1024 * 1024;
            await next(context);
        });
        app.UseWhen(IsAuthority, branch => branch.Use(AuthorityHost.Transport));
        app.UseRateLimiter();
        app.UseWhen(IsAuthority, branch => branch.Use(AuthorityHost.ResourceBoundary));
        app.UseWhen(context => GetModule(context.GetEndpoint(), context.Request.Path) == Module.Counseling,
            branch => branch.Use(PolicyGate.Invoke));

        var authority = app.MapGroup("").WithMetadata(new ModuleOwner(Module.Authority));
        SimpleLogin.Map(authority);
        if (app.Configuration["DirectorIntegration:Enabled"] == "true") LegacyDirectorPortal.Map(authority);
        CounselingModule.Map(app.MapGroup("").WithMetadata(new ModuleOwner(Module.Counseling)), app.Configuration,
            remoteWorkloads: false);
        app.MapControllers();
    }

    private static bool IsAuthority(HttpContext context) =>
        GetModule(context.GetEndpoint(), context.Request.Path) == Module.Authority;

    internal static Module? GetModule(Endpoint? endpoint, PathString path)
    {
        if (endpoint?.Metadata.GetMetadata<ControllerActionDescriptor>() is { } action)
        {
            var assembly = action.ControllerTypeInfo.Assembly;
            if (assembly == typeof(CounselingModule).Assembly) return Module.Counseling;
            if (assembly == typeof(AuthorityHost).Assembly) return Module.Authority;
            return null;
        }
        if (endpoint?.Metadata.GetMetadata<ModuleOwner>()?.Value is { } module) return module;
        return null;
    }

    internal static void CheckRoutes(WebApplication app)
    {
        var methodsByRoute = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        var modules = new HashSet<Module>();
        foreach (var route in ((IEndpointRouteBuilder)app).DataSources.SelectMany(source => source.Endpoints).OfType<RouteEndpoint>())
        {
            var module = GetModule(route, PathString.Empty) ??
                throw new InvalidOperationException("An application route has no module owner.");
            modules.Add(module);
            var shape = route.RoutePattern.RawText?.Trim('/') ??
                throw new InvalidOperationException("An application route has no template.");
            if (!methodsByRoute.TryGetValue(shape, out var verbs))
                methodsByRoute.Add(shape, verbs = new HashSet<string>(StringComparer.OrdinalIgnoreCase));
            foreach (var verb in route.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods ?? ["*"])
            {
                if (verbs.Contains("*") || verb == "*" && verbs.Count != 0 || !verbs.Add(verb))
                    throw new InvalidOperationException($"Duplicate HTTP method and template: {verb} /{shape}.");
            }
        }
        if (modules.Count != 2)
            throw new InvalidOperationException("Both application modules are required.");
    }

    internal static void VerifyProtectedStorage(IWebHostEnvironment environment, IConfiguration config)
    {
        var keyPath = ReadPath(config, "Authority:KeyDirectory", directory: true);
        var tickets = ReadPath(config, "Portal:TicketDirectory", directory: true);
        var signing = ReadPath(config, "Authority:SigningCertificate", directory: false);
        var encryption = ReadPath(config, "Authority:EncryptionCertificate", directory: false);
        var issuer = ReadPath(config, "Phase5D:IssuerSigningPublicCertificate", directory: false);
        foreach (var path in new[] { keyPath, tickets, signing, encryption, issuer })
            RequireOutsideSite(environment, path);
        if (Within(keyPath, tickets) || Within(tickets, keyPath))
            throw new InvalidOperationException("The protected key ring and ticket store require separate directories.");
    }

    internal static IConfigurationProvider? LoadProtectedSettings(WebApplicationBuilder builder)
    {
        const string setting = "HostedSynthetic:ProtectedSettingsPath";
        if (string.IsNullOrEmpty(builder.Configuration[setting])) return null;
        var path = ReadPath(builder.Configuration, setting, directory: false);
        RequireOutsideSite(builder.Environment, path);
        try
        {
            builder.Configuration.AddJsonFile(path, optional: false, reloadOnChange: false);
            return ((IConfigurationRoot)builder.Configuration).Providers.Last();
        }
        catch (Exception error) when (error is IOException or FormatException or InvalidOperationException or UnauthorizedAccessException)
        {
            throw new InvalidOperationException("The protected SmartASP settings file could not be loaded.");
        }
    }

    private static void RequireOutsideSite(IWebHostEnvironment environment, string path)
    {
        if (Within(path, environment.ContentRootPath) ||
            !string.IsNullOrEmpty(environment.WebRootPath) && Within(path, environment.WebRootPath))
            throw new InvalidOperationException("Protected files and directories must be outside the publish and document roots.");
    }

    private static string ReadPath(IConfiguration config, string name, bool directory)
    {
        var setting = config[name];
        if (string.IsNullOrWhiteSpace(setting) || !Path.IsPathFullyQualified(setting) ||
            !(directory ? Directory.Exists(setting) : File.Exists(setting)))
            throw new InvalidOperationException($"Configure an existing protected path for {name}.");
        var path = Path.GetFullPath(setting);
        for (var current = path; current is not null; current = Path.GetDirectoryName(current))
        {
            if (File.GetAttributes(current).HasFlag(FileAttributes.ReparsePoint))
                throw new InvalidOperationException("Protected paths must have no filesystem redirections.");
        }
        return path;
    }

    private static bool Within(string path, string root)
    {
        var relative = Path.GetRelativePath(root, path);
        return !Path.IsPathRooted(relative) && relative != ".." &&
            !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal);
    }
}
