using CounselLink.API.Authorization;

var builder = WebApplication.CreateBuilder(args);
if (builder.Configuration["HostedSynthetic:Profile"] is not null)
    throw new InvalidOperationException("Use the shared host for SmartASP synthetic staging.");
DisposableHost.Configure(builder);
CounselingModule.Add(builder);

var app = builder.Build();
await CounselingModule.Verify(app);
app.UseRouting();
app.Use(PolicyGate.Invoke);
CounselingModule.Map(app, app.Configuration);
app.MapControllers();
app.Run();
