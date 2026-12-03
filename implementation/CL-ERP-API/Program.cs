using CounselLink.Erp.Auth;

var builder = WebApplication.CreateBuilder(args);
if (builder.Configuration["HostedSynthetic:Profile"] is not null)
    throw new InvalidOperationException("Use the shared host for SmartASP synthetic staging.");
if (!string.Equals(builder.Environment.EnvironmentName, "Synthetic", StringComparison.Ordinal) ||
    !builder.Configuration.GetValue<bool>("Authority:Enabled"))
    throw new InvalidOperationException("Phase 5C requires the guarded synthetic HTTPS authority profile.");

await AuthorityHost.Run(builder, args);
