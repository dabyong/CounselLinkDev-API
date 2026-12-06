using CounselLink.API.Authorization;
using CounselLink.Hosting;

var builder = WebApplication.CreateBuilder(args);
if (builder.Configuration["HostedSynthetic:Profile"] is not null)
    throw new InvalidOperationException("Use the shared host for SmartASP synthetic staging.");
if (RestrictedRuntime.Admit(builder))
{
    await RestrictedRuntime.VerifyStartup(builder.Configuration, erp: false);
    builder.Services.AddSingleton(new DirectorCalendar(2026));
}
DisposableHost.Configure(builder);
CounselingModule.Add(builder);

var app = builder.Build();
await CounselingModule.Verify(app);
app.UseRouting();
app.Use(PolicyGate.Invoke);
CounselingModule.Map(app, app.Configuration);
app.MapControllers();
app.Run();
