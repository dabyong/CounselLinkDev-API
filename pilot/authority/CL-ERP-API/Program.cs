using CounselLink.Erp.Auth;
using CounselLink.Erp.Hosting;

var builder = WebApplication.CreateBuilder(args);
if (builder.Configuration["HostedSynthetic:Profile"] is not null)
    throw new InvalidOperationException("Use the shared host for SmartASP synthetic staging.");
var restricted = RestrictedRuntime.Admit(builder);
if ((!string.Equals(builder.Environment.EnvironmentName, "Synthetic", StringComparison.Ordinal) && !restricted) ||
    !builder.Configuration.GetValue<bool>("Authority:Enabled"))
    throw new InvalidOperationException("Phase 5C requires the guarded synthetic HTTPS authority profile.");

if (restricted)
{
    if (args.Any(argument => argument.StartsWith("--authority-operator", StringComparison.Ordinal) ||
                             argument.StartsWith("--emit-openiddict-ddl", StringComparison.Ordinal)))
        throw new InvalidOperationException("The restricted runtime only supports serving mode.");
    await RestrictedRuntime.VerifyStartup(builder.Configuration, erp: true);
}
await AuthorityHost.Run(builder, args);
