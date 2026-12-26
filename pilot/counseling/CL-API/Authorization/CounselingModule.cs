using CounselLink.API.Data;
using CounselLink.API.Repositories;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ApplicationModels;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace CounselLink.API.Authorization;

internal static class CounselingModule
{
    internal static void Add(WebApplicationBuilder builder)
    {
        builder.Services.AddControllers(options => options.Conventions.Add(new CounselingControllerPolicies())).ConfigureApiBehaviorOptions(options =>
        {
            var standard = options.InvalidModelStateResponseFactory;
            options.InvalidModelStateResponseFactory = context =>
            {
                if (context.ActionDescriptor is not ControllerActionDescriptor action ||
                    action.ControllerTypeInfo.Assembly != typeof(CounselingModule).Assembly)
                    return standard(context);
                var path = context.HttpContext.Request.Path.Value?.TrimEnd('/') ?? "";
                if ((path.EndsWith("/clinical-completion", StringComparison.OrdinalIgnoreCase)
                        || path.Equals("/api/clinical/sessions", StringComparison.OrdinalIgnoreCase)
                        || path.Equals("/api/clinical/assessments", StringComparison.OrdinalIgnoreCase))
                    && (HttpMethods.IsPut(context.HttpContext.Request.Method) || HttpMethods.IsPost(context.HttpContext.Request.Method)))
                    return CounselLink.API.Controllers.ClinicalWriteErrors.Invalid("The clinical request contains invalid or missing fields.");
                return standard(context);
            };
        });
        builder.Services.AddSingleton<AuthorityClient>();
        builder.Services.AddSingleton<ErpScopeCredentials>();
        builder.Services.AddScoped<RequestAudit>();
        builder.Services.AddScoped<CounselingScope>();
        builder.Services.TryAddSingleton(new DirectorCalendar(2030));
        builder.Services.AddScoped<DirectorManagement>();
        if (builder.Configuration["PhaseR4B:ConfirmedTransfersEnabled"]=="true")
            throw new InvalidOperationException("Consent-based confirmed transfer is retired.");
        if (builder.Configuration[ConfirmedTransfers.DirectFlag]=="true" && !ConfirmedTransfers.Enabled(builder.Configuration))
            throw new InvalidOperationException("Direct transfer requires the restricted runtime and approved Director features.");
        if (ConfirmedTransfers.Enabled(builder.Configuration)) builder.Services.AddScoped<ConfirmedTransfers>();
        builder.Services.AddScoped<AppointmentProvenance>();
        builder.Services.AddScoped<CounselingAccessFilter>();

        // Preserve the services expected by the current CounselLink controllers.
        builder.Services.AddScoped<IDbConnectionFactory, SqlConnectionFactory>();
        builder.Services.AddScoped<IAppointmentRepository, AppointmentRepository>();
        builder.Services.AddSingleton<ClinicalCompletionKey>();
        builder.Services.AddScoped<ClinicalCompletionRepository>();
        builder.Services.AddScoped<IClinicalRepository, ClinicalRepository>();
        builder.Services.AddScoped<IConstantRepository, ConstantRepository>();
        builder.Services.AddScoped<ICounselorRepository, CounselorRepository>();
        builder.Services.AddScoped<ICounselorAssignmentRepository, CounselorAssignmentRepository>();
        builder.Services.AddScoped<ICounselorScheduleRepository, CounselorScheduleRepository>();
        builder.Services.AddScoped<INotificationRepository, NotificationRepository>();
        builder.Services.AddScoped<IReportRepository, ReportRepository>();
        builder.Services.AddScoped<ICounselorScopedRepository, CounselorScopedRepository>();
        builder.Services.AddScoped<IRescheduleV2Repository, RescheduleV2Repository>();

    }

    internal static async Task Verify(WebApplication app)
    {
        await DisposableHost.CheckSql(app.Configuration);
        _ = app.Services.GetRequiredService<AuthorityClient>();
        if (app.Services.GetService<ILocalAuthority>() is not null) return;
        _ = app.Services.GetRequiredService<ErpScopeCredentials>();
        if (CounselLink.Hosting.HostedStage.Enabled(app.Configuration) &&
            !app.Services.GetRequiredService<ClinicalCompletionKey>().Ready)
            throw new InvalidOperationException("A protected clinical fingerprint key is required.");
    }

    internal static void Map(IEndpointRouteBuilder app, IConfiguration configuration, bool remoteWorkloads = true)
    {
        app.MapGet("/health", () => Results.Ok(new { status = "ok" })).WithMetadata(new EndpointRule(EndpointAccess.Health));
        if (remoteWorkloads)
        {
            app.MapPost("/internal/counseling/erp-scope", ErpScopeEndpoint.Handle).WithMetadata(new EndpointRule(EndpointAccess.ErpScope));
            app.MapGet("/internal/counseling/portal-context",PortalContext.Read)
                .WithMetadata(new EndpointRule(EndpointAccess.PortalContext),new CounselingAccessAttribute(CounselingPolicy.Reference));
        }
        DirectorManagement.Map(app, configuration, combinedCatalog: !remoteWorkloads);
        if (ConfirmedTransfers.Enabled(configuration)) ConfirmedTransfers.Map(app);
        if (configuration["Phase73A:OperationsEnabled"]=="true")
            app.MapPost("/api/appointments/intake",(HttpContext http,IntakeSubmission input,AppointmentProvenance service) =>
                service.OpenIntake(http,input)).WithMetadata(new CounselingAccessAttribute(CounselingPolicy.Student));

    }

    private sealed class CounselingControllerPolicies : IControllerModelConvention
    {
        public void Apply(ControllerModel controller)
        {
            if (controller.ControllerType.Assembly == typeof(CounselingModule).Assembly)
                controller.Filters.Add(new ServiceFilterAttribute(typeof(CounselingAccessFilter)));
        }
    }
}
